use super::local_item;
use anyhow::{Context, Result, ensure};
use rusty_hub_engine::{
    catalog::Product,
    packages::{self, Package, Portable},
};
use std::{
    collections::BTreeMap,
    env, fs,
    io::{self, Write},
    os::windows::{
        ffi::OsStrExt,
        fs::MetadataExt,
        io::{AsRawHandle, FromRawHandle, OwnedHandle},
    },
    path::{Path, PathBuf},
};
use windows_sys::Win32::{
    Storage::FileSystem::{FILE_ATTRIBUTE_REPARSE_POINT, MoveFileW},
    System::Threading::{
        OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE,
        QueryFullProcessImageNameW, WaitForSingleObject,
    },
};

const HUB: Product = Product {
    name: "Hub",
    title: "Rusty Hub",
    settings_dir: "",
    detail: "",
    group: "",
    icon: &[],
};
const RECEIPT: &str = ".rusty-hub-files.json";

fn running_hub(pid: u32) -> Result<(OwnedHandle, PathBuf)> {
    let handle = unsafe {
        OpenProcess(
            PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
            0,
            pid,
        )
    };
    ensure!(!handle.is_null(), "Hub is no longer running");
    let handle = unsafe { OwnedHandle::from_raw_handle(handle) };
    let mut text = vec![0u16; 32768];
    let mut len = text.len() as u32;
    ensure!(
        unsafe {
            QueryFullProcessImageNameW(handle.as_raw_handle(), 0, text.as_mut_ptr(), &mut len)
        } != 0,
        "Could not identify the running Hub"
    );
    let exe = PathBuf::from(String::from_utf16(&text[..len as usize])?);
    local_item(&exe)?;
    let root = exe.parent().context("No Hub folder")?;
    let msi =
        PathBuf::from(env::var_os("LOCALAPPDATA").context("No profile")?).join(r"Rusty Apps\Hub");
    ensure!(
        root.file_name().is_some()
            && !root
                .to_string_lossy()
                .eq_ignore_ascii_case(&msi.to_string_lossy()),
        "Use Windows Installer for this copy"
    );
    Ok((handle, exe))
}

fn inventory(path: &Path) -> Result<BTreeMap<String, String>> {
    let file = path.join(RECEIPT);
    local_item(&file)?;
    ensure!(
        file.metadata()?.len() <= 1024 * 1024,
        "Invalid Hub inventory"
    );
    Ok(serde_json::from_slice(&fs::read(file)?)?)
}

fn dedicated(root: &Path, prefix: &str, files: &BTreeMap<String, String>) -> Result<()> {
    for entry in fs::read_dir(root)? {
        let entry = entry?;
        let name = format!(
            "{prefix}{}",
            entry.file_name().to_string_lossy().to_ascii_lowercase()
        );
        let metadata = entry.path().symlink_metadata()?;
        ensure!(
            metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
            "Move links out of the Hub folder first"
        );
        if metadata.is_dir() {
            let prefix = format!("{name}/");
            ensure!(
                files.keys().any(|key| key.starts_with(&prefix)),
                "Move the extra folder {name} out of Hub before updating"
            );
            dedicated(&entry.path(), &prefix, files)?;
        } else {
            ensure!(
                name == RECEIPT || files.contains_key(&name),
                "Move the extra file {name} out of Hub before updating"
            );
        }
    }
    Ok(())
}

fn move_new(from: &Path, to: &Path) -> io::Result<()> {
    let wide = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
    if unsafe { MoveFileW(wide(from).as_ptr(), wide(to).as_ptr()) } == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(())
}

fn swap(
    root: &Path,
    update: &Path,
    previous: &Path,
    files: &BTreeMap<String, String>,
) -> Result<()> {
    dedicated(root, "", files)?;
    move_new(root, previous)?;
    if let Err(error) = move_new(update, root) {
        move_new(previous, root)
            .with_context(|| format!("Restore the previous Hub from {}", previous.display()))?;
        return Err(error).context("Update failed. Restored the previous Hub");
    }
    // Never let temporary-directory cleanup discard the old copy if rollback failed.
    dedicated(previous, "", files)?;
    fs::remove_dir_all(previous).context("Could not remove the previous Hub files")
}

fn stage_package(
    archive: &Path,
    version: packages::Version,
    digest: &str,
    next: &Portable,
) -> Result<PathBuf> {
    local_item(archive)?;
    let package = Package::new(
        version,
        packages::asset_names(HUB, packages::native_arch())[0].clone(),
        archive.metadata()?.len(),
        digest,
    )?;
    package.install_with(next, HUB, None, |target| {
        fs::copy(archive, target)?;
        Ok(())
    })?;
    Ok(packages::target(next, HUB)
        .parent()
        .context("No staged folder")?
        .to_owned())
}

// Runs from a private staging folder so the old engine and WinUI runtime can exit before the swap.
pub(crate) fn update_portable() -> Result<()> {
    let mut args = env::args().skip(2);
    let (process, exe) = running_hub(args.next().context("Missing Hub process")?.parse()?)?;
    let root = exe.parent().context("No Hub folder")?;
    let version = packages::version(&args.next().context("Missing version")?)?;
    ensure!(
        packages::external_version(&exe, HUB)? < version,
        "The portable copy has changed"
    );
    let helper = env::current_exe()?;
    local_item(&helper)?;
    let staging = helper.parent().context("No update folder")?;
    ensure!(
        staging.parent() == Some(crate::data_dir()?.as_path())
            && staging
                .file_name()
                .and_then(|s| s.to_str())
                .is_some_and(|s| s.starts_with("hub-update-"))
            && !staging.starts_with(root),
        "Invalid Hub update location"
    );
    let archive = staging.join(&packages::asset_names(HUB, packages::native_arch())[0]);
    let digest = args.next().context("Missing digest")?;
    let parent = root
        .parent()
        .context("Use a dedicated folder for portable Hub")?;
    let stage = tempfile::Builder::new()
        .prefix("RustyHub-update-")
        .tempdir_in(parent)?;
    let next = Portable::detect(stage.path().to_path_buf()).context("Use standalone Hub")?;
    let folder = stage_package(&archive, version, &digest, &next)?;
    let files = inventory(if root.join(RECEIPT).try_exists()? {
        root
    } else {
        &folder
    })?;
    dedicated(root, "", &files)?;
    let previous = parent.join(format!(
        "RustyHub-replacing-{}",
        stage
            .path()
            .file_name()
            .unwrap()
            .to_string_lossy()
            .trim_start_matches("RustyHub-update-")
    ));
    println!("ready");
    io::stdout().flush()?;
    let mut answer = String::new();
    io::stdin().read_line(&mut answer)?;
    ensure!(answer.trim() == "apply", "Portable update cancelled");
    ensure!(
        unsafe { WaitForSingleObject(process.as_raw_handle(), 120_000) } == 0,
        "Hub has not exited"
    );
    packages::verify(&next, HUB)?;
    ensure!(
        packages::external_version(&exe, HUB)? < version,
        "Hub changed while waiting"
    );
    swap(root, &folder, &previous, &files)?;
    fs::remove_file(archive)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    #[ignore = "set RUSTY_HUB_PORTABLE_ZIP and RUSTY_HUB_PORTABLE_VERSION to a native Hub release"]
    fn verifies_and_replaces_a_full_portable_package_in_isolation() -> Result<()> {
        use sha2::{Digest, Sha256};
        let archive = PathBuf::from(env::var("RUSTY_HUB_PORTABLE_ZIP")?);
        let version = packages::version(&env::var("RUSTY_HUB_PORTABLE_VERSION")?)?;
        let mut digest = Sha256::new();
        io::copy(&mut fs::File::open(&archive)?, &mut digest)?;
        let digest = format!("{:x}", digest.finalize());
        let (scratch, next) = super::super::tests::isolated()?;
        let folder = stage_package(&archive, version, &digest, &next)?;
        packages::verify(&next, HUB)?;
        let files = inventory(&folder)?;
        dedicated(&folder, "", &files)?;
        let root = scratch.path().join("portable");
        let previous = scratch.path().join("previous");
        fs::create_dir(&root)?;
        fs::write(root.join("Hub.exe"), "old")?;
        swap(&root, &folder, &previous, &files)?;
        assert!(!previous.exists());
        assert_eq!(
            packages::external_version(&root.join("Hub.exe"), HUB)?,
            version
        );
        dedicated(&root, "", &inventory(&root)?)?;
        Ok(())
    }

    #[test]
    fn portable_replacement_restores_on_failure_and_leaves_no_backup_on_success() -> Result<()> {
        let scratch = tempfile::tempdir()?;
        let root = scratch.path().join("Hub");
        let backup = scratch.path().join("previous");
        let next = scratch.path().join("new");
        fs::create_dir(&root)?;
        fs::write(root.join("Hub.exe"), "original")?;
        let files = BTreeMap::from([("hub.exe".to_owned(), String::new())]);
        dedicated(&root, "", &files)?;
        assert!(swap(&root, &next, &backup, &files).is_err());
        assert_eq!(fs::read(root.join("Hub.exe"))?, b"original");
        fs::create_dir(&next)?;
        fs::write(next.join("Hub.exe"), "updated")?;
        swap(&root, &next, &backup, &files)?;
        assert!(!backup.exists());
        assert_eq!(fs::read(root.join("Hub.exe"))?, b"updated");
        fs::write(root.join("personal.txt"), "keep")?;
        assert!(swap(&root, &next, &backup, &files).is_err());
        assert_eq!(fs::read(root.join("personal.txt"))?, b"keep");
        Ok(())
    }
}
