use crate::catalog::{APPS, Product};
use anyhow::{Result, ensure};
use pulse_ui as p;
use serde::{Deserialize, Serialize};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs,
    path::Path,
};

#[derive(Default, Serialize, Deserialize, Clone)]
#[serde(default)]
pub struct Preferences {
    pub pinned: BTreeSet<String>,
    pub shortcuts: BTreeMap<String, char>,
}

pub fn supports_theme(p: Product) -> bool {
    p.name != "Pulse"
}

pub fn appearance(local: &Path, product: Product, light: bool, compact: bool) -> Result<()> {
    ensure!(
        supports_theme(product),
        "Pulse uses its own appearance settings"
    );
    let dir = local.join(product.settings_dir);
    fs::create_dir_all(&dir)?;
    p::save(&dir.join("appearance"), [light as u8, compact as u8])?;
    Ok(())
}

impl Preferences {
    pub fn read(dir: &Path) -> Result<Self> {
        let file = dir.join("library.json");
        if !file.try_exists()? {
            return Ok(Self::default());
        }
        Ok(serde_json::from_slice(&fs::read(file)?)?)
    }

    pub fn write(&self, dir: &Path) -> Result<()> {
        p::save(&dir.join("library.json"), serde_json::to_vec_pretty(self)?)?;
        Ok(())
    }

    pub fn assign(&mut self, product: Product, key: Option<char>) -> Result<()> {
        if let Some(key) = key {
            ensure!(
                key.is_ascii_uppercase() || key.is_ascii_digit(),
                "Use A-Z or 0-9"
            );
            if let Some((other, _)) = self.shortcuts.iter().find(|(name, k)| {
                name.as_str() != product.name
                    && **k == key
                    && APPS.iter().any(|a| a.name == name.as_str())
            }) {
                anyhow::bail!("Ctrl+Alt+Shift+{key} already opens {other}");
            }
            self.shortcuts.insert(product.name.into(), key);
        } else {
            self.shortcuts.remove(product.name);
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn conflicts_preserve_both_previous_bindings_after_restart() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let mut prefs = Preferences::default();
        let (a, b) = (APPS[0], APPS[1]);
        prefs.assign(a, Some('G'))?;
        prefs.assign(b, Some('H'))?;
        assert!(prefs.assign(b, Some('G')).is_err());
        prefs.write(dir.path())?;
        let mut saved = Preferences::read(dir.path())?;
        assert_eq!(saved.shortcuts[b.name], 'H');
        saved.assign(a, None)?;
        saved.assign(b, Some('G'))?;
        assert_eq!(saved.shortcuts.len(), 1);
        Ok(())
    }
}
