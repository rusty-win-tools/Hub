#[derive(Clone, Copy)]
pub struct Product {
    pub name: &'static str,
    pub detail: &'static str,
    pub group: &'static str,
    pub icon: &'static [u8],
}

impl Product {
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
        Product {
            name: $name,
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
];
