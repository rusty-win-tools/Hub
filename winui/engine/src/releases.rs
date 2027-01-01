use super::installed;
use anyhow::{Context, Result, ensure};
use reqwest::{
    Method, StatusCode, Url,
    blocking::{Client, Response},
    header::{CONTENT_LENGTH, LOCATION},
    redirect::Policy,
};
use rusty_hub_engine::{
    catalog::Product,
    packages::{self, MAX_BYTES, Package, Portable, Source, Version},
};
use std::{
    fs,
    io::{self, Read},
    path::Path,
    time::Duration,
};

pub(super) struct Public(Client);
pub(super) struct Artifact {
    pub(super) version: Version,
    pub(super) size: u64,
    source: Origin,
}

enum Origin {
    SignedIn(Package),
    Public(Package),
}

impl From<Package> for Artifact {
    fn from(package: Package) -> Self {
        Self {
            version: package.version,
            size: package.size,
            source: Origin::SignedIn(package),
        }
    }
}

fn release_root(app: Product) -> String {
    format!("https://github.com/rusty-win-tools/{}/releases", app.name)
}

fn version_from_location(app: Product, target: &str) -> Result<Version> {
    let tag = target
        .strip_prefix(&format!("{}/download/v", release_root(app)))
        .and_then(|s| s.strip_suffix("/SHA256SUMS.txt"))
        .context("Unexpected release location")?;
    let version = packages::version(tag)?;
    ensure!(version.to_string() == tag, "Not a canonical release tag");
    Ok(version)
}

fn select_asset(app: Product, contents: &str) -> Result<(String, String)> {
    for name in packages::asset_names(app, packages::native_arch()) {
        if let Some(digest) = packages::checksum(contents, &name)? {
            return Ok((name, digest));
        }
    }
    anyhow::bail!("No checksum for this Windows architecture")
}

fn download(mut source: impl Read, path: &Path, size: u64) -> Result<()> {
    ensure!((70..=MAX_BYTES).contains(&size), "Invalid release size");
    let mut output = fs::File::create_new(path)?;
    let received = io::copy(&mut source.by_ref().take(size + 1), &mut output)?;
    ensure!(received == size, "Release size mismatch");
    output.sync_all()?;
    Ok(())
}

impl Public {
    pub(super) fn new() -> Result<Self> {
        let client = Client::builder()
            .https_only(true)
            .user_agent("Rusty-Hub-WinUI")
            .connect_timeout(Duration::from_secs(8))
            .timeout(Duration::from_secs(20))
            .redirect(Policy::none())
            .build()?;
        Ok(Self(client))
    }

    pub(super) fn latest(&self, app: Product) -> Result<Version> {
        let url = format!("{}/latest/download/SHA256SUMS.txt", release_root(app));
        let response = self.0.head(url).send()?;
        ensure!(
            response.status().is_redirection(),
            "No public stable release ({})",
            response.status()
        );
        version_from_location(
            app,
            response
                .headers()
                .get(LOCATION)
                .context("Release not found")?
                .to_str()?,
        )
    }

    fn asset(
        &self,
        app: Product,
        version: Version,
        asset: &str,
        method: Method,
    ) -> Result<Response> {
        let url = format!("{}/download/v{version}/{asset}", release_root(app));
        let request = |url: Url| {
            let mut builder = self.0.request(method.clone(), url);
            if method == Method::GET && asset != "SHA256SUMS.txt" {
                builder = builder.timeout(Duration::from_secs(300));
            }
            builder.send().map_err(reqwest::Error::without_url)
        };
        let mut response = request(Url::parse(&url)?)?;
        if response.status().is_redirection() {
            let destination = Url::parse(
                response
                    .headers()
                    .get(LOCATION)
                    .context("Release asset not found")?
                    .to_str()?,
            )?;
            ensure!(
                destination.scheme() == "https"
                    && destination.username().is_empty()
                    && destination.password().is_none()
                    && destination.port().is_none()
                    && matches!(
                        destination.host_str(),
                        Some(
                            "release-assets.githubusercontent.com"
                                | "objects.githubusercontent.com"
                        )
                    ),
                "Unexpected release asset host"
            );
            response = request(destination)?;
        }
        ensure!(
            response.status() == StatusCode::OK,
            "Could not fetch {asset} ({})",
            response.status()
        );
        Ok(response)
    }

    pub(super) fn package(&self, app: Product, version: Version) -> Result<Artifact> {
        let mut checksums = String::new();
        self.asset(app, version, "SHA256SUMS.txt", Method::GET)?
            .take(65537)
            .read_to_string(&mut checksums)?;
        ensure!(checksums.len() <= 65536, "Oversized checksum manifest");
        let (name, digest) = select_asset(app, &checksums)?;
        let response = self.asset(app, version, &name, Method::HEAD)?;
        let size = response
            .headers()
            .get(CONTENT_LENGTH)
            .context("No download size available")?
            .to_str()?
            .parse()?;
        Ok(Artifact {
            version,
            size,
            source: Origin::Public(Package::new(version, name, size, &digest)?),
        })
    }

    pub(super) fn update(&self, local: &Portable, app: Product, from: Version) -> Result<Version> {
        let version = self.latest(app)?;
        if version <= from {
            return Ok(from);
        }
        self.package(app, version)?.install(local, app, Some(from))
    }
}

impl Artifact {
    pub(super) fn latest(local: &Portable, app: Product) -> Result<Self> {
        let client = Public::new()?;
        match client.latest(app) {
            Ok(version) => client.package(app, version),
            Err(public) => local.latest(app).map(Self::from).context(public),
        }
    }

    pub(super) fn install(
        self,
        local: &Portable,
        app: Product,
        from: Option<Version>,
    ) -> Result<Version> {
        ensure!(
            from.is_none_or(|v| self.version > v),
            "No newer stable version"
        );
        ensure!(
            installed(local, app)? == from,
            "The managed copy changed after review"
        );

        match self.source {
            Origin::SignedIn(package) => {
                packages::install_reviewed(local, app, from, Source::Github(package))
            }
            Origin::Public(package) => package.install_with(local, app, from, |path| {
                let response =
                    Public::new()?.asset(app, self.version, package.name(), Method::GET)?;
                download(response, path, self.size)
            }),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rusty_hub_engine::catalog::APPS;
    use serde_json::json;
    use sha2::{Digest, Sha256};

    #[test]
    fn batch_tickets_require_approval_and_are_invalid_after_change_or_dismissal() -> Result<()> {
        use super::super::{Engine, Review, tests::isolated};
        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        let app = APPS[0];
        let review = || Review {
            ticket: 42,
            from: Some(Version(1, 0, 0)),
            package: Artifact {
                version: Version(1, 0, 1),
                size: 100,
                source: Origin::Public(
                    Package::new(
                        Version(1, 0, 1),
                        packages::asset_names(app, packages::native_arch())[0].clone(),
                        100,
                        &"0".repeat(64),
                    )
                    .unwrap(),
                ),
            },
        };
        let mut request = json!({"op":"apply","name":app.name,"ticket":42});
        engine.reviews.insert(app.name, review());
        assert!(engine.run(&local, &request).is_err());
        assert!(engine.reviews.contains_key(app.name));
        request["approved"] = true.into();
        assert!(engine.run(&local, &request).is_err());
        assert!(engine.reviews.is_empty());
        engine.reviews.insert(app.name, review());
        engine.run(&local, &json!({"op":"discardReview"}))?;
        assert!(engine.run(&local, &request).is_err());
        assert!(!local.root().join("Rusty").exists());
        Ok(())
    }

    #[test]
    fn redirect_must_match_the_reviewed_app_and_stable_tag() {
        let app = APPS[0];
        let location = format!("{}/download/v1.2.3/SHA256SUMS.txt", release_root(app));
        assert_eq!(
            version_from_location(app, &location).unwrap(),
            Version(1, 2, 3)
        );
        assert!(version_from_location(APPS[1], &location).is_err());
        for bad in ["1.02.3", "1.2.3-rc1", "1.2.3/other"] {
            assert!(version_from_location(app, &location.replace("1.2.3", bad)).is_err());
        }
    }

    #[test]
    fn verifies_one_exact_asset_and_rejects_modified_or_partial_downloads() -> Result<()> {
        let (dir, local) = super::super::tests::isolated()?;
        let app = APPS[0];
        let [zip, exe] = packages::asset_names(app, packages::native_arch());
        let data = [45u8; 128];
        let expected = format!("{:x}", Sha256::digest(data));
        let line = format!("{expected}  {zip}\n");
        assert_eq!(select_asset(app, &line)?, (zip.clone(), expected.clone()));
        assert_eq!(
            select_asset(app, &format!("{line}{expected} *{exe}\n"))?.0,
            zip
        );
        assert_eq!(select_asset(app, &format!("{expected} *{exe}\n"))?.0, exe);
        assert!(select_asset(APPS[1], &line).is_err());
        assert!(select_asset(app, &line.repeat(2)).is_err());
        assert!(select_asset(app, &format!("bad  {zip}\n")).is_err());
        assert!(select_asset(app, &format!("bad  {zip}\n{expected}  {exe}\n")).is_err());
        download(&data[..], &dir.path().join("ok"), 128)?;
        let wrong_size = Package::new(Version(1, 2, 3), zip.clone(), 129, &expected)?;
        let error = wrong_size
            .install_with(&local, app, None, |path| Ok(fs::write(path, data)?))
            .unwrap_err();
        assert!(error.to_string().contains("Incomplete download"));
        for (received, size) in [([8u8; 128], 128), (data, 127), (data, 129)] {
            let package = Package::new(Version(1, 2, 3), zip.clone(), size, &expected)?;
            let error = package
                .install_with(&local, app, None, |path| {
                    download(&received[..], path, size)
                })
                .unwrap_err();
            assert!(
                error
                    .to_string()
                    .contains(if size == 128 { "checksum" } else { "size" })
            );
        }
        assert!(!packages::target(&local, app).exists());
        Ok(())
    }
}
