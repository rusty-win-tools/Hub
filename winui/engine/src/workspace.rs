use super::{installed, local_item, product};
use anyhow::{Context, Result, ensure};
use rusty_hub_engine::{
    catalog::{APPS, Product},
    microsoft_store,
    packages::{self, Portable, Version},
    preferences::Preferences,
};
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs,
    io::Read,
    path::{Path, PathBuf},
};

pub(super) fn search(query: &str, handoff: bool) -> Vec<&'static str> {
    let words = query.to_lowercase().replace("wi-fi", "wifi");
    let mut terms: Vec<_> = words
        .split(|ch: char| !ch.is_alphanumeric())
        .filter(|w| !w.is_empty())
        .filter(|word| {
            !matches!(
                *word,
                "i" | "a"
                    | "an"
                    | "the"
                    | "to"
                    | "my"
                    | "me"
                    | "can"
                    | "how"
                    | "do"
                    | "want"
                    | "is"
                    | "for"
                    | "please"
                    | "help"
                    | "with"
                    | "another"
                    | "pc's"
            )
        })
        .collect();
    if terms.is_empty() && !query.trim().is_empty() {
        terms.push(words.trim());
    }
    let has = |set: &str| {
        terms
            .iter()
            .any(|term| set.split_whitespace().any(|s| s == *term))
    };
    let intent = if has("compress shrink reduce smaller big size")
        && has("pdf attachment email video")
    {
        "Fit"
    } else if has("slow sluggish lagging") && !has("internet wifi network") {
        "Pulse"
    } else if has("extend extended second extra") && has("screen monitor display desktop") {
        "Extend"
    } else if has("phone phones iphone ipad android mobile")
        && has("gamepad gamepads controller controllers joystick")
    {
        "Arcade"
    } else if has("multiple switch record multicam live") && has("cameras angles multicam") {
        "Director"
    } else if has("phone iphone android mobile") && has("camera webcam mic microphone") {
        "Cam"
    } else if has("keyboard hotkeys") && has("shortcut shortcuts practice learn") {
        "Chord"
    } else if has("share control one same")
        && has("mouse keyboard cursor")
        && (has("computers pcs devices") || has("mouse") && has("keyboard"))
    {
        "Glide"
    } else if has("reverse source original") && has("image photo picture screenshot slide") {
        "Origin"
    } else if has("remove strip clear erase") && has("metadata gps exif author") {
        "Scrub"
    } else if has("scrolling long entire full") && has("screenshot capture page webpage") {
        "Stitch"
    } else if has("translate translation") && has("screen image text region") {
        "Translate"
    } else if has("save saves progress") && has("game games gaming") {
        "Savepoint"
    } else if has("party together sync synchronized rooms") && has("music speakers audio") {
        "Chorus"
    } else if has("guest guests wedding event") && has("photo photos pictures gallery") {
        "Booth"
    } else if has("block distracting distractions") && has("sites apps websites distractions") {
        "Focus"
    } else if has("folder folders directory directories") && has("dialog dialogs picker save jump")
    {
        "Jump"
    } else if has("teleprompter") || has("voice speech") && has("follow script scroll") {
        "Cue"
    } else if has("poll polls survey surveys") && has("qr build create live share local") {
        "Forms"
    } else if has("inventory belongings boxes") && has("labels qr print photos organize") {
        "Crate"
    } else if has("furniture desk bedroom rooms") && has("plan arrange design layout measure") {
        "Floorplan"
    } else if has("flashcards") || has("spaced") && has("repetition") {
        "Deck"
    } else if has("chores groceries shopping reminders") && has("family tablet dashboard home") {
        "Hearth"
    } else if has("stop") && has("motion") || has("onion") && has("skin") {
        "Studio"
    } else if has("widget island") && has("floating music calls timer timers downloads") {
        "Island"
    } else if has("text typing snippets") && has("shortcut shortcuts expand expansion templates") {
        "Expand"
    } else if has("notifications notification") && has("snooze group digest summary search") {
        "Inbox"
    } else if has("epub ebook audiobook audiobooks") && has("read listen aloud library") {
        "Books"
    } else if has("draw highlight annotate zoom magnify") && has("screen presentation presenting") {
        "Spotlight"
    } else if has("airdrop")
        || has("send share transfer")
            && has("files file device devices pc computer phone iphone ipad android mac browser")
    {
        "Relay"
    } else if has("compare difference diff") && has("folder folders directories files documents") {
        "Delta"
    } else if has("speed bandwidth fast slow test") && has("internet network wifi connection lan") {
        "SpeedTest"
    } else if has("resize convert") && has("images image photos pictures photo") {
        "ImageConverter"
    } else if has("zip archive") && !has("extract unzip open unpack") {
        "FileCompressor"
    } else if has("edit sign redact") && has("pdf") {
        "Paper"
    } else {
        ""
    };
    let simplified = terms.join(" ");
    let requested = words.trim();
    let unbranded = requested
        .strip_prefix("rusty ")
        .unwrap_or(requested)
        .trim_start();
    let mut found = Vec::new();
    for &app in APPS {
        let exact = app.name.eq_ignore_ascii_case(unbranded)
            || app.title.eq_ignore_ascii_case(unbranded)
            || app.title.eq_ignore_ascii_case(requested);
        let matches = if handoff {
            app.handoff_matches(&simplified)
        } else {
            app.matches(&simplified)
        };
        if exact || app.name == intent || matches {
            let rank = if exact {
                0
            } else if app.name == intent {
                1
            } else if app.title.to_lowercase().starts_with(&simplified) {
                2
            } else {
                3
            };
            found.push((rank, app.title, app.name));
        }
    }
    found.sort_unstable();
    found.into_iter().map(|(_, _, name)| name).collect()
}

fn read_json(path: &Path, limit: u64) -> Result<Option<Value>> {
    let mut bytes = Vec::new();
    let file = match fs::File::open(path) {
        Ok(file) => file,
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(None),
        Err(e) => return Err(e.into()),
    };
    file.take(limit + 1).read_to_end(&mut bytes)?;
    ensure!(bytes.len() as u64 <= limit, "Hub preferences are too large");
    Ok(Some(serde_json::from_slice(&bytes)?))
}

pub(super) fn preferences(local: &Portable, request: &Value) -> Result<Value> {
    const LIMIT: u64 = 512 * 1024;
    let path = local.root().join("workspace.json");
    if let Some(data) = request.get("save") {
        ensure!(data.is_object(), "Invalid Hub preferences");
        let bytes = serde_json::to_vec(data)?;
        ensure!(bytes.len() as u64 <= LIMIT, "Hub preferences are too large");
        crate::store::save(&path, bytes)?;
        Ok(json!(true))
    } else {
        Ok(read_json(&path, LIMIT)?.unwrap_or(json!({})))
    }
}

pub(super) fn restore_keys(local: &Portable, request: &Value) -> Result<Value> {
    ensure!(
        request["approved"] == true,
        "Review the setup before restoring"
    );
    let pins: BTreeSet<String> = serde_json::from_value(request["pins"].clone())?;
    let keys: BTreeMap<String, char> = serde_json::from_value(request["keys"].clone())?;
    let lookup = |name: &str| {
        APPS.iter()
            .copied()
            .find(|p| p.name == name)
            .context("Unknown app in setup")
    };
    for name in &pins {
        lookup(name)?;
    }
    let original = Preferences::read(local.root())?;
    let mut prefs = original.clone();
    prefs.shortcuts.clear();
    for (name, key) in keys {
        prefs.assign(lookup(&name)?, Some(key))?;
    }
    prefs.write(local.root())?;
    if let Err(error) =
        crate::store::save(&local.root().join("pins.json"), serde_json::to_vec(&pins)?)
    {
        original.write(local.root())?;
        return Err(error.into());
    }
    Ok(json!(true))
}

pub(super) type Links = BTreeMap<String, PathBuf>;

pub(super) fn links(local: &Portable) -> Result<Links> {
    read_json(&local.root().join("portable-links.json"), 512 * 1024)?
        .map(serde_json::from_value)
        .transpose()
        .map(|value| value.unwrap_or_default())
        .context("Cannot read portable app links")
}

pub(super) fn link(local: &Portable, request: &Value) -> Result<Value> {
    ensure!(
        request["approved"] == true,
        "Confirm this portable copy first"
    );
    let app = product(request)?;
    let mut values = links(local)?;
    if let Some(file) = request["path"].as_str() {
        let path = local_item(Path::new(file))?.path;
        ensure!(
            !path.starts_with(local.root()),
            "Choose a copy outside Hub's managed library"
        );
        packages::external_version(&path, app)?;
        values.insert(app.name.to_owned(), path);
    } else {
        values.remove(app.name);
    }
    crate::store::save(
        &local.root().join("portable-links.json"),
        serde_json::to_vec(&values)?,
    )?;
    Ok(json!(true))
}

pub(super) fn external(
    local: &Portable,
    app: Product,
    links: &Links,
    kind: &str,
) -> Result<(Version, Option<PathBuf>)> {
    if kind == "Store" {
        return Ok((
            microsoft_store::installed(app)?.context("Store package is not installed")?,
            None,
        ));
    }
    let base = local
        .root()
        .parent()
        .and_then(Path::parent)
        .context("Missing app data")?;
    let path = match kind {
        "MSI" => base
            .join("Rusty Apps")
            .join(app.name)
            .join(format!("{}.exe", app.name)),
        "Classic" => base
            .join(r"Rusty\apps")
            .join(app.name)
            .join(format!("{}.exe", app.name)),
        "Portable" => links
            .get(app.name)
            .context("Link a portable copy first")?
            .clone(),
        _ => anyhow::bail!("Unknown installation source"),
    };
    let item = local_item(&path)?;
    Ok((
        packages::external_version(&item.path, app)?,
        Some(item.path),
    ))
}

pub(super) fn copies(local: &Portable, app: Product, links: &Links) -> Vec<Value> {
    ["MSI", "Store", "Portable", "Classic"]
        .into_iter()
        .filter_map(|source| match external(local, app, links, source) {
            Ok((version, path)) => {
                Some(json!({"source":source, "version":version.to_string(), "path":path}))
            }
            Err(_) if source == "Portable" && links.contains_key(app.name) => {
                Some(json!({"source":source, "version":null, "path":links[app.name]}))
            }
            _ => None,
        })
        .collect()
}

pub(super) fn health(local: &Portable) -> Result<Value> {
    let mut sizes = BTreeMap::new();
    let mut issues = BTreeMap::new();
    let mut seen = BTreeSet::new();
    let mut duplicate = 0;
    for &app in APPS {
        if installed(local, app).ok().flatten().is_none() {
            continue;
        }
        let (bytes, runtime) = match packages::footprint(local, app) {
            Ok(measurement) => measurement,
            Err(error) => {
                issues.insert(
                    app.name,
                    format!(
                        "Could not measure {}. Verify or repair this package. {error:#}",
                        app.title
                    ),
                );
                continue;
            }
        };
        sizes.insert(app.name, bytes);
        for (hash, length) in runtime {
            if !seen.insert(hash) {
                duplicate += length;
            }
        }
    }
    Ok(json!({"sizes":sizes, "duplicateRuntimeBytes":duplicate, "issues":issues}))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn task_phrases_rank_the_action_ahead_of_related_apps() {
        for (query, name) in [
            ("How do I reduce my PDF size?", "Fit"),
            ("My computer is slow", "Pulse"),
            ("send files to another PC", "Relay"),
            ("send photos to my iPhone", "Relay"),
            ("AirDrop alternative", "Relay"),
            ("share with Android", "Relay"),
            ("Use my iPad as a second monitor", "Extend"),
            ("Use my phone as a webcam", "Cam"),
            ("Switch between phone cameras", "Director"),
            ("Share a mouse and keyboard between PCs", "Glide"),
            ("Phone game controller", "Arcade"),
            ("Find the original screenshot", "Origin"),
            ("Remove GPS from photos", "Scrub"),
            ("Scrolling screenshot", "Stitch"),
            ("Translate text on my screen", "Translate"),
            ("Rusty Translate", "Translate"),
            ("Back up my game saves", "Savepoint"),
            ("Play music together", "Chorus"),
            ("Share photos with wedding guests", "Booth"),
            ("Block distracting websites", "Focus"),
            ("Jump to a folder in Save As", "Jump"),
            ("Follow my voice while I present", "Cue"),
            ("Build a QR poll", "Forms"),
            ("Print QR labels for my boxes", "Crate"),
            ("Arrange my bedroom furniture", "Floorplan"),
            ("Turn my notes into flashcards", "Deck"),
            ("Share my keyboard shortcuts", "Chord"),
            ("Share my keyboard with two PCs", "Glide"),
            ("Show chores on a tablet", "Hearth"),
            ("Make a stop motion movie", "Studio"),
            ("Floating music widget", "Island"),
            ("Create a text shortcut", "Expand"),
            ("Snooze Windows notifications", "Inbox"),
            ("Read an EPUB aloud", "Books"),
            ("Draw on my screen", "Spotlight"),
            ("test my Wi-Fi", "SpeedTest"),
            ("compare two folders", "Delta"),
            ("file compressor", "FileCompressor"),
            ("WinGet", "Migration"),
        ] {
            assert_eq!(
                search(query, query == "WinGet").first(),
                Some(&name),
                "{query}"
            );
        }
        assert!(search("notacatalogterm", false).is_empty());
        assert!(search("compress", false).contains(&"ImageConverter"));
    }

    #[test]
    fn conflicting_or_unknown_restored_shortcuts_do_not_replace_settings() -> Result<()> {
        let (_dir, local) = super::super::tests::isolated()?;
        let mut setup = json!({"approved":true,"pins":["Pulse"],"keys":{"Pulse":"A"}});
        restore_keys(&local, &setup)?;
        setup["pins"] = json!(["Fit"]);
        setup["keys"]["Fit"] = json!("A");
        assert!(restore_keys(&local, &setup).is_err());
        setup["keys"] = json!({"not-an-app":"B"});
        assert!(restore_keys(&local, &setup).is_err());
        assert!(super::super::pins(&local)?.contains("Pulse"));
        assert_eq!(Preferences::read(local.root())?.shortcuts.len(), 1);
        Ok(())
    }
}
