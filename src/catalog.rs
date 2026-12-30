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
            "Relay" => "lan share copy transfer",
            "Cut" | "Frame" => "subtitle video captions srt vtt",
            "FileCompressor" | "Unpack" => "zip archive compress",
            "Lock" => "file in use locked processes",
            "Pulse" => "system cpu ram gpu memory disk network monitor",
            "AiAgentSuite" | "AiAvatar" => "ai local model",
            "Tally" | "Ledger" | "Receipts" => "price money cost budget",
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
    app!("Relay", "Send files directly between devices", "Files"),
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
