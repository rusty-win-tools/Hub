use crate::packages::Version;
use anyhow::{Context, Result, bail, ensure};
use std::{
    fs,
    os::windows::ffi::OsStrExt,
    path::{Component, Path, PathBuf, Prefix},
};
use windows_sys::Win32::{
    Storage::FileSystem::GetDriveTypeW, System::WindowsProgramming::DRIVE_REMOTE,
};

pub const LIMIT: usize = 64;

pub struct Item {
    pub path: PathBuf,
    pub selected: bool,
    folder: bool,
    extension: String,
}

impl Item {
    pub fn open(path: &Path) -> Result<Self> {
        let path = std::path::absolute(path)?;
        let Some(Component::Prefix(prefix)) = path.components().next() else {
            bail!("Use local drive paths");
        };
        let Prefix::Disk(drive) = prefix.kind() else {
            bail!("Use local drive paths");
        };
        let root = [u16::from(drive), b':' as u16, b'\\' as u16, 0];
        ensure!(
            unsafe { GetDriveTypeW(root.as_ptr()) } != DRIVE_REMOTE
                && path.to_str().is_some_and(|s| s.len() <= 4096
                    && !s[2..].contains([':', '"'])
                    && !s.chars().any(char::is_control)),
            "Use local drive paths"
        );
        let meta =
            fs::metadata(&path).with_context(|| format!("Cannot read {}", path.display()))?;
        ensure!(meta.is_file() || meta.is_dir(), "Select a file or folder");
        Ok(Self::new(path, meta.is_dir()))
    }

    fn new(path: PathBuf, folder: bool) -> Self {
        let extension = path
            .extension()
            .unwrap_or_default()
            .to_string_lossy()
            .to_ascii_lowercase();
        Self {
            path,
            selected: true,
            folder,
            extension,
        }
    }

    fn has_extension(&self, extensions: &str) -> bool {
        !self.folder
            && extensions
                .split_ascii_whitespace()
                .any(|ext| ext == self.extension)
    }
}

// Only return app IDs. Synthetic items must never reach the launch selection.
pub fn sample_targets(names: &[&str]) -> Vec<&'static str> {
    let items: Vec<_> = names
        .iter()
        .map(|name| Item::new(PathBuf::from(name), Path::new(name).extension().is_none()))
        .collect();
    let selected: Vec<_> = items.iter().collect();
    crate::catalog::APPS
        .iter()
        .filter(|app| route(app.name, &selected).is_some())
        .map(|app| app.name)
        .collect()
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Mode {
    Paths,
    Drop,
}

impl Mode {
    pub fn switch(self) -> Option<&'static str> {
        (self == Self::Drop).then_some("--handoff")
    }
}

#[derive(Clone, Copy, Debug)]
pub struct Route {
    minimum: Version,
    pub mode: Mode,
}

impl Route {
    pub fn ready(self, version: Version) -> bool {
        version >= self.minimum
    }
}

pub fn route(name: &str, selection: &[&Item]) -> Option<Route> {
    let n = selection.len();
    if !(1..=LIMIT).contains(&n) {
        return None;
    }
    let folders = selection.iter().filter(|item| item.folder).count();
    let files = folders == 0;
    let all = |extensions: &str| selection.iter().all(|item| item.has_extension(extensions));
    let named = || selection.iter().all(|item| item.path.file_name().is_some());
    let with_folders = |extensions: &str| {
        named()
            && selection
                .iter()
                .all(|item| item.folder || item.has_extension(extensions))
    };
    let separate_folders = |max| {
        if n > max || folders != n || !named() {
            return false;
        }
        let paths: Vec<_> = selection
            .iter()
            .map(|item| PathBuf::from(item.path.to_string_lossy().to_lowercase()))
            .collect();
        paths.iter().enumerate().all(|(index, path)| {
            !paths[..index]
                .iter()
                .any(|other| path.starts_with(other) || other.starts_with(path))
        })
    };
    let picture = "jpg jpeg png bmp webp";
    let video = "mp4 mov m4v avi wmv mkv webm";
    let text = "txt md markdown mkd mdown";
    let direct = Route {
        minimum: Version(1, 0, 0),
        mode: Mode::Paths,
    };
    let native_drop = Route {
        mode: Mode::Drop,
        ..direct
    };
    let drop = Route {
        minimum: Version(1, 1, 0),
        mode: Mode::Drop,
    };
    match name {
        "Shelf" | "Lock" | "Batch" | "Route" | "Peek" => Some(direct),
        "Relay" if named() => Some(direct),
        "Recipes"
            if with_folders("jpg jpeg jfif png bmp webp pdf txt csv md log docx xlsx pptx zip") =>
        {
            Some(direct)
        }
        "Replay" if n == 1 && all("avi") => Some(native_drop),
        "Commander" => Some(native_drop),
        "Sync" if separate_folders(2) => Some(native_drop),
        "Jump" if folders == n || n == 1 && all("jump") => Some(native_drop),
        "Savepoint" if separate_folders(8) => Some(native_drop),
        "Origin" if n == 1 && with_folders("jpg jpeg jfif png webp bmp gif tif tiff") => {
            Some(native_drop)
        }
        "Chorus" if all("mp3 wav flac m4a ogg") => Some(native_drop),
        "Cue" if n <= 12 && all("txt md markdown") => Some(native_drop),
        "Crate" if n == 1 && all("jpg jpeg png webp") => Some(native_drop),
        "Floorplan" if n == 1 && all("floorplan") => Some(native_drop),
        "Chord" if n == 1 && all("rustychord") => Some(native_drop),
        "Deck" if n <= 8 && all("txt md markdown tsv docx pptx pdf png jpg jpeg bmp") => {
            Some(native_drop)
        }
        "Books" if all("epub pdf mp3 m4b m4a wav flac") => Some(native_drop),
        "Inbox" if n == 1 && all("jsonl") => Some(native_drop),
        "Island" if n == 1 && files => Some(native_drop),
        "Studio" if all("jpg jpeg png bmp") || n == 1 && all("rustystudio") => Some(native_drop),
        "Scrub" if all("jpg jpeg png webp docx xlsx pptx pdf") => Some(native_drop),
        "Fleet" if folders == n && named() => Some(native_drop),
        "Fetch" if all("txt url") => Some(native_drop),
        "Crash" if n == 1 && all("json") => Some(native_drop),
        "Diagram" if n == 1 && all("diagram") => Some(native_drop),
        "Paper" if n == 1 && all("pdf") => Some(native_drop),
        "Grid" if n == 1 && all("csv tsv xlsx xls xlsb xlsm ods parquet") => Some(native_drop),
        "Print" if (n == 1 && all("csv")) || all("pdf png jpg jpeg bmp webp tif tiff") => {
            Some(native_drop)
        }
        "Wave"
            if n == 1
                && all(
                    "wav wave aif aiff aifc flac mp3 mp2 mp1 ogg oga aac adts m4a mp4 caf mka",
                ) =>
        {
            Some(native_drop)
        }
        "Cinema"
            if all(
                "mp4 m4v mov mkv avi wmv asf webm mpg mpeg ts m2ts mts 3gp mp3 m4a m4b aac flac wav wma ogg oga opus aif aiff srt vtt",
            ) =>
        {
            Some(native_drop)
        }
        "Rewind" if folders == n && named() => Some(native_drop),
        "Drift" | "Migration" if n == 1 && all("json") => Some(native_drop),
        "Battery" | "Boot" | "Sleep" if n == 1 && all("xml json") => Some(native_drop),
        "Photos" if with_folders("jpg jpeg jfif png gif bmp webp tif tiff") => Some(native_drop),
        "Fonts" if with_folders("ttf otf ttc otc") => Some(native_drop),
        "Preflight"
            if n == 1
                && with_folders(
                    "pptx pptm potx potm ppsx ppsm docx docm dotx dotm xlsx xlsm xltx xltm md markdown html htm",
                ) =>
        {
            Some(native_drop)
        }
        "Webcam" if n == 1 && all("jpg jpeg png") => Some(native_drop),
        "Scanner" if n <= 48 && all("jpg jpeg jfif png webp bmp tif tiff heif heic") => {
            Some(native_drop)
        }
        "Subtitle"
            if n == 1
                && all(
                    "srt vtt rustysub wav mp3 m4a aac flac wma mp4 mov m4v wmv avi mkv webm ogg opus 3gp mpg mpeg mts m2ts",
                ) =>
        {
            Some(native_drop)
        }
        "PowerToys" if files => Some(Route {
            mode: Mode::Paths,
            ..drop
        }),
        "Fit" if all("jpg jpeg png bmp webp pdf mp4 mov m4v avi wmv mkv webm") => Some(direct),
        "Delta" if (2..=3).contains(&n) && (files || n == folders) => Some(direct),
        "Fork" | "Clear" if n == 1 && folders == 1 => Some(direct),
        "AzUtilities" if n == 1 && all("json") => Some(direct),
        "MarkdownEditor" if n == 1 && all(text) => Some(direct),
        "Tally" if n == 1 && (all(picture) || all("json")) => Some(direct),
        "Carbon"
            if all("pdf jpg jpeg png webp bmp tif tiff")
                && selection
                    .iter()
                    .filter(|item| item.extension != "pdf")
                    .count()
                    <= 32 =>
        {
            Some(direct)
        }
        "Unpack" if n == 1 && all("zip 7z rar tar gz tgz jar cbz cbr") => Some(direct),
        "FileCompressor" if named() => Some(drop),
        "Atlas" if n == 1 && folders == 1 => Some(drop),
        "FuzzyFinder" if n == folders && n <= 32 => Some(drop),
        "Crew" if n == 1 && (folders == 1 || all("txt md markdown")) => Some(drop),
        "Canvas" if all(picture) => Some(Route {
            minimum: Version(1, 2, 0),
            ..drop
        }),
        "Lens" | "Spec" | "Mask" if n == 1 && all(picture) => Some(drop),
        "Scenes" if n == 1 && all("jpg jpeg png bmp") => Some(drop),
        "Duo" if n == 1 && (all(picture) || all("duo")) => Some(drop),
        "ImageConverter" if all("jpg jpeg jfif png bmp webp tif tiff gif") => Some(drop),
        "VideoConverter" if all("mp4 mov m4v avi wmv mkv webm 3gp m2ts") => Some(drop),
        "Frame"
            if selection.iter().all(|item| {
                item.folder || item.has_extension("mp4 mov m4v avi wmv mkv webm mpg mpeg m2ts")
            }) =>
        {
            Some(Route {
                minimum: Version(1, 2, 0),
                ..drop
            })
        }
        "Cut" if n <= 2 && files => {
            let movies = selection
                .iter()
                .filter(|item| item.has_extension(video))
                .count();
            let captions = selection
                .iter()
                .filter(|item| item.has_extension("srt vtt json"))
                .count();
            (movies <= 1 && captions <= 1 && movies + captions == n).then_some(drop)
        }
        "Ghost" if n == 1 && all("ghost") => Some(Route {
            minimum: Version(1, 2, 0),
            ..drop
        }),
        "Agenda" if n == 1 && all("ics") => Some(drop),
        "Council" if n <= 8 && all("txt md markdown") => Some(drop),
        "Evidence" if all("pdf txt text md markdown csv tsv log") => Some(drop),
        "Ledger" if n == 1 && all("csv tsv") => Some(drop),
        "Receipts" if n == 1 && all("jpg jpeg png bmp tif tiff webp heic pdf csv tsv") => {
            Some(drop)
        }
        "Timeline" if n == 1 && all("csv json") => Some(drop),
        "Minutes" if n == 1 && all("txt text md vtt srt transcript minutes") => Some(drop),
        "Voice" if n == 1 && all("wav txt") => Some(drop),
        "Notes" if n <= 32 && all(text) => Some(drop),
        "Outline" if n == 1 && all("outline") => Some(drop),
        "Reader" if all("rss xml atom rdf txt md html htm") => Some(drop),
        "Radio" if n == 1 && all("xml rss atom m3u m3u8 pls txt") => Some(drop),
        "Writer" if all("md markdown") || (n == 1 && all("writer")) => Some(drop),
        "Query" if n == 1 && all("sqlite sqlite3 db db3") => Some(drop),
        "LogViewer" if n == 1 && all("log txt csv tsv json ndjson jsonl out trace") => Some(drop),
        "Bench" if n == 1 && all("txt json csv xml toml yaml yml sql md html ts js css tsv") => {
            Some(drop)
        }
        "DevTools" if n == 1 && files => Some(drop),
        _ => None,
    }
}

pub fn prepare(name: &str, version: Version, items: &[Item]) -> Result<(Mode, Vec<PathBuf>)> {
    let mut selected = Vec::new();
    let mut units = 0;
    for item in items.iter().filter(|item| item.selected) {
        let current = Item::open(&item.path)?;
        ensure!(
            current.folder == item.folder,
            "An item changed type. Remove it and add it again."
        );
        units += current.path.as_os_str().encode_wide().count() + 4;
        selected.push(current);
    }
    ensure!(
        units <= 30_000,
        "Paths are too long for one launch. Select fewer items."
    );
    let route = route(name, &selected.iter().collect::<Vec<_>>())
        .context("Choose a compatible selection first")?;
    ensure!(
        route.ready(version),
        "Update this app before handing off files"
    );
    Ok((
        route.mode,
        selected.into_iter().map(|item| item.path).collect(),
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn filters_pairs_batches_and_folders_by_the_complete_selection() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let make = |name: &str| {
            let path = dir.path().join(name);
            fs::write(&path, b"")?;
            Item::open(&path)
        };
        let (png, jpg, srt, mp4) = (
            make("a.PNG")?,
            make("B.jpg")?,
            make("B.srt")?,
            make("A.mp4")?,
        );
        let folder = Item::open(dir.path())?;
        assert!(route("ImageConverter", &[&png, &jpg]).is_some());
        let canvas = route("Canvas", &[&png, &jpg]).unwrap();
        assert!(!canvas.ready(Version(1, 1, 0)) && canvas.ready(Version(1, 2, 0)));
        assert!(route("Lens", &[&png, &jpg]).is_none());
        assert!(route("ImageConverter", &[&png, &mp4]).is_none());
        assert!(route("Cut", &[&srt, &mp4]).is_some());
        assert!(route("Cut", &[&srt, &srt]).is_none());
        assert!(route("Cut", &[&mp4, &mp4]).is_none());
        assert!(route("Frame", &[&folder, &mp4]).is_some());
        assert!(route("Frame", &[&folder, &srt]).is_none());
        assert!(route("Peek", &[&folder, &png]).is_some());
        assert_eq!(
            route("Recipes", &[&folder, &png]).unwrap().mode,
            Mode::Paths
        );
        assert!(route("Recipes", &[&png, &mp4]).is_none());
        assert!(route("Delta", &[&folder, &png]).is_none());
        assert!(route("FuzzyFinder", &[&folder]).is_some());
        assert!(route("FileCompressor", &[&folder, &png]).is_some());
        let drive = Item::open(dir.path().ancestors().last().unwrap())?;
        assert!(route("Atlas", &[&drive]).is_some());
        for name in ["Relay", "Recipes", "FileCompressor"] {
            assert!(route(name, &[&drive]).is_none());
        }
        assert!(route("Relay", &[]).is_none());
        assert!(route("Relay", &[&png; LIMIT + 1]).is_none());
        Ok(())
    }

    #[test]
    fn target_limits_apply_to_photos_and_text_batches_not_all_files_equally() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let make = |name: &str| {
            let path = dir.path().join(name);
            fs::write(&path, b"")?;
            Item::open(&path)
        };
        let (image, pdf, text) = (make("one.jpg")?, make("input.pdf")?, make("note.md")?);
        let mut mixed = vec![&image; 32];
        mixed.push(&pdf);
        assert!(route("Carbon", &mixed).is_some());
        mixed.push(&image);
        assert!(route("Carbon", &mixed).is_none());
        assert!(route("Council", &[&text; 8]).is_some());
        assert!(route("Council", &[&text; 9]).is_none());
        assert!(route("Notes", &[&text; 32]).is_some());
        assert!(route("Notes", &[&text; 33]).is_none());
        assert!(route("Writer", &[&text; LIMIT]).is_some());
        assert!(route("Minutes", &[&text]).is_some());
        assert!(route("Ledger", &[&make("statement.tsv")?]).is_some());
        Ok(())
    }

    #[test]
    fn single_file_importers_require_one_compatible_input_and_use_the_startup_switch() -> Result<()>
    {
        let dir = tempfile::tempdir()?;
        for (app, filename) in [
            ("Replay", "clip.avi"),
            ("Drift", "before.json"),
            ("Migration", "transfer.json"),
            ("Boot", "startup.xml"),
            ("Sleep", "history.json"),
            ("Battery", "health.xml"),
            ("Preflight", "slides.pptx"),
            ("Webcam", "backdrop.PNG"),
            ("Subtitle", "rough cut.rustysub"),
            ("Subtitle", "sound.opus"),
            ("Subtitle", "lines.srt"),
            ("Grid", "sales.PARQUET"),
            ("Grid", "expenses.XLSB"),
            ("Crash", "events.json"),
            ("Wave", "track.flac"),
            ("Paper", "form.pdf"),
            ("Diagram", "design.diagram"),
            ("Print", "addresses.csv"),
        ] {
            let path = dir.path().join(filename);
            fs::write(&path, b"")?;
            let item = Item::open(&path)?;
            assert!(route(app, &[&item, &item]).is_none(), "{app}");
            assert_eq!(
                prepare(app, Version(1, 0, 0), &[item])?,
                (Mode::Drop, vec![path]),
                "{app}"
            );
        }
        let captions = Item::open(&dir.path().join("lines.srt"))?;
        assert!(route("Captions", &[&captions]).is_none());
        let sound = Item::open(&dir.path().join("sound.opus"))?;
        assert!(route("Replay", &[&sound]).is_none());
        let report = Item::open(&dir.path().join("health.xml"))?;
        assert!(route("Migration", &[&report]).is_none());
        Ok(())
    }

    #[test]
    fn folder_pairs_and_mixed_inputs_require_compatible_destinations() -> Result<()> {
        let root = tempfile::tempdir()?;
        let a = tempfile::tempdir_in(root.path())?;
        let b = tempfile::tempdir_in(root.path())?;
        let parent = Item::open(root.path())?;
        let (left, right) = (Item::open(a.path())?, Item::open(b.path())?);
        let make = |filename: &str| {
            let path = root.path().join(filename);
            fs::write(&path, [])?;
            Item::open(&path)
        };
        let (url, txt, mp4, srt, pdf, jpg) = (
            make("one.url")?,
            make("two.TXT")?,
            make("show.mp4")?,
            make("show.srt")?,
            make("a.PDF")?,
            make("b.jpg")?,
        );
        for app in ["Commander", "Sync", "Fleet"] {
            assert_eq!(route(app, &[&left, &right]).unwrap().mode, Mode::Drop);
        }
        assert!(route("Fleet", &[&left, &txt]).is_none());
        assert!(route("Sync", &[&parent, &left]).is_none());
        assert!(route("Sync", &[&left, &left]).is_none());
        assert!(route("Commander", &[&parent, &left, &right, &txt]).is_some());
        assert!(route("Fetch", &[&txt, &url]).is_some());
        assert!(route("Fetch", &[&url, &pdf]).is_none());
        assert!(route("Cinema", &[&mp4, &srt]).is_some());
        assert!(route("Cinema", &[&mp4, &pdf]).is_none());
        assert!(route("Print", &[&pdf, &jpg]).is_some());
        assert!(route("Print", &[&pdf, &make("labels.csv")?]).is_none());
        assert!(route("Paper", &[&pdf, &jpg]).is_none());
        for app in ["Patch", "Uninstall", "Mirror", "Bluetooth"] {
            assert!(route(app, &[&txt]).is_none());
        }
        Ok(())
    }

    #[test]
    fn mixed_folders_and_image_limits_match_the_destination() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let folder = Item::open(dir.path())?;
        let drive = Item::open(dir.path().ancestors().last().unwrap())?;
        let make = |name: &str| {
            let path = dir.path().join(name);
            fs::write(&path, b"")?;
            Item::open(&path)
        };
        let (font, image, heic) = (make("book.OTC")?, make("one.tiff")?, make("page.heic")?);
        for app in ["Photos", "Fonts", "Rewind", "Preflight"] {
            assert!(route(app, &[&folder]).is_some(), "{app}");
            assert!(route(app, &[&drive]).is_none(), "{app}");
        }
        assert!(route("Fonts", &[&folder, &font]).is_some());
        assert!(route("Fonts", &[&folder, &image]).is_none());
        assert!(route("Photos", &[&folder, &image]).is_some());
        assert!(route("Photos", &[&image, &heic]).is_none());
        assert!(route("Rewind", &[&folder, &image]).is_none());
        assert!(route("Preflight", &[&folder, &make("index.htm")?]).is_none());
        assert!(route("Scanner", &[&heic; 48]).is_some());
        assert!(route("Scanner", &[&heic; 49]).is_none());
        assert!(route("Scanner", &[&folder]).is_none());
        assert!(route("Webcam", &[&image]).is_none());
        Ok(())
    }

    #[test]
    fn rechecks_version_selection_and_file_presence_before_launch() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("day & night.ics");
        fs::write(&path, b"")?;
        let mut items = [Item::open(dir.path())?, Item::open(&path)?];
        items[0].selected = false;
        assert!(prepare("Agenda", Version(1, 0, 0), &items).is_err());
        assert_eq!(
            prepare("Agenda", Version(1, 1, 0), &items)?,
            (Mode::Drop, vec![path.clone()])
        );
        assert_eq!(prepare("Shelf", Version(1, 0, 0), &items)?.0, Mode::Paths);
        fs::remove_file(path)?;
        assert!(prepare("Agenda", Version(1, 1, 0), &items).is_err());
        Ok(())
    }
}
