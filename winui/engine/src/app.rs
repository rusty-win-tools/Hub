#[path = "automatic.rs"]
mod automatic;
#[path = "channels.rs"]
mod channels;
#[path = "news.rs"]
mod news;
#[path = "portable.rs"]
mod portable;
pub(crate) use portable::update_portable;
#[path = "profiles.rs"]
mod profiles;
#[path = "releases.rs"]
mod releases;
#[path = "tools.rs"]
mod tools;
#[path = "transfers.rs"]
mod transfers;
#[path = "workspace.rs"]
mod workspace;

use anyhow::{Context, Result, bail, ensure};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use profiles::Profiles;
use releases::{Artifact, Public};
use rusty_hub_engine::{
    catalog::{APPS, GROUPS, Product},
    handoff::{self, Item},
    microsoft_store,
    packages::{self, Portable, Releases, Source, Version},
    preferences::{Preferences, supports_theme},
};
use serde_json::{Value, json};
use std::{
    collections::{BTreeSet, HashMap},
    fs,
    os::windows::fs::MetadataExt,
    path::{Component, Path, PathBuf},
    process::{Command, Stdio},
};
use windows_sys::Win32::{
    Storage::FileSystem::{FILE_ATTRIBUTE_REPARSE_POINT, GetDriveTypeW},
    System::WindowsProgramming::DRIVE_REMOTE,
};

struct Review {
    ticket: u64,
    from: Option<Version>,
    from_created: Option<u64>,
    package: Artifact,
    repair: Option<String>,
    once: bool,
    pack: bool,
}

enum Catalog {
    SignedIn(Releases),
    Public(Public),
    Beta(Public),
}

impl Catalog {
    fn offer(
        &mut self,
        local: &Portable,
        app: Product,
        from: Option<Version>,
    ) -> Result<(String, Option<Artifact>)> {
        match self {
            Self::SignedIn(releases) => {
                let package = releases.take(app, packages::native_arch())?;
                Ok((
                    format!("v{}", package.version),
                    channels::newer(local, app, from, package.version, "").then(|| package.into()),
                ))
            }
            Self::Public(client) => {
                let latest = client.latest(app)?;
                let package = channels::newer(local, app, from, latest, "")
                    .then(|| client.package(app, latest))
                    .transpose()?;
                Ok((format!("v{latest}"), package))
            }
            Self::Beta(client) => {
                let release = channels::latest(client, app.name, true)?;
                let (version, tag) = channels::build(&release, true)?;
                let package = channels::newer(local, app, from, version, tag)
                    .then(|| client.release_package(app, &release))
                    .transpose()?;
                Ok((tag.to_owned(), package))
            }
        }
    }
}

#[derive(Default)]
pub struct Engine {
    serial: u64,
    reviews: HashMap<&'static str, Review>,
    offline: Option<releases::PackReview>,
    items: Vec<Item>,
    workflow: Vec<Item>,
    automatic: automatic::Automatic,
    transfers: transfers::Manager,
    hub_update: Option<news::HubUpdate>,
    library_lock: Option<fs::File>,
    catalog: Option<Catalog>,
}

fn product(r: &Value) -> Result<Product> {
    APPS.iter()
        .copied()
        .find(|p| Some(p.name) == r["name"].as_str())
        .context("Select an app in the Hub catalog")
}

fn installed(local: &Portable, app: Product) -> Result<Option<Version>> {
    local.installed(app)
}

fn pins(local: &Portable) -> Result<BTreeSet<String>> {
    match fs::read(local.root().join("pins.json")) {
        Ok(data) => serde_json::from_slice(&data).context("Cannot read Hub pins"),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(BTreeSet::new()),
        Err(e) => Err(e.into()),
    }
}

fn current(local: &Portable, app: Product, r: &Value) -> Result<Option<Version>> {
    let version = installed(local, app)?;
    ensure!(
        json!(version.map(|v| v.to_string())) == r["from"],
        "The managed copy changed. Refresh your library first."
    );
    if let Some(expected) = r.get("created") {
        ensure!(
            expected == &json!(version.map(|_| channels::created(local, app)).transpose()?),
            "The installed package changed. Refresh your library first."
        );
    }
    Ok(version)
}

fn local_item(path: &Path) -> Result<Item> {
    ensure!(
        crate::store::local(path) && !path.components().any(|c| c == Component::ParentDir),
        "Choose absolute local paths"
    );
    let drive = [u16::from(path.as_os_str().as_encoded_bytes()[0]), 58, 92, 0];
    ensure!(
        unsafe { GetDriveTypeW(drive.as_ptr()) } != DRIVE_REMOTE,
        "Choose a local drive"
    );
    for part in path.ancestors().collect::<Vec<_>>().into_iter().rev() {
        ensure!(
            part.symlink_metadata()?.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
            "Choose original local items, not links or junctions"
        );
    }
    Item::open(path)
}

fn launch(local: &Portable, app: Product, items: &[Item], source: &str) -> Result<u32> {
    for item in items.iter().filter(|item| item.selected) {
        local_item(&item.path)?;
    }
    let (version, file) = if source == "Hub" {
        (
            installed(local, app)?.context("Import or install this app first")?,
            packages::target(local, app),
        )
    } else {
        let (version, file) = workspace::external(local, app, &workspace::links(local)?, source)?;
        let Some(file) = file else {
            return microsoft_store::launch_process(app, items);
        };
        (version, file)
    };
    let mut command = Command::new(&file);
    if source == "Hub" {
        Profiles::read(local)?.prepare(local, app, &mut command)?;
    }
    if !items.is_empty() {
        let (mode, paths) = handoff::prepare(app.name, version, items)?;
        command.args(mode.switch()).args(paths);
    }
    // A launched app must not inherit either side of the JSON-lines transport.
    let child = command
        .current_dir(file.parent().context("Invalid managed path")?)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .context("Could not open the managed app")?;
    Ok(child.id())
}

impl Engine {
    fn checked_paths(paths: Vec<PathBuf>) -> Result<Vec<Item>> {
        ensure!(
            (1..=handoff::LIMIT).contains(&paths.len()),
            "Choose 1–64 local items"
        );
        let mut incoming = Vec::new();
        let mut distinct = BTreeSet::new();
        for path in paths {
            let item = local_item(&path)?;
            if distinct.insert(item.path.clone()) {
                incoming.push(item);
            }
        }
        Ok(incoming)
    }

    fn add_paths(&mut self, paths: Vec<PathBuf>) -> Result<()> {
        let incoming = Self::checked_paths(paths)?;
        let existing = self
            .items
            .iter()
            .filter(|item| !incoming.iter().any(|new| new.path == item.path))
            .count();
        ensure!(
            existing + incoming.len() <= handoff::LIMIT,
            "Choose at most 64 items in total"
        );
        for item in incoming {
            if let Some(old) = self.items.iter_mut().find(|i| i.path == item.path) {
                *old = item;
            } else {
                self.items.push(item);
            }
        }
        Ok(())
    }

    pub fn handle(&mut self, r: &Value) -> Result<Value> {
        let local = Portable::detect(crate::data_dir()?)
            .context("Managing apps requires an unpackaged copy of Hub")?
            .with_recovery();
        if self.library_lock.is_none() {
            local_item(local.root())?;
            let lock = fs::OpenOptions::new()
                .create(true)
                .truncate(false)
                .read(true)
                .write(true)
                .open(local.root().join("library.lock"))?;
            lock.try_lock()
                .context("Another Hub window is managing this library")?;
            self.library_lock = Some(lock);
        }
        self.run(&local, r)
    }

    fn run(&mut self, local: &Portable, r: &Value) -> Result<Value> {
        let op = r["op"].as_str().unwrap_or_default();
        ensure!(
            !self.transfers.running()
                || matches!(op, "transfer" | "workspace" | "matches" | "trials"),
            "Finish the current download first"
        );
        ensure!(
            !self.automatic.running()
                || !matches!(
                    op,
                    "review"
                        | "beginDownload"
                        | "savePack"
                        | "importPack"
                        | "stageHub"
                        | "apply"
                        | "import"
                        | "remove"
                        | "open"
                        | "send"
                        | "sendWorkflow"
                        | "startCatalog"
                        | "managedAppearance"
                        | "shortcut"
                        | "rollback"
                        | "verify"
                        | "restoreKeys"
                        | "link"
                        | "health"
                ),
            "Wait for automatic updates to finish or stop after the current app"
        );
        match op {
            "transfer" => self.transfers.poll(r),
            "discardPartial" => releases::discard_partial(local, product(r)?, r),
            "trials" => self.transfers.reap(),
            "automaticControl" => self
                .automatic
                .control(r["control"].as_str().unwrap_or_default()),
            "quick" => tools::run(r),
            "sampleRoutes" => tools::sample_routes(r),
            "releaseInfo" => news::preview(product(r)?, r["beta"] == true),
            "news" => news::feed(),
            "screenshots" => news::screenshots(product(r)?),
            "hubRelease" => {
                self.hub_update = None;
                self.serial += 1;
                let (offer, details) = news::HubUpdate::review(self.serial, r)?;
                self.hub_update = Some(offer);
                Ok(details)
            }
            "stageHub" => {
                ensure!(
                    r["approved"] == true
                        && self
                            .hub_update
                            .as_ref()
                            .is_some_and(|offer| r["ticket"] == offer.ticket),
                    "Review this Hub release before downloading"
                );
                self.transfers
                    .stage_hub(local, self.hub_update.take().context("Hub review expired")?)
            }
            "workspace" => workspace::preferences(local, r),
            "restoreKeys" => workspace::restore_keys(local, r),
            "link" => workspace::link(local, r),
            "health" => workspace::health(local),
            "packContents" => {
                self.offline = None;
                self.serial += 1;
                let (review, rows) = releases::PackReview::read(self.serial, r)?;
                self.offline = Some(review);
                Ok(rows)
            }
            "importPack" => self
                .offline
                .as_mut()
                .context("Review this pack first")?
                .import(local, r),
            "verify" => {
                let app = product(r)?;
                packages::verify(local, app)?;
                Ok(json!(true))
            }
            "rollback" => {
                ensure!(r["approved"] == true, "Review the earlier version first");
                ensure!(
                    self.automatic.status(local)["enabled"] == false,
                    "Turn off automatic updates before rolling back"
                );
                let app = product(r)?;
                let from = current(local, app, r)?.context("Missing managed copy")?;
                let target = packages::version(
                    r["previous"]
                        .as_str()
                        .context("Choose a previous version")?,
                )?;
                ensure!(target < from, "No earlier version to restore");
                self.reviews.remove(app.name);
                Ok(json!(packages::rollback(local, app, target)?.to_string()))
            }
            "setAutomatic" => self.automatic.set(local, r),
            "automaticStatus" => Ok(self.automatic.status(local)),
            "startAutomatic" => {
                ensure!(
                    self.catalog.is_none(),
                    "Finish the manual release check first"
                );
                let result = self.automatic.start(local, r["now"] == true)?;
                if self.automatic.running() {
                    self.reviews.clear();
                }
                Ok(result)
            }
            "pollAutomatic" => self.automatic.poll(),
            "stopAutomatic" => {
                self.automatic.stop();
                Ok(json!(true))
            }
            "managedAppearance" => Profiles::change(local, r),
            "library" => {
                let pinned = pins(local)?;
                let links = workspace::links(local)?;
                let prefs = Preferences::read(local.root()).ok();
                let profiles = Profiles::read(local);
                let mut entries = Vec::new();
                for &app in APPS {
                    let (version, issue) = match installed(local, app) {
                        Ok(None) if packages::repair_key(local, app).is_ok() => (
                            None,
                            Some("The launcher is missing. Repair this copy.".into()),
                        ),
                        Ok(v) => (v.map(|v| v.to_string()), None),
                        Err(e) => (None, Some(format!("{e:#}"))),
                    };
                    entries.push(json!({
                        "name":app.name, "title":app.title, "group":app.group,
                        "detail":app.detail, "version":version, "issue":issue,
                        "preview":version.as_deref().and_then(|s| packages::version(s).ok()).and_then(|v| channels::preview(local, app, v)),
                        "created":version.as_ref().and_then(|_| channels::created(local, app).ok()),
                        "handoff":app.handoff_detail(),
                        "store":app.store_id().is_some(),
                        "copies":workspace::copies(local, app, &links),
                        "previous":packages::previous(local, app).ok().flatten().map(|v| v.to_string()),
                        "pinned":pinned.contains(app.name),
                        "theme":supports_theme(app),
                        "shortcut":prefs.as_ref().and_then(|p| p.shortcuts.get(app.name)),
                        "icon":(r["icons"] == true).then(|| STANDARD.encode(app.icon))
                    }));
                }
                Ok(json!({
                    "entries":entries, "groups":GROUPS, "arch":packages::native_arch(),
                    "samples": (r["icons"] == true).then(tools::examples),
                    "automatic":self.automatic.status(local),
                    "profiles": profiles.as_ref().ok(),
                    "profileIssue": profiles.err().map(|e| format!("{e:#}")),
                    "folder":local.root().join("Rusty").join("apps")
                }))
            }
            "matches" => {
                let query = r["query"].as_str().unwrap_or_default();
                Ok(json!(workspace::search(query, r["handoff"] == true)))
            }
            "shortcut" => {
                let app = product(r)?;
                let key: Option<char> = serde_json::from_value(r["key"].clone())?;
                ensure!(
                    key.is_none() || installed(local, app)?.is_some(),
                    "Choose an installed Hub copy"
                );
                let mut prefs = Preferences::read(local.root())?;
                prefs.assign(app, key)?;
                prefs.write(local.root())?;
                Ok(json!(true))
            }
            "startCatalog" => {
                ensure!(r["approved"] == true, "Authorize a catalog check first");
                self.catalog = Some(if r["beta"] == true {
                    Catalog::Beta(Public::new()?)
                } else {
                    match local.catalog() {
                        Ok(listings) => Catalog::SignedIn(listings),
                        Err(_) => Catalog::Public(Public::new()?),
                    }
                });
                Ok(json!(true))
            }
            "catalogEntry" => {
                let app = product(r)?;
                let version = match self
                    .catalog
                    .as_mut()
                    .context("Start a catalog check first")?
                {
                    Catalog::SignedIn(listings) => {
                        listings.take(app, packages::native_arch())?.version
                    }
                    Catalog::Public(client) => client.latest(app)?,
                    Catalog::Beta(client) => {
                        let release = channels::latest(client, app.name, true)?;
                        return Ok(json!(
                            channels::build(&release, true)?.1.trim_start_matches('v')
                        ));
                    }
                };
                Ok(json!(version.to_string()))
            }
            "endCatalog" => {
                self.catalog = None;
                Ok(json!(true))
            }
            "discardReview" => {
                self.reviews.clear();
                self.offline = None;
                Ok(json!(true))
            }
            "pin" => {
                let app = product(r)?;
                let mut pinned = pins(local)?;
                if r["value"].as_bool().context("Choose a pin state")? {
                    pinned.insert(app.name.to_owned());
                } else {
                    pinned.remove(app.name);
                }
                crate::store::save(
                    &local.root().join("pins.json"),
                    serde_json::to_vec(&pinned)?,
                )?;
                Ok(Value::Null)
            }
            "review" => {
                let app = product(r)?;
                self.reviews.remove(app.name);
                let once = r["mode"] == "once";
                let pack = r["mode"] == "pack";
                let repair = if r["mode"] == "repair" {
                    Some(packages::repair_key(local, app)?)
                } else {
                    None
                };
                ensure!(
                    !(once || repair.is_some()) || r["batch"] != true,
                    "Review this app individually"
                );
                let from = if pack {
                    ensure!(r["batch"] == true, "Start an offline pack review first");
                    None
                } else if repair.is_some() {
                    installed(local, app).ok().flatten()
                } else {
                    current(local, app, r)?
                };
                let from_created = from.map(|_| channels::created(local, app)).transpose()?;
                let (tag, offer) = if r["batch"] == true {
                    if r["mode"] == "bundle" || pack {
                        ensure!(from.is_none(), "Bundles only install missing apps");
                    } else {
                        ensure!(
                            from.is_some(),
                            "Only managed apps can be updated in a batch"
                        );
                    }
                    self.catalog
                        .as_mut()
                        .context("Start a catalog check first")?
                        .offer(local, app, from)?
                } else {
                    ensure!(r["mode"] != "bundle", "Start a bundle check first");
                    let package = Artifact::latest(local, app, r["beta"] == true)?;
                    ensure!(
                        repair.is_none() || from.is_none_or(|v| v <= package.version),
                        "No matching or newer repair package"
                    );
                    (
                        package.tag(),
                        (once
                            || repair.is_some()
                            || channels::newer(local, app, from, package.version, &package.tag()))
                        .then_some(package),
                    )
                };
                let latest = tag
                    .trim_start_matches('v')
                    .split('-')
                    .next()
                    .unwrap_or_default();
                let Some(package) = offer else {
                    return Ok(json!({"latest":latest, "tag":tag, "ticket":null}));
                };
                self.serial += 1;
                let ticket = self.serial;
                let size = package.size;
                let digest = package.package().digest().to_owned();
                self.reviews.insert(
                    app.name,
                    Review {
                        ticket,
                        from,
                        from_created,
                        package,
                        repair,
                        once,
                        pack,
                    },
                );
                Ok(
                    json!({"latest":latest, "ticket":ticket, "size":size, "digest":digest, "tag":tag}),
                )
            }
            "apply" | "beginDownload" | "savePack" => {
                ensure!(r["approved"] == true, "Confirm the reviewed download first");
                let app = product(r)?;
                ensure!(
                    self.reviews
                        .get(app.name)
                        .is_some_and(|review| Some(review.ticket) == r["ticket"].as_u64()),
                    "Check this release again before installing"
                );
                let review = self.reviews.remove(app.name).context("Review expired")?;
                ensure!(review.pack == (op == "savePack"), "Wrong release approval");
                if review.pack {
                    return self.transfers.pack(local, app, r, review);
                }
                if op == "beginDownload" {
                    return self.transfers.start(local, r, review);
                }
                ensure!(
                    !review.once && review.repair.is_none(),
                    "Use the reviewed download manager"
                );
                ensure!(
                    installed(local, app)? == review.from,
                    "The managed copy changed after review"
                );
                let version = review.package.install(
                    local,
                    app,
                    review.from,
                    review.from_created,
                    &transfers::Control::default(),
                )?;
                Ok(json!(version.to_string()))
            }
            "import" => {
                ensure!(r["approved"] == true, "Confirm the import first");
                let app = product(r)?;
                let from = current(local, app, r)?;
                let item = local_item(Path::new(
                    r["path"].as_str().context("Select a ZIP or legacy EXE")?,
                ))?;
                ensure!(
                    item.path.is_file()
                        && item.path.extension().is_some_and(
                            |e| e.eq_ignore_ascii_case("exe") || e.eq_ignore_ascii_case("zip")
                        ),
                    "Choose a trusted local Windows ZIP or legacy EXE"
                );
                if item
                    .path
                    .extension()
                    .is_some_and(|e| e.eq_ignore_ascii_case("zip"))
                {
                    local_item(&item.path.with_file_name("SHA256SUMS.txt"))
                        .context("Put SHA256SUMS.txt from the same release beside the ZIP")?;
                }
                self.reviews.remove(app.name);
                let v = packages::install_reviewed(local, app, from, Source::Local(item.path))?;
                channels::remember(local, app, "")?;
                Ok(json!(v.to_string()))
            }
            "remove" => {
                ensure!(r["approved"] == true, "Confirm the removal first");
                let app = product(r)?;
                current(local, app, r)?.context("No managed copy to remove")?;
                self.reviews.remove(app.name);
                packages::remove(local, app)?;
                channels::remember(local, app, "")?;
                if let Ok(mut prefs) = Preferences::read(local.root())
                    && prefs.shortcuts.remove(app.name).is_some()
                {
                    prefs
                        .write(local.root())
                        .context("App removed, but the shortcut could not be cleared")?;
                }
                Ok(Value::Null)
            }
            "open" | "send" | "sendWorkflow" => {
                let items = match op {
                    "send" => self.items.as_slice(),
                    "sendWorkflow" => {
                        ensure!(
                            r["approved"] == true,
                            "Review the workflow destinations first"
                        );
                        self.workflow.as_slice()
                    }
                    _ => &[],
                };
                if op != "open" {
                    let selected: Vec<_> = items
                        .iter()
                        .filter(|i| i.selected)
                        .map(|i| &i.path)
                        .collect();
                    ensure!(
                        !selected.is_empty() && json!(selected) == r["paths"],
                        "The selection changed. Review it again."
                    );
                }
                let pid = launch(
                    local,
                    product(r)?,
                    items,
                    r["source"].as_str().unwrap_or("Hub"),
                )?;
                Ok(json!({"pid":pid}))
            }
            "add" | "addMany" | "replaceSelection" | "choose" | "chooseAll" | "forget"
            | "clear" | "routes" | "workflowRoutes" => {
                match r["op"].as_str() {
                    Some("workflowRoutes") => {
                        self.workflow.clear();
                        self.workflow =
                            Self::checked_paths(serde_json::from_value(r["paths"].clone())?)?;
                    }
                    Some("add") => {
                        let path = PathBuf::from(r["path"].as_str().context("Choose an item")?);
                        self.add_paths(vec![path])?;
                    }
                    Some("addMany") => {
                        self.add_paths(serde_json::from_value(r["paths"].clone())?)?
                    }
                    Some("replaceSelection") => {
                        self.items =
                            Self::checked_paths(serde_json::from_value(r["paths"].clone())?)?;
                    }
                    Some("choose") => {
                        let path = Path::new(r["path"].as_str().context("Choose an item")?);
                        let item = self
                            .items
                            .iter_mut()
                            .find(|i| i.path == path)
                            .context("This selection changed")?;
                        item.selected = r["selected"].as_bool().context("Choose an item state")?;
                    }
                    Some("chooseAll") => {
                        let value = r["selected"].as_bool().context("Choose a selection")?;
                        for item in &mut self.items {
                            item.selected = value;
                        }
                    }
                    Some("forget") => {
                        let path = Path::new(r["path"].as_str().context("Choose an item")?);
                        self.items.retain(|item| item.path != path);
                    }
                    Some("clear") => self.items.clear(),
                    _ => {}
                }
                let items = if op == "workflowRoutes" {
                    &self.workflow
                } else {
                    &self.items
                };
                let selected: Vec<_> = items.iter().filter(|i| i.selected).collect();
                let mut routes = Vec::new();
                let links = workspace::links(local)?;
                for &app in APPS {
                    if let Some(route) = handoff::route(app.name, &selected) {
                        let version = installed(local, app).ok().flatten();
                        let source = if version.is_some_and(|v| route.ready(v)) {
                            Some("Hub")
                        } else {
                            ["MSI", "Store", "Portable", "Classic"]
                                .into_iter()
                                .find(|s| {
                                    workspace::external(local, app, &links, s)
                                        .is_ok_and(|(v, _)| route.ready(v))
                                })
                        };
                        routes.push(json!({
                            "name":app.name, "title":app.title, "detail":app.handoff_detail(),
                            "managed":version.is_some(), "ready":source.is_some(), "source":source
                        }));
                    }
                }
                Ok(
                    json!({"paths":items.iter().map(|i| &i.path).collect::<Vec<_>>(),
                        "selected":selected.iter().map(|i| &i.path).collect::<Vec<_>>(), "routes":routes}),
                )
            }
            _ => bail!("Unknown Hub command"),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    pub(super) fn isolated() -> Result<(tempfile::TempDir, Portable)> {
        let dir = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let local = Portable::detect(dir.path().to_owned()).context("Not unpackaged")?;
        Ok((dir, local))
    }

    #[test]
    fn invalid_copies_cannot_be_imported_or_removed() -> Result<()> {
        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        let path = local.root().join("input.exe");
        fs::write(&path, "not an app")?;
        let import =
            json!({"op":"import", "name":"Relay", "path":path, "from":null,"approved":true});
        assert!(engine.run(&local, &import).is_err());
        let dest = packages::target(&local, product(&import)?);
        assert!(!dest.exists());
        fs::create_dir_all(dest.parent().unwrap())?;
        fs::copy(&path, &dest)?;
        assert!(
            engine
                .run(
                    &local,
                    &json!({"op":"remove", "name":"Relay","approved":true})
                )
                .is_err()
        );
        assert_eq!(fs::read(&dest)?, fs::read(path)?);
        Ok(())
    }

    #[test]
    fn local_zip_requires_approval_exact_checksum_and_safe_entries() -> Result<()> {
        use sha2::{Digest, Sha256};
        use std::io::Write;
        use zip::{ZipWriter, write::SimpleFileOptions};

        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        let app = APPS[0];
        let name = &packages::asset_names(app, packages::native_arch())[0];
        let path = local.root().join(name);
        let sums = local.root().join("SHA256SUMS.txt");
        let mut request = json!({"op":"import", "name":app.name, "from":null, "path":path});
        let mut zip = ZipWriter::new(fs::File::create_new(&path)?);
        zip.start_file("../outside.txt", SimpleFileOptions::default())?;
        zip.write_all(b"not a valid release")?;
        drop(zip.finish()?);
        assert!(
            engine
                .run(&local, &request)
                .unwrap_err()
                .to_string()
                .contains("Confirm")
        );
        request["approved"] = true.into();
        assert!(
            engine
                .run(&local, &request)
                .unwrap_err()
                .to_string()
                .contains("SHA256SUMS")
        );
        fs::write(&sums, format!("{}  {name}\n", "0".repeat(64)))?;
        assert!(
            engine
                .run(&local, &request)
                .unwrap_err()
                .to_string()
                .contains("checksum")
        );
        fs::write(
            sums,
            format!("{:x}  {name}\n", Sha256::digest(fs::read(path)?)),
        )?;
        assert!(engine.run(&local, &request).is_err());
        assert!(!packages::target(&local, app).exists());
        assert!(!local.root().join("outside.txt").exists());
        Ok(())
    }

    #[test]
    #[ignore = "set RUSTY_HUB_LEGACY and RUSTY_HUB_ZIP to a classic EXE and newer native WinUI ZIP of the same app"]
    fn upgrade_and_remove_offline_in_an_isolated_library() -> Result<()> {
        use sha2::{Digest, Sha256};
        use std::io::Write;
        use zip::{ZipWriter, write::SimpleFileOptions};

        let (_dir, local) = isolated()?;
        let local = local.with_recovery();
        let legacy = PathBuf::from(std::env::var_os("RUSTY_HUB_LEGACY").context("Missing EXE")?);
        let zip = PathBuf::from(std::env::var_os("RUSTY_HUB_ZIP").context("Missing ZIP")?);
        let app = *APPS
            .iter()
            .find(|app| legacy.file_stem().is_some_and(|name| name == app.name))
            .context("Unknown app")?;
        let mut engine = Engine::default();
        let mut import =
            json!({"op":"import","approved":true,"name":app.name,"from":null,"path":legacy});
        let old = engine.run(&local, &import)?;
        let exe = packages::target(&local, app);
        let changed = json!({"op":"remove","name":app.name,"from":old,
            "created":channels::created(&local, app)? + 1,"approved":true});
        assert!(
            engine
                .run(&local, &changed)
                .unwrap_err()
                .to_string()
                .contains("package changed")
        );
        assert!(exe.exists());
        let dir = exe.parent().unwrap();
        let original = fs::read(&legacy)?;
        let mut archive = ZipWriter::new(std::io::Cursor::new(Vec::new()));
        archive.start_file(format!("{}.exe", app.name), SimpleFileOptions::default())?;
        archive.write_all(&original)?;
        archive.start_file("README.md", SimpleFileOptions::default())?;
        archive.write_all(b"classic release")?;
        let bytes = archive.finish()?.into_inner();
        let previous = installed(&local, app)?.unwrap();
        let [name, _] = packages::asset_names(app, packages::native_arch());
        let classic = packages::Package::new(
            previous,
            name,
            bytes.len() as u64,
            &format!("{:x}", Sha256::digest(&bytes)),
        )?;
        classic.install_with(&local, app, Some(previous), |path| {
            Ok(fs::write(path, &bytes)?)
        })?;
        assert_eq!(fs::read(&exe)?, original);
        assert_eq!(fs::read_dir(dir)?.count(), 1);

        import["path"] = json!(zip);
        import["from"] = old.clone();
        let extra = dir.join("notes.txt");
        fs::write(&extra, "retain")?;
        assert!(engine.run(&local, &import).is_err());
        assert_eq!(fs::read_to_string(&extra)?, "retain");
        assert_eq!(fs::read(&exe)?, original);
        fs::remove_file(&extra)?;
        let version = engine.run(&local, &import)?;
        assert_ne!(version, old);
        assert_eq!(installed(&local, app)?.unwrap().to_string(), version);
        assert_eq!(packages::previous(&local, app)?, Some(previous));
        let history = local.root().join(r"rollback\Rusty\apps").join(app.name);
        let stored = history.join(format!("{}.exe", app.name));
        assert_eq!(fs::read(&stored)?, original);
        let rollback = json!({"op":"rollback", "name":app.name, "from":version, "previous":old});
        assert!(engine.run(&local, &rollback).is_err());
        let mut rollback = rollback;
        rollback["approved"] = json!(true);
        assert_eq!(engine.run(&local, &rollback)?, old);
        assert_eq!(fs::read(&exe)?, original);
        // Exercise rotation when a classic rollback already occupies the destination.
        fs::create_dir_all(&history)?;
        fs::copy(&legacy, &stored)?;
        let personal = history.join("notes.txt");
        fs::write(&personal, "keep")?;
        assert!(engine.run(&local, &import).is_err());
        assert_eq!(fs::read_to_string(&personal)?, "keep");
        assert_eq!(fs::read(&exe)?, original);
        fs::remove_file(personal)?;
        assert_eq!(engine.run(&local, &import)?, version);
        assert_eq!(fs::read(&stored)?, original);
        assert!(dir.join("coreclr.dll").is_file());
        let icon = dir.join(r"docs\images\icon.svg");
        let saved = fs::read(&icon)?;
        fs::remove_file(&icon)?;
        let health = engine.run(&local, &json!({"op":"health"}))?;
        assert!(health["issues"][app.name].is_string());
        assert!(health["sizes"][app.name].is_null());
        fs::write(&icon, &saved)?;
        import["from"] = version.clone();
        import["path"] = json!(exe);
        assert!(engine.run(&local, &import).is_err());
        import["path"] = json!(legacy);
        assert!(engine.run(&local, &import).is_err());
        let remove = json!({"op":"remove","approved":true,"name":app.name,"from":version});
        fs::write(&extra, "retain")?;
        assert!(engine.run(&local, &remove).is_err());
        assert_eq!(fs::read_to_string(&extra)?, "retain");
        fs::remove_file(&extra)?;
        let mut edited = saved.clone();
        edited[0] ^= 1;
        fs::write(&icon, &edited)?;
        assert!(engine.run(&local, &remove).is_err());
        assert_eq!(fs::read(&icon)?, edited);
        let (_staging, clean) = isolated()?;
        let fresh = json!({"op":"import","name":app.name,"approved":true,"from":null,"path":zip});
        engine.run(&clean, &fresh)?;
        fs::write(&extra, "preserve during repair")?;
        fs::remove_file(&exe)?;
        assert!(packages::repair(&local, app, "expired-key", &clean).is_err());
        let key = packages::repair_key(&local, app)?;
        let retained = packages::repair(&local, app, &key, &clean)?;
        assert_eq!(
            fs::read_to_string(retained.join("notes.txt"))?,
            "preserve during repair"
        );
        assert_eq!(fs::read(retained.join(r"docs\images\icon.svg"))?, edited);
        assert_eq!(fs::read(icon)?, saved);
        packages::verify(&local, app)?;
        engine.run(&local, &remove)?;
        assert!(!dir.exists());
        assert!(legacy.is_file() && zip.is_file());
        Ok(())
    }

    #[test]
    fn cannot_apply_a_forged_or_stale_review() -> Result<()> {
        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        for request in [
            json!({"op":"apply", "name":"Relay", "ticket":1, "size":2048, "latest":"1.9.9","approved":true}),
            json!({"op":"review", "name":"Relay", "from":"1.0.0"}),
            json!({"op":"review", "name":"Relay", "batch":true,"from":null}),
            json!({"op":"remove", "name":r"..\..\Other","approved":true}),
        ] {
            assert!(engine.run(&local, &request).is_err());
        }
        assert_eq!(fs::read_dir(local.root())?.count(), 0);
        Ok(())
    }

    #[test]
    fn bundle_can_review_the_whole_catalog_without_authorizing_downloads() -> Result<()> {
        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        let review = |app: Product| json!({"op":"review","name":app.name,"batch":true,"mode":"bundle","from":null});
        let first = APPS[0];
        assert!(engine.run(&local, &review(first)).is_err());
        let rows = APPS
            .iter()
            .map(|&app| {
                let [name, _] = packages::asset_names(app, packages::native_arch());
                json!({"name":app.name,"release":{
                    "tag_name":"v1.2.3","draft":false,"prerelease":false,
                    "assets":{"nodes":[{"name":name,"size":1024,"digest":format!("sha256:{}", "a".repeat(64))}]}
                }}).to_string()
            })
            .collect::<Vec<_>>()
            .join("\n");
        engine.catalog = Some(Catalog::SignedIn(Releases::parse(rows.as_bytes())?));
        let mut update = review(first);
        update["mode"] = "install".into();
        assert!(engine.run(&local, &update).is_err());
        for &app in APPS {
            let offer = engine.run(&local, &review(app))?;
            assert_eq!(offer["latest"], "1.2.3");
            assert_eq!(offer["size"], 1024);
            let download = json!({"op":"beginDownload","name":app.name,"ticket":offer["ticket"]});
            assert!(engine.run(&local, &download).is_err());
        }
        engine.run(&local, &json!({"op":"endCatalog"}))?;
        assert_eq!(engine.reviews.len(), APPS.len());
        engine.run(&local, &json!({"op":"discardReview"}))?;
        assert!(engine.reviews.is_empty());
        assert_eq!(fs::read_dir(local.root())?.count(), 0);
        Ok(())
    }

    #[test]
    fn automatic_checks_exclude_locks_and_approved_downloads_after_restart() -> Result<()> {
        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        for app in &APPS[..3] {
            let file = packages::target(&local, *app);
            fs::create_dir_all(file.parent().unwrap())?;
            fs::write(file, "incomplete")?;
        }
        engine.run(
            &local,
            &json!({"op":"workspace","save":{
                "LockedApps":[APPS[0].name], "Pending":[{"Name":APPS[1].name}]
            }}),
        )?;
        engine.run(
            &local,
            &json!({"op":"setAutomatic","enabled":true,"approved":true}),
        )?;
        let report = Engine::default().run(&local, &json!({"op":"startAutomatic","now":true}))?;
        assert_eq!(report["running"], false);
        let skipped = report["skipped"].as_array().unwrap();
        assert_eq!(skipped.len(), 1);
        assert_eq!(skipped[0]["name"], APPS[2].name);
        Ok(())
    }

    #[test]
    fn automatic_updates_require_persisted_consent_and_never_install_missing_products() -> Result<()>
    {
        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        let start = json!({"op":"startAutomatic","now":true,"name":"Relay","from":"1.0.0"});
        let mut enable = json!({"op":"setAutomatic","enabled":true});
        assert!(engine.run(&local, &start).is_err());
        assert!(engine.run(&local, &enable).is_err());
        engine.run(&local, &json!({"op":"pin","name":"Relay","value":true}))?;
        enable["approved"] = true.into();
        engine.run(&local, &enable)?;
        let mut restarted = Engine::default();
        let status = restarted.run(&local, &json!({"op":"automaticStatus"}))?;
        assert_eq!(status["enabled"], true);
        assert_eq!(status["dueMs"], 0);
        let scheduled = restarted.run(&local, &start)?;
        assert_eq!(scheduled["running"], false);
        assert!(scheduled["dueMs"].as_u64().unwrap() > 0);
        assert!(!local.root().join("Rusty").exists());
        assert!(pins(&local)?.contains("Relay"));
        restarted.run(&local, &json!({"op":"setAutomatic","enabled":false}))?;
        assert!(engine.run(&local, &start).is_err());
        fs::write(local.root().join("automatic-updates.json"), b"not valid")?;
        let status = engine.run(&local, &json!({"op":"automaticStatus"}))?;
        assert_eq!(status["enabled"], false);
        assert!(status["issue"].is_string());
        assert!(engine.run(&local, &start).is_err());
        Ok(())
    }

    #[test]
    fn handoff_matches_the_whole_selection_and_never_deletes_inputs() -> Result<()> {
        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        for (file, suitable) in [("photo.png", true), ("memo.txt", false)] {
            let path = local.root().join(file);
            fs::write(&path, b"data")?;
            let response = engine.run(&local, &json!({"op":"add", "path":path}))?;
            assert_eq!(
                response["routes"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .any(|r| r["name"] == "Canvas"),
                suitable
            );
        }
        let photo = local.root().join("photo.png");
        let memo = local.root().join("memo.txt");
        let workflow = engine.run(&local, &json!({"op":"workflowRoutes","paths":[memo]}))?;
        assert_eq!(workflow["selected"], json!([memo]));
        let stale = json!({"op":"sendWorkflow","name":"Shelf","paths":[photo],"approved":true});
        assert!(
            engine
                .run(&local, &stale)
                .unwrap_err()
                .to_string()
                .contains("selection changed")
        );
        assert_eq!(
            engine.run(&local, &json!({"op":"routes"}))?["selected"],
            json!([photo, memo])
        );
        let choice = engine.run(
            &local,
            &json!({"op":"choose", "path":memo, "selected":false}),
        )?;
        assert_eq!(choice["selected"], json!([photo]));
        assert!(
            choice["routes"]
                .as_array()
                .unwrap()
                .iter()
                .any(|r| r["name"] == "Canvas")
        );
        assert!(
            engine
                .run(
                    &local,
                    &json!({"op":"send","name":"Canvas","paths":[photo,memo]})
                )
                .is_err()
        );
        let batch = json!({"op":"addMany","paths":[memo,local.root().join("missing.txt")]});
        assert!(engine.run(&local, &batch).is_err());
        for rejected in [
            json!([]),
            json!(vec![&photo; 65]),
            json!([r"C:\Dropbox\..\Other"]),
        ] {
            assert!(
                engine
                    .run(&local, &json!({"op":"addMany","paths":rejected}))
                    .is_err()
            );
        }
        assert_eq!(
            engine.run(&local, &json!({"op":"routes"}))?["selected"],
            json!([photo])
        );
        let response = engine.run(&local, &json!({"op":"clear"}))?;
        assert_eq!(response["paths"], json!([]));
        assert!(local.root().join("photo.png").is_file());
        Ok(())
    }
}
