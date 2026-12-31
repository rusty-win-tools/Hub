#[path = "automatic.rs"]
mod automatic;
#[path = "profiles.rs"]
mod profiles;
#[path = "releases.rs"]
mod releases;

use anyhow::{Context, Result, bail, ensure};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use profiles::Profiles;
use releases::{Artifact, Public};
use rusty_hub_engine::{
    catalog::{APPS, GROUPS, Product},
    handoff::{self, Item},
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
    package: Artifact,
}

enum Catalog {
    SignedIn(Releases),
    Public(Public),
}

impl Catalog {
    fn offer(&mut self, app: Product, from: Version) -> Result<(Version, Option<Artifact>)> {
        match self {
            Self::SignedIn(releases) => {
                let package = releases.take(app, packages::native_arch())?;
                Ok((
                    package.version,
                    (package.version > from).then(|| package.into()),
                ))
            }
            Self::Public(client) => {
                let latest = client.latest(app)?;
                let package = (latest > from)
                    .then(|| client.package(app, latest))
                    .transpose()?;
                Ok((latest, package))
            }
        }
    }
}

#[derive(Default)]
pub struct Engine {
    serial: u64,
    reviews: HashMap<&'static str, Review>,
    items: Vec<Item>,
    automatic: automatic::Automatic,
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
    // Refuse a redirected managed directory or executable before any file operation.
    let file = packages::target(local, app);
    let mut path = local.root().to_owned();
    for part in file.strip_prefix(local.root())? {
        path.push(part);
        match fs::symlink_metadata(&path) {
            Ok(m) => ensure!(
                m.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
                "The managed copy includes a link or junction"
            ),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(None),
            Err(e) => return Err(e.into()),
        }
    }
    local.installed(app)
}

fn pins(local: &Portable) -> Result<BTreeSet<String>> {
    match fs::read(local.root().join("pins.json")) {
        Ok(data) => serde_json::from_slice(&data).context("Cannot read preview pins"),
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

fn launch(local: &Portable, app: Product, items: &[Item]) -> Result<()> {
    let version = installed(local, app)?.context("Import or install this app first")?;
    let file = packages::target(local, app);
    let mut command = Command::new(&file);
    Profiles::read(local)?.prepare(local, app, &mut command)?;
    if !items.is_empty() {
        for item in items.iter().filter(|item| item.selected) {
            local_item(&item.path)?;
        }
        let (mode, paths) = handoff::prepare(app.name, version, items)?;
        command.args(mode.switch()).args(paths);
    }
    // A launched app must not inherit either side of the JSON-lines transport.
    command
        .current_dir(file.parent().context("Invalid managed path")?)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .context("Could not open the managed app")?;
    Ok(())
}

impl Engine {
    fn add_paths(&mut self, paths: Vec<PathBuf>) -> Result<()> {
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
        let existing = self
            .items
            .iter()
            .filter(|item| !distinct.contains(&item.path))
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
            .context("Managing executable copies requires an unpackaged Hub preview")?;
        if self.library_lock.is_none() {
            local_item(local.root())?;
            let lock = fs::OpenOptions::new()
                .create(true)
                .truncate(false)
                .read(true)
                .write(true)
                .open(local.root().join("library.lock"))?;
            lock.try_lock()
                .context("Another Hub preview is managing this library")?;
            self.library_lock = Some(lock);
        }
        self.run(&local, r)
    }

    fn run(&mut self, local: &Portable, r: &Value) -> Result<Value> {
        let op = r["op"].as_str().unwrap_or_default();
        ensure!(
            !self.automatic.running()
                || !matches!(
                    op,
                    "review"
                        | "apply"
                        | "import"
                        | "remove"
                        | "open"
                        | "send"
                        | "startCatalog"
                        | "managedAppearance"
                        | "shortcut"
                ),
            "Wait for automatic updates to finish or stop after the current app"
        );
        match op {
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
                let prefs = Preferences::read(local.root()).ok();
                let profiles = Profiles::read(local);
                let mut entries = Vec::new();
                for &app in APPS {
                    let (version, issue) = match installed(local, app) {
                        Ok(v) => (v.map(|v| v.to_string()), None),
                        Err(e) => (None, Some(format!("{e:#}"))),
                    };
                    entries.push(json!({
                        "name":app.name, "title":app.title, "group":app.group,
                        "detail":app.detail, "version":version, "issue":issue,
                        "pinned":pinned.contains(app.name),
                        "theme":supports_theme(app),
                        "shortcut":prefs.as_ref().and_then(|p| p.shortcuts.get(app.name)),
                        "icon":(r["icons"] == true).then(|| STANDARD.encode(app.icon))
                    }));
                }
                Ok(json!({
                    "entries":entries, "groups":GROUPS, "arch":packages::native_arch(),
                    "automatic":self.automatic.status(local),
                    "profiles": profiles.as_ref().ok(),
                    "profileIssue": profiles.err().map(|e| format!("{e:#}")),
                    "folder":local.root().join("Rusty").join("apps")
                }))
            }
            "matches" => {
                let query = r["query"].as_str().unwrap_or_default();
                Ok(json!(
                    APPS.iter()
                        .filter(|p| if r["handoff"] == true {
                            p.handoff_matches(query)
                        } else {
                            p.matches(query)
                        })
                        .map(|p| p.name)
                        .collect::<Vec<_>>()
                ))
            }
            "shortcut" => {
                let app = product(r)?;
                let key: Option<char> = serde_json::from_value(r["key"].clone())?;
                ensure!(
                    key.is_none() || installed(local, app)?.is_some(),
                    "Choose an installed preview copy"
                );
                let mut prefs = Preferences::read(local.root())?;
                prefs.assign(app, key)?;
                prefs.write(local.root())?;
                Ok(json!(true))
            }
            "startCatalog" => {
                ensure!(r["approved"] == true, "Authorize a catalog check first");
                self.catalog = Some(match local.catalog() {
                    Ok(listings) => Catalog::SignedIn(listings),
                    Err(_) => Catalog::Public(Public::new()?),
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
                };
                Ok(json!(version.to_string()))
            }
            "endCatalog" => {
                self.catalog = None;
                Ok(json!(true))
            }
            "discardReview" => {
                self.reviews.clear();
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
                let from = current(local, app, r)?;
                let (latest, offer) = if r["batch"] == true {
                    let previous = from.context("Only managed apps can be updated in a batch")?;
                    self.catalog
                        .as_mut()
                        .context("Start a managed release check first")?
                        .offer(app, previous)?
                } else {
                    let package = Artifact::latest(local, app)?;
                    (
                        package.version,
                        from.is_none_or(|v| v < package.version).then_some(package),
                    )
                };
                let latest = latest.to_string();
                let Some(package) = offer else {
                    return Ok(json!({"latest": latest, "ticket":null}));
                };
                self.serial += 1;
                let ticket = self.serial;
                let size = package.size;
                self.reviews.insert(
                    app.name,
                    Review {
                        ticket,
                        from,
                        package,
                    },
                );
                Ok(json!({"latest":latest, "ticket":ticket, "size":size}))
            }
            "apply" => {
                ensure!(r["approved"] == true, "Confirm the reviewed download first");
                let app = product(r)?;
                ensure!(
                    self.reviews
                        .get(app.name)
                        .is_some_and(|review| Some(review.ticket) == r["ticket"].as_u64()),
                    "Check this release again before installing"
                );
                let review = self.reviews.remove(app.name).context("Review expired")?;
                ensure!(
                    installed(local, app)? == review.from,
                    "The managed copy changed after review"
                );
                let version = review.package.install(local, app, review.from)?;
                Ok(json!(version.to_string()))
            }
            "import" => {
                ensure!(r["approved"] == true, "Confirm the import first");
                let app = product(r)?;
                current(local, app, r)?;
                let item = local_item(Path::new(r["path"].as_str().context("Select an EXE")?))?;
                ensure!(
                    item.path.is_file()
                        && item
                            .path
                            .extension()
                            .is_some_and(|e| e.eq_ignore_ascii_case("exe")),
                    "Choose a trusted local Windows EXE"
                );
                self.reviews.remove(app.name);
                let v = packages::install(local, app, Source::Local(item.path))?;
                Ok(json!(v.to_string()))
            }
            "remove" => {
                ensure!(r["approved"] == true, "Confirm the removal first");
                let app = product(r)?;
                current(local, app, r)?.context("No managed copy to remove")?;
                self.reviews.remove(app.name);
                packages::remove(local, app)?;
                if let Ok(mut prefs) = Preferences::read(local.root())
                    && prefs.shortcuts.remove(app.name).is_some()
                {
                    prefs
                        .write(local.root())
                        .context("App removed, but the shortcut could not be cleared")?;
                }
                Ok(Value::Null)
            }
            "open" | "send" => {
                let items = if r["op"] == "send" {
                    let selected: Vec<_> = self
                        .items
                        .iter()
                        .filter(|i| i.selected)
                        .map(|i| &i.path)
                        .collect();
                    ensure!(
                        !selected.is_empty() && json!(selected) == r["paths"],
                        "The selection changed. Review it again."
                    );
                    self.items.as_slice()
                } else {
                    &[]
                };
                launch(local, product(r)?, items)?;
                Ok(Value::Null)
            }
            "add" | "addMany" | "choose" | "chooseAll" | "forget" | "clear" | "routes" => {
                match r["op"].as_str() {
                    Some("add") => {
                        let path = PathBuf::from(r["path"].as_str().context("Choose an item")?);
                        self.add_paths(vec![path])?;
                    }
                    Some("addMany") => {
                        self.add_paths(serde_json::from_value(r["paths"].clone())?)?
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
                let selected: Vec<_> = self.items.iter().filter(|i| i.selected).collect();
                let mut routes = Vec::new();
                for &app in APPS {
                    if let Some(route) = handoff::route(app.name, &selected) {
                        let version = installed(local, app).ok().flatten();
                        routes.push(json!({
                            "name":app.name, "title":app.title, "detail":app.handoff_detail(),
                            "managed":version.is_some(), "ready":version.is_some_and(|v| route.ready(v))
                        }));
                    }
                }
                Ok(
                    json!({"paths":self.items.iter().map(|i| &i.path).collect::<Vec<_>>(),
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
