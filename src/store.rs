use crate::{
    catalog::Product,
    handoff::{self, Item, Mode},
    packages::{self, Version},
};
use anyhow::{Context, Result, ensure};
use std::{os::windows::ffi::OsStrExt, path::PathBuf};
use windows::{
    Win32::{
        Foundation::{ERROR_INSUFFICIENT_BUFFER, RPC_E_CHANGED_MODE},
        Storage::Packaging::Appx::{FindPackagesByPackageFamily, PACKAGE_FILTER_HEAD},
        System::Com::{
            CLSCTX_LOCAL_SERVER, COINIT_APARTMENTTHREADED, CoCreateInstance, CoInitializeEx,
            CoUninitialize,
        },
        UI::{
            Shell::{
                AO_NONE, ApplicationActivationManager, IApplicationActivationManager, ShellExecuteW,
            },
            WindowsAndMessaging::SW_SHOWNORMAL,
        },
    },
    core::{HSTRING, PCWSTR, PWSTR, w},
};

pub enum Page {
    App(Product),
    Updates,
}

impl Page {
    fn uri(&self) -> String {
        match self {
            Self::Updates => "ms-windows-store://downloadsandupdates".into(),
            Self::App(app) => match app.store_id() {
                Some(id) => format!("ms-windows-store://pdp/?ProductId={id}"),
                None => format!(
                    "ms-windows-store://search/?query=Rusty%20{}",
                    app.title.replace(' ', "%20")
                ),
            },
        }
    }

    pub fn open(self) -> Result<()> {
        let uri = HSTRING::from(self.uri());
        let result = unsafe {
            ShellExecuteW(
                None,
                w!("open"),
                &uri,
                PCWSTR::null(),
                PCWSTR::null(),
                SW_SHOWNORMAL,
            )
        };
        ensure!(
            result.0 as isize > 32,
            "Could not open Microsoft Store. Check that it is available on this PC."
        );
        Ok(())
    }
}

fn family(app: Product) -> String {
    format!("21112CushyApps.Rusty{}_42xndztarj5xj", app.name)
}

fn package_version(full_name: &str) -> Result<Version> {
    let (version, revision) = full_name
        .split('_')
        .nth(1)
        .and_then(|v| v.rsplit_once('.'))
        .context("Missing package version")?;
    revision.parse::<u16>()?;
    packages::version(version)
}

pub fn installed(app: Product) -> Result<Option<Version>> {
    let family = HSTRING::from(family(app));
    let (mut count, mut len) = (0, 0);
    let status = unsafe {
        FindPackagesByPackageFamily(
            &family,
            PACKAGE_FILTER_HEAD,
            &mut count,
            None,
            &mut len,
            None,
            None,
        )
    };
    if status != ERROR_INSUFFICIENT_BUFFER {
        status.ok()?;
        return Ok(None);
    }
    let mut names = vec![PWSTR::null(); count as usize];
    let mut buffer = vec![0u16; len as usize];
    unsafe {
        FindPackagesByPackageFamily(
            &family,
            PACKAGE_FILTER_HEAD,
            &mut count,
            Some(names.as_mut_ptr()),
            &mut len,
            Some(PWSTR(buffer.as_mut_ptr())),
            None,
        )
        .ok()?;
    }
    let mut latest = None;
    for name in names.into_iter().take(count as usize) {
        // Windows returns pointers to terminated names inside `buffer`.
        let name = unsafe { name.to_string()? };
        latest = latest.max(Some(package_version(&name)?));
    }
    Ok(latest)
}

fn arguments(mode: Mode, paths: &[PathBuf]) -> Result<HSTRING> {
    let mut args = Vec::new();
    if !paths.is_empty()
        && let Some(switch) = mode.switch()
    {
        args.extend(switch.encode_utf16());
    }
    for path in paths {
        let path = std::path::absolute(path)?;
        let wide: Vec<_> = path.as_os_str().encode_wide().collect();
        ensure!(
            !wide.contains(&0) && !wide.contains(&(b'"' as u16)),
            "Invalid file path"
        );
        if !args.is_empty() {
            args.push(b' ' as u16);
        }
        args.push(b'"' as u16);
        let trailing = wide
            .iter()
            .rev()
            .take_while(|&&c| c == b'\\' as u16)
            .count();
        args.extend(wide);
        args.extend(std::iter::repeat_n(b'\\' as u16, trailing));
        args.push(b'"' as u16);
    }
    Ok(HSTRING::from_wide(&args))
}

pub fn launch(app: Product, items: &[Item]) -> Result<()> {
    launch_process(app, items).map(|_| ())
}

pub fn launch_process(app: Product, items: &[Item]) -> Result<u32> {
    let id = HSTRING::from(format!("{}!App", family(app)));
    let args = if items.is_empty() {
        HSTRING::new()
    } else {
        let version = installed(app)?.context("This Store app is not installed")?;
        let (mode, paths) = handoff::prepare(app.name, version, items)?;
        arguments(mode, &paths)?
    };
    unsafe {
        let init = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        if init != RPC_E_CHANGED_MODE {
            init.ok()?;
        }
        let result = CoCreateInstance::<_, IApplicationActivationManager>(
            &ApplicationActivationManager,
            None,
            CLSCTX_LOCAL_SERVER,
        )
        .and_then(|manager| manager.ActivateApplication(&id, &args, AO_NONE));
        if init.is_ok() {
            CoUninitialize();
        }
        Ok(result?)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::APPS;

    #[test]
    fn published_and_unlisted_apps_use_different_store_destinations() {
        let app = |name| *APPS.iter().find(|a| a.name == name).unwrap();
        assert_eq!(
            Page::App(app("Relay")).uri(),
            "ms-windows-store://pdp/?ProductId=9PPNR2TW88CD"
        );
        assert_eq!(
            Page::App(app("Eject")).uri(),
            "ms-windows-store://search/?query=Rusty%20Eject"
        );
        assert_eq!(
            Page::App(app("MarkdownEditor")).uri(),
            "ms-windows-store://search/?query=Rusty%20Markdown%20Editor"
        );
        for &product in APPS {
            assert!(product.name.bytes().all(|c| c.is_ascii_alphanumeric()));
            assert!(Page::App(product).uri().starts_with("ms-windows-store://"));
        }
    }

    #[test]
    fn installed_version_excludes_the_store_revision() {
        assert_eq!(
            package_version("Demo_2.1.15.7_arm64__42xndztarj5xj").unwrap(),
            Version(2, 1, 15)
        );
        assert!(package_version("Demo_2.1.15_x64__42xndztarj5xj").is_err());
    }

    #[test]
    fn handoff_passes_individual_absolute_paths_without_a_command_shell() -> Result<()> {
        let args = arguments(
            Mode::Paths,
            &[r"C:\Two Words\one.txt".into(), r"C:\A&B\two.txt".into()],
        )?;
        assert_eq!(
            args.to_string(),
            r#""C:\Two Words\one.txt" "C:\A&B\two.txt""#
        );
        assert!(arguments(Mode::Paths, &[r#"C:\bad"quote"#.into()]).is_err());
        assert!(arguments(Mode::Drop, &[])?.is_empty());
        assert_eq!(
            arguments(Mode::Drop, &[r"C:\".into(), r"C:\My folder".into()])?.to_string(),
            r#"--handoff "C:\\" "C:\My folder""#
        );
        Ok(())
    }
}
