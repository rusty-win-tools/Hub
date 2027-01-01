use super::{Review, installed, product};
use anyhow::{Context, Result, ensure};
use rusty_hub_engine::{
    catalog::Product,
    packages::{self, Portable},
};
use serde_json::{Value, json};
use std::{
    fs, io,
    os::windows::fs::OpenOptionsExt,
    process::{Child, Command, Stdio},
    sync::{
        Arc,
        atomic::{AtomicBool, AtomicU8, AtomicU64, Ordering::Relaxed},
    },
    thread::{self, JoinHandle},
    time::Duration,
};

const WAITING: u8 = 1;
const TRANSFERRING: u8 = 2;
const VERIFYING: u8 = 3;
const PAUSED: u8 = 4;
const CANCELLED: u8 = 5;
const SUSPENDED: u8 = 6;
const CANCEL_MESSAGE: &str = "Download cancelled. No package was replaced.";

#[derive(Default)]
pub(super) struct Control {
    size: AtomicU64,
    bytes: AtomicU64,
    offset: AtomicU64,
    phase: AtomicU8,
    stopping: AtomicBool,
}

impl Control {
    pub(super) fn start(&self, size: u64, offset: u64) {
        self.size.store(size, Relaxed);
        self.offset.store(offset, Relaxed);
        self.bytes.store(offset, Relaxed);
        let _ = self.phase.try_update(Relaxed, Relaxed, |phase| {
            (!matches!(phase, CANCELLED | SUSPENDED)).then_some(TRANSFERRING)
        });
    }

    pub(super) fn received(&self, bytes: u64) {
        self.bytes.store(bytes, Relaxed);
    }

    pub(super) fn cancelled(&self) -> bool {
        self.phase.load(Relaxed) == CANCELLED
    }

    pub(super) fn checkpoint(&self) -> Result<()> {
        while self.phase.load(Relaxed) == PAUSED {
            thread::sleep(Duration::from_millis(80));
        }
        ensure!(
            self.phase.load(Relaxed) != SUSPENDED,
            "Download saved for later"
        );
        ensure!(!self.cancelled(), CANCEL_MESSAGE);
        Ok(())
    }

    pub(super) fn verifying(&self) -> Result<()> {
        loop {
            self.checkpoint()?;
            if self
                .phase
                .compare_exchange(TRANSFERRING, VERIFYING, Relaxed, Relaxed)
                .is_ok()
            {
                return Ok(());
            }
        }
    }

    pub(super) fn reset(&self) {
        self.phase.store(0, Relaxed);
        self.bytes.store(0, Relaxed);
        self.offset.store(0, Relaxed);
        self.size.store(0, Relaxed);
    }

    pub(super) fn status(&self) -> Value {
        let phase = match self.phase.load(Relaxed) {
            WAITING => "Waiting for app to close",
            PAUSED => "Paused",
            SUSPENDED => "Saving for restart",
            CANCELLED => "Cancelling",
            TRANSFERRING => "Downloading",
            VERIFYING => "Verifying and installing",
            _ => "Connecting",
        };
        json!({"phase":phase, "bytes":self.bytes.load(Relaxed), "size":self.size.load(Relaxed),
            "offset":self.offset.load(Relaxed)})
    }

    pub(super) fn change(&self, command: &str) -> Result<Value> {
        match command {
            "cancel" | "suspend" => {
                let next = if command == "suspend" {
                    SUSPENDED
                } else {
                    CANCELLED
                };
                ensure!(
                    self.phase
                        .try_update(Relaxed, Relaxed, |phase| {
                            (!matches!(phase, VERIFYING | CANCELLED | SUSPENDED)).then_some(next)
                        })
                        .is_ok(),
                    "Finishing verification. Please wait."
                );
            }
            "pause" if !self.stopping.load(Relaxed) => {
                let _ = self
                    .phase
                    .compare_exchange(TRANSFERRING, PAUSED, Relaxed, Relaxed);
            }
            "resume" => {
                let _ = self
                    .phase
                    .compare_exchange(PAUSED, TRANSFERRING, Relaxed, Relaxed);
            }
            _ => anyhow::bail!("Invalid transfer action"),
        }
        Ok(self.status())
    }

    pub(super) fn stop_after_current(&self) {
        self.stopping.store(true, Relaxed);
        let _ = self.change("resume");
    }

    pub(super) fn wait_for_exit(&self, local: &Portable, app: Product) -> Result<()> {
        let exe = packages::target(local, app);
        loop {
            self.checkpoint()?;
            match fs::File::options().write(true).share_mode(0).open(&exe) {
                Ok(_) => return Ok(()),
                Err(e) if matches!(e.raw_os_error(), Some(32 | 33)) => {
                    ensure!(
                        !self.stopping.load(Relaxed),
                        "Stopped while waiting for the app to close"
                    );
                    let _ = self.phase.compare_exchange(0, WAITING, Relaxed, Relaxed);
                    thread::sleep(Duration::from_millis(500));
                }
                Err(e) => return Err(e).context("Could not check the managed launcher"),
            }
        }
    }
}

struct Trial {
    app: Product,
    local: Portable,
    child: Child,
}

struct Completion {
    details: Value,
    trial: Option<Trial>,
}

struct Job {
    ticket: u64,
    resumable: bool,
    control: Arc<Control>,
    worker: JoinHandle<Result<Completion>>,
}

#[derive(Default)]
pub(super) struct Manager {
    active: Option<Job>,
    trials: Vec<Trial>,
}

fn install(
    local: &Portable,
    app: Product,
    review: Review,
    control: &Control,
    wait: bool,
) -> Result<Completion> {
    let mut trial = None;
    let mut details = json!({"version":review.package.version.to_string()});
    if review.repair.is_some() || review.once {
        let stage = tempfile::Builder::new()
            .prefix("session-")
            .tempdir_in(local.root())?;
        let copy = Portable::detect(stage.path().to_owned()).context("Use standalone Hub")?;
        let tag = review.package.tag();
        review.package.install(&copy, app, None, None, control)?;
        if let Some(key) = review.repair {
            details["retained"] = json!(packages::repair(local, app, &key, &copy)?);
            super::channels::remember(local, app, &tag)?;
        } else {
            let executable = packages::target(&copy, app);
            let child = Command::new(&executable)
                .current_dir(executable.parent().context("No app directory")?)
                .stdin(Stdio::null())
                .stdout(Stdio::null())
                .stderr(Stdio::null())
                .spawn()
                .context("Could not start this temporary copy")?;
            // Only remove the verified package after exit, never arbitrary files saved beside it.
            let _ = stage.keep();
            trial = Some(Trial {
                app,
                local: copy,
                child,
            });
        }
    } else {
        if wait && review.from.is_some() {
            control.wait_for_exit(local, app)?;
        }
        control.checkpoint()?;
        review
            .package
            .install(local, app, review.from, review.from_created, control)?;
    }
    if !review.once {
        details["created"] = json!(super::channels::created(local, app)?);
    }
    Ok(Completion { details, trial })
}

impl Manager {
    pub(super) fn running(&self) -> bool {
        self.active.is_some()
    }

    pub(super) fn pack(
        &mut self,
        local: &Portable,
        app: Product,
        request: &Value,
        review: Review,
    ) -> Result<Value> {
        let folder =
            std::path::PathBuf::from(request["folder"].as_str().context("Choose a pack folder")?);
        let local = local.clone();
        self.spawn(review.ticket, false, move |control| {
            review.package.save_pack(&local, app, &folder, control)?;
            Ok(Completion {
                details: json!({"saved":app.name}),
                trial: None,
            })
        })
    }

    pub(super) fn start(
        &mut self,
        local: &Portable,
        request: &Value,
        review: Review,
    ) -> Result<Value> {
        ensure!(!self.running(), "Finish the current download first");
        let app = product(request)?;
        ensure!(
            request["approved"] == true && request["ticket"] == review.ticket,
            "Review this release first"
        );
        if review.repair.is_none() {
            ensure!(
                installed(local, app)? == review.from,
                "The managed copy changed after review"
            );
        }
        let local = local.clone();
        let ticket = review.ticket;
        let wait = request["whenClosed"] == true;
        let resumable = !review.once && review.repair.is_none();
        self.spawn(ticket, resumable, move |control| {
            install(&local, app, review, control, wait)
        })
    }

    pub(super) fn stage_hub(
        &mut self,
        local: &Portable,
        update: super::news::HubUpdate,
    ) -> Result<Value> {
        let local = local.clone();
        self.spawn(update.ticket, false, move |control| {
            Ok(Completion {
                details: update.stage(&local, control)?,
                trial: None,
            })
        })
    }

    fn spawn(
        &mut self,
        ticket: u64,
        resumable: bool,
        work: impl FnOnce(&Control) -> Result<Completion> + Send + 'static,
    ) -> Result<Value> {
        ensure!(!self.running(), "Finish the current download first");
        let control = Arc::new(Control::default());
        let signal = control.clone();
        let worker = thread::Builder::new()
            .name("Hub download".into())
            .spawn(move || work(&signal))?;
        self.active = Some(Job {
            ticket,
            resumable,
            control,
            worker,
        });
        Ok(json!(true))
    }

    pub(super) fn poll(&mut self, request: &Value) -> Result<Value> {
        let job = self.active.as_ref().context("No active download")?;
        ensure!(
            request["ticket"] == job.ticket,
            "This download has finished"
        );
        if let Some(change) = request["control"].as_str() {
            ensure!(
                change != "suspend" || job.resumable,
                "This transfer cannot be saved for restart"
            );
            return job.control.change(change);
        }
        if !job.worker.is_finished() {
            return Ok(job.control.status());
        }
        let job = self.active.take().context("No active download")?;
        let result = job
            .worker
            .join()
            .map_err(|_| anyhow::anyhow!("Download stopped unexpectedly"))?;
        if job.control.phase.load(Relaxed) == SUSPENDED {
            return Ok(json!({"done":{"suspended":true}}));
        }
        // A failed read can race with Cancel. Never put a cancelled transfer back on the retry queue.
        ensure!(!job.control.cancelled(), CANCEL_MESSAGE);
        let result = result?;
        if let Some(trial) = result.trial {
            self.trials.push(trial);
        }
        Ok(json!({"done":result.details}))
    }

    pub(super) fn reap(&mut self) -> Result<Value> {
        let mut retained = Vec::new();
        let mut index = 0;
        while index < self.trials.len() {
            if self.trials[index].child.try_wait()?.is_none() {
                index += 1;
                continue;
            }
            let trial = self.trials.swap_remove(index);
            let root = trial.local.root();
            if packages::remove(&trial.local, trial.app).is_ok() {
                for part in [
                    root.join(r"Rusty\apps").join(trial.app.name),
                    root.join(r"Rusty\apps"),
                    root.join("Rusty"),
                    root.to_owned(),
                ] {
                    if let Err(err) = fs::remove_dir(&part)
                        && err.kind() != io::ErrorKind::NotFound
                    {
                        break;
                    }
                }
            }
            if root.try_exists()? {
                retained.push(root.to_owned());
            }
        }
        Ok(json!({"active":self.trials.len(),"retained":retained}))
    }
}

impl Drop for Manager {
    fn drop(&mut self) {
        if let Some(job) = self.active.take() {
            let _ = job
                .control
                .change(if job.resumable { "suspend" } else { "cancel" });
            if let Ok(Ok(result)) = job.worker.join()
                && let Some(trial) = result.trial
            {
                self.trials.push(trial);
            }
        }
        let _ = self.reap();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_locked_launcher_can_be_waited_out_or_cancelled() -> Result<()> {
        let (_dir, local) = super::super::tests::isolated()?;
        let app = rusty_hub_engine::catalog::APPS[0];
        let exe = packages::target(&local, app);
        fs::create_dir_all(exe.parent().unwrap())?;
        fs::write(&exe, b"unchanged")?;
        for action in ["close", "cancel", "stop"] {
            let locked = fs::File::options().read(true).share_mode(0).open(&exe)?;
            let control = Control::default();
            thread::scope(|scope| -> Result<()> {
                let worker = scope.spawn(|| control.wait_for_exit(&local, app));
                for _ in 0..200 {
                    if control.phase.load(Relaxed) == WAITING || worker.is_finished() {
                        break;
                    }
                    thread::sleep(Duration::from_millis(10));
                }
                let waiting = control.phase.load(Relaxed) == WAITING;
                match action {
                    "cancel" => {
                        control.change("cancel")?;
                    }
                    "stop" => control.stop_after_current(),
                    _ => {}
                }
                if action == "close" || !waiting {
                    drop(locked);
                }
                assert_eq!(worker.join().unwrap().is_ok(), action == "close");
                assert!(waiting);
                Ok(())
            })?;
        }
        assert_eq!(fs::read(exe)?, b"unchanged");
        Ok(())
    }

    #[test]
    fn suspending_a_reviewed_transfer_keeps_the_partial_for_the_next_session() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("download.part");
        let mut manager = Manager::default();
        let part = path.clone();
        manager.spawn(1, true, move |control| {
            control.start(128, 0);
            fs::write(part, [7u8; 56])?;
            control.received(56);
            control.change("pause")?;
            control.checkpoint()?;
            anyhow::bail!("Not suspended")
        })?;
        let poll = json!({"ticket":1});
        for _ in 0..200 {
            if manager.poll(&poll)?["phase"] == "Paused" {
                break;
            }
            thread::sleep(Duration::from_millis(5));
        }
        assert_eq!(manager.poll(&poll)?["bytes"], 56);
        manager.poll(&json!({"ticket":1,"control":"suspend"}))?;
        for _ in 0..200 {
            if let Some(done) = manager.poll(&poll)?.get("done") {
                assert_eq!(done["suspended"], true);
                assert_eq!(fs::read(path)?, [7u8; 56]);
                return Ok(());
            }
            thread::sleep(Duration::from_millis(5));
        }
        anyhow::bail!("Suspension timed out")
    }

    #[test]
    fn accepted_cancellation_wins_over_a_concurrent_network_error() -> Result<()> {
        let mut manager = Manager::default();
        manager.spawn(1, true, |_| anyhow::bail!("Connection timed out"))?;
        manager.poll(&json!({"ticket":1,"control":"cancel"}))?;
        for _ in 0..200 {
            if let Err(error) = manager.poll(&json!({"ticket":1})) {
                assert!(error.to_string().contains("cancelled"));
                assert!(!manager.running());
                return Ok(());
            }
            thread::sleep(Duration::from_millis(5));
        }
        anyhow::bail!("Cancellation timed out")
    }

    #[test]
    fn a_paused_transfer_can_be_cancelled_without_installing() -> Result<()> {
        let control = Control::default();
        control.start(200, 48);
        control.received(83);
        let paused = control.change("pause")?;
        assert_eq!(paused["phase"], "Paused");
        assert_eq!(paused["offset"], 48);
        assert_eq!(control.change("resume")?["bytes"], 83);
        control.change("pause")?;
        control.change("cancel")?;
        assert!(control.checkpoint().is_err());
        control.start(200, 0);
        assert!(control.verifying().is_err());
        let committed = Control::default();
        committed.start(200, 0);
        committed.verifying()?;
        assert!(committed.change("cancel").is_err());
        Ok(())
    }
}
