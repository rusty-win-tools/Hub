#[derive(Clone, Copy)]
pub struct Product {
    pub name: &'static str,
    pub title: &'static str,
    pub settings_dir: &'static str,
    pub detail: &'static str,
    pub group: &'static str,
    pub icon: &'static [u8],
}

impl Product {
    pub fn handoff_detail(self) -> &'static str {
        match self.name {
            "Battery" => "Open a Windows battery report (XML) or Battery export (JSON)",
            "Boot" => "Open startup events (XML) or a Boot export (JSON)",
            "Sleep" => "Open System sleep events (XML) or a Sleep export (JSON)",
            "Drift" => "Review a Drift snapshot before saving it to your library",
            "Migration" => "Review a Migration plan or WinGet export without installing apps",
            "Replay" => "Open an indexed AVI recorded by Replay",
            "Rewind" => "Review folders before tracking them. No snapshot is taken",
            "Photos" => "Compare pictures, including photos in subfolders",
            "Fonts" => "Preview local fonts without activating them",
            "Preflight" => "Check one document or project folder without changing files",
            "Webcam" => "Load a background without starting the camera",
            "Scanner" => "Import page images into a document, up to 48 pages or 120 MP",
            "Subtitle" => "Open subtitles, a Rusty Subtitle project or a media file",
            "Recipes" => "Add inputs for review without running a recipe",
            "Commander" => "Open folders in tabs and highlight files without running them",
            "Sync" => "Review a pair of folders before starting synchronization",
            "Fleet" => "Find repositories in folders and review them before trusting",
            "Fetch" => "Review shortcuts or text lists before adding links to the queue",
            "Grid" => "Open a table from a CSV, Excel or Parquet file",
            "Paper" => "Open a PDF for editing, forms, signatures or redaction",
            "Diagram" => "Open an editable diagram project",
            "Cinema" => "Add local media and SRT or VTT subtitles to a playlist",
            "Crash" => "Open a Rusty Crash report exported as JSON",
            "Print" => "Review PDFs and images, or import one CSV for address labels",
            "Wave" => "Load an audio file for waveform editing",
            "Origin" => "Review one picture to find its source or one folder to index",
            "Chorus" => "Load local music into a playlist without starting a shared room",
            "Jump" => "Review local folders or one Jump list before saving shortcuts",
            "Cue" => "Import copies of up to 12 text or Markdown scripts",
            "Crate" => "Review one JPEG, PNG or WebP photo or label image",
            "Floorplan" => "Preview one room design before importing a separate copy",
            "Chord" => "Review a Rusty Chord shortcut profile before importing it",
            "Deck" => "Review up to eight documents or screenshots to create study cards",
            "Books" => "Add EPUBs, PDFs and supported audio files to your reading library",
            "Inbox" => "Review one JSONL notification feed before importing local posts",
            "Island" => "Choose one file to copy, then review the destination before starting",
            "Savepoint" => "Review up to eight separate game save folders for a profile",
            "Studio" => "Open a stop-motion project or add JPEG, PNG or BMP frames",
            "Scrub" => "Inspect images, Office documents and PDFs before making clean copies",
            _ => self.detail,
        }
    }

    pub fn matches(self, query: &str) -> bool {
        self.matches_with(query, "")
    }

    pub fn handoff_matches(self, query: &str) -> bool {
        self.matches_with(query, self.handoff_detail())
    }

    fn matches_with(self, query: &str, extra: &str) -> bool {
        let text = format!(
            "Rusty {} {} {} {} {} {extra}",
            self.name,
            self.title,
            self.group,
            self.detail,
            self.keywords()
        )
        .to_lowercase();
        query
            .split_whitespace()
            .all(|word| text.contains(&word.to_lowercase()))
    }

    fn keywords(self) -> &'static str {
        match self.name {
            "PowerToys" => {
                "toolbox zones window tiling on top color picker ruler preview image resizer checksum registry hosts file tray ocr"
            }
            "Lens" | "Scanner" => "ocr photo document scan",
            "Photos" => "blur similar duplicate burst cull",
            "DevTools" | "Bench" => "json csv codecs base64 url formatter",
            "LogViewer" => "tail follow regex log file json",
            "Notes" | "MarkdownEditor" | "Writer" => "md markdown text editor",
            "Boot" => "startup duration delay performance",
            "Drift" => "drivers updates changes compare windows",
            "Battery" => "capacity charging health drain",
            "Sleep" | "Awake" => "power suspend idle wake",
            "Rewind" => "undo restore recover file history backup",
            "Captions" | "Subtitle" => "speech transcription translate srt vtt",
            "Webcam" => "camera effects framing filters",
            "Batch" | "Recipes" => "workflow automate automation rename files",
            "Relay" => {
                "lan wifi wi-fi share copy transfer qr phone browser apple iphone ipad ios android mac linux airdrop photos folders"
            }
            "Fit" => "reduce size shrink smaller compress pdf photo video attachment email limit",
            "ImageConverter" => "resize shrink compress pictures jpg jpeg png webp photos batch",
            "Delta" => "compare two folders compare files difference diff",
            "SpeedTest" => {
                "speed test wifi wi-fi internet upload download latency lan bandwidth coverage"
            }
            "Cut" | "Frame" => "subtitle video captions srt vtt",
            "FileCompressor" | "Unpack" => "zip archive compress",
            "Lock" => "file in use locked processes",
            "Pulse" => {
                "system cpu ram gpu memory disk network monitor slow computer pc performance"
            }
            "AiAgentSuite" | "AiAvatar" => "ai local model",
            "Tally" | "Ledger" | "Receipts" => "price money cost budget",
            "Commander" => "explorer manager dual pane folders copy move rename search",
            "Sync" => "continuous synchronization folder pair compare NAS drive network",
            "Fetch" => "downloads link url queue pause resume schedule browser extension",
            "Grid" => "spreadsheet data table xls xlsx csv parquet filter analysis",
            "Fleet" => {
                "git github repositories branches builds ci actions pipelines releases pull request"
            }
            "Wave" => "sound waveform editor noise reduction wav mp3 convert",
            "Crash" => "blue screen bsod crash dump minidump reliability failures",
            "Paper" => "pdf document forms fill sign signatures redaction redact ocr",
            "Print" => "printer queue jobs spooler booklet labels",
            "Bluetooth" => "wireless paired devices battery connection profiles",
            "Mirror" => "screen display stream casting share projection",
            "Uninstall" => "remove installed software programs leftovers history",
            "Patch" => "winget packages upgrade software updates",
            "Diagram" => "flowchart whiteboard architecture mind map connectors",
            "Cinema" => "video movies media playback subtitles playlist picture in picture pip",
            "Extend" => "second screen monitor ipad android laptop wireless desktop display wifi",
            "Origin" => "reverse image search picture cropped photo PDF slide presentation video",
            "Chorus" => "synchronized sound multiroom speakers audio listening party wifi playlist",
            "Jump" => "project favorites quick access file picker explorer shortcuts",
            "Director" => {
                "multi camera switcher live video production recording angles iphone android"
            }
            "Savepoint" => "game saves backup snapshot checkpoints recovery rollback players",
            "Cue" => "teleprompter speech following voice scrolling presenter webcam",
            "Forms" => "questionnaire survey poll feedback votes answers phone local",
            "Crate" => "home inventory boxes storage search print QR labels pictures",
            "Floorplan" => "room layout floor plan designer furniture dimensions measurements",
            "Arcade" => "gamepad multiplayer joystick phone controller buttons wifi",
            "Deck" => "flash cards spaced repetition study review learn memorize screenshot",
            "Chord" => "keyboard shortcut keys hotkeys visual layout practice rustychord",
            "Hearth" => {
                "family household shared dashboard wallboard shopping groceries tablet reminders"
            }
            "Studio" => "animation stop motion frame camera onion skin film rustystudio",
            "Glide" => "control multiple computers cursor keyboard mouse drag file transfer KVM",
            "Island" => "floating activity capsule widget downloads music timers transfers calls",
            "Cam" => "mobile camera iphone android wireless webcam mic microphone wifi",
            "Translate" => "translation language on screen overlay OCR app image",
            "Stitch" => "scrolling screenshot capture entire webpage conversation document long",
            "Scrub" => "strip remove EXIF location GPS author metadata private information history",
            "Expand" => "expand text expansion snippets abbreviations placeholders shortcuts",
            "Inbox" => "Windows notification center history reminders snooze daily digest summary",
            "Booth" => "event phone guest gallery slideshow wedding pictures QR upload",
            "Books" => "ebook EPUB PDF reader audiobook library highlights read aloud speech",
            "Spotlight" => "screen annotation magnify zoom highlight draw pointer presentation",
            "Focus" => "distraction website app blocker timer productivity schedule",
            _ => "",
        }
    }

    // Only link directly to published listings, not name reservations.
    pub fn store_id(self) -> Option<&'static str> {
        match self.name {
            "Clear" => Some("9P7B2RV38ZGX"),
            "Orbit" => Some("9P3R92J5B31C"),
            "Peek" => Some("9NNW0VW124XC"),
            "Pulse" => Some("9NR03NNJ4XMW"),
            "Relay" => Some("9PPNR2TW88CD"),
            _ => None,
        }
    }
}

macro_rules! app {
    ($name:literal, $detail:literal, $group:literal $(,)?) => {
        app!($name, $name, $detail, $group, $name)
    };
    ($name:literal, $title:literal, $detail:literal, $group:literal $(,)?) => {
        app!($name, $title, $detail, $group, concat!("Rusty\\", $name))
    };
    ($name:literal, $title:literal, $detail:literal, $group:literal, $dir:expr) => {
        Product {
            name: $name,
            title: $title,
            settings_dir: $dir,
            detail: $detail,
            group: $group,
            icon: include_bytes!(concat!("..\\assets\\", $name, ".png")),
        }
    };
}

pub const GROUPS: &[&str] = &[
    "All",
    "Files",
    "Creative",
    "System",
    "Workspace",
    "Developer",
    "Planning",
    "Finance",
    "Writing",
];
pub const APPS: &[Product] = &[
    app!(
        "Shelf",
        "Collect files, images and text across apps",
        "Files"
    ),
    app!(
        "Fit",
        "Compress images, PDFs and videos to a limit",
        "Files"
    ),
    app!(
        "Relay",
        "Share files with a PC or phone over local Wi-Fi",
        "Files"
    ),
    app!("Lock", "Identify apps holding a file open", "System"),
    app!("Lens", "Read screen text, tables and QR codes", "Creative"),
    app!("Mask", "Cover sensitive details in screenshots", "Creative"),
    app!(
        "Batch",
        "Rename, convert and organize files in bulk",
        "Files"
    ),
    app!("Canvas", "Edit images and annotate screenshots", "Creative"),
    app!("Unpack", "Browse and extract archives", "Files"),
    app!("Delta", "Compare folders, documents and images", "Files"),
    app!(
        "Eject",
        "Inspect and safely remove external drives",
        "System"
    ),
    app!(
        "Ghost",
        "Make and follow interactive walkthroughs",
        "Workspace"
    ),
    app!("Fork", "Try edits in a copy, then merge changes", "Files"),
    app!(
        "Signal",
        "Get notified when a screen region changes",
        "Workspace"
    ),
    app!(
        "Mosaic",
        "Arrange live regions from other windows",
        "Workspace"
    ),
    app!(
        "Stage",
        "Compose a separate window for presenting",
        "Workspace"
    ),
    app!(
        "Carbon",
        "Overlay handwritten revisions on a PDF",
        "Creative"
    ),
    app!("Atlas", "Find files on disconnected drives", "Files"),
    app!("Frame", "Search on-screen text in local videos", "Creative"),
    app!("Duo", "Draw together with two mice", "Creative"),
    app!(
        "Habitat",
        "Explore system activity as a live city",
        "System"
    ),
    app!(
        "Portal",
        "Use your phone as a local input device",
        "Workspace"
    ),
    app!(
        "Tomorrow",
        "Trigger reminders from a change in context",
        "Workspace"
    ),
    app!("Pulse", "Explore system performance and history", "System"),
    app!(
        "Recall",
        "Find clipboard items and saved snippets",
        "Workspace"
    ),
    app!(
        "Orbit",
        "Switch between windows and workspaces",
        "Workspace"
    ),
    app!("Clear", "Inspect disk usage and reclaim storage", "System"),
    app!("Flow", "Mix audio and choose playback devices", "System"),
    app!("Peek", "Preview files without opening an editor", "Files"),
    app!(
        "Tally",
        "Calculate recurring prices, tax and unit conversions",
        "Finance"
    ),
    app!("Dock", "Recall display and desk configurations", "System"),
    app!(
        "Route",
        "Choose a browser profile or file handler",
        "Workspace"
    ),
    app!(
        "Spec",
        "Measure screen spacing, colors and contrast",
        "Creative"
    ),
    app!(
        "Release",
        "Compare MSIX packages and application manifests",
        "Developer"
    ),
    app!("Link", "Connect files, web pages and notes", "Files"),
    app!(
        "Evidence",
        "Find and compare passages in documents",
        "Writing"
    ),
    app!(
        "Minutes",
        "Review decisions and actions in meeting transcripts",
        "Writing"
    ),
    app!("Forge", "Find slower steps in software builds", "Developer"),
    app!("Cut", "Edit video using a timed transcript", "Creative"),
    app!("Gesture", "Practice and assign mouse gestures", "Workspace"),
    app!("Invoke", "Find commands in application menus", "Workspace"),
    app!("Tray", "Group tray utilities by activity", "Workspace"),
    app!("Voice", "Dictate and review text locally", "Writing"),
    app!(
        "Crew",
        "Review coding jobs and overlapping changes",
        "Developer"
    ),
    app!(
        "Query",
        "Preview SQLite edits before applying them",
        "Developer"
    ),
    app!(
        "Agenda",
        "Schedule tasks around calendar events",
        "Planning"
    ),
    app!(
        "Hours",
        "Review time entries and prepare invoices",
        "Finance"
    ),
    app!(
        "Receipts",
        "Track purchases, warranties and refunds",
        "Finance"
    ),
    app!(
        "Ledger",
        "Find recurring charges in bank statements",
        "Finance"
    ),
    app!("Writer", "Assemble editions from shared writing", "Writing"),
    app!("Bench", "Inspect and format developer data", "Developer"),
    app!(
        "Zones",
        "Plan calls across time zones and clock changes",
        "Planning"
    ),
    app!("Outline", "Map ideas, dependencies and tasks", "Planning"),
    app!(
        "Reader",
        "Find new information across related articles",
        "Writing"
    ),
    app!(
        "Scenes",
        "Manage desktop backgrounds and appearance",
        "Creative"
    ),
    app!("Radio", "Listen to stations and podcasts", "Creative"),
    app!(
        "Keys",
        "Design typing sounds and visual feedback",
        "Creative"
    ),
    app!(
        "Council",
        "Compare answers and conflicting claims",
        "Writing"
    ),
    app!(
        "Pause",
        "Time rest reminders for natural breaks",
        "Planning"
    ),
    app!(
        "Privacy",
        "Choose which Windows telemetry and diagnostics to limit",
        "System"
    ),
    app!(
        "Bar",
        "Pin apps and switch windows on a modern taskbar",
        "Workspace"
    ),
    app!(
        "Network",
        "Check internet access, Wi-Fi and adapter health",
        "System"
    ),
    app!(
        "MarkdownEditor",
        "Markdown Editor",
        "Write, preview and export Markdown documents",
        "Writing"
    ),
    app!(
        "DevTools",
        "Dev Tools",
        "Format, convert and inspect developer data offline",
        "Developer"
    ),
    app!(
        "Notes",
        "Notes",
        "Organize and find local notes by topic",
        "Writing"
    ),
    app!(
        "SoundManager",
        "Sound Manager",
        "Adjust output devices and individual app volumes",
        "System"
    ),
    app!(
        "Awake",
        "Awake",
        "Keep the PC awake for a timer or a running app",
        "System"
    ),
    app!(
        "PowerToys",
        "Power Toys",
        "Arrange windows and work with files, images and text",
        "Workspace"
    ),
    app!(
        "LogViewer",
        "Log Viewer",
        "Follow and filter local log files",
        "Developer"
    ),
    app!(
        "LocalNetworkChatter",
        "Local Network Chatter",
        "Chat directly with a teammate on your LAN",
        "Workspace"
    ),
    app!(
        "LocalNetworkExplorer",
        "Local Network Explorer",
        "Browse mapped drives and shared folders",
        "Files"
    ),
    app!(
        "SpeedTest",
        "Speed Test",
        "Measure internet latency and transfer speeds",
        "System"
    ),
    app!(
        "AzUtilities",
        "Az Utilities",
        "Inspect Azure inventory exports and resource IDs",
        "Developer"
    ),
    app!(
        "AiAgentSuite",
        "AI Agent Suite",
        "Run assistant workflows with local models",
        "Developer"
    ),
    app!(
        "MouseFunny",
        "Mouse Funny",
        "Add pointer trails and visual effects",
        "Creative"
    ),
    app!(
        "FuzzyFinder",
        "Fuzzy Finder",
        "Find local files from a few letters of their path",
        "Files"
    ),
    app!(
        "Terminal",
        "Terminal",
        "Work with interactive Windows shells in tabs",
        "Developer"
    ),
    app!(
        "FileCompressor",
        "File Compressor",
        "Create and verify compressed archives",
        "Files"
    ),
    app!(
        "ImageConverter",
        "Image Converter",
        "Convert and resize batches of pictures",
        "Creative"
    ),
    app!(
        "VideoConverter",
        "Video Converter",
        "Transcode video for playback and sharing",
        "Creative"
    ),
    app!(
        "Timeline",
        "Timeline",
        "Map events and milestones on a timeline",
        "Planning"
    ),
    app!(
        "Clock",
        "Clock",
        "Set alarms and timers or run a stopwatch",
        "Planning"
    ),
    app!(
        "AiAvatar",
        "AI Avatar",
        "Design illustrated avatars with local AI",
        "Creative"
    ),
    app!(
        "Replay",
        "Replay",
        "Keep a rolling recording of a chosen window",
        "Creative"
    ),
    app!(
        "Rewind",
        "Rewind",
        "Browse folder history and recover earlier files",
        "Files"
    ),
    app!(
        "Drift",
        "Drift",
        "Compare Windows, application and driver snapshots",
        "System"
    ),
    app!(
        "Captions",
        "Captions",
        "Caption live audio and review transcripts",
        "Writing"
    ),
    app!(
        "Recipes",
        "Recipes",
        "Build visual workflows for batches of files",
        "Workspace"
    ),
    app!(
        "Battery",
        "Battery",
        "Track battery health, charging and overnight drain",
        "System"
    ),
    app!(
        "Boot",
        "Boot",
        "Inspect Windows startup timing and slowdowns",
        "System"
    ),
    app!(
        "Photos",
        "Photos",
        "Compare similar shots and keep the best photos",
        "Creative"
    ),
    app!(
        "Preflight",
        "Preflight",
        "Check offline files, fonts and presentation links",
        "Files"
    ),
    app!(
        "Webcam",
        "Webcam",
        "Frame and style live camera video",
        "Creative"
    ),
    app!(
        "Fonts",
        "Fonts",
        "Compare typefaces and temporarily load fonts",
        "Creative"
    ),
    app!(
        "Migration",
        "Migration",
        "Plan a move to another PC and transfer settings",
        "System"
    ),
    app!(
        "Subtitle",
        "Subtitle",
        "Create, edit and synchronize subtitles",
        "Creative"
    ),
    app!(
        "Scanner",
        "Scanner",
        "Correct perspective and scan documents to PDF",
        "Files"
    ),
    app!(
        "Sleep",
        "Sleep",
        "Investigate sleep blockers and wake events",
        "System"
    ),
    app!(
        "Commander",
        "Commander",
        "Browse and organize files in two panes",
        "Files"
    ),
    app!(
        "Sync",
        "Sync",
        "Keep folders in sync across PCs, drives and NAS",
        "Files"
    ),
    app!(
        "Fetch",
        "Fetch",
        "Queue, schedule and resume downloads",
        "Files"
    ),
    app!(
        "Grid",
        "Grid",
        "Analyze large CSV, Excel and Parquet tables",
        "Developer"
    ),
    app!(
        "Fleet",
        "Fleet",
        "Manage Git repositories, builds and releases",
        "Developer"
    ),
    app!(
        "Wave",
        "Wave",
        "Edit waveforms, reduce noise and convert audio",
        "Creative"
    ),
    app!(
        "Crash",
        "Crash",
        "Investigate crashes and Windows reliability",
        "System"
    ),
    app!(
        "Paper",
        "Paper",
        "Fill, sign, redact and edit PDFs with offline OCR",
        "Files"
    ),
    app!(
        "Print",
        "Print",
        "Manage printers, queues, booklets and labels",
        "System"
    ),
    app!(
        "Bluetooth",
        "Bluetooth",
        "Review paired devices, battery and profiles",
        "System"
    ),
    app!(
        "Mirror",
        "Mirror",
        "Mirror a screen and cast between devices",
        "Workspace"
    ),
    app!(
        "Uninstall",
        "Uninstall",
        "Review installed apps, history and leftovers",
        "System"
    ),
    app!(
        "Patch",
        "Patch",
        "Review and apply updates from package managers",
        "System"
    ),
    app!(
        "Diagram",
        "Diagram",
        "Draw flowcharts, mind maps and architecture boards",
        "Creative"
    ),
    app!(
        "Cinema",
        "Cinema",
        "Play local media, playlists and subtitles",
        "Creative"
    ),
    app!(
        "Extend",
        "Extend",
        "Use a tablet as an extra Windows display",
        "Workspace"
    ),
    app!(
        "Origin",
        "Origin",
        "Find the source of a screenshot or cropped image",
        "Files"
    ),
    app!(
        "Chorus",
        "Chorus",
        "Play music in sync on phones and PCs",
        "Creative"
    ),
    app!(
        "Jump",
        "Jump",
        "Switch folders in Open and Save dialogs",
        "Workspace"
    ),
    app!(
        "Director",
        "Director",
        "Switch and record live phone cameras",
        "Creative"
    ),
    app!(
        "Savepoint",
        "Savepoint",
        "Back up game saves and restore player profiles",
        "Files"
    ),
    app!(
        "Cue",
        "Cue",
        "Follow your script as you speak on camera",
        "Creative"
    ),
    app!(
        "Forms",
        "Forms",
        "Collect surveys and live polls with a QR code",
        "Planning"
    ),
    app!(
        "Crate",
        "Crate",
        "Find belongings with photos and QR labels",
        "Planning"
    ),
    app!(
        "Floorplan",
        "Floorplan",
        "Lay out rooms and furniture to scale",
        "Planning"
    ),
    app!(
        "Arcade",
        "Arcade",
        "Turn phones into multiplayer game controllers",
        "Workspace"
    ),
    app!(
        "Deck",
        "Deck",
        "Study documents and screenshots with flashcards",
        "Planning"
    ),
    app!(
        "Chord",
        "Chord",
        "Explore and practice keyboard shortcuts",
        "Workspace"
    ),
    app!(
        "Hearth",
        "Hearth",
        "Share a home calendar, chores and shopping lists",
        "Planning"
    ),
    app!(
        "Studio",
        "Studio",
        "Make stop-motion films one frame at a time",
        "Creative"
    ),
    app!(
        "Glide",
        "Glide",
        "Share one mouse and keyboard across PCs",
        "Workspace"
    ),
    app!(
        "Island",
        "Island",
        "Keep live activities in a floating widget",
        "Workspace"
    ),
    app!(
        "Cam",
        "Cam",
        "Use your phone as a webcam and microphone",
        "Creative"
    ),
    app!(
        "Translate",
        "Translate",
        "Translate text directly over a screen region",
        "Writing"
    ),
    app!(
        "Stitch",
        "Stitch",
        "Capture long pages as a single screenshot",
        "Creative"
    ),
    app!(
        "Scrub",
        "Scrub",
        "Remove private metadata from files before sharing",
        "Files"
    ),
    app!(
        "Expand",
        "Expand",
        "Turn typing shortcuts into reusable templates",
        "Writing"
    ),
    app!(
        "Inbox",
        "Inbox",
        "Search, group and snooze Windows notifications",
        "Workspace"
    ),
    app!(
        "Booth",
        "Booth",
        "Collect event photos in a shared live gallery",
        "Creative"
    ),
    app!(
        "Books",
        "Books",
        "Read EPUBs and PDFs and listen to audiobooks",
        "Writing"
    ),
    app!(
        "Spotlight",
        "Spotlight",
        "Draw, zoom and highlight during presentations",
        "Creative"
    ),
    app!(
        "Focus",
        "Focus",
        "Schedule distraction-free time for focused work",
        "Planning"
    ),
];

#[test]
fn handoff_search_combines_app_and_input_terms() {
    let migration = *APPS.iter().find(|p| p.name == "Migration").unwrap();
    assert!(migration.handoff_matches("WinGet system"));
    assert!(migration.handoff_matches("transfer settings"));
    assert!(!migration.handoff_matches("boot xml"));
    assert!(!migration.matches("WinGet"));
}

#[test]
fn find_app_by_display_name_repo_or_feature() {
    let app = *APPS
        .iter()
        .find(|app| app.name == "MarkdownEditor")
        .unwrap();
    assert!(app.matches("rusty markdown editor"));
    assert!(app.matches("markdowneditor"));
    assert!(app.matches("preview"));
    assert!(!app.matches("network"));
}

#[test]
fn task_search_matches_new_tools_across_names_categories_and_features() {
    for (name, query) in [
        ("Fleet", "Developer CI branches"),
        ("Paper", "PDF sign OCR"),
        ("Grid", "Excel parquet spreadsheet"),
        ("Fetch", "browser schedule resume"),
        ("Sync", "folder NAS"),
        ("Cinema", "subtitles pip"),
        ("Commander", "explorer dual pane"),
    ] {
        let product = APPS.iter().find(|a| a.name == name).unwrap();
        assert!(product.matches(query), "{query}");
    }
}

#[test]
fn cross_field_task_search_keeps_each_app_in_its_own_settings_folder() {
    let found = APPS
        .iter()
        .filter(|a| a.matches("RUSTY  startup   system"))
        .map(|a| a.name)
        .collect::<Vec<_>>();
    assert!(found.contains(&"Boot"));
    let mut directories = std::collections::HashSet::new();
    for &app in APPS {
        assert!(
            directories.insert(app.settings_dir.to_lowercase()),
            "{}",
            app.name
        );
        assert!(GROUPS[1..].contains(&app.group));
    }
}
