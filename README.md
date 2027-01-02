<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Hub: Manage the Rusty Windows applications in one place"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Hub</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Hub/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Hub/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Hub/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Hub/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install Hub</a> &middot; <a href="#find-and-install-apps">Install apps</a> &middot; <a href="#tools-and-workflows">Tools</a> &middot; <a href="#work-across-apps">Open With</a> &middot; <a href="#microsoft-store-edition">Microsoft Store</a> &middot; <a href="#build">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Hub/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Search for a task, drop files to find an app that can open them, or use a
built-in tool without installing anything. Rusty Hub brings 140 companion
apps together in one Windows library. The catalog, search and examples work
offline. Automatic updates are optional.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Hub** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Hub.exe`. Keep `rusty-hub-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Hub.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Hub-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Hub/releases/latest/download/SHA256SUMS.txt) from the same release.

## Home and Mini Hub

On **Home**, press **Ctrl+F** and try `compare folders`, `reduce PDF size`
or `test my Wi-Fi`. Try `use my phone as a webcam` for Cam, `second
monitor` for Extend or `scrolling screenshot` for Stitch. Use the arrow
keys and **Enter** to open a result.
Choose the information icon beside an app to see details without starting
an installation. **Show in Discover** lists all matching apps. Use the
**Back** button or **Alt+Left** to return to your search.

Choose interests to personalize suggestions, or select **Not now**.
Star an app or choose **Pin task to Home** in Tools to keep it in
**Favorites** and on Home. Press **Ctrl+K** for the compact **Mini Hub**
launcher. **Esc** returns to the full window.

Choose **Explore > Customize Home** to show, hide or reorder sections,
favorites and pinned tasks. **Feature of the day** highlights a different
app each day. Try **Surprise me**, find **App alternatives** by the name
of a tool you know, or use **Interactive playground** with sample data.
In Discover, press **Space** on a result for **Quick Look**, then choose
**Take a tour**. You can replay the **What's new tour** from Explore.

**Request a feature** and **Community voting** use
[GitHub Ideas](https://github.com/rusty-win-tools/Hub/discussions/categories/ideas).
Use a signed-in GitHub CLI to post or vote in Hub, or open Ideas in your
browser. Hub shows the account and asks before posting or changing a vote.

## Find and install apps

Both the MSI and ZIP run the standalone edition. To use private releases,
install [GitHub CLI](https://cli.github.com/) and sign in to GitHub.com with
access to `rusty-win-tools`. Hub uses the CLI's sign-in and stores no token.

1. In **Discover**, search by name, feature or file type, or choose a
   category. Select an app for details. **Try a sample** is available for
   supported tasks. **Preview & release notes** checks GitHub and can
   show Microsoft Store screenshots where available.
2. Choose **Install** and review the version, size, architecture and source.
   Before installing, Hub checks the download size, SHA-256 digest, product,
   version and architecture. **Run once** uses a temporary package instead.
   Close that app before exiting Hub. Its settings may remain.
3. Choose **Open** in Discover or **My Apps**. **Refresh library** looks
   for local copies, including MSI, Store and classic Hub installations.
   **Check releases** (**F5**) reviews the whole catalog on GitHub without
   installing anything.

### App bundles

Choose **App bundles** on Home or in Discover. Pick a collection such as
**Rusty Connect**, **Live production**, **Study and focus**, **Family and home**,
**Game night** or **Desktop shortcuts**. You can also search for a bundle
by name on Home. A catalog entry can precede its first published release.

**Super Bundle** includes every app in Hub's catalog. When a Hub update adds
apps, reopen Super Bundle to see them. Nothing installs automatically.
Installed apps, queued downloads and apps that need repair are skipped. Hidden apps start
unchecked and can be selected individually.

Search within a bundle by app, category or task. **Select shown** and
**Clear shown** affect only the filtered list. Choose **Check releases**
to review the selected apps, versions and total download size. Downloads
start only after **Confirm installation**.

Use the bell to **Follow** a bundle. Hub reports new additions when its
catalog changes, without installing them. The bundle menu lets you create
a collection, edit it or share the app list as JSON. Sharing an app list
does not include installers, files or account information.

To undo a bundle, find it in **Updates > Update history**, choose
**Undo bundle** and review the list. Only unchanged managed copies added
by that installation are eligible. Existing apps, later updates and
personal settings stay in place.

The **More options** menu in an app's details lets you compare it with
another app, or hide an app or category without uninstalling it. Choose
**Hidden** in Discover's library filter to show it again.

## My Apps and recovery

**My Apps > App Health Center** checks installed packages, required runtime
files and portable links. **Verify packages** checks file integrity.
Unexpected exits observed by Hub may indicate a crash or a cancellation.
**Usage & cleanup** shows launches from Hub and suggests older, unpinned
copies that haven't been opened here in 30 days. Select and review what
to remove. Hub never removes an app just because it appears in this list.

If you already have a portable copy, open **Discover**, select the app and
choose **Installation & recovery > Link portable copy**. Hub can open a
linked app without taking over its updates.

For an offline installation, put the original ZIP and `SHA256SUMS.txt` from
the same release in one folder. In **Installation & recovery**, choose
**Import ZIP or legacy EXE** and pick the ZIP, not the launcher inside.
Only import files you trust:
matching checksums and product information do not authenticate a publisher.

Hub keeps each app in `%LOCALAPPDATA%\Rusty\Hub.WinUI\Rusty\apps\<Name>`.
**Remove** deletes the managed copy and its Hub shortcut, not original
downloads, profiles, classic Hub copies, Store apps or MSI installations.
Keep personal files outside the package folder. Hub stops if a managed
WinUI file is changed or an extra file is present. **Repair** keeps the old
files in a recovery folder before replacing the package. To **Restore** a
previous version when one is available, close the app and turn off automatic
updates first.

## Updates and downloads

**Updates > Check updates** (**Ctrl+U**) checks apps managed by Hub.
**Update all** skips apps already in the queue. To change a scheduled
download, review the app individually. Cancelling keeps the original plan.
The **Installation planner** shows the download size, free space and
estimated space and time. Adjust the example connection speed or choose
**Schedule for later**. Hub must be running to start a scheduled download.
If you miss the time, it checks again the next time you open Hub.

During a reviewed installation or update, choose **Pause > Resume next
launch** to save the transfer and the rest of its batch. See **Scheduled
& interrupted** to resume or cancel it. Hub checks that the installed copy,
channel and approved release still match before continuing. If they have
changed, choose **Review**. Hub reuses saved bytes when the server supports
it and verifies the complete package before installation.

**Update history** searches the last 500 installation changes on this PC.
**What's new** loads recent public releases from GitHub. Use **Offline
packs** to save several Windows packages to a separate folder, then choose
**Install from a folder** on a PC with the same architecture. You can also
choose **Install offline pack** in an empty **My Apps** library. To review
only one missing app, use **Discover > From offline pack** on its page. Pick the
folder containing the app subfolders, not an individual ZIP. Use **Clear all**,
filter by task, and **Select shown** or tick individual apps. Totals include
selections outside the filter. Hub estimates space on the library drive using
unpacked sizes and the temporary package needed during each install. If space
is tight, select fewer apps. On Stable, preview versions start
unchecked. Selecting one does not change your usual update channel.
Keep each app's ZIP, checksums
and version file together. Only import packs you trust.

**Settings > Updates > Automatic updates** is off by default. When enabled, Hub checks
public releases now, at startup and every six hours while open. It waits for
managed apps to close, including tray apps, and installs verified updates
without another prompt. **Version lock** excludes selected apps from
automatic updates. Manual updates are still available.

- **Managed app channel** defaults to Stable. Beta includes newer previews.
  Switching back to Stable does not downgrade installed apps.
- **Intelligent updates** defers background downloads on metered connections,
  during presentations and when Windows reports a full-screen game.

### Updating Hub itself

Choose **Updates > Check Hub** for a manual check. Under **Settings > Updates**,
enable **Check for Hub updates** for a startup check and a check every six
hours while open. With **Update notifications** on, Hub announces each new
stable version in the app or tray. This does not download or install a package.

To download and install automatically, enable **Update Hub on exit** instead.
It includes the same scheduled checks. Both settings are separate from updates
for managed apps. Hub uses stable releases only.
You can cancel a staged update in **Updates** before exiting.

- **Installer:** Hub starts the verified MSI on exit.
- **Portable:** Keep Hub in its own folder. The setting applies to this
  copy only. Hub verifies the ZIP and stages the replacement before
  exiting. Extra files or folders stop the update. If the swap fails, Hub
  attempts to restore the previous copy. A successful update leaves no
  backup. You can also extract the latest ZIP into a new folder manually.

If you use the tray, choose **Exit Hub** to apply the update.

## Microsoft Store edition

Select an app and choose **Open Microsoft Store**. For entries without a
confirmed live listing, **Search Microsoft Store** searches by name instead.
Look for the publisher **Own Apps**. A search may return no matching app.
Choose **Store updates** to check for updates in Microsoft Store and use
Windows Settings for removal.

Choose **Rescan** after installing an app. Hub checks the current user's
registered Rusty packages, not portable copies. Use **Open**, launch
shortcuts or **Handoff** with an installed package. Each app controls its
own appearance. This edition never runs GitHub CLI, imports executables or
installs, replaces or removes other applications.

## Work across apps

Drop files or folders onto Hub, or use **Open With** to add or paste up to
64 local items. Check the items to open and search the suggested apps. Hub
checks the whole selection, including file types, folders and batch limits.
Choose **Open**, **Install & open** or **Update & open**. Review any
installation before proceeding. Hub keeps your selection.

With an empty list, select **PDF**, **Photo** or **Two folders** to explore
compatible apps. These examples only show details. With your own files,
use **Selection options** to copy files or clear the list, **Quick tools**
to work on them, or **Send to Shelf** to collect them.

### Examples of compatible files

For example, open a set of images in **Canvas** for product shots, a video
and one caption file in **Cut**, or a folder of invoices in **Recipes**.
The receiving app checks the contents. Opening files in **Relay** prepares
a transfer without sending anything. Clearing the list never deletes originals.

Choose one picture for **Origin** to look for a source, or one folder
to review for indexing. Send MP3, WAV, FLAC, M4A or Ogg tracks to **Chorus**
without starting a room. **Studio** accepts a `.rustystudio` project or
JPEG, PNG and BMP frames. **Scrub** queues supported images, Office files
and PDFs for inspection without changing originals. **Savepoint** accepts
up to eight separate, non-nested game save folders per profile.

Send a mix of EPUB, PDF, MP3, M4B, M4A, WAV or FLAC files to **Books**.
**Inbox** accepts one `.jsonl` notification feed for review. Choose a
single file for **Island** to prepare a copy without starting the transfer.
**Jump** reviews folders or one `.jump` list. **Deck** accepts up to eight
text, Markdown, TSV, DOCX, PPTX, PDF, PNG, JPEG or BMP files in one batch.
**Crate** accepts one JPEG, PNG or WebP photo or label image. **Chord**
reviews a single `.rustychord` shortcut profile before importing it.
Send up to 12 TXT, MD or Markdown scripts to **Cue**, or open one
`.floorplan` room design in **Floorplan** to preview and import a copy.

Send local folders to **Rewind** to review them before adding them, or one
project folder or modern Office, HTML or Markdown document to **Preflight**.
**Photos** and **Fonts** accept files and folders together; Photos includes
subfolders at startup. **Scanner** accepts up to 48 page images from Hub.
Choose one JPEG or PNG for a **Webcam** background, a Replay-recorded AVI for
**Replay**, or one subtitle, project or media file for **Subtitle**.

Open folders and highlight files in **Commander**, review a non-overlapping folder
pair in **Sync**, or search selected folders for repositories in **Fleet**.
For **Fetch**, select `.url` shortcuts or UTF-8 `.txt` link lists. Review the
links before queuing them. No handoff starts a sync, build or download.

**Grid** opens one CSV, TSV, Excel, OpenDocument spreadsheet or Parquet file.
Choose a PDF for **Paper**, a `.diagram` board for **Diagram**, or PDFs and
images for **Print**. Send a single CSV separately for address labels. Open
one audio file for editing in **Wave**, or send
local media together with SRT or VTT subtitles to **Cinema**. Supported
codecs depend on the app and the Windows installation.

For reports, choose one XML or JSON file for **Battery**, **Boot** or **Sleep**,
a **Drift** snapshot, a **Crash** JSON report, or a **Migration** plan or
WinGet export in JSON.
Hub filters by extension. Search for terms such as `WinGet` or `startup events`
to find the app that matches the report's contents.
Opening a plan does not install apps or apply settings.

## Tools and workflows

In **Tools**, make a QR code, convert units, pick a color, check a file's
SHA-256 checksum, create a ZIP or resize photos. Guided tasks open a companion
app for PDF compression, network measurements or cleanup. **Estimate download
time** uses example values, not a live speed test.

For **Photos for email**, try **Preview sample** without choosing a file.
Adjust the longest side and JPEG quality to see how the image and size change.
Then choose your own photos and an output folder. Hub saves copies, not
changes to the originals. You can pack them into a ZIP and open Windows
Share. Hub never sends a message for you.

Choose **Save workflow** to reuse settings with other files. **Open in apps**
can offer the same selection to up to six compatible apps. Hub asks before
opening the files. **Activity** in Tools or My Apps lets you repeat tasks;
links to output files last only for the current session.

In **Tools > Build workflow**, arrange up to 12 steps. For example,
resize photos, convert them to JPEG, then create a ZIP. Each built-in
step passes its output to the next and keeps the originals. An **Open
in app** step opens the current files. Select **Pause to choose edited
output files** to continue with files you save in that app.

### Desktop tools

Open **Settings > Desktop** to choose which tools to keep available.

- **Rusty Drop:** Drag files to the right edge target and drop to review
  suggested actions, or click the target to choose files.
- **Floating Toolbox:** Choose and arrange up to eight shortcuts above
  your other windows. Closing the toolbox turns it off.
- **Smart Clipboard:** Press **Ctrl+Shift+V** in Hub to get actions for
  copied files, an image, a link, a hex color or text. Hub reads the
  clipboard only when you ask.
- **Smart Folders:** Choose separate local input and output folders to
  resize new images, convert them to JPEG or make a ZIP per file. Rules
  run while Hub is open. Existing files and subfolders are ignored.
  Originals and earlier output copies are preserved.

## Spaces and Worksets

Use **Spaces** to group up to 16 apps. Customize a starter collection or
choose **Create space**. Saving a space does not install or launch anything.
Launch the space, arrange its windows and choose **Save layout**. Restore
minimized or maximized windows first. Some apps control their own positions.

Expand **Project Capsule** while editing a space to link local files and
folders. **Open capsule** lets you review the links, launch available apps
and restore their layout. It loads the items into **Open With** without
sending them to any app until you choose a destination.

Use **Worksets** (**Ctrl+Alt+J**) to save a sequence of Hub pages or search
the offline guide. Attaching inputs to a saved workset stores their local
paths in plain text, not their contents. Opening a step does not open files.

## Settings and shortcuts

Press **Ctrl+1** through **Ctrl+9** to switch pages, **Ctrl+B** to toggle the
sidebar and **Ctrl+O** to choose files. In **Settings > Shortcuts**, assign
Ctrl+Alt+Shift plus a letter or digit to a managed app. Shortcuts work while
Hub is running and are unregistered on exit.

**Desktop** has optional controls for the Mini Hub shortcut, tray icon,
sign-in and the **Rusty Tools** File Explorer menu. Turn off sign-in and
Explorer integration before moving a portable copy.

Under **General**, choose a theme and accent, change interests or turn off
recent activity. **Managed app appearance** applies a light or dark theme and sidebar
size on the next launch from Hub. These launches use a separate local profile
under `Hub.WinUI\ManagedProfiles`. **Reset profiles** switches back to the
usual data folders without deleting either profile. Bar, Pulse and Hub have
separate controls.

**Backup** exports your managed app list, favorites, shortcuts, custom
bundles, Home layout, toolbox buttons, spaces, workflows and appearance
to JSON. Review the setup before restoring it. Personal files, capsule and
workset paths, Smart Folders, history, portable links, desktop integration,
update settings and queued downloads are not transferred. Missing apps
require a separate review.

Hub stores workspace preferences and optional recent activity in `workspace.json`,
pins in `pins.json` and launch shortcuts in `library.json` under
`%LOCALAPPDATA%\Rusty\Hub.WinUI`. Turning off activity clears recent tasks,
launch counts, launch dates and exit reports, not update history or files.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Hub.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyHub.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Hub.exe` in the build output. Keep `rusty-hub-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build

Use stable Rust with rustfmt and Clippy, the Windows SDK, Visual Studio C++
desktop tools, and PowerShell 7. Run `.\release.ps1` for a checked WinUI ZIP
in `dist`. For a cross-build, install the matching MSVC libraries
and Rust target and pass `-Architecture arm64` or `-Architecture x64`.
The `ui` crate ships in this repository. No adjacent checkout is required.

`cargo test --locked` runs offline tests. To exercise a real upgrade in a
temporary library, set `RUSTY_HUB_LEGACY` to a classic `<Name>.exe` and
`RUSTY_HUB_ZIP` to a newer native ZIP for that app, with its checksums beside
it. Run `cargo test --locked --manifest-path .\winui\engine\Cargo.toml upgrade_and_remove_offline -- --ignored`.
To exercise portable replacement without changing a running Hub, set
`RUSTY_HUB_PORTABLE_ZIP` to the absolute path of a native Hub ZIP and
`RUSTY_HUB_PORTABLE_VERSION` to its numeric version. Run
`cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml verifies_and_replaces_a_full_portable_package -- --ignored`.

With GitHub CLI access to Relay,
`cargo test --locked install_import_and_remove_in_isolation -- --ignored`
checks real release downloads and launcher handling in temporary directories,
without executing the downloaded file.
To check local app builds instead, set `RUSTY_HUB_TEST_APPS` to a semicolon-separated
list of paths to named classic EXEs, then run `cargo test --locked import_named_builds_offline -- --ignored`.

[Microsoft Store packaging](store/README.md) is paused.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
