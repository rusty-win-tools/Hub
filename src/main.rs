#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod catalog;
pub mod handoff;
// The WinUI engine also consumes the package API, including recovery and verification.
pub mod packages;
mod preferences;
mod store;
mod views;

use anyhow::{Context as _, Result, ensure};
use catalog::{APPS, Product};
use packages::{Package, Portable, Releases, Source, Version, native_arch};
use preferences::Preferences;
use pulse_ui::{self as p, eframe, egui, native::Hotkey};
use std::{
    path::PathBuf,
    sync::mpsc::{self, Receiver},
    thread,
};

const NAV: [(&str, &str); 5] = [
    ("\u{e80a}", "Apps"),
    ("\u{e896}", "Installed"),
    ("\u{e895}", "Updates"),
    ("\u{e8c8}", "Handoff"),
    ("\u{e713}", "Settings"),
];

#[derive(Default)]
enum Release {
    #[default]
    Unchecked,
    Checking,
    Available(Package),
    Unavailable(String),
}

#[derive(Default)]
struct Entry {
    icon: Option<egui::TextureHandle>,
    installed: Option<Version>,
    release: Release,
    issue: Option<String>,
    shortcut: Option<Hotkey>,
    key_issue: Option<String>,
}

impl Entry {
    fn new(ctx: &egui::Context, app: Product) -> Self {
        let icon = image::load_from_memory_with_format(app.icon, image::ImageFormat::Png)
            .ok()
            .map(|image| {
                let size = [image.width() as usize, image.height() as usize];
                let rgba = image.into_rgba8();
                ctx.load_texture(
                    app.name,
                    egui::ColorImage::from_rgba_unmultiplied(size, &rgba),
                    egui::TextureOptions::LINEAR,
                )
            });
        Self {
            icon,
            ..Self::default()
        }
    }

    fn checked(&mut self, result: Result<Package>) {
        self.release = match result {
            Ok(package) => Release::Available(package),
            Err(e) => Release::Unavailable(format!("{e:#}")),
        };
    }

    fn offer(&self) -> Option<&Package> {
        match &self.release {
            Release::Available(pkg) if self.installed.is_none_or(|v| pkg.version > v) => Some(pkg),
            _ => None,
        }
    }

    fn update(&self) -> bool {
        self.installed.is_some() && self.offer().is_some()
    }
}

#[test]
fn every_catalog_entry_loads_an_offline_icon() {
    let ctx = egui::Context::default();
    for &app in APPS {
        let entry = Entry::new(&ctx, app);
        assert!(
            entry.icon.is_some(),
            "Could not decode the {} icon",
            app.name
        );
    }
}

enum Change {
    Install(usize, Source),
    Remove(usize),
    Appearance,
}
enum Event {
    Scanned(Result<Releases>),
    Checked {
        index: usize,
        review: bool,
        result: Result<Package>,
    },
    Installed(usize, Result<Version>),
}

struct Hub {
    shell: p::Shell,
    portable: Option<Portable>,
    hwnd: isize,
    tab: usize,
    selected: usize,
    query: String,
    group: usize,
    pinned_only: bool,
    prefs: Preferences,
    prefs_issue: Option<String>,
    entries: Vec<Entry>,
    pending: Option<Change>,
    work: Option<Receiver<Event>>,
    status: String,
    light: bool,
    compact: bool,
    files: Vec<handoff::Item>,
    destination: String,
}

impl Hub {
    fn new(cc: &eframe::CreationContext<'_>, shell: p::Shell) -> Self {
        let local = shell.dir.parent().unwrap().to_owned();
        let (prefs, prefs_issue) = match Preferences::read(&shell.dir) {
            Ok(value) => (value, None),
            Err(e) => (
                Preferences::default(),
                Some(format!(
                    "Cannot load library.json. Repair or move the file, then reopen Hub: {e}"
                )),
            ),
        };
        let mut hub = Self {
            shell,
            portable: Portable::detect(local),
            hwnd: p::native::window(cc),
            tab: 0,
            selected: 0,
            query: String::new(),
            group: 0,
            pinned_only: false,
            prefs,
            prefs_issue,
            entries: APPS
                .iter()
                .map(|&app| Entry::new(&cc.egui_ctx, app))
                .collect(),
            pending: None,
            work: None,
            status: "Ready".into(),
            light: false,
            compact: false,
            files: Vec::new(),
            destination: String::new(),
        };
        hub.add_files(std::env::args_os().skip(1).map(PathBuf::from).collect());
        if !hub.files.is_empty() {
            hub.tab = 3;
        }
        hub.scan_local(&cc.egui_ctx);
        hub
    }

    fn scan_local(&mut self, ctx: &egui::Context) {
        for (i, p) in APPS.iter().enumerate() {
            self.refresh(i);
            if let Some(&key) = self.prefs.shortcuts.get(p.name)
                && self.entries[i].installed.is_some()
                && self.entries[i].shortcut.is_none()
            {
                match self.register(ctx, key) {
                    Ok(h) => {
                        self.entries[i].shortcut = Some(h);
                        self.entries[i].key_issue = None;
                    }
                    Err(e) => self.entries[i].key_issue = Some(e.to_string()),
                }
            }
        }
    }

    fn refresh(&mut self, i: usize) {
        let installed = match &self.portable {
            Some(local) => local.installed(APPS[i]),
            None => store::installed(APPS[i]),
        };
        let entry = &mut self.entries[i];
        entry.issue = None;
        entry.installed = match installed {
            Ok(version) => version,
            Err(e) => {
                entry.issue = Some(format!("{e:#}"));
                None
            }
        };
        if entry.installed.is_none() {
            entry.shortcut = None;
            entry.key_issue = None;
        }
    }

    fn register(&self, ctx: &egui::Context, key: char) -> Result<Hotkey> {
        ensure!(
            key.is_ascii_uppercase() || key.is_ascii_digit(),
            "Invalid shortcut"
        );
        use p::native::{MOD_ALT, MOD_CONTROL, MOD_SHIFT};
        Hotkey::register(
            ctx,
            self.hwnd,
            MOD_CONTROL | MOD_ALT | MOD_SHIFT,
            key as u32,
        )
        .context("Shortcut unavailable. Choose a different key.")
    }

    fn set_key(&mut self, ctx: &egui::Context, i: usize, key: Option<char>) -> Result<()> {
        ensure!(self.prefs_issue.is_none(), "Library settings unavailable");
        let mut prefs = self.prefs.clone();
        prefs.assign(APPS[i], key)?;
        let hotkey = key.map(|k| self.register(ctx, k)).transpose()?;
        prefs.write(&self.shell.dir)?;
        self.entries[i].shortcut = hotkey;
        self.entries[i].key_issue = None;
        self.prefs = prefs;
        Ok(())
    }

    fn toggle_pin(&mut self, p: Product) -> Result<()> {
        ensure!(self.prefs_issue.is_none(), "Library settings unavailable");
        let mut prefs = self.prefs.clone();
        if !prefs.pinned.remove(p.name) {
            prefs.pinned.insert(p.name.into());
        }
        prefs.write(&self.shell.dir)?;
        self.prefs = prefs;
        Ok(())
    }

    fn launch(&mut self, i: usize, handoff: bool) {
        let items = if handoff { &self.files[..] } else { &[] };
        let result = match &self.portable {
            Some(local) => packages::launch(local, APPS[i], items),
            None => store::launch(APPS[i], items),
        };
        if let Err(e) = result {
            self.refresh(i);
            self.shell
                .notice(format!("Could not launch {}: {e:#}", APPS[i].title));
        } else if handoff {
            let count = items.iter().filter(|item| item.selected).count();
            let noun = if count == 1 { "item" } else { "items" };
            self.shell.notice(format!(
                "Asked {} to open {count} selected {noun}.",
                APPS[i].title
            ));
        }
    }

    fn run_job(&mut self, ctx: &egui::Context, job: impl FnOnce() -> Event + Send + 'static) {
        let (tx, rx) = mpsc::channel();
        self.work = Some(rx);
        let ctx = ctx.clone();
        thread::spawn(move || {
            let _ = tx.send(job());
            ctx.request_repaint();
        });
    }

    fn rescan(&mut self, ctx: &egui::Context) {
        if self.work.is_some() || self.pending.is_some() {
            return;
        }
        self.scan_local(ctx);
        let Some(local) = self.portable.clone() else {
            self.status = "Store apps refreshed".into();
            return;
        };
        self.status = format!("Checking GitHub for all {} apps...", APPS.len());
        for entry in &mut self.entries {
            entry.release = Release::Checking;
        }
        self.run_job(ctx, move || Event::Scanned(local.catalog()));
    }

    fn check(&mut self, ctx: &egui::Context, index: usize, review: bool) {
        let Some(local) = self.portable.clone() else {
            return;
        };
        if self.work.is_some() || self.pending.is_some() {
            return;
        }
        self.refresh(index);
        self.status = format!("Checking {} on GitHub...", APPS[index].title);
        self.entries[index].release = Release::Checking;
        self.run_job(ctx, move || Event::Checked {
            index,
            review,
            result: local.latest(APPS[index]),
        });
    }

    fn review_install(&mut self, ctx: &egui::Context, i: usize) {
        if self.portable.is_none() || self.work.is_some() || self.pending.is_some() {
            return;
        }
        if let Some(pkg) = self.entries[i].offer() {
            self.pending = Some(Change::Install(i, Source::Github(pkg.clone())));
        } else if !matches!(self.entries[i].release, Release::Available(_)) {
            self.check(ctx, i, true);
        }
    }

    fn execute(&mut self, ctx: &egui::Context, change: Change) -> Result<()> {
        let local = self
            .portable
            .as_ref()
            .context("Manage apps in Microsoft Store")?;
        ensure!(self.work.is_none(), "Wait for the current operation");
        match change {
            Change::Install(i, source) => {
                let root = local.clone();
                self.status = format!("Installing {}...", APPS[i].title);
                self.entries[i].issue = None;
                self.run_job(ctx, move || {
                    Event::Installed(i, packages::install(&root, APPS[i], source))
                });
            }
            Change::Remove(i) => {
                packages::remove(local, APPS[i])?;
                self.refresh(i);
                self.status = format!("Removed {}. Settings retained.", APPS[i].title);
                self.set_key(ctx, i, None)?;
            }
            Change::Appearance => {
                let mut applied = 0;
                for (p, entry) in APPS.iter().zip(&self.entries) {
                    if entry.installed.is_some() && preferences::supports_theme(*p) {
                        preferences::appearance(local.root(), *p, self.light, self.compact)
                            .with_context(|| format!("Could not update {}", p.name))?;
                        applied += 1;
                    }
                }
                self.status =
                    format!("Appearance saved for {applied} apps. Reopen them to see it.");
            }
        }
        Ok(())
    }

    fn poll(&mut self) {
        for i in 0..self.entries.len() {
            if self.entries[i]
                .shortcut
                .as_ref()
                .and_then(Hotkey::take)
                .is_some()
            {
                self.launch(i, false);
            }
        }
        let Some(rx) = &self.work else {
            return;
        };
        let result = rx.try_recv();
        if matches!(result, Err(mpsc::TryRecvError::Empty)) {
            return;
        }
        self.work = None;
        match result {
            Ok(Event::Scanned(Ok(mut releases))) => {
                for (entry, &app) in self.entries.iter_mut().zip(APPS) {
                    entry.checked(releases.take(app, native_arch()));
                }
                let unavailable = self
                    .entries
                    .iter()
                    .filter(|e| matches!(e.release, Release::Unavailable(_)))
                    .count();
                let ready = self
                    .entries
                    .iter()
                    .filter(|e| e.installed.is_none() && e.offer().is_some())
                    .count();
                self.status = format!(
                    "{} checked  /  {ready} ready to install  /  {unavailable} unavailable",
                    APPS.len()
                );
            }
            Ok(Event::Checked {
                index,
                review,
                result,
            }) => {
                let app = APPS[index];
                let entry = &mut self.entries[index];
                entry.checked(result);
                self.status = match &entry.release {
                    Release::Available(package) => {
                        format!("{} {} on GitHub", app.title, package.version)
                    }
                    _ => format!("Could not check {}", app.title),
                };
                if review && let Some(pkg) = entry.offer() {
                    self.selected = index;
                    self.pending = Some(Change::Install(index, Source::Github(pkg.clone())));
                }
            }
            Ok(Event::Installed(i, result)) => match result {
                Ok(v) => {
                    self.refresh(i);
                    self.status = format!("Installed {} {v}", APPS[i].title);
                }
                Err(e) => {
                    self.entries[i].issue = Some(format!("{e:#}"));
                    self.status = format!("Could not install {}", APPS[i].title);
                }
            },
            other => {
                self.status = match other {
                    Ok(Event::Scanned(Err(e))) => format!("{e:#}"),
                    _ => "Background job interrupted. Try again.".into(),
                };
                for e in &mut self.entries {
                    if matches!(e.release, Release::Checking) {
                        e.release = Release::Unavailable(self.status.clone());
                    }
                }
            }
        }
    }
}

fn main() {
    p::run("Hub", Hub::new)
}
