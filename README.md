![Rusty Hub](docs/images/banner.svg)

# Rusty Hub

Find Rusty apps, pin the ones you use, and pass files between them. Hub is a
native Windows desktop app written in Rust. Other apps are separate and not
all catalog entries are available in every market.

**[Download Hub](https://github.com/rusty-win-tools/Hub/releases/latest)** ·
[Intel / AMD x64](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-x64.zip) ·
[Windows on Arm](https://github.com/rusty-win-tools/Hub/releases/latest/download/Hub-windows-arm64.zip)

Extract the ZIP and open `Hub.exe`. Access to a private release requires
signing in to GitHub with permission to read that repository.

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

## Add an app in the portable edition

1. Search **Apps** with Ctrl+F. Select a name for details, or right-click it
   to pin it to the top.
   Use the category filter to narrow the library. For example, **Developer**
   includes Release, Forge, Crew, Query and Bench. **Finance** includes Tally,
   Hours, Receipts and Ledger. **System** includes Privacy and Network;
   **Workspace** includes Bar. A catalog entry does not mean the application
   is installed or has a published release. Names, categories and icons are
   bundled with Hub; browsing never needs a GitHub connection.
2. Choose **Check GitHub**. Hub uses the signed-in [GitHub CLI](https://cli.github.com/)
   to read the latest stable release from `rusty-win-tools`. Choose **Install**
   and confirm the version. Hub downloads only the EXE for this PC, checks
   its size and SHA-256 against the release digest and reads its Windows
   product name, version and CPU architecture before replacing a managed copy.
3. Alternatively, choose **Import EXE** to install a trusted local copy.
   This works offline. Product and version checks help catch a wrong file;
   they do not authenticate the publisher of a local download.
4. Double-click an installed app or choose **Open**. **Check installed** checks
   for new versions; review each one under **Updates**. Close the target app
   before updating or removing it. Hub will not downgrade a managed app.

Hub manages `%LOCALAPPDATA%\Rusty\apps\<Name>\<Name>.exe`. It never uninstalls
a Store app or changes the original EXE you imported. **Remove** takes out
the managed executable and its Hub shortcut, not your app data. Update Hub
itself from its release page.

## Work across apps

Drop files onto Hub or use **Handoff**. Open a batch in **Shelf** to collect
more items, **Fit** to make upload-sized copies, or **Relay** to prepare a
transfer. Choose the outputs you want to send in Relay. Opening the files
does not send them. Clearing the handoff list never deletes originals.

Under **Settings**, assign Ctrl+Alt+Shift plus a letter or digit to an installed
app. Shortcuts work while Hub is running and are unregistered on exit. If a
shortcut is already in use, choose a different key. Ctrl+B collapses the
sidebar. The portable edition's appearance panel sets light/dark mode and rail width for the
next launch of compatible managed apps; Pulse and Hub have separate controls.

Hub stores pins and launch shortcuts in `%LOCALAPPDATA%\Hub\library.json`.
File handoff paths stay in memory. The portable edition checks GitHub releases
and downloads only on request using GitHub CLI's existing sign-in. Hub stores
no GitHub tokens.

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
[Microsoft Store packaging](store/README.md) is separate.
