use super::{channels, installed, local_item, transfers::Control};
use anyhow::{Context, Result, ensure};
use reqwest::{
    Method, StatusCode, Url,
    blocking::{Client, Response},
    header::{CONTENT_LENGTH, CONTENT_RANGE, LOCATION, RANGE},
    redirect::Policy,
};
use rusty_hub_engine::{
    catalog::Product,
    packages::{self, MAX_BYTES, Package, Portable, Version},
};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::HashMap,
    fs,
    io::{self, Read, Seek, Write},
    os::windows::process::CommandExt,
    path::{Path, PathBuf},
    process::{Command, Stdio},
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
    Channel(Package, String),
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

fn release_root(name: &str) -> String {
    format!("https://github.com/rusty-win-tools/{name}/releases")
}

fn version_from_location(app: Product, target: &str) -> Result<Version> {
    let tag = target
        .strip_prefix(&format!("{}/download/v", release_root(app.name)))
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

pub(super) fn download(source: impl Read, path: &Path, size: u64, control: &Control) -> Result<()> {
    ensure!((70..=MAX_BYTES).contains(&size), "Invalid release size");
    copy_stream(source, &mut fs::File::create_new(path)?, size, 0, control)
}

fn copy_stream(
    mut source: impl Read,
    output: &mut fs::File,
    size: u64,
    mut received: u64,
    control: &Control,
) -> Result<()> {
    let mut buffer = vec![0; 128 * 1024];
    control.start(size, received);
    loop {
        control.checkpoint()?;
        let count = source.read(&mut buffer)?;
        if count == 0 {
            break;
        }

        received += count as u64;
        ensure!(received <= size, "Release size mismatch");
        output.write_all(&buffer[..count])?;
        control.received(received);
    }
    ensure!(received == size, "Release size mismatch");
    output.sync_all()?;
    control.verifying()?;
    Ok(())
}

fn resume_offset(status: StatusCode, range: Option<&str>, offset: u64, size: u64) -> Result<u64> {
    if status == StatusCode::OK {
        return Ok(0);
    }
    ensure!(
        status == StatusCode::PARTIAL_CONTENT
            && offset > 0
            && offset < size
            && range == Some(format!("bytes {offset}-{}/{size}", size - 1).as_str()),
        "Unexpected resume range"
    );
    Ok(offset)
}

fn partial(local: &Portable, app: Product, digest: &str) -> Result<PathBuf> {
    ensure!(
        digest.len() == 64 && digest.bytes().all(|ch| ch.is_ascii_hexdigit()),
        "Invalid download digest"
    );
    Ok(local.root().join(format!("{}-{digest}.part", app.name)))
}

pub(super) fn discard_partial(local: &Portable, app: Product, request: &Value) -> Result<Value> {
    let path = partial(
        local,
        app,
        request["digest"]
            .as_str()
            .context("Missing download digest")?,
    )?;
    if path.try_exists()? {
        local_item(&path)?;
        fs::remove_file(path)?;
    }
    Ok(json!(true))
}

fn signed_download(
    app: Product,
    package: &Package,
    output: &mut fs::File,
    control: &Control,
) -> Result<()> {
    let mut child = Command::new("gh.exe")
        .creation_flags(0x08000000)
        .env("GH_HOST", "github.com")
        .env("GH_PROMPT_DISABLED", "1")
        .args([
            "release",
            "download",
            &format!("v{}", package.version),
            "--repo",
            &format!("github.com/rusty-win-tools/{}", app.name),
            "--pattern",
            package.name(),
            "--output",
            "-",
        ])
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()?;
    let result = copy_stream(
        child.stdout.take().context("No GitHub download stream")?,
        output,
        package.size,
        0,
        control,
    );
    if result.is_err() {
        let _ = child.kill();
    }
    let status = child.wait()?;
    result?;
    ensure!(
        status.success(),
        "GitHub download failed. Check access and try again."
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
        let url = format!("{}/latest/download/SHA256SUMS.txt", release_root(app.name));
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

    pub(super) fn metadata(&self, url: &str) -> Result<serde_json::Value> {
        let response = self.0.get(url).send()?.error_for_status()?;
        let mut bytes = Vec::new();
        response.take(8_388_609).read_to_end(&mut bytes)?;
        ensure!(
            bytes.len() <= 8_388_608,
            "Release information was too large"
        );
        Ok(serde_json::from_slice(&bytes)?)
    }

    pub(super) fn asset(
        &self,
        name: &str,
        tag: &str,
        asset: &str,
        method: Method,
        offset: u64,
    ) -> Result<Response> {
        let url = format!("{}/download/{tag}/{asset}", release_root(name));
        let request = |url: Url| {
            let mut builder = self.0.request(method.clone(), url);
            if offset > 0 {
                builder = builder.header(RANGE, format!("bytes={offset}-"));
            }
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
            response.status() == StatusCode::OK
                || offset > 0 && response.status() == StatusCode::PARTIAL_CONTENT,
            "Could not fetch {asset} ({})",
            response.status()
        );
        Ok(response)
    }

    pub(super) fn package(&self, app: Product, version: Version) -> Result<Artifact> {
        self.tagged_package(app, version, &format!("v{version}"))
    }

    pub(super) fn release_package(
        &self,
        app: Product,
        row: &serde_json::Value,
    ) -> Result<Artifact> {
        let (version, tag) = channels::build(row, true)?;
        self.tagged_package(app, version, tag)
    }

    fn tagged_package(&self, app: Product, version: Version, tag: &str) -> Result<Artifact> {
        let mut checksums = String::new();
        self.asset(app.name, tag, "SHA256SUMS.txt", Method::GET, 0)?
            .take(65537)
            .read_to_string(&mut checksums)?;
        ensure!(checksums.len() <= 65536, "Oversized checksum manifest");
        let (name, digest) = select_asset(app, &checksums)?;
        let response = self.asset(app.name, tag, &name, Method::HEAD, 0)?;
        let size = response
            .headers()
            .get(CONTENT_LENGTH)
            .context("No download size available")?
            .to_str()?
            .parse()?;
        let package = Package::new(version, name, size, &digest)?;
        Ok(Artifact {
            version,
            size,
            source: if tag == format!("v{version}") {
                Origin::Public(package)
            } else {
                Origin::Channel(package, tag.to_owned())
            },
        })
    }

    pub(super) fn update(
        &self,
        local: &Portable,
        app: Product,
        from: Version,
        beta: bool,
        control: &Control,
    ) -> Result<Option<Version>> {
        let created = channels::created(local, app)?;
        let release = beta
            .then(|| channels::latest(self, app.name, true))
            .transpose()?;
        let (version, tag) = match &release {
            Some(row) => channels::build(row, true)?,
            None => (self.latest(app)?, ""),
        };
        if !channels::newer(local, app, Some(from), version, tag) {
            return Ok(None);
        }
        control.wait_for_exit(local, app)?;
        let artifact = match release {
            Some(row) => self.release_package(app, &row)?,
            None => self.package(app, version)?,
        };
        artifact
            .install(local, app, Some(from), Some(created), control)
            .map(Some)
    }
}

impl Artifact {
    pub(super) fn latest(local: &Portable, app: Product, beta: bool) -> Result<Self> {
        let client = Public::new()?;
        if beta {
            return client.release_package(app, &channels::latest(&client, app.name, true)?);
        }
        match client.latest(app) {
            Ok(version) => client.package(app, version),
            Err(public) => local.latest(app).map(Self::from).context(public),
        }
    }

    pub(super) fn package(&self) -> &Package {
        match &self.source {
            Origin::SignedIn(p) | Origin::Public(p) | Origin::Channel(p, _) => p,
        }
    }

    pub(super) fn tag(&self) -> String {
        match &self.source {
            Origin::Channel(_, tag) => tag.clone(),
            _ => format!("v{}", self.version),
        }
    }

    fn fetch(&self, local: &Portable, app: Product, path: &Path, control: &Control) -> Result<()> {
        let package = self.package();
        let part = partial(local, app, package.digest())?;
        let prior = if part.try_exists()? {
            local_item(&part)?;
            fs::metadata(&part)?.len()
        } else {
            0
        };
        // Never append through an existing link. Replace the partial with a fresh private file.
        let mut fresh = tempfile::NamedTempFile::new_in(local.root())?;
        let offset = if prior > 0 && prior <= self.size {
            io::copy(&mut fs::File::open(&part)?.take(prior), &mut fresh)?
        } else {
            0
        };
        let mut output = fresh.persist(&part)?;
        let result = (|| -> Result<()> {
            if offset == self.size {
                return copy_stream(io::empty(), &mut output, self.size, offset, control);
            }
            control.checkpoint()?;
            let response =
                Public::new()?.asset(app.name, &self.tag(), package.name(), Method::GET, offset);
            match response {
                Ok(body) => {
                    let start = resume_offset(
                        body.status(),
                        body.headers()
                            .get(CONTENT_RANGE)
                            .and_then(|h| h.to_str().ok()),
                        offset,
                        self.size,
                    )?;
                    if start == 0 {
                        output.set_len(0)?;
                        output.rewind()?;
                    }
                    copy_stream(body, &mut output, self.size, start, control)
                }
                Err(_) if matches!(self.source, Origin::SignedIn(_)) => {
                    output.set_len(0)?;
                    output.rewind()?;
                    signed_download(app, package, &mut output, control)
                }
                Err(error) => Err(error),
            }
        })();
        if let Err(error) = result {
            drop(output);
            if control.cancelled() {
                fs::remove_file(&part)?;
            }
            return Err(error);
        }
        output.rewind()?;
        let mut digest = Sha256::new();
        let length = io::copy(&mut output.take(self.size + 1), &mut digest)?;
        if length != self.size || format!("{:x}", digest.finalize()) != package.digest() {
            fs::remove_file(&part)?;
            anyhow::bail!("Release checksum mismatch");
        }
        // Packs may be on removable media; the final destination is always a new staging folder.
        let mut destination = fs::File::create_new(path)?;
        io::copy(&mut fs::File::open(&part)?, &mut destination)?;
        destination.sync_all()?;
        fs::remove_file(&part)?;
        Ok(())
    }

    pub(super) fn save_pack(
        &self,
        local: &Portable,
        app: Product,
        folder: &Path,
        control: &Control,
    ) -> Result<()> {
        local_item(folder)?;
        ensure!(
            folder.is_dir() && !folder.starts_with(local.root()),
            "Choose a separate pack folder"
        );
        let stage = tempfile::Builder::new()
            .prefix("rusty-pack-")
            .tempdir_in(folder)?;
        let package = self.package();
        let payload = stage.path().join(package.name());
        self.fetch(local, app, &payload, control)?;
        fs::write(
            stage.path().join("SHA256SUMS.txt"),
            format!("{}  {}\n", package.digest(), package.name()),
        )?;
        fs::write(stage.path().join("version.txt"), self.tag())?;
        let target = folder.join(app.name);
        ensure!(!target.try_exists()?, "The pack already contains this app");
        fs::rename(stage.path(), target)?;
        Ok(())
    }

    pub(super) fn install(
        self,
        local: &Portable,
        app: Product,
        from: Option<Version>,
        from_created: Option<u64>,
        control: &Control,
    ) -> Result<Version> {
        let same_copy = || -> Result<()> {
            ensure!(
                installed(local, app)? == from
                    && from.map(|_| channels::created(local, app)).transpose()? == from_created,
                "The managed copy changed after review"
            );
            Ok(())
        };
        same_copy()?;
        ensure!(
            channels::newer(local, app, from, self.version, &self.tag()),
            "No newer version in this channel"
        );
        let version = self.package().install_with(local, app, from, |path| {
            self.fetch(local, app, path, control)?;
            same_copy()
        })?;
        channels::remember(local, app, &self.tag())?;
        Ok(version)
    }
}

fn packed_release(folder: &Path, app: Product) -> Result<(Package, String)> {
    let root = folder.join(app.name);
    let read = |file: &str| -> Result<String> {
        let path = root.join(file);
        local_item(&path)?;
        let mut text = String::new();
        fs::File::open(path)?
            .take(65537)
            .read_to_string(&mut text)?;
        ensure!(text.len() <= 65536, "Oversized pack metadata");
        Ok(text)
    };
    let tag = read("version.txt")?;
    let row = json!({"draft": false, "prerelease":tag.contains('-'), "tag_name":tag});
    let version = channels::build(&row, true)?.0;
    let (name, digest) = select_asset(app, &read("SHA256SUMS.txt")?)?;
    let path = local_item(&root.join(&name))?.path;
    Ok((
        Package::new(version, name, fs::metadata(path)?.len(), &digest)?,
        tag,
    ))
}

pub(super) struct PackReview {
    ticket: u64,
    folder: PathBuf,
    items: HashMap<&'static str, (Package, String)>,
}

impl PackReview {
    pub(super) fn read(ticket: u64, request: &Value) -> Result<(Self, Value)> {
        let folder = PathBuf::from(request["folder"].as_str().context("Choose a pack folder")?);
        local_item(&folder)?;
        ensure!(folder.is_dir(), "Choose an offline pack folder");
        let mut rows = Vec::new();
        let mut items = HashMap::new();
        for &app in rusty_hub_engine::catalog::APPS {
            if !folder.join(app.name).try_exists()? {
                continue;
            }
            let (package, tag) = packed_release(&folder, app)
                .with_context(|| format!("Invalid pack for {}", app.title))?;
            let path = folder.join(app.name).join(package.name());
            rows.push(json!({
                "name":app.name, "tag":tag, "digest":package.digest(), "size":package.size,
                "expanded":packages::expanded_size(&path).ok()
            }));
            items.insert(app.name, (package, tag));
        }
        Ok((
            Self {
                ticket,
                folder,
                items,
            },
            json!({"ticket":ticket,"items":rows}),
        ))
    }

    pub(super) fn import(&mut self, local: &Portable, request: &Value) -> Result<Value> {
        ensure!(
            request["approved"] == true && request["ticket"] == self.ticket,
            "Review this offline package again"
        );
        let app = super::product(request)?;
        let (package, tag) = self
            .items
            .remove(app.name)
            .context("Review this offline package again")?;
        let (current, current_tag) = packed_release(&self.folder, app)?;
        ensure!(
            tag == current_tag
                && package.name() == current.name()
                && package.size == current.size
                && package.digest() == current.digest(),
            "The pack changed after review"
        );
        let path = self.folder.join(app.name).join(package.name());
        let version = package.install_with(local, app, None, |target| {
            let mut input = fs::File::open(path)?.take(package.size + 1);
            io::copy(&mut input, &mut fs::File::create_new(target)?)?;
            Ok(())
        })?;
        channels::remember(local, app, &tag)?;
        Ok(json!({"version":version.to_string(),"created":channels::created(local, app)?}))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rusty_hub_engine::catalog::APPS;
    use serde_json::json;
    use sha2::{Digest, Sha256};

    #[test]
    fn resume_requires_exact_range_and_verifies_a_complete_cached_download() -> Result<()> {
        let partial = StatusCode::PARTIAL_CONTENT;
        assert_eq!(resume_offset(StatusCode::OK, None, 10, 100)?, 0);
        assert_eq!(
            resume_offset(partial, Some("bytes 10-99/100"), 10, 100)?,
            10
        );
        for range in [
            None,
            Some("bytes 9-99/100"),
            Some("bytes 10-98/100"),
            Some("bytes 10-99/200"),
        ] {
            assert!(resume_offset(partial, range, 10, 100).is_err());
        }
        let (dir, local) = super::super::tests::isolated()?;
        let bytes = [7u8; 128];
        let digest = format!("{:x}", Sha256::digest(bytes));
        let app = APPS[0];
        let name = packages::asset_names(app, packages::native_arch())[0].clone();
        let artifact = Artifact::from(Package::new(Version(1, 0, 0), name, 128, &digest)?);
        let part = super::partial(&local, app, &digest)?;
        let other = super::partial(&local, app, &"b".repeat(64))?;
        fs::write(&other, b"another release")?;
        let target = dir.path().join("staged");
        fs::write(&part, [7u8; 37])?;
        assert!(discard_partial(&local, app, &json!({"digest":"not a digest"})).is_err());
        assert!(part.exists());
        discard_partial(&local, app, &json!({"digest":digest}))?;
        assert!(!part.exists());
        assert_eq!(fs::read(other)?, b"another release");
        fs::write(&part, [5u8; 128])?;
        assert!(
            artifact
                .fetch(&local, app, &target, &Control::default())
                .is_err()
        );
        assert!(!part.exists() && !target.exists());
        fs::write(&part, bytes)?;
        artifact.fetch(&local, app, &target, &Control::default())?;
        assert_eq!(fs::read(target)?, bytes);
        assert!(!part.exists());
        Ok(())
    }

    #[test]
    fn offline_import_binds_approval_to_the_reviewed_pack() -> Result<()> {
        use super::super::{Engine, tests::isolated};
        let (_dir, local) = isolated()?;
        let pack = tempfile::tempdir()?;
        let app = APPS[0];
        let name = &packages::asset_names(app, packages::native_arch())[0];
        let dir = pack.path().join(app.name);
        fs::create_dir(&dir)?;
        fs::write(dir.join(name), [0u8; 128])?;
        fs::write(dir.join("version.txt"), "v1.2.3")?;
        fs::write(
            dir.join("SHA256SUMS.txt"),
            format!("{}  {name}", "a".repeat(64)),
        )?;
        let mut engine = Engine::default();
        let read = json!({"op":"packContents","folder":pack.path()});
        let mut apply = json!({"op":"importPack","name":app.name,"approved":true,"ticket":1});
        assert!(engine.run(&local, &apply).is_err());
        let review = engine.run(&local, &read)?;
        assert!(review["items"][0]["expanded"].is_null());
        let ticket = review["ticket"].clone();
        apply["approved"] = false.into();
        apply["ticket"] = ticket;
        assert!(engine.run(&local, &apply).is_err());
        apply["approved"] = true.into();
        fs::write(dir.join("version.txt"), "v1.2.4")?;
        assert!(
            engine
                .run(&local, &apply)
                .unwrap_err()
                .to_string()
                .contains("changed")
        );
        assert!(engine.run(&local, &apply).is_err());
        apply["ticket"] = engine.run(&local, &read)?["ticket"].clone();
        assert!(
            engine
                .run(&local, &apply)
                .unwrap_err()
                .to_string()
                .contains("checksum")
        );
        assert!(!packages::target(&local, app).exists());
        Ok(())
    }

    #[test]
    fn pack_review_counts_unpacked_files_without_installing() -> Result<()> {
        use zip::{ZipWriter, write::SimpleFileOptions};

        let pack = tempfile::tempdir()?;
        let app = APPS[0];
        let dir = pack.path().join(app.name);
        fs::create_dir(&dir)?;
        let [name, legacy] = packages::asset_names(app, packages::native_arch());
        let mut zip = ZipWriter::new(fs::File::create_new(dir.join(&name))?);
        zip.start_file("App.exe", SimpleFileOptions::default())?;
        zip.write_all(&[7; 8192])?;
        zip.start_file("docs/guide.md", SimpleFileOptions::default())?;
        zip.write_all(b"guide")?;
        drop(zip.finish()?);
        fs::write(dir.join("version.txt"), "v1.0.0-local.1")?;
        let read = |name: &str| -> Result<Value> {
            fs::write(
                dir.join("SHA256SUMS.txt"),
                format!("{}  {name}", "a".repeat(64)),
            )?;
            Ok(PackReview::read(1, &json!({"folder":pack.path()}))?.1["items"][0].clone())
        };
        let item = read(&name)?;
        assert_eq!(item["expanded"], 8197);
        assert_eq!(item["size"], fs::metadata(dir.join(&name))?.len());
        assert!(!dir.join("App.exe").exists());
        fs::write(dir.join(&legacy), [1; 256])?;
        assert_eq!(read(&legacy)?["expanded"], 256);
        Ok(())
    }

    #[test]
    fn batch_tickets_require_approval_and_are_invalid_after_change_or_dismissal() -> Result<()> {
        use super::super::{Engine, Review, tests::isolated};
        let (_dir, local) = isolated()?;
        let mut engine = Engine::default();
        let app = APPS[0];
        let review = || Review {
            ticket: 42,
            repair: None,
            once: false,
            pack: false,
            from: Some(Version(1, 0, 0)),
            from_created: Some(1),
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
        let location = format!("{}/download/v1.2.3/SHA256SUMS.txt", release_root(app.name));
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
        download(&data[..], &dir.path().join("ok"), 128, &Control::default())?;
        let wrong_size = Package::new(Version(1, 2, 3), zip.clone(), 129, &expected)?;
        let error = wrong_size
            .install_with(&local, app, None, |path| Ok(fs::write(path, data)?))
            .unwrap_err();
        assert!(error.to_string().contains("Incomplete download"));
        for (received, size) in [([8u8; 128], 128), (data, 127), (data, 129)] {
            let package = Package::new(Version(1, 2, 3), zip.clone(), size, &expected)?;
            let error = package
                .install_with(&local, app, None, |path| {
                    download(&received[..], path, size, &Control::default())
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
