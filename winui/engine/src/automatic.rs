use super::{installed, releases::Public, transfers::Control};
use anyhow::{Context, Result, ensure};
use rusty_hub_engine::{
    catalog::{APPS, Product},
    packages::{Portable, Version},
};
use serde_json::{Value, json};
use std::{
    fs,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::{Receiver, channel},
    },
    thread::{self, JoinHandle},
    time::{Duration, Instant},
};

const INTERVAL: Duration = Duration::from_secs(6 * 3600);
fn enabled(local: &Portable) -> Result<bool> {
    let file = local.root().join("automatic-updates.json");
    if !file.try_exists()? {
        return Ok(false);
    }
    ensure!(
        file.metadata()?.len() <= 16,
        "Invalid automatic update setting"
    );
    serde_json::from_slice(&fs::read(file)?).context("Cannot read automatic update consent")
}

struct Job {
    stop: Arc<AtomicBool>,
    control: Arc<Control>,
    events: Receiver<Value>,
    task: JoinHandle<Result<()>>,
}

#[derive(Default)]
pub(super) struct Automatic {
    next: Option<Instant>,
    job: Option<Job>,
}

impl Drop for Automatic {
    fn drop(&mut self) {
        self.stop();
        if let Some(job) = self.job.take() {
            let _ = job.task.join();
        }
    }
}

fn scan(
    targets: Vec<(Product, Version)>,
    stop: &AtomicBool,
    mut update: impl FnMut(Product, Version) -> Result<Option<Version>>,
    mut report: impl FnMut(Value) -> Result<()>,
) -> Result<()> {
    for (app, from) in targets {
        if stop.load(Ordering::Relaxed) {
            break;
        }
        report(json!({"current":app.title}))?;
        let result = update(app, from);
        report(json!({
            "name":app.name, "from":from.to_string(),
            "updated":result.as_ref().is_ok_and(Option::is_some),
            "version":result.as_ref().ok().map(|version| version.unwrap_or(from).to_string()),
            "issue":result.err().map(|e| format!("{e:#}"))
        }))?;
    }
    Ok(())
}

impl Automatic {
    pub(super) fn running(&self) -> bool {
        self.job.is_some()
    }

    fn until(&self, now: Instant) -> Duration {
        self.next
            .map_or(Duration::ZERO, |due| due.saturating_duration_since(now))
    }

    pub(super) fn status(&self, local: &Portable) -> Value {
        let preference = enabled(local);
        json!({
            "enabled":preference.as_ref().is_ok_and(|value| *value),
            "issue":preference.err().map(|e| format!("{e:#}")),
            "running":self.running(), "dueMs":self.until(Instant::now()).as_millis()
        })
    }

    pub(super) fn set(&mut self, local: &Portable, r: &Value) -> Result<Value> {
        let value = r["enabled"].as_bool().context("Choose an update setting")?;
        if value {
            ensure!(r["approved"] == true, "Approve automatic updates first");
            ensure!(!self.running(), "Wait for the current check");
        } else {
            self.stop();
        }
        crate::store::save(
            &local.root().join("automatic-updates.json"),
            serde_json::to_vec(&value)?,
        )?;
        self.next = None;
        Ok(self.status(local))
    }

    pub(super) fn start(&mut self, local: &Portable, now: bool) -> Result<Value> {
        ensure!(enabled(local)?, "Automatic updates are off");
        ensure!(!self.running(), "An automatic check is already running");
        let started = Instant::now();
        if !now && !self.until(started).is_zero() {
            return Ok(self.status(local));
        }
        self.next = Some(started + INTERVAL);
        let mut targets = Vec::new();
        let mut skipped = Vec::new();
        let profile = super::workspace::preferences(local, &Value::Null)?;
        let mut locks: std::collections::BTreeSet<String> = profile
            .get("LockedApps")
            .map(|v| serde_json::from_value(v.clone()))
            .transpose()?
            .unwrap_or_default();
        if let Some(plans) = profile["Pending"].as_array() {
            locks.extend(
                plans
                    .iter()
                    .filter_map(|p| p["Name"].as_str().map(str::to_owned)),
            );
        }
        let beta = profile["BetaUpdates"] == true;
        for &app in APPS {
            if app.name == "Hub" || locks.contains(app.name) {
                continue;
            }
            match installed(local, app) {
                Ok(Some(from)) => targets.push((app, from)),
                Ok(None) => {}
                Err(e) => skipped.push(json!({"name":app.name, "issue":format!("{e:#}")})),
            }
        }
        let count = targets.len();
        if count != 0 {
            let local = local.clone();
            let stop = Arc::new(AtomicBool::new(false));
            let signal = stop.clone();
            let control = Arc::new(Control::default());
            let progress = control.clone();
            let (tx, events) = channel();
            let task = thread::Builder::new()
                .name("Hub automatic updates".into())
                .spawn(move || {
                    // Automatic checks use public releases only, never the authenticated CLI fallback.
                    let client = Public::new()?;
                    scan(
                        targets,
                        &signal,
                        |app, from| {
                            ensure!(enabled(&local)?, "Automatic updates are off");
                            ensure!(
                                installed(&local, app)? == Some(from),
                                "Managed copy changed since the check began"
                            );
                            progress.reset();
                            let latest = client.update(&local, app, from, beta, &progress)?;
                            let actual =
                                installed(&local, app)?.context("The managed copy was removed")?;
                            ensure!(
                                actual == latest.unwrap_or(from),
                                "Managed copy changed during the check"
                            );
                            Ok(latest)
                        },
                        |mut event| {
                            if event["updated"] == true {
                                let app = super::product(&event)?;
                                let installed = installed(&local, app)?
                                    .context("The managed app disappeared")?;
                                if let Some(tag) = super::channels::preview(&local, app, installed)
                                {
                                    event["version"] = json!(tag.trim_start_matches('v'));
                                }
                            }
                            Ok(tx.send(event)?)
                        },
                    )
                })?;
            self.job = Some(Job {
                stop,
                control,
                events,
                task,
            });
        }
        let mut status = self.status(local);
        status["count"] = json!(count);
        status["skipped"] = json!(skipped);
        Ok(status)
    }

    pub(super) fn poll(&mut self) -> Result<Value> {
        let job = self.job.as_ref().context("No active automatic check")?;
        let transfer = job.control.status();
        let done = job.task.is_finished();
        let events: Vec<_> = job.events.try_iter().collect();
        let stopped = job.stop.load(Ordering::Relaxed);
        if done {
            self.job
                .take()
                .context("Automatic check already completed")?
                .task
                .join()
                .map_err(|_| {
                    anyhow::anyhow!("The automatic update worker stopped unexpectedly")
                })??;
        }
        Ok(json!({"done":done,"stopped":stopped,"events":events,"transfer":transfer}))
    }

    pub(super) fn control(&self, action: &str) -> Result<Value> {
        ensure!(
            matches!(action, "pause" | "resume"),
            "Use Stop after current for automatic updates"
        );
        self.job
            .as_ref()
            .context("No active automatic download")?
            .control
            .change(action)
    }

    pub(super) fn stop(&self) {
        if let Some(job) = &self.job {
            job.stop.store(true, Ordering::Relaxed);
            job.control.stop_after_current();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stops_between_products_and_keeps_going_after_a_failure() -> Result<()> {
        let stop = AtomicBool::new(false);
        let from = Version(1, 0, 0);
        let mut results = Vec::new();
        scan(
            APPS.iter().take(3).map(|&app| (app, from)).collect(),
            &stop,
            |app, _| {
                if app.name == APPS[0].name {
                    anyhow::bail!("Offer unavailable")
                }
                stop.store(true, Ordering::Relaxed);
                Ok(Some(Version(1, 1, 0)))
            },
            |event| {
                if event.get("current").is_none() {
                    results.push(event);
                }
                Ok(())
            },
        )?;
        assert_eq!(results.len(), 2);
        assert_eq!(results[0]["issue"], "Offer unavailable");
        assert_eq!(results[1]["updated"], true);
        Ok(())
    }

    #[test]
    fn a_suspended_window_can_resume_one_due_check() {
        let now = Instant::now();
        let schedule = Automatic {
            next: Some(now + INTERVAL),
            job: None,
        };
        assert!(
            !schedule
                .until(now + Duration::from_secs(5 * 3600))
                .is_zero()
        );
        assert!(
            schedule
                .until(now + Duration::from_secs(7 * 3600))
                .is_zero()
        );
    }
}
