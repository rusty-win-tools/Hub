use super::{
    channels,
    releases::{self, Public},
    transfers::Control,
};
use anyhow::{Context, Result, ensure};
use reqwest::Method;
use rusty_hub_engine::{
    catalog::{APPS, Product},
    packages::{self, MAX_BYTES, Portable, Version},
};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    fs,
    io::{self, Read},
};

fn info(name: &str, release: &Value, beta: bool) -> Result<Value> {
    let (version, tag) = channels::build(release, beta)?;
    let body = release["body"].as_str().unwrap_or_default();
    let notes = body
        .split_once("## What's Changed")
        .map_or(body, |(_, changes)| changes)
        .split("**Full Changelog**")
        .next()
        .unwrap_or_default()
        .trim()
        .chars()
        .take(4000)
        .collect::<String>();
    let expected = packages::native_arch();
    let zip = format!("{name}-windows-{expected}.zip");
    let size = release["assets"]
        .as_array()
        .and_then(|assets| assets.iter().find(|a| a["name"] == zip))
        .and_then(|asset| asset["size"].as_u64());
    Ok(
        json!({"name":name,"version":version.to_string(),"tag":tag,"preview":release["prerelease"],"date":release["published_at"],"notes":notes,"size":size}),
    )
}

pub(super) fn preview(app: Product, beta: bool) -> Result<Value> {
    info(
        app.name,
        &channels::latest(&Public::new()?, app.name, beta)?,
        beta,
    )
}

pub(super) fn feed() -> Result<Value> {
    let events = Public::new()?
        .metadata("https://api.github.com/orgs/rusty-win-tools/events?per_page=100")?;
    let mut items = Vec::new();
    for event in events
        .as_array()
        .context("Could not read release activity")?
    {
        if event["type"] != "ReleaseEvent" {
            continue;
        }
        let Some(name) = event["repo"]["name"]
            .as_str()
            .and_then(|n| n.strip_prefix("rusty-win-tools/"))
        else {
            continue;
        };
        if (name == "Hub" || APPS.iter().any(|app| app.name == name))
            && let Ok(item) = info(name, &event["payload"]["release"], false)
            && !items.iter().any(|old: &Value| old["name"] == name)
        {
            items.push(item);
        }
    }
    Ok(Value::Array(items))
}

pub(super) fn screenshots(app: Product) -> Result<Value> {
    let id = app.store_id().context("No published Store listing")?;
    let result = Public::new()?.metadata(&format!("https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={id}&market=US&languages=en-US"))?;
    let item = &result["Products"][0];
    let listing = &item["LocalizedProperties"][0];
    ensure!(
        item["ProductId"] == id
            && listing["PublisherName"] == "Own Apps"
            && listing["ProductTitle"] == format!("Rusty {}", app.title),
        "Store listing changed"
    );
    let mut images = Vec::new();
    for image in listing["Images"]
        .as_array()
        .context("No Store images available")?
    {
        if image["ImagePurpose"] == "Screenshot"
            && let Some(asset) = image["Uri"]
                .as_str()
                .and_then(|s| s.strip_prefix("//store-images.s-microsoft.com/image/apps."))
            && !asset.is_empty()
            && asset.len() < 200
            && asset
                .bytes()
                .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'-' | b'.'))
        {
            images.push(format!(
                "https://store-images.s-microsoft.com/image/apps.{asset}?w=960"
            ));
            if images.len() == 4 {
                break;
            }
        }
    }
    Ok(json!(images))
}

pub(super) struct HubUpdate {
    pub(super) ticket: u64,
    version: Version,
    tag: String,
    name: String,
    size: u64,
    digest: String,
}

impl HubUpdate {
    pub(super) fn review(ticket: u64, request: &Value) -> Result<(Self, Value)> {
        let beta = request["beta"] == true;
        let release = channels::latest(&Public::new()?, "Hub", beta)?;
        let (version, tag) = channels::build(&release, beta)?;
        let mut details = info("Hub", &release, beta)?;
        let kind = if request["portable"] == true {
            "zip"
        } else {
            "msi"
        };
        let name = format!("Hub-windows-{}.{kind}", packages::native_arch());
        let installer = release["assets"]
            .as_array()
            .and_then(|assets| assets.iter().find(|asset| asset["name"] == name))
            .context("No native Hub installer for this release")?;
        let size = installer["size"]
            .as_u64()
            .filter(|n| (70..=MAX_BYTES).contains(n))
            .context("Invalid installer size")?;
        let digest = installer["digest"]
            .as_str()
            .and_then(|d| d.strip_prefix("sha256:"))
            .filter(|s| s.len() == 64 && s.bytes().all(|c| c.is_ascii_hexdigit()))
            .context("Missing installer checksum")?
            .to_owned();
        details["installerSize"] = json!(size);
        details["ticket"] = json!(ticket);
        Ok((
            Self {
                ticket,
                version,
                tag: tag.to_owned(),
                name,
                size,
                digest,
            },
            details,
        ))
    }

    pub(super) fn stage(self, local: &Portable, control: &Control) -> Result<Value> {
        let client = Public::new()?;
        let name = self.name;
        let mut manifest = String::new();
        client
            .asset("Hub", &self.tag, "SHA256SUMS.txt", Method::GET, 0)?
            .take(65537)
            .read_to_string(&mut manifest)?;
        ensure!(
            packages::checksum(&manifest, &name)?.as_ref() == Some(&self.digest),
            "Installer checksums disagree"
        );
        control.checkpoint()?;
        let folder = tempfile::Builder::new()
            .prefix("hub-update-")
            .tempdir_in(local.root())?;
        let path = folder.path().join(&name);
        releases::download(
            client.asset("Hub", &self.tag, &name, Method::GET, 0)?,
            &path,
            self.size,
            control,
        )?;
        let mut digest = Sha256::new();
        let bytes = io::copy(&mut fs::File::open(&path)?.take(self.size + 1), &mut digest)?;
        ensure!(
            bytes == self.size && format!("{:x}", digest.finalize()) == self.digest,
            "Hub installer checksum mismatch"
        );
        let _ = folder.keep();
        Ok(
            json!({"path":path,"size":self.size,"digest":self.digest,"version":self.version.to_string()}),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn news_only_describes_canonical_stable_releases_and_native_downloads() -> Result<()> {
        let mut release = json!({"draft":false,"prerelease":false,"tag_name":"v1.2.0",
            "body":"Install directions\n## What's Changed\nImproved resizing\n**Full Changelog**: ...",
            "assets":[{"name":format!("Fit-windows-{}.zip",packages::native_arch()),"size":1234}]});
        let result = info("Fit", &release, false)?;
        assert_eq!(result["notes"], "Improved resizing");
        assert_eq!(result["size"], 1234);
        release["tag_name"] = "v1.02.0".into();
        assert!(info("Fit", &release, false).is_err());
        release["tag_name"] = "v1.2.1".into();
        release["prerelease"] = true.into();
        assert!(info("Fit", &release, false).is_err());
        Ok(())
    }
}
