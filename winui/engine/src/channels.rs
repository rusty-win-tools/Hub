use super::releases::Public;
use anyhow::{Context, Result, ensure};
use rusty_hub_engine::{
    catalog::Product,
    packages::{self, Portable, Version},
};
use serde_json::Value;
use std::{fs, os::windows::fs::MetadataExt};

// The ZIP/MSI still has a numeric Windows ProductVersion, even for a beta tag.
pub(super) fn build(release: &Value, beta: bool) -> Result<(Version, &str)> {
    let preview = release["prerelease"]
        .as_bool()
        .context("Missing release channel")?;
    ensure!(
        release["draft"] == false && (!preview || beta),
        "Release is not in this channel"
    );
    let tag = release["tag_name"]
        .as_str()
        .context("Missing release tag")?;
    let raw = tag.strip_prefix('v').context("Expected a version tag")?;
    let number =
        if let Some((version, suffix)) = raw.split_once('-') {
            ensure!(
                preview
                    && (1..=40).contains(&suffix.len())
                    && suffix.split('.').all(|s| !s.is_empty()
                        && s.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'-')),
                "Unsupported beta tag"
            );
            version
        } else {
            ensure!(!preview, "Expected a prerelease suffix");
            raw
        };
    let version = packages::version(number)?;
    ensure!(version.to_string() == number, "Invalid release tag");
    Ok((version, tag))
}

fn rank(tag: &str) -> (bool, Vec<(bool, usize, &str)>) {
    let Some((_, suffix)) = tag.split_once('-') else {
        return (true, Vec::new());
    };
    // Numeric prerelease components sort by value, not lexically (beta.10 follows beta.2).
    (
        false,
        suffix
            .split('.')
            .map(|part| {
                let numeric = part.bytes().all(|b| b.is_ascii_digit());
                (!numeric, if numeric { part.len() } else { 0 }, part)
            })
            .collect(),
    )
}

pub(super) fn created(local: &Portable, app: Product) -> Result<u64> {
    Ok(fs::metadata(packages::target(local, app))?.creation_time())
}

pub(super) fn remember(local: &Portable, app: Product, tag: &str) -> Result<()> {
    let path = local.root().join(format!("{}-preview.json", app.name));
    if tag.contains('-') {
        crate::store::save(&path, serde_json::to_vec(&(created(local, app)?, tag))?)?;
    } else if path.try_exists()? {
        fs::remove_file(path)?;
    }
    Ok(())
}

pub(super) fn preview(local: &Portable, app: Product, version: Version) -> Option<String> {
    let path = local.root().join(format!("{}-preview.json", app.name));
    if path.symlink_metadata().ok()?.len() > 256 || !path.is_file() {
        return None;
    }
    let (id, tag): (u64, String) = serde_json::from_slice(&fs::read(path).ok()?).ok()?;
    (id == created(local, app).ok()? && tag.starts_with(&format!("v{version}-"))).then_some(tag)
}

pub(super) fn newer(
    local: &Portable,
    app: Product,
    from: Option<Version>,
    version: Version,
    tag: &str,
) -> bool {
    from.is_none_or(|old| {
        version > old
            || version == old
                && preview(local, app, old).is_some_and(|previous| rank(tag) > rank(&previous))
    })
}

fn newest(rows: &Value) -> Result<Value> {
    let mut best = None;
    let mut rank = None;
    for row in rows.as_array().context("Invalid release list")? {
        if let Ok((version, tag)) = build(row, true) {
            let key = (version, self::rank(tag));
            if rank.as_ref().is_none_or(|previous| &key > previous) {
                best = Some(row);
                rank = Some(key);
            }
        }
    }
    best.cloned().context("No compatible release")
}

pub(super) fn latest(client: &Public, name: &str, beta: bool) -> Result<Value> {
    let endpoint = format!("https://api.github.com/repos/rusty-win-tools/{name}/releases");
    if beta {
        newest(&client.metadata(&format!("{endpoint}?per_page=30"))?)
    } else {
        let row = client.metadata(&format!("{endpoint}/latest"))?;
        build(&row, false)?;
        Ok(row)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn a_final_build_supersedes_the_same_numbered_preview_only_once() -> Result<()> {
        let (_dir, local) = super::super::tests::isolated()?;
        let app = rusty_hub_engine::catalog::APPS[0];
        let path = packages::target(&local, app);
        fs::create_dir_all(path.parent().unwrap())?;
        fs::write(path, b"preview")?;
        let v = Version(2, 3, 0);
        let offered = |tag: &str| newer(&local, app, Some(v), v, tag);
        assert!(!offered("v2.3.0-beta.2"));
        remember(&local, app, "v2.3.0-beta.2")?;
        assert!(!offered("v2.3.0-beta.1"));
        assert!(!offered("v2.3.0-beta.2"));
        assert!(offered("v2.3.0-beta.10"));
        assert!(offered("v2.3.0"));
        remember(&local, app, "v2.3.0")?;
        assert!(!offered("v2.3.0"));
        Ok(())
    }

    #[test]
    fn beta_is_opt_in_and_never_treats_a_draft_as_an_upgrade() -> Result<()> {
        let beta = json!({"tag_name":"v2.3.0-beta.2","prerelease":true,"draft":false});
        let stable = json!({"tag_name":"v2.2.0","prerelease":false,"draft":false});
        assert!(build(&beta, false).is_err());
        assert_eq!(build(&beta, true)?.0, Version(2, 3, 0));
        let rows = json!([stable,beta,{"tag_name":"v3.0.0","draft":true,"prerelease":false},
            {"tag_name":"v4.1.0-../../","prerelease":true,"draft":false}]);
        assert_eq!(newest(&rows)?, beta);
        let final_release = json!({"tag_name":"v2.3.0","prerelease":false,"draft":false});
        assert_eq!(newest(&json!([beta, final_release]))?, final_release);
        Ok(())
    }
}
