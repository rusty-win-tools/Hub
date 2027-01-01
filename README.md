<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Hub: Manage the Rusty Windows applications in one place"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Hub</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Hub/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Hub/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Hub/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Hub/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install Hub</a> &middot; <a href="#find-and-install-apps">Install apps</a> &middot; <a href="#microsoft-store-edition">Microsoft Store</a> &middot; <a href="#work-across-apps">Handoff</a> &middot; <a href="#build">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Hub/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Find, install and update Rusty apps from one Windows library. Search by name
or feature, pin the tools you use every day and pass files between them.
The catalog and its icons are built in. Hub starts offline unless you enable
automatic updates.
The library lists 113 companion apps; Hub itself is updated separately.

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

## Find and install apps

Both the MSI and ZIP run the standalone edition. To use private releases,
install [GitHub CLI](https://cli.github.com/) and sign in to GitHub.com with
access to `rusty-win-tools`. Hub uses the CLI's sign-in and stores no token.

1. In **Apps**, search with **Ctrl+F** or choose a category. Right-click a
   row to pin it or check its release. **Refresh library** reads local copies;
   **Rescan all** (**F5**) checks GitHub for every app without installing any.
2. Select an app and choose **Review install from GitHub**. Check the version,
   download size, architecture and source, then confirm. Hub prefers the
   native ZIP and checks the size, SHA-256 digest, product, version and
   architecture before installing it. Classic releases also support a
   standalone EXE.
3. Double-click a managed app or choose **Open**. Use **Check updates** to
   review newer versions together. Quit affected apps, including tray apps,
   before updating or removing them. Hub does not downgrade apps.

For an offline installation, put the original ZIP and `SHA256SUMS.txt` from
the same release in one folder. Select the app, choose **Import ZIP or legacy
EXE** and pick the ZIP, not the launcher inside. Only import files you trust:
matching checksums and product information do not authenticate a publisher.

Hub keeps each app in `%LOCALAPPDATA%\Rusty\Hub.WinUI\Rusty\apps\<Name>`.
**Remove** deletes the managed copy and its Hub shortcut, not original
downloads, profiles, classic Hub copies, Store apps or MSI installations.
Keep personal files outside the package folder. Hub stops if a managed
WinUI file is changed or an extra file is present. Update Hub itself from
its release page.

**Settings > Automatic updates** is off by default. When enabled, Hub checks
public releases now, at startup and every six hours while open. It installs
newer versions of managed apps, including imports, without another prompt.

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
sidebar. **Managed app appearance** applies a light or dark theme and sidebar
size on the next launch from Hub. These launches use a separate local profile
under `Hub.WinUI\ManagedProfiles`. **Reset profiles** switches back to the
usual data folders without deleting either profile. Bar, Pulse and Hub have
separate controls.

Hub stores pins in `pins.json` and launch shortcuts in `library.json` under
`%LOCALAPPDATA%\Rusty\Hub.WinUI`.
File handoff paths and GitHub release details stay in memory.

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
and publishes both formats and checksums only for the current approved PR
merge on `main`.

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
