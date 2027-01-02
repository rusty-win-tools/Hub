use super::local_item;
use anyhow::{Context, Result, bail, ensure};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use image::{DynamicImage, ImageFormat, ImageReader, Rgb, RgbImage, codecs::jpeg::JpegEncoder};
use qrcode::{Color, QrCode};
use rusty_hub_engine::handoff;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    fs::File,
    io::{self, Cursor, Read, Write},
    path::{Path, PathBuf},
};
use zip::{ZipWriter, write::SimpleFileOptions};

const MAX_INPUT: u64 = 512 * 1024 * 1024;

pub(super) fn examples() -> Vec<Value> {
    const EXAMPLES: &[(&str, &[&str])] = &[
        ("PDF", &["report.pdf"]),
        ("Photo", &["photo.jpg"]),
        ("Two folders", &["left", "right"]),
        ("Jump folder list", &["work.jump"]),
        ("Shortcut profile", &["editor.rustychord"]),
        ("Room design", &["office.floorplan"]),
        ("Video and subtitles", &["clip.mp4", "subtitles.srt"]),
        ("ZIP archive", &["files.zip"]),
        ("Spreadsheet", &["sales.csv"]),
        ("Text file", &["notes.txt"]),
        ("Folder", &["project"]),
        ("Video", &["clip.mp4"]),
        ("Subtitles", &["subtitles.srt"]),
        ("Recording", &["replay.avi"]),
        ("Audio", &["audio.wav"]),
        ("Playlist", &["track1.mp3", "track2.flac"]),
        ("Book and audiobook", &["book.epub", "narration.m4b"]),
        ("Notification feed", &["notifications.jsonl"]),
        ("Office and PDF", &["slides.pptx", "report.pdf"]),
        ("Animation frames", &["scene1.png", "scene2.jpg"]),
        ("Markdown", &["notes.md"]),
        ("JSON report", &["report.json"]),
        ("Calendar", &["event.ics"]),
        ("Diagram", &["project.diagram"]),
        ("Outline", &["project.outline"]),
        ("SQLite database", &["data.sqlite"]),
        ("Ghost project", &["project.ghost"]),
    ];
    EXAMPLES
        .iter()
        .map(|(label, files)| {
            let extension = files[0].find('.').map_or("", |i| &files[0][i..]);
            json!({"label":label, "extension":extension, "count":files.len(),
                "apps":handoff::sample_targets(files)})
        })
        .collect()
}

pub(super) fn sample_routes(request: &Value) -> Result<Value> {
    let (name, count) = match request["output"].as_str() {
        Some("zip") => ("files.zip", 1),
        Some("resize" | "jpeg") => {
            let count = request["count"]
                .as_u64()
                .filter(|n| (1..=64).contains(n))
                .context("Choose 1–64 files")?;
            let name = if request["output"] == "resize" {
                "photo.png"
            } else {
                "photo.jpg"
            };
            (name, usize::try_from(count)?)
        }
        _ => bail!("Unknown output format"),
    };
    Ok(json!(handoff::sample_targets(&vec![name; count])))
}

fn sample() -> DynamicImage {
    DynamicImage::ImageRgb8(RgbImage::from_fn(1200, 800, |x, y| {
        let sky = Rgb([(45 + y / 5) as u8, (70 + x / 10) as u8, 205]);
        if (x as i32 - 864).pow(2) + (y as i32 - 246).pow(2) < 126 * 126 {
            Rgb([255, 210, 132])
        } else if y > 370 + x.abs_diff(320) / 3 {
            Rgb([39, 65, 102])
        } else if y > 460 + x.abs_diff(880) / 4 {
            Rgb([77, 89, 147])
        } else {
            sky
        }
    }))
}

fn qr(text: &str) -> Result<DynamicImage> {
    ensure!(
        !text.trim().is_empty() && text.len() <= 1600,
        "Enter up to 1,600 bytes of text."
    );
    let code = QrCode::new(text.as_bytes()).context("This text is too long for a QR code")?;
    let modules = code.width() as u32 + 8;
    let scale = 640 / modules;
    let pixels = modules * scale;
    let image = image::GrayImage::from_fn(pixels, pixels, |x, y| {
        let (x, y) = (x / scale, y / scale);
        let inside = (4..modules - 4).contains(&x) && (4..modules - 4).contains(&y);
        let dark = inside && code[((x - 4) as usize, (y - 4) as usize)] == Color::Dark;
        image::Luma([if dark { 0 } else { 255 }])
    });
    Ok(DynamicImage::ImageLuma8(image))
}

fn png(image: &DynamicImage) -> Result<Vec<u8>> {
    let mut bytes = Cursor::new(Vec::new());
    image.write_to(&mut bytes, ImageFormat::Png)?;
    Ok(bytes.into_inner())
}

fn photo(path: &Path) -> Result<DynamicImage> {
    use image::ImageDecoder;
    let reader = ImageReader::open(path)?.with_guessed_format()?;
    let mut decoder = reader
        .into_decoder()
        .context("Choose a JPEG, PNG, BMP or WebP image")?;
    let (width, height) = decoder.dimensions();
    ensure!(
        width > 0
            && height > 0
            && u64::from(width) * u64::from(height) <= 48_000_000
            && decoder.total_bytes() <= 192 * 1024 * 1024,
        "Choose an image up to 48 megapixels"
    );
    let orientation = decoder.orientation()?;
    let mut image = DynamicImage::from_decoder(decoder)?;
    image.apply_orientation(orientation);
    Ok(image)
}

fn zip_files(paths: &[PathBuf], output: &Path) -> Result<()> {
    let mut zip = ZipWriter::new(File::create_new(output)?);
    let mut remaining = MAX_INPUT;
    for (index, path) in paths.iter().enumerate() {
        let name = path
            .file_name()
            .and_then(|s| s.to_str())
            .context("Missing filename")?;
        zip.start_file(
            format!("{:02}-{name}", index + 1),
            SimpleFileOptions::default(),
        )?;
        let file = File::open(path)?;
        let copied = io::copy(&mut file.take(remaining + 1), &mut zip)?;
        remaining = remaining
            .checked_sub(copied)
            .context("The files exceed 512 MiB")?;
    }
    zip.finish()?.sync_all()?;
    Ok(())
}

fn publish_watched(staged: &Path, source: &Path, task: &str) -> Result<PathBuf> {
    let folder = staged
        .parent()
        .and_then(Path::parent)
        .context("Missing output folder")?;
    let stem: String = source
        .file_stem()
        .and_then(|s| s.to_str())
        .context("Missing source name")?
        .chars()
        .take(80)
        .collect();
    let (label, extension) = match task {
        "resize" => ("resized", "png"),
        "jpeg" => ("compressed", "jpg"),
        "zip" => ("archive", "zip"),
        _ => bail!("Unsupported Smart Folder action"),
    };
    let mut file = tempfile::TempPath::try_from_path(staged)?;
    for index in 1..=1000 {
        let suffix = if index == 1 {
            String::new()
        } else {
            format!(" ({index})")
        };
        let target = folder.join(format!("{stem} - {label}{suffix}.{extension}"));
        match file.persist_noclobber(&target) {
            Ok(()) => return Ok(target),
            Err(e) if e.error.kind() == io::ErrorKind::AlreadyExists => file = e.path,
            Err(e) => return Err(e.error.into()),
        }
    }
    bail!("Too many copies of this file in the output folder")
}

pub(super) fn run(request: &Value) -> Result<Value> {
    let task = request["task"].as_str().context("Choose a quick action")?;
    let demo = request["sample"] == true;
    let paths: Vec<PathBuf> = match request.get("paths") {
        Some(paths) => serde_json::from_value(paths.clone())?,
        None => Vec::new(),
    };
    ensure!(
        paths.len() <= 64 && (task == "qr" || demo || !paths.is_empty()),
        "Choose up to 64 files."
    );
    ensure!(
        !demo || paths.is_empty(),
        "Samples and personal files cannot be mixed."
    );
    ensure!(
        !demo || request["folder"].is_null(),
        "Samples are preview only. Choose your own files to save a copy."
    );
    let watched = if request["watched"] == true {
        ensure!(
            paths.len() == 1
                && matches!(task, "resize" | "jpeg" | "zip")
                && request["folder"].is_string()
                && request["zip"] != true,
            "Choose a single file and an output folder for this rule"
        );
        Some(paths[0].clone())
    } else {
        None
    };
    let mut total = 0;
    for path in &paths {
        local_item(path)?;
        let info = path.metadata()?;
        ensure!(
            info.is_file() && info.len() <= MAX_INPUT - total,
            "Choose files up to 512 MiB in total."
        );
        total += info.len();
    }
    if task == "checksum" {
        let mut digest = Sha256::new();
        if demo {
            digest.update(b"Rusty Hub sample\n");
        } else {
            ensure!(paths.len() == 1, "Choose one file to check.");
            let n = io::copy(&mut File::open(&paths[0])?.take(total + 1), &mut digest)?;
            ensure!(n == total, "The file changed. Check it again.");
        }
        return Ok(json!({"text":format!("{:x}", digest.finalize())}));
    }
    let output = if let Some(folder) = request["folder"].as_str() {
        let destination = local_item(Path::new(folder))?.path;
        ensure!(
            destination.is_dir() && request["approved"] == true,
            "Choose an output folder first."
        );
        Some(
            tempfile::Builder::new()
                .prefix("Rusty-")
                .tempdir_in(destination)?,
        )
    } else {
        None
    };
    let mut results = Vec::new();
    let mut preview = Value::Null;
    let mut summary = String::new();
    if task == "zip" {
        ensure!(!demo, "Choose local files to archive.");
        results = paths;
    } else {
        let longest = request["width"].as_u64().unwrap_or(1080);
        let quality = request["quality"].as_u64().unwrap_or(82);
        ensure!(
            (32..=8192).contains(&longest) && (10..=100).contains(&quality),
            "Check the image size and quality."
        );
        let synthetic = demo || task == "qr";
        let sources = paths.iter().map(Some).chain(synthetic.then_some(None));
        for (i, source) in sources.enumerate() {
            let (image, name) = match task {
                "qr" => (
                    qr(request["text"].as_str().unwrap_or_default())?,
                    "QR.png".to_owned(),
                ),
                "resize" | "jpeg" => {
                    let original = match source {
                        Some(path) => photo(path)?,
                        None => sample(),
                    };
                    let scaled = if original.width().max(original.height()) > longest as u32 {
                        original.thumbnail(longest as u32, longest as u32)
                    } else {
                        original
                    };
                    let ext = if task == "jpeg" { "jpg" } else { "png" };
                    (scaled, format!("Image-{:02}.{ext}", i + 1))
                }
                _ => bail!("Unknown quick action"),
            };
            let mut bytes = Vec::new();
            if task == "jpeg" {
                JpegEncoder::new_with_quality(&mut bytes, quality as u8)
                    .encode_image(&image.to_rgb8())?;
            } else {
                bytes = png(&image)?;
            }
            if i == 0 {
                let thumb = if task == "qr" {
                    bytes.clone()
                } else if task == "jpeg" {
                    png(
                        &image::load_from_memory_with_format(&bytes, ImageFormat::Jpeg)?
                            .thumbnail(440, 300),
                    )?
                } else {
                    png(&image.thumbnail(440, 300))?
                };
                preview = json!(STANDARD.encode(thumb));
                summary = format!(
                    "{} x {}  ·  {} bytes",
                    image.width(),
                    image.height(),
                    bytes.len()
                );
            }
            let Some(dir) = &output else { break };
            let path = dir.path().join(name);
            File::create_new(&path)?.write_all(&bytes)?;
            results.push(path);
        }
    }
    if let Some(dir) = output {
        if task == "zip" || request["zip"] == true {
            let archive = dir.path().join("Files.zip");
            zip_files(&results, &archive)?;
            if task != "zip" {
                for path in &results {
                    std::fs::remove_file(path)?;
                }
            }
            results = vec![archive];
        }
        if let Some(source) = watched {
            results[0] = publish_watched(&results[0], &source, task)?;
        } else {
            let _ = dir.keep();
        }
    } else {
        ensure!(task != "zip", "Choose a destination for the archive.");
    }
    Ok(json!({"text":summary, "preview":preview, "outputs":results}))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    #[test]
    fn example_routes_respect_file_types_and_whole_selections() {
        let examples = examples();
        let accepts = |label, app| {
            let sample = examples.iter().find(|s| s["label"] == label).unwrap();
            sample["apps"].as_array().unwrap().contains(&json!(app))
        };
        assert!(accepts("PDF", "Fit") && accepts("PDF", "Paper"));
        assert!(!accepts("Photo", "Paper"));
        assert!(accepts("Two folders", "Delta") && !accepts("Folder", "Delta"));
        assert!(accepts("Two folders", "Jump") && accepts("Jump folder list", "Jump"));
        assert!(!handoff::sample_targets(&["Projects", "work.jump"]).contains(&"Jump"));
        assert!(accepts("Photo", "Crate") && !accepts("Animation frames", "Crate"));
        assert!(!handoff::sample_targets(&["scan.bmp"]).contains(&"Crate"));
        assert!(accepts("Shortcut profile", "Chord") && !accepts("JSON report", "Chord"));
        assert!(!handoff::sample_targets(&["a.rustychord", "b.rustychord"]).contains(&"Chord"));
        assert!(accepts("Room design", "Floorplan") && !accepts("Diagram", "Floorplan"));
        assert!(accepts("Markdown", "Cue") && !accepts("PDF", "Cue"));
        assert!(handoff::sample_targets(&["script.txt"; 12]).contains(&"Cue"));
        assert!(!handoff::sample_targets(&["script.txt"; 13]).contains(&"Cue"));
        assert!(accepts("Office and PDF", "Deck") && !accepts("Book and audiobook", "Deck"));
        assert!(accepts("Video and subtitles", "Cut") && !accepts("Video and subtitles", "Fit"));
        assert!(accepts("Calendar", "Agenda"));
        assert!(accepts("Playlist", "Chorus") && !accepts("Video", "Chorus"));
        assert!(accepts("Book and audiobook", "Books") && !accepts("Office and PDF", "Books"));
        assert!(accepts("Notification feed", "Inbox") && !accepts("JSON report", "Inbox"));
        assert!(!handoff::sample_targets(&["one.jsonl", "two.jsonl"]).contains(&"Inbox"));
        assert!(accepts("PDF", "Island") && !accepts("Folder", "Island"));
        assert!(!accepts("Animation frames", "Island"));
        assert!(accepts("Photo", "Origin") && !accepts("Animation frames", "Origin"));
        assert!(accepts("Animation frames", "Studio") && !accepts("Office and PDF", "Studio"));
        assert!(accepts("Office and PDF", "Scrub") && !accepts("Playlist", "Scrub"));
        assert!(accepts("Two folders", "Savepoint") && !accepts("Photo", "Savepoint"));
        assert!(
            !handoff::sample_targets(&[r"Game\Saves", r"game\saves\Profile"])
                .contains(&"Savepoint")
        );
        assert!(!handoff::sample_targets(&["shot.png", "song.wav"]).contains(&"Scrub"));
    }

    #[test]
    fn workflow_recipients_match_the_output_type_and_count() -> Result<()> {
        let routes = |request| -> Result<Vec<String>> {
            Ok(serde_json::from_value(sample_routes(&request)?)?)
        };
        let image = routes(json!({"output":"resize","count":1}))?;
        let photos = routes(json!({"output":"jpeg","count":3}))?;
        let archived = routes(json!({"output":"zip","count":3}))?;
        for count in [8, 9] {
            let batch = routes(json!({"output":"resize","count":count}))?;
            assert_eq!(batch.iter().any(|id| id == "Deck"), count == 8);
        }
        assert!(image.iter().any(|id| id == "Mask"));
        assert!(!photos.iter().any(|id| id == "Mask" || id == "Unpack"));
        assert!(photos.iter().any(|id| id == "ImageConverter"));
        assert!(archived.iter().any(|id| id == "Unpack"));
        assert!(!archived.iter().any(|id| id == "ImageConverter"));
        assert!(routes(json!({"output":"jpeg","count":65})).is_err());
        Ok(())
    }

    #[test]
    fn watched_files_have_recognizable_names_and_never_overwrite_earlier_copies() -> Result<()> {
        let dir = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let input = dir.path().join("Family photo.png");
        fs::write(&input, png(&sample())?)?;
        let earlier = dir.path().join("Family photo - resized.png");
        fs::write(&earlier, b"existing")?;
        let request = json!({"task":"resize","paths":[input],"width":480,"folder":dir.path(),
            "approved":true,"watched":true});
        let path = dir.path().join("Family photo - resized (2).png");
        assert_eq!(run(&request)?["outputs"], json!([path]));
        assert_eq!(image::image_dimensions(path)?, (480, 320));
        assert_eq!(fs::read(earlier)?, b"existing");
        assert_eq!(image::image_dimensions(input)?, (1200, 800));
        assert_eq!(fs::read_dir(dir.path())?.count(), 3);
        Ok(())
    }

    #[test]
    fn photo_workflow_resizes_compresses_archives_and_leaves_original_alone() -> Result<()> {
        let dir = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let input = dir.path().join("Image-01.jpg");
        let old = png(&sample())?;
        fs::write(&input, &old)?;
        let mut request =
            json!({"task":"jpeg","paths":[input],"width":300,"zip":true,"folder":dir.path()});
        assert!(run(&request).is_err());
        request["approved"] = true.into();
        let response = run(&request)?;
        let mut archive =
            zip::ZipArchive::new(File::open(response["outputs"][0].as_str().unwrap())?)?;
        let mut bytes = Vec::new();
        archive.by_index(0)?.read_to_end(&mut bytes)?;
        let scaled = image::load_from_memory_with_format(&bytes, ImageFormat::Jpeg)?;
        assert_eq!((scaled.width(), scaled.height()), (300, 200));
        assert_eq!(fs::read(input)?, old);
        Ok(())
    }

    #[test]
    fn sample_and_qr_previews_are_offline_and_do_not_write_files() -> Result<()> {
        for request in [
            json!({"task":"resize","sample":true}),
            json!({"task":"qr","text":"local"}),
        ] {
            let response = run(&request)?;
            let bytes = STANDARD.decode(response["preview"].as_str().unwrap())?;
            assert!(image::load_from_memory(&bytes).is_ok());
            assert_eq!(response["outputs"], json!([]));
        }
        assert!(run(&json!({"task":"qr","text":""})).is_err());
        Ok(())
    }

    #[test]
    fn samples_cannot_be_saved_even_with_an_approved_folder() -> Result<()> {
        let dir = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let request = json!({
            "task":"jpeg", "sample":true, "folder":dir.path(), "approved":true, "zip":true
        });
        assert!(run(&request).is_err());
        assert_eq!(fs::read_dir(dir.path())?.count(), 0);
        Ok(())
    }
}
