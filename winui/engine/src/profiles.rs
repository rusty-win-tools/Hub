use super::{current, product};
use anyhow::{Context, Result, ensure};
use rusty_hub_engine::{catalog::Product, packages::Portable, preferences};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    collections::BTreeSet,
    fs,
    os::windows::fs::MetadataExt,
    path::{Component, Path, PathBuf},
    process::Command,
};
use windows_sys::Win32::Storage::FileSystem::FILE_ATTRIBUTE_REPARSE_POINT;

const PROFILES: &str = "ManagedProfiles";
const CONFIG: &str = "managed-appearance.json";

#[derive(Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Profiles {
    light: bool,
    compact: bool,
    apps: BTreeSet<String>,
}

fn check(root: &Path, file: &Path) -> Result<()> {
    let mut path = root.to_owned();
    for part in file.strip_prefix(root)?.components() {
        ensure!(
            matches!(part, Component::Normal(_)),
            "Invalid managed profile path"
        );
        path.push(part);
        match path.symlink_metadata() {
            Ok(info) => ensure!(
                info.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
                "Cannot use links in managed profiles"
            ),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => break,
            Err(e) => return Err(e.into()),
        }
    }
    Ok(())
}

fn appearance(local: &Portable, app: Product) -> Result<PathBuf> {
    ensure!(
        preferences::supports_theme(app),
        "{} controls its own theme",
        app.title
    );
    let file = local
        .root()
        .join(PROFILES)
        .join(app.settings_dir)
        .join("appearance");
    check(local.root(), &file)?;
    check(local.root(), &file.with_added_extension("pending"))?;
    Ok(file)
}

struct WinUiAppearance {
    window: PathBuf,
    separate_theme: Option<PathBuf>,
}

impl WinUiAppearance {
    fn for_app(local: &Portable, app: Product) -> Result<Self> {
        let dir = local
            .root()
            .join(PROFILES)
            .join("Rusty")
            .join(format!("{}.WinUI", app.name));
        let window = dir.join("window-appearance.json");
        // Dock's own appearance selector overrides the shared window theme.
        let separate_theme = (app.name == "Dock").then(|| dir.join("appearance.txt"));
        for path in std::iter::once(&window).chain(&separate_theme) {
            check(local.root(), path)?;
            check(local.root(), &path.with_added_extension("pending"))?;
        }
        Ok(Self {
            window,
            separate_theme,
        })
    }

    fn save(&self, light: bool, compact: bool, overwrite: bool) -> Result<()> {
        let theme = if light { "Light" } else { "Dark" };
        if overwrite || !self.window.try_exists()? {
            fs::create_dir_all(self.window.parent().context("No managed profile folder")?)?;
            let data = json!({"theme":theme, "compact":compact});
            crate::store::save(&self.window, serde_json::to_vec(&data)?)?;
        }
        if let Some(path) = &self.separate_theme
            && (overwrite || !path.try_exists()?)
        {
            crate::store::save(path, theme)?;
        }
        Ok(())
    }
}

impl Profiles {
    pub(super) fn read(local: &Portable) -> Result<Self> {
        let file = local.root().join(CONFIG);
        check(local.root(), &file)?;
        if !file.try_exists()? {
            return Ok(Self::default());
        }
        ensure!(
            file.metadata()?.len() <= 8192,
            "Managed profile settings are too large"
        );
        serde_json::from_slice(&fs::read(file)?).context("Invalid managed profile settings")
    }

    pub(super) fn prepare(
        &self,
        local: &Portable,
        app: Product,
        launch: &mut Command,
    ) -> Result<()> {
        if self.apps.contains(app.name) {
            let file = appearance(local, app)?;
            ensure!(
                file.is_file(),
                "Reapply or reset managed appearance in Hub settings"
            );
            // An existing managed classic app may have just been upgraded to WinUI.
            WinUiAppearance::for_app(local, app)?.save(self.light, self.compact, false)?;
            launch.env("LOCALAPPDATA", local.root().join(PROFILES));
        }
        Ok(())
    }

    fn save(local: &Portable, targets: &[Product], light: bool, compact: bool) -> Result<Self> {
        let file = local.root().join(CONFIG);
        check(local.root(), &file)?;
        check(local.root(), &file.with_added_extension("pending"))?;
        let mut profiles = Vec::new();
        for &app in targets {
            appearance(local, app)?;
            profiles.push((app, WinUiAppearance::for_app(local, app)?));
        }
        for (app, winui) in profiles {
            preferences::appearance(&local.root().join(PROFILES), app, light, compact)
                .with_context(|| format!("Could not set the appearance of {}", app.title))?;
            winui.save(light, compact, true)?;
        }
        let next = Self {
            apps: targets.iter().map(|app| app.name.to_owned()).collect(),
            light,
            compact,
        };
        crate::store::save(&file, serde_json::to_vec(&next)?)?;
        Ok(next)
    }

    pub(super) fn change(local: &Portable, request: &Value) -> Result<Value> {
        ensure!(request["approved"] == true, "Confirm this change first");
        if request["reset"] == true {
            Self::save(local, &[], false, false)?;
            return Ok(json!(0));
        }
        let rows = request["targets"]
            .as_array()
            .context("Review the managed apps")?;
        ensure!(
            !rows.is_empty() && rows.len() <= rusty_hub_engine::catalog::APPS.len(),
            "Choose compatible managed apps"
        );
        let mut targets = Vec::new();
        let mut names = BTreeSet::new();
        for row in rows {
            let app = product(row)?;
            ensure!(names.insert(app.name), "Duplicate managed app");
            current(local, app, row)?.context("This app is no longer managed")?;
            targets.push(app);
        }
        let light = request["light"].as_bool().context("Choose a theme")?;
        let compact = request["compact"]
            .as_bool()
            .context("Choose a sidebar size")?;
        let applied = Self::save(local, &targets, light, compact)?;
        Ok(json!(applied.apps.len()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::OsStr;

    #[test]
    fn dock_uses_its_own_theme_until_the_next_explicit_apply() -> Result<()> {
        let (_dir, local) = super::super::tests::isolated()?;
        let app = product(&json!({"name":"Dock"}))?;
        let profiles = Profiles::save(&local, &[app], true, true)?;
        let theme = local
            .root()
            .join(r"ManagedProfiles\Rusty\Dock.WinUI\appearance.txt");
        assert_eq!(fs::read_to_string(&theme)?, "Light");
        fs::write(&theme, "System")?;
        profiles.prepare(&local, app, &mut Command::new("not-executed"))?;
        assert_eq!(fs::read_to_string(&theme)?, "System");
        Profiles::save(&local, &[app], false, false)?;
        assert_eq!(fs::read_to_string(&theme)?, "Dark");
        Ok(())
    }

    #[test]
    fn appearance_requires_managed_copies_and_only_affects_opted_in_launches() -> Result<()> {
        let (_dir, local) = super::super::tests::isolated()?;
        let request = json!({"approved":true,"targets":[{"name":"Recipes","from":null}],"light":true,"compact":false});
        assert!(Profiles::change(&local, &request).is_err());
        let app = product(&request["targets"][0])?;
        let bar = product(&json!({"name":"Bar"}))?;
        assert!(Profiles::save(&local, &[app, bar], true, false).is_err());
        assert!(!local.root().join(PROFILES).exists());
        Profiles::save(&local, &[app], true, false)?;
        let file = appearance(&local, app)?;
        assert_eq!(fs::read(&file)?, [1, 0]);
        let winui = local
            .root()
            .join(r"ManagedProfiles\Rusty\Recipes.WinUI\window-appearance.json");
        let expected = json!({"theme":"Light","compact":false});
        assert_eq!(
            serde_json::from_slice::<Value>(&fs::read(&winui)?)?,
            expected
        );
        fs::remove_file(&winui)?;
        let mut launch = Command::new("not-executed");
        Profiles::read(&local)?.prepare(&local, app, &mut launch)?;
        assert_eq!(
            serde_json::from_slice::<Value>(&fs::read(&winui)?)?,
            expected
        );
        assert_eq!(
            launch.get_envs().next(),
            Some((
                OsStr::new("LOCALAPPDATA"),
                Some(local.root().join(PROFILES).as_os_str())
            ))
        );
        Profiles::change(&local, &json!({"approved":true,"reset":true}))?;
        let mut launch = Command::new("not-executed");
        Profiles::read(&local)?.prepare(&local, app, &mut launch)?;
        assert!(launch.get_envs().next().is_none());
        assert!(file.exists());
        Ok(())
    }
}
