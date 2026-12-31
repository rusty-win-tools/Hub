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
use sha2::{Digest, Sha256};
use std::{
    fs,
    io::{self, Read},
    os::windows::ffi::OsStrExt,
    path::Path,
    time::Duration,
};
use windows_sys::Win32::Storage::FileSystem::MoveFileW;

pub(super) struct Public(Client);
pub(super) struct Artifact {
    pub(super) version: Version,
    pub(super) size: u64,
    source: Origin,
}

enum Origin {
    SignedIn(Package),
    Public(String),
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

fn asset_name(app: Product) -> String {
    format!("{}-windows-{}.exe", app.name, packages::native_arch())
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

fn checksum(contents: &str, name: &str) -> Result<String> {
    let mut matches = contents.lines().filter_map(|line| {
        let (digest, asset) = line.split_once("  ")?;
        (asset == name).then_some(digest)
    });
    let value = matches.next().context("No checksum for this Windows EXE")?;
    ensure!(
        matches.next().is_none()
            && value.len() == 64
            && value.bytes().all(|b| b.is_ascii_hexdigit()),
        "Invalid or duplicate release checksum"
    );
    Ok(value.to_ascii_lowercase())
}

fn download(mut source: impl Read, path: &Path, size: u64, sha256: &str) -> Result<()> {
    ensure!((70..=MAX_BYTES).contains(&size), "Invalid release size");
    let mut output = fs::File::create_new(path)?;
    let received = io::copy(&mut source.by_ref().take(size + 1), &mut output)?;
    ensure!(received == size, "Release size mismatch");
    output.sync_all()?;
    drop(output);
    let mut hash = Sha256::new();
    io::copy(&mut fs::File::open(path)?.take(size + 1), &mut hash)?;
    ensure!(
        format!("{:x}", hash.finalize()) == sha256,
        "Release checksum mismatch"
    );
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
            if method == Method::GET && asset.ends_with(".exe") {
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
        let name = asset_name(app);
        let mut checksums = String::new();
        self.asset(app, version, "SHA256SUMS.txt", Method::GET)?
            .take(65537)
            .read_to_string(&mut checksums)?;
        ensure!(checksums.len() <= 65536, "Oversized checksum manifest");
        let digest = checksum(&checksums, &name)?;
        let response = self.asset(app, version, &name, Method::HEAD)?;
        let size = response
            .headers()
            .get(CONTENT_LENGTH)
            .context("No download size available")?
            .to_str()?
            .parse()?;
        ensure!((70..=MAX_BYTES).contains(&size), "Invalid release size");
        Ok(Artifact {
            version,
            size,
            source: Origin::Public(digest),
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

        // Let the original installer verify the PE, product and architecture in a private
        // staging library, then re-check the real destination immediately before replacement.
        let stage = tempfile::Builder::new()
            .prefix("review-")
            .tempdir_in(local.root())?;
        let staged = Portable::detect(stage.path().to_owned())
            .context("Only unpackaged Hub can install EXEs")?;
        let source = match self.source {
            Origin::SignedIn(package) => Source::Github(package),
            Origin::Public(digest) => {
                let file = stage.path().join(asset_name(app));
                let response =
                    Public::new()?.asset(app, self.version, &asset_name(app), Method::GET)?;
                download(response, &file, self.size, &digest)?;
                Source::Local(file)
            }
        };
        let verified = packages::install(&staged, app, source)?;
        ensure!(verified == self.version, "Unexpected product version");
        ensure!(
            installed(local, app)? == from,
            "The managed copy changed during the download"
        );
        let source = packages::target(&staged, app);
        let dest = packages::target(local, app);
        if from.is_some() {
            fs::rename(source, dest).context("Close the app before installing the update")?;
        } else {
            fs::create_dir_all(dest.parent().context("Invalid application path")?)?;
            let from: Vec<u16> = source.as_os_str().encode_wide().chain([0]).collect();
            let to: Vec<u16> = dest.as_os_str().encode_wide().chain([0]).collect();
            // MoveFileW, unlike rename, never replaces a file created since review.
            if unsafe { MoveFileW(from.as_ptr(), to.as_ptr()) } == 0 {
                return Err(io::Error::last_os_error())
                    .context("Cannot install without replacing an existing copy");
            }
        }
        Ok(verified)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rusty_hub_engine::catalog::APPS;
    use serde_json::json;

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
                source: Origin::Public("0".repeat(64)),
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
        let dir = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let data = [45u8; 128];
        let expected = format!("{:x}", Sha256::digest(data));
        let line = format!("{expected}  example.exe\n");
        assert_eq!(checksum(&line, "example.exe")?, expected);
        assert!(checksum(&line, "other.exe").is_err());
        assert!(checksum(&line.repeat(2), "example.exe").is_err());
        download(&data[..], &dir.path().join("ok"), 128, &expected)?;
        for (i, (received, size)) in [([8u8; 128], 128), (data, 127), (data, 129)]
            .into_iter()
            .enumerate()
        {
            assert!(
                download(
                    &received[..],
                    &dir.path().join(i.to_string()),
                    size,
                    &expected
                )
                .is_err()
            );
        }
        Ok(())
    }
}
