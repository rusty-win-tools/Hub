use super::{
    MAX_BYTES, Package, Portable, Product, Version, asset_names, checksum, file_digest, identity,
    native_arch, target, validate_binary, validate_download, validate_pe,
};
use anyhow::{Context, Result, ensure};
use std::{
    collections::BTreeMap,
    fs::{self, File},
    io::{self, BufReader, Read},
    os::windows::{
        ffi::OsStrExt,
        fs::{MetadataExt, OpenOptionsExt},
    },
    path::Path,
};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_ATTRIBUTE_REPARSE_POINT, FILE_SHARE_READ, MoveFileW,
};

const RECEIPT: &str = ".rusty-hub-files.json";
const MAX_FILES: usize = 2048;
const MAX_EXPANDED: u64 = 1024 * 1024 * 1024;
type Inventory = BTreeMap<String, String>;

fn regular(path: &Path) -> Result<fs::Metadata> {
    let meta = path.symlink_metadata()?;
    ensure!(
        meta.is_file() && meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
        "Expected an ordinary file: {}",
        path.display()
    );
    Ok(meta)
}

fn verify_local(file: &mut File, path: &Path, app: Product) -> Result<()> {
    let [name, _] = asset_names(app, native_arch());
    ensure!(
        path.file_name().is_some_and(|value| value == name.as_str()),
        "Choose {name} for this app and PC"
    );
    let sums = path.with_file_name("SHA256SUMS.txt");
    regular(&sums).context("Put SHA256SUMS.txt from the same release beside the ZIP")?;
    let mut contents = String::new();
    File::open(sums)?
        .take(65537)
        .read_to_string(&mut contents)?;
    let expected =
        checksum(&contents, &name)?.context("No matching ZIP checksum in SHA256SUMS.txt")?;
    validate_download(file, &expected)
}

fn valid_name(name: &str) -> bool {
    name.len() <= 200
        && name.split('/').count() <= 8
        && name.split('/').all(|part| {
            if part.is_empty()
                || part.starts_with('.')
                || part.ends_with('.')
                || !part
                    .bytes()
                    .all(|b| b.is_ascii_alphanumeric() || b"._+-".contains(&b))
            {
                return false;
            }
            let stem = part
                .split('.')
                .next()
                .unwrap_or_default()
                .to_ascii_uppercase();
            !matches!(stem.as_str(), "CON" | "PRN" | "AUX" | "NUL")
                && !(stem.len() == 4
                    && (stem.starts_with("COM") || stem.starts_with("LPT"))
                    && stem.as_bytes()[3].is_ascii_digit())
        })
}

fn extract(file: File, root: &Path) -> Result<Inventory> {
    let mut archive = zip::ZipArchive::new(BufReader::new(file))?;
    ensure!(
        (1..=MAX_FILES).contains(&archive.len()) && !archive.has_duplicate_names(),
        "Invalid ZIP entry count or duplicate entries"
    );
    archive.validate_header_consistency()?;
    let mut files = Inventory::new();
    let mut remaining = MAX_EXPANDED;
    for i in 0..archive.len() {
        let entry = archive.by_index_data(i)?;
        let name = entry.name()?.into_owned();
        let key = name.to_ascii_lowercase();
        let size = entry.size();
        ensure!(
            valid_name(&name)
                && !entry.is_dir()
                && !entry.encrypted()
                && !entry.is_symlink()
                && entry.external_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0
                && matches!(
                    entry.unix_mode().unwrap_or_default() & 0o170000,
                    0 | 0o100000
                )
                && !files.contains_key(&key),
            "Unsupported or duplicate ZIP entry: {name}"
        );
        ensure!(
            (1..=MAX_BYTES).contains(&size) && size <= remaining,
            "Invalid expanded ZIP size"
        );
        remaining -= size;
        let path = root.join(&name);
        fs::create_dir_all(path.parent().context("Missing entry folder")?)?;
        let mut output = File::create_new(path)?;
        let copied = io::copy(&mut archive.by_index(i)?.take(size + 1), &mut output)?;
        ensure!(copied == size, "Incomplete ZIP entry: {name}");
        files.insert(key, file_digest(&mut output)?);
    }
    Ok(files)
}

fn engine(app: Product) -> String {
    if app.name == "Clock" {
        "clock-engine.exe".into()
    } else {
        format!("rusty-{}-engine.exe", app.name.to_ascii_lowercase())
    }
}

pub(super) fn check_installed(
    path: &Path,
    app: Product,
    version: Version,
) -> Result<serde_json::Value> {
    let dir = path.parent().context("No app folder")?;
    let name = app.name;
    for file in [
        RECEIPT,
        &engine(app),
        &format!("{name}.dll"),
        &format!("{name}.pri"),
        &format!("{name}.runtimeconfig.json"),
        "coreclr.dll",
        "hostfxr.dll",
        "hostpolicy.dll",
        "Microsoft.UI.Xaml.dll",
        "Microsoft.WindowsAppRuntime.dll",
        "Microsoft.UI.pri",
        "Microsoft.UI.Xaml.Controls.pri",
        "Microsoft.WindowsAppRuntime.pri",
        if name == "Clock" {
            "Clock.ico"
        } else {
            "App.ico"
        },
        if name == "Clock" {
            "Clock.png"
        } else {
            "Logo.png"
        },
    ] {
        ensure!(
            regular(&dir.join(file))
                .with_context(|| format!("Incomplete WinUI package: {file}"))?
                .len()
                > 0,
            "Empty WinUI file: {file}"
        );
    }
    let deps = dir.join(format!("{name}.deps.json"));
    ensure!(
        regular(&deps)?.len() <= 4 * 1024 * 1024,
        "Oversized dependency manifest"
    );
    let data: serde_json::Value = serde_json::from_reader(BufReader::new(File::open(deps)?))?;
    let runtime = data["runtimeTarget"]["name"]
        .as_str()
        .context("Missing .NET runtime")?;
    let id = format!("{name}/{version}");
    ensure!(
        runtime.ends_with(&format!("/win-{}", native_arch()))
            && data["libraries"][&id].is_object()
            && data["targets"][runtime][&id].is_object(),
        "Wrong WinUI product, version or architecture"
    );
    Ok(data)
}

fn validate_payload(
    dir: &Path,
    app: Product,
    deps: &serde_json::Value,
    files: &Inventory,
) -> Result<()> {
    let arch = native_arch();
    let config = dir.join(format!("{}.runtimeconfig.json", app.name));
    ensure!(
        regular(&config)?.len() <= 64 * 1024,
        "Oversized runtime configuration"
    );
    let config: serde_json::Value = serde_json::from_reader(BufReader::new(File::open(config)?))?;
    let options = &config["runtimeOptions"];
    let tfm = options["tfm"]
        .as_str()
        .and_then(|s| s.strip_prefix("net"))
        .context("Missing .NET version")?;
    let runtime = format!(".NETCoreApp,Version=v{tfm}/win-{arch}");
    let framework = options["includedFrameworks"]
        .as_array()
        .and_then(|list| list.iter().find(|fx| fx["name"] == "Microsoft.NETCore.App"))
        .and_then(|fx| fx["version"].as_str())
        .context("Expected a self-contained .NET runtime")?;
    let packages = deps["targets"][&runtime]
        .as_object()
        .context("Runtime configuration does not match dependencies")?;
    ensure!(
        deps["runtimeTarget"]["name"] == runtime
            && packages.contains_key(&format!(
                "runtimepack.Microsoft.NETCore.App.Runtime.win-{arch}/{framework}"
            ))
            && packages
                .keys()
                .any(|name| name.starts_with("Microsoft.WindowsAppSDK.WinUI/")),
        "Missing .NET or WinUI runtime"
    );
    let require = |name: &str| -> Result<()> {
        ensure!(
            files.contains_key(&name.to_ascii_lowercase()),
            "Missing runtime file: {name}"
        );
        Ok(())
    };
    // Publish flattens native and managed assets. WinUI's PRI and XAML assets
    // are copied by the Windows App SDK and aren't listed in the .NET manifest.
    for package in packages.values() {
        for kind in ["runtime", "native"] {
            if let Some(entries) = package.get(kind) {
                for path in entries
                    .as_object()
                    .context("Invalid dependency list")?
                    .keys()
                {
                    require(path.rsplit('/').next().context("Invalid dependency name")?)?;
                }
            }
        }
    }
    for name in [
        "System.Private.CoreLib.dll",
        "Microsoft.UI.dll",
        "Microsoft.UI.Xaml.Controls.dll",
        "Microsoft.UI.Xaml.resources.common.dll",
        "Microsoft.Windows.ApplicationModel.Resources.dll",
        "Microsoft.UI.Xaml/Assets/NoiseAsset_256x256_PNG.png",
        "en-us/Microsoft.UI.Xaml.dll.mui",
    ] {
        require(name)?;
    }
    validate_pe(&mut File::open(dir.join(engine(app)))?, arch)?;
    for file in [
        "coreclr.dll",
        "hostfxr.dll",
        "hostpolicy.dll",
        "Microsoft.UI.Xaml.dll",
        "Microsoft.WindowsAppRuntime.dll",
    ] {
        validate_binary(&mut File::open(dir.join(file))?, arch, true)?;
    }
    Ok(())
}

// Only replace or remove a folder if every entry still belongs to the managed copy.
fn check_contents(dir: &Path, prefix: &str, files: &mut Inventory) -> Result<()> {
    for entry in fs::read_dir(dir)? {
        let entry = entry?;
        let name = entry
            .file_name()
            .into_string()
            .map_err(|_| anyhow::anyhow!("Unexpected filename"))?;
        let name = format!("{prefix}{}", name.to_ascii_lowercase());
        let meta = entry.path().symlink_metadata()?;
        ensure!(
            meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
            "Managed folder contains a link"
        );
        if meta.is_dir() {
            let sub = format!("{name}/");
            ensure!(
                files.keys().any(|file| file.starts_with(&sub)),
                "Unmanaged folder: {name}"
            );
            check_contents(&entry.path(), &sub, files)?;
        } else if name != RECEIPT {
            let expected = files.remove(&name).with_context(|| {
                format!("Move this extra file out of the managed copy first: {name}")
            })?;
            ensure!(
                meta.is_file() && file_digest(&mut File::open(entry.path())?)? == expected,
                "The managed file has been modified: {name}"
            );
        }
    }
    Ok(())
}

fn replaceable(exe: &Path, app: Product) -> Result<()> {
    let root = exe.parent().context("No app folder")?;
    File::options()
        .write(true)
        .share_mode(0)
        .open(exe)
        .context("Close the app first")?;
    if identity(exe, app)?.1 {
        let receipt = root.join(RECEIPT);
        ensure!(
            regular(&receipt)?.len() <= 1024 * 1024,
            "Invalid installation record"
        );
        let mut files: Inventory = serde_json::from_slice(&fs::read(receipt)?)?;
        check_contents(root, "", &mut files)?;
        ensure!(files.is_empty(), "The managed copy is incomplete");
    } else {
        ensure!(
            fs::read_dir(root)?.count() == 1,
            "Move extra files out of the classic app folder first"
        );
    }
    Ok(())
}

// MoveFileW never overwrites a destination created after the last review.
fn move_new(from: &Path, to: &Path) -> io::Result<()> {
    let wide = |path: &Path| {
        path.as_os_str()
            .encode_wide()
            .chain([0])
            .collect::<Vec<_>>()
    };
    if unsafe { MoveFileW(wide(from).as_ptr(), wide(to).as_ptr()) } == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(())
}

fn replace(stage: tempfile::TempDir, root: &Path, folder: &Path) -> Result<()> {
    let backup = stage.path().join("previous");
    move_new(root, &backup).context("Close the app before installing the update")?;
    if let Err(error) = move_new(folder, root) {
        if move_new(&backup, root).is_err() {
            let _ = stage.keep();
            return Err(error)
                .with_context(|| format!("Previous copy retained at {}", backup.display()));
        }
        return Err(error).context("Could not replace the app; the previous copy was restored");
    }
    Ok(())
}

pub(super) fn install(
    local: &Portable,
    app: Product,
    from: Option<Version>,
    path: &Path,
    expected: Option<&Package>,
) -> Result<Version> {
    ensure!(
        local.installed(app)? == from,
        "The managed copy changed after review"
    );
    ensure!(
        (70..=MAX_BYTES).contains(&regular(path)?.len()),
        "Invalid package size"
    );
    let mut file = File::options()
        .read(true)
        .share_mode(FILE_SHARE_READ)
        .open(path)?;
    if let Some(pkg) = expected {
        ensure!(file.metadata()?.len() == pkg.size, "Incomplete download");
        validate_download(&mut file, &pkg.digest)?;
    }
    let zip = path
        .extension()
        .is_some_and(|e| e.eq_ignore_ascii_case("zip"));
    let stage = tempfile::Builder::new()
        .prefix("install-")
        .tempdir_in(local.root())?;
    let mut folder = stage.path().join("new");
    fs::create_dir(&folder)?;
    let candidate = folder.join(format!("{}.exe", app.name));
    let contents = if zip {
        if expected.is_none() {
            verify_local(&mut file, path, app)?;
        }
        Some(extract(file, &folder)?)
    } else {
        ensure!(
            path.extension()
                .is_some_and(|e| e.eq_ignore_ascii_case("exe")),
            "Choose a ZIP or legacy EXE"
        );
        let mut output = File::create_new(&candidate)?;
        io::copy(&mut file.take(MAX_BYTES + 1), &mut output)?;
        output.sync_all()?;
        None
    };
    let (version, winui) =
        identity(&candidate, app).context("Expected the selected app's Windows launcher")?;
    ensure!(
        expected.is_none_or(|pkg| pkg.version == version),
        "Product version does not match the selected release"
    );
    ensure!(
        from.is_none_or(|v| v <= version),
        "A newer version is already installed"
    );
    if winui {
        let files = contents.context("Choose the complete WinUI ZIP, not its launcher")?;
        fs::write(folder.join(RECEIPT), serde_json::to_vec(&files)?)?;
        let deps = check_installed(&candidate, app, version)?;
        validate_payload(&folder, app, &deps, &files)?;
    } else if let Some(files) = contents {
        // Historical ZIPs contain a standalone EXE plus documentation only.
        let exe = format!("{}.exe", app.name);
        ensure!(
            files.keys().all(|name| name.eq_ignore_ascii_case(&exe)
                || matches!(
                    name.as_str(),
                    "readme.md" | "license" | "docs/images/banner.svg" | "docs/images/icon.svg"
                )),
            "Unexpected files in a classic release"
        );
        folder = stage.path().join("classic");
        fs::create_dir(&folder)?;
        move_new(&candidate, &folder.join(exe))?;
    }
    ensure!(
        local.installed(app)? == from,
        "The managed copy changed during installation"
    );
    let dest = target(local, app);
    let root = dest.parent().context("Missing destination")?;
    fs::create_dir_all(root.parent().context("Missing library")?)?;
    if from.is_some() {
        replaceable(&dest, app)?;
        replace(stage, root, &folder)?;
    } else {
        if root.try_exists()? {
            fs::remove_dir(root).context("The app folder is not empty")?;
        }
        move_new(&folder, root).context("Could not install without replacing an existing copy")?;
    }
    Ok(version)
}

pub(super) fn remove(local: &Portable, app: Product) -> Result<()> {
    local.installed(app)?.context("No managed copy to remove")?;
    let exe = target(local, app);
    if !identity(&exe, app)?.1 {
        return fs::remove_file(exe).context("Close this app before removing it");
    }
    replaceable(&exe, app)?;
    let stage = tempfile::Builder::new()
        .prefix("remove-")
        .tempdir_in(local.root())?;
    move_new(
        exe.parent().context("Missing app folder")?,
        &stage.path().join("package"),
    )
    .context("Close this app before removing it")?;
    stage
        .close()
        .context("Could not finish removing the managed package")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_failed_swap_restores_the_previous_folder() -> Result<()> {
        let library = tempfile::tempdir()?;
        let root = library.path().join("app");
        fs::create_dir_all(root.join("resources"))?;
        fs::write(root.join("resources").join("data"), "original")?;
        let stage = tempfile::tempdir_in(library.path())?;
        let missing = stage.path().join("missing");
        let error = replace(stage, &root, &missing).unwrap_err();
        assert!(error.to_string().contains("restored"));
        assert_eq!(fs::read(root.join("resources").join("data"))?, b"original");
        Ok(())
    }

    #[test]
    fn dependency_paths_are_flattened_but_must_be_present() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let app = crate::catalog::APPS[0];
        let arch = native_arch();
        let runtime = format!(".NETCoreApp,Version=v10.0/win-{arch}");
        let config = serde_json::json!({"runtimeOptions":{
            "tfm":"net10.0", "includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.1"}]
        }});
        fs::write(
            dir.path().join(format!("{}.runtimeconfig.json", app.name)),
            config.to_string(),
        )?;
        let deps = serde_json::json!({
            "runtimeTarget":{"name":runtime},
            "targets":{runtime:{
                format!("runtimepack.Microsoft.NETCore.App.Runtime.win-{arch}/10.0.1"):{},
                "Microsoft.WindowsAppSDK.WinUI/2.1.0":{
                    "runtime":{"lib/net10.0/Projection.dll":{}},
                    "native":{"runtimes/native/Native.dll":{}}
                }
            }}
        });
        let mut files = Inventory::new();
        let missing = |files: &Inventory| {
            validate_payload(dir.path(), app, &deps, files)
                .unwrap_err()
                .to_string()
        };
        assert!(missing(&files).contains("Projection.dll"));
        files.insert("projection.dll".into(), "digest".into());
        assert!(missing(&files).contains("Native.dll"));
        Ok(())
    }
}
