use crate::catalog::Product;
use anyhow::{Context, Result, ensure};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::{
    collections::HashMap,
    fs::{self, File},
    io::{self, Read, Seek, SeekFrom},
    os::windows::{ffi::OsStrExt, process::CommandExt},
    path::{Path, PathBuf},
    process::{Command, Stdio},
    ptr::null_mut,
};
use windows::Win32::{
    Foundation::{APPMODEL_ERROR_NO_PACKAGE, WIN32_ERROR},
    Storage::Packaging::Appx::GetCurrentPackageFullName,
};
use windows_sys::Win32::{
    Storage::FileSystem::{
        FILE_ATTRIBUTE_REPARSE_POINT, GetFileVersionInfoSizeW, GetFileVersionInfoW, VerQueryValueW,
    },
    System::{
        SystemInformation::{IMAGE_FILE_MACHINE_AMD64, IMAGE_FILE_MACHINE_ARM64},
        Threading::{GetCurrentProcess, IsWow64Process2},
    },
};

mod bundle;
pub use bundle::{
    expanded_size, external_version, footprint, previous, repair, repair_key, rollback, verify,
};

pub const MAX_BYTES: u64 = 512 * 1024 * 1024;

#[derive(Clone)]
pub struct Portable {
    root: PathBuf,
    recovery: bool,
}

impl Portable {
    pub fn detect(local: PathBuf) -> Option<Self> {
        let status = unsafe { GetCurrentPackageFullName(&mut 0, None) };
        Self::for_status(local, status)
    }

    fn for_status(local: PathBuf, status: WIN32_ERROR) -> Option<Self> {
        // A package or an inconclusive identity check must never enable EXE management.
        (status == APPMODEL_ERROR_NO_PACKAGE).then_some(Self {
            root: local,
            recovery: false,
        })
    }

    pub fn with_recovery(mut self) -> Self {
        self.recovery = true;
        self
    }

    pub fn root(&self) -> &Path {
        &self.root
    }

    pub fn installed(&self, product: Product) -> Result<Option<Version>> {
        let path = target(self, product);
        let mut part = self.root().to_owned();
        for component in path.strip_prefix(self.root())? {
            part.push(component);
            match fs::symlink_metadata(&part) {
                Ok(meta) => {
                    use std::os::windows::fs::MetadataExt;
                    ensure!(
                        meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
                        "The managed copy includes a link or junction"
                    );
                }
                Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(None),
                Err(e) => return Err(e.into()),
            }
        }
        if !path.is_file() {
            return Ok(None);
        }
        inspect(&path, product)
            .map(Some)
            .with_context(|| path.display().to_string())
    }

    pub fn latest(&self, product: Product) -> Result<Package> {
        let output = github()
            .args([
                "api",
                &format!("repos/rusty-win-tools/{}/releases/latest", product.name),
            ])
            .output()
            .context(NEED_CLI)?;
        ensure!(
            output.status.success(),
            "No accessible release. Check repository access and gh sign-in."
        );
        select(
            product,
            native_arch(),
            serde_json::from_slice(&output.stdout)?,
        )
    }

    pub fn catalog(&self) -> Result<Releases> {
        // Fetch version, native asset size and digest together, including apps not installed yet.
        let output = github()
            .args([
                "api",
                "graphql",
                "--paginate",
                "-f",
                r#"query=query($endCursor:String) {
                  organization(login:"rusty-win-tools") {
                    repositories(first:100,after:$endCursor) {
                      nodes {
                        name
                        release:latestRelease {
                          tag_name:tagName draft:isDraft prerelease:isPrerelease
                          assets:releaseAssets(first:50) { nodes { name size digest } }
                        }
                      }
                      pageInfo { hasNextPage endCursor }
                    }
                  }
                }"#,
                "--jq",
                ".data.organization.repositories.nodes[]",
            ])
            .output()
            .context(NEED_CLI)?;
        ensure!(
            output.status.success(),
            "Could not reach GitHub releases. Check your connection, gh sign-in and repository access."
        );
        Releases::parse(&output.stdout)
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub struct Version(pub u16, pub u16, pub u16);

impl std::fmt::Display for Version {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{}.{}.{}", self.0, self.1, self.2)
    }
}

pub fn version(input: &str) -> Result<Version> {
    let mut parts = input.split('.');
    let mut next = || -> Result<u16> {
        let word = parts.next().context("Incomplete version")?;
        ensure!(word.bytes().all(|c| c.is_ascii_digit()), "Invalid version");
        Ok(word.parse()?)
    };
    let v = Version(next()?, next()?, next()?);
    ensure!(v.0 != 0 && parts.next().is_none(), "Invalid stable version");
    Ok(v)
}

#[derive(Clone, Debug)]
pub struct Package {
    pub version: Version,
    pub size: u64,
    name: String,
    digest: String,
}

pub fn native_arch() -> &'static str {
    let mut native = 0;
    let mut current = 0;
    let ok = unsafe { IsWow64Process2(GetCurrentProcess(), &mut current, &mut native) };
    if cfg!(target_arch = "aarch64") || (ok != 0 && native == IMAGE_FILE_MACHINE_ARM64) {
        "arm64"
    } else {
        "x64"
    }
}

fn validate_pe(file: &mut File, arch: &str) -> Result<()> {
    validate_binary(file, arch, false)
}

fn validate_binary(file: &mut File, arch: &str, dll: bool) -> Result<()> {
    ensure!(
        (70..=MAX_BYTES).contains(&file.metadata()?.len()),
        "Invalid file size"
    );
    let mut header = [0; 64];
    file.read_exact(&mut header)?;
    ensure!(&header[..2] == b"MZ", "Not a Windows executable");
    let start = u32::from_le_bytes(header[60..64].try_into()?);
    file.seek(SeekFrom::Start(start.into()))?;
    let mut pe = [0; 24];
    file.read_exact(&mut pe)?;
    ensure!(
        &pe[..4] == b"PE\0\0" && (pe[23] & 0x20 != 0) == dll,
        "Unexpected Windows binary type"
    );
    let machine = u16::from_le_bytes([pe[4], pe[5]]);
    let expected = if arch == "arm64" {
        IMAGE_FILE_MACHINE_ARM64
    } else {
        IMAGE_FILE_MACHINE_AMD64
    };
    ensure!(machine == expected, "Select the Windows {arch} version");
    file.rewind()?;
    Ok(())
}

fn query<'a>(data: &'a [u8], key: &str) -> Result<&'a [u16]> {
    let mut ptr = null_mut();
    let mut n = 0;
    let k: Vec<_> = key.encode_utf16().chain([0]).collect();
    let found = unsafe { VerQueryValueW(data.as_ptr().cast(), k.as_ptr(), &mut ptr, &mut n) };
    ensure!(
        found != 0 && !ptr.is_null() && n > 0,
        "Missing Windows version field: {key}"
    );
    // Translation length is in bytes; string lengths count UTF-16 code units.
    let len = if key.starts_with(r"\Var") { n / 2 } else { n } as usize;
    let offset = (ptr as usize)
        .checked_sub(data.as_ptr() as usize)
        .context("Invalid resource")?;
    ensure!(
        ptr.cast::<u16>().is_aligned() && offset + len * 2 <= data.len(),
        "Invalid version resource"
    );
    Ok(unsafe { std::slice::from_raw_parts(ptr.cast(), len) })
}

fn inspect(path: &Path, product: Product) -> Result<Version> {
    let (version, winui) = identity(path, product)?;
    if winui {
        bundle::check_installed(path, product, version)?;
    }
    Ok(version)
}

fn identity(path: &Path, product: Product) -> Result<(Version, bool)> {
    validate_pe(&mut File::open(path)?, native_arch())?;
    let wide: Vec<_> = path.as_os_str().encode_wide().chain([0]).collect();
    let n = unsafe { GetFileVersionInfoSizeW(wide.as_ptr(), null_mut()) };
    ensure!(
        n > 0 && n <= 2 * 1024 * 1024,
        "Missing or oversized Windows version information"
    );
    let mut info = vec![0u8; n as usize];
    ensure!(
        unsafe { GetFileVersionInfoW(wide.as_ptr(), 0, n, info.as_mut_ptr().cast()) } != 0,
        "Unable to read Windows version information"
    );
    let langs = query(&info, r"\VarFileInfo\Translation")?;
    ensure!(langs.len() >= 2, "No version translation");
    let get = |key| -> Result<String> {
        let s = query(
            &info,
            &format!(r"\StringFileInfo\{:04x}{:04x}\{key}", langs[0], langs[1]),
        )?;
        Ok(String::from_utf16(s)?.trim_end_matches('\0').to_owned())
    };
    ensure!(
        get("ProductName")? == product.name,
        "Expected a {} executable",
        product.name
    );
    let v = version(&get("ProductVersion")?)?;
    let original = get("OriginalFilename")?;
    let winui = original.eq_ignore_ascii_case(&format!("{}.dll", product.name));
    if winui {
        ensure!(
            get("FileVersion")? == format!("{v}.0"),
            "Inconsistent WinUI version"
        );
    } else {
        ensure!(
            original.eq_ignore_ascii_case(&format!("{}.exe", product.name)),
            "Unexpected application launcher"
        );
    }
    Ok((v, winui))
}

#[derive(Deserialize)]
struct Release {
    tag_name: String,
    draft: bool,
    prerelease: bool,
    assets: Assets,
}

#[derive(Deserialize)]
#[serde(untagged)]
enum Assets {
    Rest(Vec<Asset>),
    Graph { nodes: Vec<Asset> },
}

#[derive(Deserialize)]
struct Repository {
    name: String,
    release: Option<serde_json::Value>,
}

pub struct Releases(HashMap<String, Option<serde_json::Value>>);

impl Releases {
    pub fn parse(bytes: &[u8]) -> Result<Self> {
        let mut repos = HashMap::new();
        for row in serde_json::Deserializer::from_slice(bytes).into_iter::<Repository>() {
            let repo = row.context("Unexpected GitHub catalog response")?;
            repos.insert(repo.name, repo.release);
        }
        ensure!(
            !repos.is_empty(),
            "No repositories visible. Check your GitHub access."
        );
        Ok(Self(repos))
    }

    pub fn take(&mut self, app: Product, arch: &str) -> Result<Package> {
        let value = self
            .0
            .remove(app.name)
            .context("Repository not visible. Check your GitHub access or try again later.")?
            .context("No stable release published yet.")?;
        let release =
            serde_json::from_value(value).context("Incomplete GitHub release information")?;
        select(app, arch, release)
    }
}

#[derive(Deserialize)]
struct Asset {
    name: String,
    digest: Option<String>,
    size: u64,
}

fn select(product: Product, arch: &str, r: Release) -> Result<Package> {
    ensure!(!r.draft && !r.prerelease, "No stable release");
    let v = version(
        r.tag_name
            .strip_prefix('v')
            .context("Expected a version tag")?,
    )?;
    ensure!(r.tag_name == format!("v{v}"), "Unexpected version tag");
    let assets = match r.assets {
        Assets::Rest(list) | Assets::Graph { nodes: list } => list,
    };
    let name = asset_names(product, arch)
        .into_iter()
        .find(|name| assets.iter().any(|asset| asset.name == *name))
        .context("No release for this Windows architecture")?;
    let mut matches = assets.into_iter().filter(|asset| asset.name == name);
    let asset = matches.next().context("Release is missing")?;
    ensure!(matches.next().is_none(), "Duplicate release asset");
    let digest = asset
        .digest
        .as_deref()
        .and_then(|d| d.strip_prefix("sha256:"))
        .context("No release digest")?;
    Package::new(v, name, asset.size, digest)
}

// A WinUI launcher is unusable without the rest of its ZIP.
pub fn asset_names(product: Product, arch: &str) -> [String; 2] {
    ["zip", "exe"].map(|ext| format!("{}-windows-{arch}.{ext}", product.name))
}

pub fn checksum(contents: &str, name: &str) -> Result<Option<String>> {
    ensure!(contents.len() <= 65536, "Oversized checksum manifest");
    let mut matches = contents
        .trim_start_matches('\u{feff}')
        .lines()
        .filter_map(|line| {
            let (digest, asset) = line.split_once("  ").or_else(|| line.split_once(" *"))?;
            (asset == name).then_some(digest)
        });
    let Some(value) = matches.next() else {
        return Ok(None);
    };
    ensure!(
        matches.next().is_none() && valid_digest(value),
        "Invalid or duplicate release checksum"
    );
    Ok(Some(value.to_ascii_lowercase()))
}

fn valid_digest(digest: &str) -> bool {
    digest.len() == 64 && digest.bytes().all(|b| b.is_ascii_hexdigit())
}

impl Package {
    pub fn new(version: Version, name: String, size: u64, digest: &str) -> Result<Self> {
        ensure!((70..=MAX_BYTES).contains(&size), "Invalid download size");
        ensure!(valid_digest(digest), "Invalid release digest");
        Ok(Self {
            version,
            name,
            size,
            digest: digest.to_ascii_lowercase(),
        })
    }

    pub fn name(&self) -> &str {
        &self.name
    }

    pub fn digest(&self) -> &str {
        &self.digest
    }

    pub fn install_with(
        &self,
        local: &Portable,
        product: Product,
        from: Option<Version>,
        download: impl FnOnce(&Path) -> Result<()>,
    ) -> Result<Version> {
        ensure!(
            asset_names(product, native_arch()).contains(&self.name),
            "Wrong app or architecture"
        );
        ensure!(
            local.installed(product)? == from,
            "Managed copy changed after review"
        );
        let stage = tempfile::Builder::new()
            .prefix("download-")
            .tempdir_in(local.root())?;
        let path = stage.path().join(self.name());
        download(&path)?;
        bundle::install(local, product, from, &path, Some(self))
    }
}

fn github() -> Command {
    let mut c = Command::new("gh.exe");
    c.stdin(Stdio::null())
        .creation_flags(0x08000000)
        .env("GH_HOST", "github.com")
        .env("GH_PROMPT_DISABLED", "1")
        .env("GH_NO_UPDATE_NOTIFIER", "1");
    c
}

const NEED_CLI: &str = "Install GitHub CLI (gh) and sign in with repository access, or import a local ZIP or legacy EXE";

pub fn target(local: &Portable, p: Product) -> PathBuf {
    local
        .root()
        .join("Rusty")
        .join("apps")
        .join(p.name)
        .join(format!("{}.exe", p.name))
}

fn file_digest(file: &mut File) -> Result<String> {
    file.rewind()?;
    let mut sha = Sha256::new();
    let count = io::copy(&mut file.take(MAX_BYTES + 1), &mut sha)?;
    ensure!(count <= MAX_BYTES, "File too large");
    file.rewind()?;
    Ok(format!("{:x}", sha.finalize()))
}

fn validate_download(file: &mut File, digest: &str) -> Result<()> {
    ensure!(file_digest(file)? == digest, "Release checksum mismatch");
    Ok(())
}

pub enum Source {
    Github(Package),
    Local(PathBuf),
}

pub fn install(local: &Portable, product: Product, source: Source) -> Result<Version> {
    install_reviewed(local, product, local.installed(product)?, source)
}

pub fn install_reviewed(
    local: &Portable,
    product: Product,
    from: Option<Version>,
    source: Source,
) -> Result<Version> {
    match source {
        Source::Github(pkg) => pkg.install_with(local, product, from, |path| {
            let tag = format!("v{}", pkg.version);
            let repo = format!("github.com/rusty-win-tools/{}", product.name);
            let status = github()
                .args([
                    "release",
                    "download",
                    &tag,
                    "--repo",
                    &repo,
                    "--pattern",
                    pkg.name(),
                    "--dir",
                ])
                .arg(path.parent().context("No download directory")?)
                .output()
                .context(NEED_CLI)?;
            ensure!(
                status.status.success(),
                "Release unavailable. Check gh access or try again."
            );
            Ok(())
        }),
        Source::Local(path) => bundle::install(local, product, from, &path, None),
    }
}

pub fn remove(local: &Portable, product: Product) -> Result<()> {
    bundle::remove(local, product)
}

pub fn launch(local: &Portable, product: Product, items: &[crate::handoff::Item]) -> Result<()> {
    let file = target(local, product);
    let version = inspect(&file, product)?;
    launch_command(&file, product.name, version, items)?
        .spawn()
        .context("Could not start app")?;
    Ok(())
}

fn launch_command(
    file: &Path,
    name: &str,
    version: Version,
    items: &[crate::handoff::Item],
) -> Result<Command> {
    let mut app = Command::new(file);
    if !items.is_empty() {
        let (mode, paths) = crate::handoff::prepare(name, version, items)?;
        app.args(mode.switch()).args(paths);
    }
    app.current_dir(file.parent().context("Invalid app location")?);
    Ok(app)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::APPS;
    use std::io::Write;

    #[test]
    fn portable_launch_preserves_paths_and_uses_only_the_destinations_switch() -> Result<()> {
        use crate::handoff::Item;
        use std::ffi::OsStr;

        let dir = tempfile::tempdir()?;
        let path = dir.path().join("one & two.PNG");
        fs::write(&path, b"")?;
        let items = [Item::open(&path)?];
        let exe = dir.path().join("Sample.exe");
        let command = |name, items: &[Item]| launch_command(&exe, name, Version(1, 2, 0), items);
        for name in [
            "Canvas",
            "ImageConverter",
            "FileCompressor",
            "Webcam",
            "Photos",
            "Scanner",
        ] {
            assert!(
                command(name, &items)?
                    .get_args()
                    .eq([OsStr::new("--handoff"), path.as_os_str()])
            );
        }
        for name in ["Relay", "Recipes", "PowerToys", "Shelf"] {
            assert!(command(name, &items)?.get_args().eq([path.as_os_str()]));
        }
        assert_eq!(command("Canvas", &[])?.get_args().len(), 0);
        assert!(command("Agenda", &items).is_err());
        Ok(())
    }

    #[test]
    fn only_a_confirmed_unpackaged_process_can_manage_exes() {
        use windows::Win32::Foundation::{
            ERROR_ACCESS_DENIED, ERROR_INSUFFICIENT_BUFFER, ERROR_SUCCESS,
        };
        for status in [
            ERROR_SUCCESS,
            ERROR_INSUFFICIENT_BUFFER,
            ERROR_ACCESS_DENIED,
        ] {
            assert!(Portable::for_status(PathBuf::new(), status).is_none());
        }
        let portable =
            Portable::for_status(PathBuf::from(r"C:\Example"), APPMODEL_ERROR_NO_PACKAGE).unwrap();
        let shelf = *APPS.iter().find(|a| a.name == "Shelf").unwrap();
        assert_eq!(
            target(&portable, shelf),
            Path::new(r"C:\Example\Rusty\apps\Shelf\Shelf.exe")
        );
    }

    #[test]
    #[ignore = "set RUSTY_HUB_TEST_APPS to a path list of local release executables"]
    fn import_named_builds_offline() -> Result<()> {
        let list = std::env::var_os("RUSTY_HUB_TEST_APPS").context("No test builds supplied")?;
        let root = tempfile::tempdir()?;
        let portable = Portable::detect(root.path().to_owned()).context("Not portable")?;
        for file in std::env::split_paths(&list) {
            let name = file
                .file_stem()
                .and_then(|s| s.to_str())
                .context("Missing product name")?;
            let app = *APPS
                .iter()
                .find(|app| app.name == name)
                .with_context(|| format!("{name} not in Hub"))?;
            let installed =
                install(&portable, app, Source::Local(file.clone())).context(app.name)?;
            assert_eq!(portable.installed(app)?, Some(installed));
            remove(&portable, app)?;
            assert!(file.is_file() && portable.installed(app)?.is_none());
        }
        Ok(())
    }

    #[test]
    #[ignore = "requires GitHub CLI access to the private Relay release"]
    fn install_import_and_remove_in_isolation() -> Result<()> {
        let root = tempfile::tempdir()?;
        let local = tempfile::tempdir()?;
        let first = Portable::detect(root.path().to_owned()).context("Not portable")?;
        let second = Portable::detect(local.path().to_owned()).context("Not portable")?;
        let app = APPS.iter().find(|a| a.name == "Relay").copied().unwrap();
        let pkg = first.catalog()?.take(app, native_arch())?;
        let single = first.latest(app)?;
        assert_eq!(pkg.version, single.version);
        assert_eq!(pkg.digest, single.digest);
        let expected = pkg.version;
        let original = target(&first, app);
        let copy = target(&second, app);
        install(&first, app, Source::Github(pkg))?;
        assert_eq!(inspect(&original, app)?, expected);
        assert!(inspect(&original, APPS[0]).is_err());
        if identity(&original, app)?.1 {
            assert!(install(&second, app, Source::Local(original.clone())).is_err());
            install(&second, app, Source::Github(single))?;
        } else {
            install(&second, app, Source::Local(original.clone()))?;
        }
        assert_eq!(inspect(&copy, app)?, expected);
        remove(&second, app)?;
        assert!(original.is_file() && !copy.exists());
        Ok(())
    }

    #[test]
    fn chooses_native_stable_artifact_and_verifies_contents() -> Result<()> {
        let bytes = [2u8; 128];
        let release = serde_json::json!({
            "tag_name":"v1.2.10","draft":false,"prerelease":false,
            "assets":[
                {"name":"Shelf-windows-x64.exe","size":180},
                {"name":"Shelf-windows-arm64.exe","digest":format!("sha256:{:x}",Sha256::digest(bytes)),"size":128}
            ]
        });
        let shelf = APPS.iter().find(|a| a.name == "Shelf").copied().unwrap();
        let pkg = select(shelf, "arm64", serde_json::from_value(release.clone())?)?;
        assert!(pkg.version > version("1.2.9")?);
        assert!(select(shelf, "x64", serde_json::from_value(release.clone())?).is_err());
        let mut tmp = tempfile::NamedTempFile::new()?;
        tmp.write_all(&bytes)?;
        validate_download(tmp.as_file_mut(), &pkg.digest)?;
        tmp.rewind()?;
        tmp.write_all(b"bad")?;
        assert!(validate_download(tmp.as_file_mut(), &pkg.digest).is_err());
        for tag in ["v1.2.3-rc1", "1.3.4", "v1.2.3.4", "v1.0.0/other"] {
            let mut v = release.clone();
            v["tag_name"] = tag.into();
            assert!(select(shelf, "arm64", serde_json::from_value(v)?).is_err());
        }
        for flag in ["draft", "prerelease"] {
            let mut v = release.clone();
            v[flag] = true.into();
            assert!(select(shelf, "arm64", serde_json::from_value(v)?).is_err());
        }
        Ok(())
    }

    #[test]
    fn catalog_prefers_the_complete_native_zip_and_requires_its_own_digest() -> Result<()> {
        let app = APPS[0];
        let [zip, exe] = asset_names(app, "arm64");
        let mut release = serde_json::json!({
            "tag_name":"v1.5.0","draft":false,"prerelease":false,
            "assets":{"nodes":[
                {"name":exe,"size":128,"digest":format!("sha256:{}", "a".repeat(64))},
                {"name":zip,"size":4096,"digest":format!("sha256:{}", "b".repeat(64))}
            ]}
        });
        let choose =
            |r: &serde_json::Value| select(app, "arm64", serde_json::from_value(r.clone())?);
        let package = choose(&release)?;
        assert_eq!(package.name(), zip);
        assert_eq!(package.size, 4096);
        assert_eq!(package.digest, "b".repeat(64));
        release["assets"]["nodes"][1]["digest"] = serde_json::Value::Null;
        assert!(choose(&release).is_err());
        release["assets"]["nodes"].as_array_mut().unwrap().pop();
        assert_eq!(choose(&release)?.name(), exe);
        Ok(())
    }

    #[test]
    fn offers_install_then_update_but_never_a_stale_or_older_build() {
        let mut entry = crate::Entry::default();
        entry.checked(Ok(Package {
            version: Version(1, 10, 0),
            size: 2048,
            name: "Duo-windows-x64.exe".into(),
            digest: "a".repeat(64),
        }));
        assert!(entry.offer().is_some() && !entry.update());
        entry.installed = Some(Version(1, 9, 0));
        assert!(entry.update());
        for current in [Version(1, 10, 0), Version(2, 0, 0)] {
            entry.installed = Some(current);
            assert!(entry.offer().is_none());
        }
        entry.installed = Some(Version(1, 9, 0));
        entry.checked(Err(anyhow::anyhow!("Release withdrawn")));
        assert!(entry.offer().is_none() && !entry.update());
        assert_eq!(entry.installed, Some(Version(1, 9, 0)));
    }

    #[test]
    fn catalog_maps_by_name_and_isolates_missing_or_invalid_releases() -> Result<()> {
        let app = |name| *APPS.iter().find(|a| a.name == name).unwrap();
        let rows = [
            serde_json::json!({"name":"Bar","release":null}),
            serde_json::json!({"name":"Fit","release":{"tag_name":"v1.2.0"}}),
            serde_json::json!({"name":"Duo","release":{
                "draft":false,"prerelease":false,"tag_name":"v2.3.4",
                "assets":{"nodes":[
                    {"name":"Duo-windows-arm64.exe","size":512,"digest":null},
                    {"name":"Duo-windows-x64.exe","size":1024,"digest":format!("sha256:{}", "a".repeat(64))}
                ]}
            }}),
        ];
        let input = rows.map(|r| r.to_string()).join("\n");
        let mut batch = Releases::parse(input.as_bytes())?;
        for name in ["Bar", "Fit", "Lock"] {
            assert!(batch.take(app(name), "x64").is_err());
        }
        let package = batch.take(app("Duo"), "x64")?;
        assert_eq!((package.version, package.size), (Version(2, 3, 4), 1024));
        assert!(
            Releases::parse(input.as_bytes())?
                .take(app("Duo"), "arm64")
                .is_err()
        );
        assert!(Releases::parse(b"").is_err());
        Ok(())
    }

    #[test]
    fn wrong_architecture_or_dll_is_rejected() -> Result<()> {
        let mut header = vec![0; 88];
        header[..2].copy_from_slice(b"MZ");
        header[60] = 64;
        header[64..68].copy_from_slice(b"PE\0\0");
        header[68..70].copy_from_slice(&IMAGE_FILE_MACHINE_AMD64.to_le_bytes());
        let mut f = tempfile::tempfile()?;
        f.write_all(&header)?;
        f.rewind()?;
        validate_pe(&mut f, "x64")?;
        assert!(validate_pe(&mut f, "arm64").is_err());
        f.rewind()?;
        header[87] = 0x20;
        f.write_all(&header)?;
        f.rewind()?;
        assert!(validate_pe(&mut f, "x64").is_err());
        Ok(())
    }
}
