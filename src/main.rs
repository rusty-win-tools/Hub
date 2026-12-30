#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod catalog;
mod packages;
mod preferences;
mod store;
mod views;

use anyhow::{Context as _, Result, ensure};
use catalog::{APPS, Product};
use packages::{Package, Portable, Source, Version};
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
struct Entry {
    icon: Option<egui::TextureHandle>,
    installed: Option<Version>,
    latest: Option<Package>,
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

    fn update(&self) -> bool {
        matches!((&self.latest,self.installed),(Some(pkg),Some(v)) if pkg.version>v)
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
    Checked(usize, Result<Package>),
    Installed(usize, Result<Version>),
    Finished,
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
    files: Vec<PathBuf>,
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
            files: std::env::args_os()
                .skip(1)
                .map(PathBuf::from)
                .filter(|p| p.is_file())
                .collect(),
        };
        if !hub.files.is_empty() {
            hub.tab = 3;
        }
        hub.rescan(&cc.egui_ctx);
        hub
    }

    fn rescan(&mut self, ctx: &egui::Context) {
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
        let args = if handoff { &self.files[..] } else { &[] };
        let result = match &self.portable {
            Some(local) => packages::launch(local, APPS[i], args),
            None => store::launch(APPS[i], args),
        };
        if let Err(e) = result {
            self.refresh(i);
            self.shell
                .notice(format!("Could not launch {}: {e:#}", APPS[i].name));
        } else if handoff {
            self.shell.notice(format!(
                "Opened {} with {} files",
                APPS[i].name,
                self.files.len()
            ));
        }
    }

    fn check(&mut self, ctx: &egui::Context, ids: Vec<usize>) {
        let Some(local) = self.portable.clone() else {
            return;
        };
        if self.work.is_some() || ids.is_empty() {
            return;
        }
        self.status = format!("Checking {} releases...", ids.len());
        for &i in &ids {
            self.entries[i].latest = None;
            self.entries[i].issue = None;
        }
        let (tx, rx) = mpsc::channel();
        self.work = Some(rx);
        let ctx = ctx.clone();
        thread::spawn(move || {
            for i in ids {
                if tx.send(Event::Checked(i, local.latest(APPS[i]))).is_err() {
                    return;
                }
                ctx.request_repaint();
            }
            let _ = tx.send(Event::Finished);
            ctx.request_repaint();
        });
    }

    fn execute(&mut self, ctx: &egui::Context, change: Change) -> Result<()> {
        let local = self
            .portable
            .as_ref()
            .context("Manage apps in Microsoft Store")?;
        ensure!(self.work.is_none(), "Wait for the current operation");
        match change {
            Change::Install(i, source) => {
                let (tx, rx) = mpsc::channel();
                self.work = Some(rx);
                let ctx = ctx.clone();
                let root = local.clone();
                self.status = format!("Installing {}...", APPS[i].name);
                thread::spawn(move || {
                    let result = packages::install(&root, APPS[i], source);
                    let _ = tx.send(Event::Installed(i, result));
                    let _ = tx.send(Event::Finished);
                    ctx.request_repaint();
                });
            }
            Change::Remove(i) => {
                packages::remove(local, APPS[i])?;
                self.refresh(i);
                self.status = format!("Removed {}. Settings retained.", APPS[i].name);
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
        while let Some(rx) = &self.work {
            match rx.try_recv() {
                Ok(Event::Checked(i, res)) => {
                    self.status = format!("Checked {}", APPS[i].name);
                    match res {
                        Ok(pkg) => self.entries[i].latest = Some(pkg),
                        Err(e) => self.entries[i].issue = Some(format!("{e:#}")),
                    }
                }
                Ok(Event::Installed(i, result)) => match result {
                    Ok(v) => {
                        self.refresh(i);
                        self.status = format!("Installed {} {v}", APPS[i].name);
                    }
                    Err(e) => {
                        self.entries[i].issue = Some(format!("{e:#}"));
                        self.status = format!("Could not install {}", APPS[i].name);
                    }
                },
                Ok(Event::Finished) => {
                    if self.status.starts_with("Checked ") {
                        self.status = "Release check finished".into();
                    }
                    self.work = None;
                }
                Err(mpsc::TryRecvError::Empty) => break,
                Err(mpsc::TryRecvError::Disconnected) => {
                    self.status = "Background job interrupted".into();
                    self.work = None;
                }
            }
        }
    }
}

fn main() {
    p::run("Hub", Hub::new)
}
