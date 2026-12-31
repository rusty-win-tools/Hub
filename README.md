<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Hub: Manage the Rusty Windows applications in one place"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Hub</h1>
<p align="center"><a href="#windows-downloads">Install Hub</a> &middot; <a href="#find-and-install-apps">Install apps</a> &middot; <a href="#microsoft-store-edition">Microsoft Store</a> &middot; <a href="#work-across-apps">Handoff</a> &middot; <a href="#build">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Hub/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Find, install and update Rusty apps from one Windows library. Search by name
or feature, pin the tools you use every day and pass files between them.
The catalog and its icons are built in. Hub starts without contacting GitHub.
The library lists 113 companion apps; Hub itself is updated separately.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Hub** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the ZIP to a folder and run `Hub.exe`. No setup is required.

The [latest release](https://github.com/rusty-win-tools/Hub/releases/latest) includes standalone executables and checksums.
To verify an MSI, ZIP or EXE, open PowerShell in your download folder and run
`Get-FileHash .\Hub-windows-x64.msi -Algorithm SHA256`, replacing the filename with yours.
Compare the hash with the entry for that filename in `SHA256SUMS.txt` from the same release.

## Find and install apps

Both the MSI and ZIP run the standalone edition. To use private releases,
install [GitHub CLI](https://cli.github.com/) and sign in to GitHub.com with
access to `rusty-win-tools`. Hub uses the CLI's sign-in and stores no token.

1. In **Apps**, choose **Rescan all** or press **F5**. Hub refreshes its
   local copies and checks the latest stable GitHub release for every app,
   even those not installed or hidden by a filter. This does not download
   any apps. You can also skip the scan and select **Install** in an app's
   details to look up just that app.
2. Search with **Ctrl+F** or choose a category. The neutral chip is the
   category. **Pinned**, **Installed** and **Update available** are separate
   labels. Right-click a row to pin it or check that release again.
3. Choose **Install** or **Update** on a row. Review the icon, version,
   download size, Windows architecture and source. Confirm to download the
   native EXE. Hub checks the size, SHA-256 digest, Windows product name,
   version and architecture before putting it in your library.
4. Double-click an installed app or choose **Open**. **Updates** puts newer
   versions first. Close the target app before updating or removing it.
   Hub does not downgrade apps or change the originals of imported files.

**Unavailable** means Hub could not find a usable release for your account
and processor. Check the details, sign-in and repository access, then retry.
An unpublished or unavailable app does not prevent installing other apps.
**Import EXE** accepts a trusted local copy offline. Product and version
checks do not authenticate a local file's publisher.

Hub manages `%LOCALAPPDATA%\Rusty\apps\<Name>\<Name>.exe`. **Remove**
deletes that executable and its Hub shortcut, not app data, Store packages
or separately installed MSI copies. Update Hub itself from its release page.

[Library preview](https://github.com/rusty-win-tools/Hub/blob/main/docs/images/library.png) · [Installation preview](https://github.com/rusty-win-tools/Hub/blob/main/docs/images/install.png) (example versions)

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

Drop files or folders onto Hub, or use **Handoff** to select up to 64 local
items. Check the items to open and search the suggested apps. Hub checks
the whole selection, including file types, folder support and batch limits.
Installed, compatible apps appear first. Close a running copy before choosing
**Open**. **Get**, **Update** or **Find** takes you to the app's details;
return to Handoff after installing.

For example, open a set of images in **Canvas** for product shots, a video
and one caption file in **Cut**, or a folder of invoices in **Recipes**.
The receiving app checks the contents. Opening files in **Relay** prepares
a transfer without sending anything. Clearing the list never deletes originals.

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

Under **Settings**, assign Ctrl+Alt+Shift plus a letter or digit to an installed
app. Shortcuts work while Hub is running and are unregistered on exit. If a
shortcut is already in use, choose a different key. Ctrl+B collapses the
sidebar. The standalone edition's appearance panel sets light/dark mode and rail width for the
next launch of compatible managed apps. Bar, Pulse and Hub have separate controls.

Hub stores pins and launch shortcuts in `%LOCALAPPDATA%\Hub\library.json`.
File handoff paths and GitHub release details stay in memory.

## WinUI 3 preview

The optional WinUI 3 interface uses a local Rust engine. It stores its own settings
and Worksets under `%LOCALAPPDATA%\Rusty\Hub.WinUI`. The release downloads
still use the original interface; some features and shortcuts differ.

From the repository root, with the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyHub.csproj -c Release -r win-x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `RustyHub.exe` in the build output. Keep `rusty-hub-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

## Build

Use stable Rust with rustfmt and Clippy, the Windows SDK, Visual Studio C++
desktop tools, and PowerShell 7. Run `.\release.ps1` for a native checked ZIP
and EXE in `dist`. For a cross-build, install the matching MSVC libraries
and Rust target and pass `-Architecture arm64` or `-Architecture x64`.
The `ui` crate ships in this repository. No adjacent checkout is required.

`cargo test --locked` runs offline tests. With GitHub CLI access to Relay,
`cargo test --locked install_import_and_remove_in_isolation -- --ignored`
also checks real release download and local import in temporary directories,
without executing the downloaded file.
To check local app builds instead, set `RUSTY_HUB_TEST_APPS` to a semicolon-separated
list of paths to named EXEs, then run `cargo test --locked import_named_builds_offline -- --ignored`.

CI runs on x64 and ARM64. Passing `main` builds publish a GitHub release.
[Microsoft Store packaging](store/README.md) is paused.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 8 SDK or newer:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks the packaged executable against the ZIP before writing
the MSI to `dist`.
