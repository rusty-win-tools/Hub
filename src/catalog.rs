#[derive(Clone, Copy)]
pub struct Product {
    pub name: &'static str,
    pub detail: &'static str,
    pub group: &'static str,
    pub icon: &'static str,
}

const fn app(
    name: &'static str,
    detail: &'static str,
    group: &'static str,
    icon: &'static str,
) -> Product {
    Product {
        name,
        detail,
        group,
        icon,
    }
}

pub const GROUPS: [&str; 5] = ["All", "Files", "Creative", "System", "Workspace"];
pub const APPS: &[Product] = &[
    app(
        "Shelf",
        "Collect files, images and text across apps",
        "Files",
        "\u{e8b7}",
    ),
    app(
        "Fit",
        "Compress images, PDFs and videos to a limit",
        "Files",
        "\u{e740}",
    ),
    app(
        "Relay",
        "Send files directly between devices",
        "Files",
        "\u{e724}",
    ),
    app(
        "Lock",
        "Identify apps holding a file open",
        "System",
        "\u{e72e}",
    ),
    app(
        "Lens",
        "Read screen text, tables and QR codes",
        "Creative",
        "\u{e721}",
    ),
    app(
        "Mask",
        "Cover sensitive details in screenshots",
        "Creative",
        "\u{e72e}",
    ),
    app(
        "Batch",
        "Rename, convert and organize files in bulk",
        "Files",
        "\u{e8c8}",
    ),
    app(
        "Canvas",
        "Edit images and annotate screenshots",
        "Creative",
        "\u{e790}",
    ),
    app("Unpack", "Browse and extract archives", "Files", "\u{e8b8}"),
    app(
        "Delta",
        "Compare folders, documents and images",
        "Files",
        "\u{e8ab}",
    ),
    app(
        "Eject",
        "Inspect and safely remove external drives",
        "System",
        "\u{e898}",
    ),
    app(
        "Ghost",
        "Make and follow interactive walkthroughs",
        "Workspace",
        "\u{e8b2}",
    ),
    app(
        "Fork",
        "Try edits in a copy, then merge changes",
        "Files",
        "\u{e8a5}",
    ),
    app(
        "Signal",
        "Get notified when a screen region changes",
        "Workspace",
        "\u{ea8f}",
    ),
    app(
        "Mosaic",
        "Arrange live regions from other windows",
        "Workspace",
        "\u{e80a}",
    ),
    app(
        "Stage",
        "Compose a separate window for presenting",
        "Workspace",
        "\u{e7f4}",
    ),
    app(
        "Carbon",
        "Overlay handwritten revisions on a PDF",
        "Creative",
        "\u{edfb}",
    ),
    app(
        "Atlas",
        "Find files on disconnected drives",
        "Files",
        "\u{e81e}",
    ),
    app(
        "Frame",
        "Search on-screen text in local videos",
        "Creative",
        "\u{e714}",
    ),
    app("Duo", "Draw together with two mice", "Creative", "\u{e716}"),
    app(
        "Habitat",
        "Explore system activity as a live city",
        "System",
        "\u{ec06}",
    ),
    app(
        "Portal",
        "Use your phone as a local input device",
        "Workspace",
        "\u{e8ea}",
    ),
    app(
        "Tomorrow",
        "Trigger reminders from a change in context",
        "Workspace",
        "\u{e823}",
    ),
    app(
        "Pulse",
        "Explore system performance and history",
        "System",
        "\u{e9d9}",
    ),
    app(
        "Recall",
        "Find clipboard items and saved snippets",
        "Workspace",
        "\u{e77f}",
    ),
    app(
        "Orbit",
        "Switch between windows and workspaces",
        "Workspace",
        "\u{e7c4}",
    ),
    app(
        "Clear",
        "Inspect disk usage and reclaim storage",
        "System",
        "\u{eda2}",
    ),
    app(
        "Flow",
        "Mix audio and choose playback devices",
        "System",
        "\u{e767}",
    ),
    app(
        "Peek",
        "Preview files without opening an editor",
        "Files",
        "\u{e890}",
    ),
];
