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
    let mut found = Vec::new();
    for &app in APPS {
        let exact = app.name.eq_ignore_ascii_case(words.trim())
            || app.title.eq_ignore_ascii_case(words.trim());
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
