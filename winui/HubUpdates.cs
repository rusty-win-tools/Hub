using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RustyPreview;

internal sealed record HubInstaller(string Path, long Size, string Digest, string Version)
{
    internal bool Portable => Path.EndsWith(".zip", StringComparison.Ordinal);
    internal static string ProfileFolder => System.IO.Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? throw new IOException("Local app data is unavailable."),
        "Rusty", "Hub.WinUI");
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabase(string path, nint mode, out uint database);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenView(uint database, string query, out uint view);
    [DllImport("msi.dll")]
    private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")]
    private static extern uint MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordGetString(uint record, uint field, StringBuilder text, ref uint length);
    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);

    private static string ReadProperty(uint database, string name)
    {
        const string error = "Invalid Windows Installer metadata.";
        if (MsiDatabaseOpenView(database, $"SELECT `Value` FROM `Property` WHERE `Property`='{name}'", out uint view) != 0)
            throw new InvalidDataException(error);
        try
        {
            if (MsiViewExecute(view, 0) != 0 || MsiViewFetch(view, out uint record) != 0)
                throw new InvalidDataException(error);
            try
            {
                var value = new StringBuilder(128);
                uint length = (uint)value.Capacity;
                if (MsiRecordGetString(record, 1, value, ref length) != 0) throw new InvalidDataException(error);
                return value.ToString();
            }
            finally { MsiCloseHandle(record); }
        }
        finally { MsiCloseHandle(view); }
    }

    internal async Task<FileStream> OpenVerifiedAsync()
    {
        var file = new FileInfo(Path);
        if (file.Directory is not { } parent || !parent.Name.StartsWith("hub-update-", StringComparison.Ordinal) ||
            !string.Equals(parent.Parent?.FullName, ProfileFolder, StringComparison.OrdinalIgnoreCase) ||
            file.Name is not ("Hub-windows-x64.msi" or "Hub-windows-arm64.msi" or "Hub-windows-x64.zip" or "Hub-windows-arm64.zip") ||
            file.Length != Size || Size is < 70 or > 536870912 || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
            (parent.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The downloaded Hub package changed.");
        var stream = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
            if (hash != Digest) throw new InvalidDataException("Hub installer checksum mismatch.");
            if (Portable) return stream;
            if (MsiOpenDatabase(file.FullName, 0, out uint database) != 0) throw new InvalidDataException("Invalid Hub installer.");
            try
            {
                if (ReadProperty(database, "ProductName") != "Rusty Hub" || ReadProperty(database, "Manufacturer") != "Own Apps"
                    || ReadProperty(database, "ProductVersion") != Version ||
                    !Guid.TryParse(ReadProperty(database, "UpgradeCode"), out var upgrade) ||
                    upgrade != new Guid("5CB635FD-2277-555C-BDC7-D67060C27E92"))
                    throw new InvalidDataException("This installer is not the expected version of Rusty Hub.");
            }
            finally { MsiCloseHandle(database); }
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal async Task DiscardAsync()
    {
        if (!File.Exists(Path)) return;
        (await OpenVerifiedAsync()).Dispose();
        File.Delete(Path);
        if (System.IO.Path.GetDirectoryName(Path) is string directory && !Directory.EnumerateFileSystemEntries(directory).Any())
            Directory.Delete(directory);
    }

    internal ProcessStartInfo InstallCommand() => new(System.IO.Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
    {
        UseShellExecute = false,
        ArgumentList = { "/i", Path, "/passive", "/norestart" }
    };

    internal async Task StartPortableAsync()
    {
        using var verified = await OpenVerifiedAsync();
        var folder = new FileInfo(Path).Directory ?? throw new InvalidDataException("Missing update folder.");
        var engine = System.IO.Path.Combine(AppContext.BaseDirectory, "rusty-hub-engine.exe");
        var helper = System.IO.Path.Combine(folder.FullName, "portable-update.exe");
        File.Copy(engine, helper);
        bool started = false;
        try
        {
            using var locked = File.OpenRead(helper);
            using var source = File.OpenRead(engine);
            var expected = await SHA256.HashDataAsync(source);
            var actual = await SHA256.HashDataAsync(locked);
            if (!CryptographicOperations.FixedTimeEquals(expected, actual))
                throw new InvalidDataException("Could not verify Hub's update helper.");
            using var process = Process.Start(new ProcessStartInfo(helper)
            {
                UseShellExecute = false, WorkingDirectory = folder.FullName, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "--update-portable", Environment.ProcessId.ToString(), Version, Digest }
            }) ?? throw new IOException("Could not start portable update.");
            using var input = process.StandardInput;
            if (await process.StandardOutput.ReadLineAsync() != "ready")
                throw new InvalidDataException($"Hub was not changed. {await process.StandardError.ReadToEndAsync()}");
            await input.WriteLineAsync("apply");
            await input.FlushAsync();
            started = true;
        }
        finally
        {
            if (!started) File.Delete(helper);
        }
    }
}

public sealed partial class MainWindow
{
    private readonly DispatcherTimer hubCheckTimer = new();
    private HubInstaller? pendingHub;
    private static readonly Version HubVersion = typeof(App).Assembly.GetName().Version ?? new Version(1, 0, 0);
    private bool AutoUpdateThisHub => InstalledHub() ? profile.UpdateHub :
        Environment.ProcessPath is string exe && exe.Equals(profile.PortableUpdatesAt, StringComparison.OrdinalIgnoreCase);
    private bool CheckThisHub => profile.CheckHub || AutoUpdateThisHub;

    private const string PortablePolicy = "Replace this dedicated Hub folder on exit, with no backup after success. " +
        "If other files or folders are present, the update stops.";

    private static bool InstalledHub()
    {
        var location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rusty Apps", "Hub", "Hub.exe");
        if (!string.Equals(location, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return false;
        using var installation = Registry.CurrentUser.OpenSubKey(@"Software\Own Apps\Installers\Hub");
        return installation?.GetValue("Version") as string == HubVersion.ToString(3);
    }

    private StackPanel HubUpdateSettings()
    {
        bool installed = InstalledHub();
        var version = Setting("\uE946", $"Rusty Hub {HubVersion.ToString(3)}", installed
            ? "Check the latest stable Windows release." : "Portable edition. " + PortablePolicy,
            ActionButton("Check for updates", () => CheckHubAsync(false)));
        var checks = Switch(CheckThisHub, async enabled =>
        {
            if (busy || hostCheckingClose) throw new InvalidOperationException("Finish the current action before changing Hub checks.");
            bool previous = profile.CheckHub;
            profile.CheckHub = enabled;
            try { await SaveWorkspaceAsync(); }
            catch { profile.CheckHub = previous; throw; }
            ScheduleHubCheck();
        });
        checks.IsEnabled = !AutoUpdateThisHub;
        var automatic = Switch(AutoUpdateThisHub, async enabled =>
        {
            if (busy || hostCheckingClose) throw new InvalidOperationException("Finish the current action before changing Hub updates.");
            if (enabled && !await ConfirmAsync("Allow automatic updates for Hub?",
                "Check stable GitHub releases at startup and every six hours while open. " +
                (installed ? "Run the verified MSI when you exit Hub." : PortablePolicy + "\n" + AppContext.BaseDirectory) +
                "\nYou can cancel in Updates.", "Allow", preferCancel: true))
            {
                BuildDesktopSettings();
                return;
            }
            bool previous = profile.UpdateHub;
            string? previousPath = profile.PortableUpdatesAt;
            if (installed) profile.UpdateHub = enabled;
            else profile.PortableUpdatesAt = enabled ? Environment.ProcessPath : null;
            try { await SaveWorkspaceAsync(); }
            catch
            {
                profile.UpdateHub = previous;
                profile.PortableUpdatesAt = previousPath;
                throw;
            }
            ScheduleHubCheck();
            if (!enabled) await CancelHubAsync();
            BuildDesktopSettings();
        });
        return SettingsGroup("Hub updates", version,
            Setting("\uE895", "Check for Hub updates", AutoUpdateThisHub
                ? "Required while Update Hub on exit is enabled."
                : "Check GitHub at startup and every six hours while open. Notify only, without downloading.", checks),
            Setting("\uE896", "Update Hub on exit",
                "Download a verified package in the background and apply it when you exit this copy.", automatic));
    }

    private void StartHubChecks()
    {
        hubCheckTimer.Tick += async (_, _) =>
        {
            hubCheckTimer.Stop();
            if (!CheckThisHub || hostClosing) return;
            if (busy || hostCheckingClose || hostDialog || changingAutomatic) { ScheduleHubCheck(); return; }
            if (UpdateDelayReason() != null) { ScheduleHubCheck(deferred: true); return; }
            try { await GuardAsync(() => CheckHubAsync(true)); }
            finally { ScheduleHubCheck(later: true); }
        };
        ScheduleHubCheck();
    }

    private void ScheduleHubCheck(bool later = false, bool deferred = false)
    {
        hubCheckTimer.Stop();
        if (!CheckThisHub || hostClosing) return;
        hubCheckTimer.Interval = later ? TimeSpan.FromHours(6) : deferred ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(15);
        hubCheckTimer.Start();
    }

    private Task CheckHubAsync(bool automatic) => ExclusiveAsync(async () =>
    {
        if (pendingHub != null) { if (!automatic) GoTo(Pages.Updates); return; }
        if (automatic && !CheckThisHub) return;
        bool portable = !InstalledHub();
        if (!automatic) Notify("Checking the latest public Hub release…");
        var reply = await CallAsync(new { op = "hubRelease", portable });
        var info = reply.Deserialize<ReleaseInfo>(JsonSerializerOptions.Web) ?? throw new InvalidDataException("Missing release details.");
        RecordRelease(info);
        ShowNews();
        var current = HubVersion.ToString(3);
        bool newer = Version.Parse(info.Version) > Version.Parse(current);
        if (automatic && !AutoUpdateThisHub)
        {
            if (newer && profile.CheckHub && preferences.Notifications && profile.AnnouncedHubVersion != info.Version)
            {
                UpdateNotice($"Hub {info.Version} is available. Choose Updates > Check Hub to review it.", InfoBarSeverity.Informational);
                profile.AnnouncedHubVersion = info.Version;
                await SaveWorkspaceAsync();
            }
            return;
        }
        if (!automatic)
        {
            HostMessage.IsOpen = false;
            var summary = Stack(Note($"Running {current} · Latest {info.Version}"), Hint(info.Summary), ReleaseLink("Hub", info.Version));
            if (newer)
                summary.Children.Add(Note($"Download the {arch} package ({SizeOf(reply.GetProperty("installerSize").GetInt64())}) from GitHub. " +
                    (portable ? PortablePolicy + "\n" + AppContext.BaseDirectory : "After verification, Windows Installer runs when you exit Hub.")));
            if (!await AskAsync(newer ? "New Hub release" : "Hub is up to date", summary,
                newer ? "Download for exit" : "Done", newer ? "Cancel" : "", preferCancel: newer) || !newer)
                return;
        }
        if (!newer) return;
        var ticket = reply.GetProperty("ticket").GetInt64();
        StartProgress("Rusty Hub", ticket);
        try
        {
            await CallAsync(new { op = "stageHub", approved = true, ticket });
            var staged = (await PollDownloadAsync(ticket)).Deserialize<HubInstaller>(JsonSerializerOptions.Web);
            if (staged == null || staged.Version != info.Version || portable != staged.Portable) throw new InvalidDataException("The Hub offer changed.");
            using var verified = await staged.OpenVerifiedAsync();
            pendingHub = staged;
            if (!automatic) GoTo(Pages.Updates);
            ShowNews();
            var message = $"Hub {info.Version} is ready. Exit to install, or cancel in Updates.";
            if (automatic) UpdateNotice(message, InfoBarSeverity.Success);
            else Notify(message, InfoBarSeverity.Success);
        }
        finally { EndProgress(); }
    });

    private async Task CancelHubAsync()
    {
        if (pendingHub is not { } staged || hostCheckingClose) return;
        pendingHub = null;
        ShowNews();
        try
        {
            await staged.DiscardAsync();
            Notify("Cancelled the pending Hub update.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Notify($"Update cancelled. The installer could not be safely removed: {staged.Path}", InfoBarSeverity.Warning);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint window, string text, string title, uint type);

    private async Task PrepareHubExitAsync()
    {
        if (pendingHub is not { } staged) return;
        if (InstalledHub() == staged.Portable || Version.Parse(staged.Version) <= Version.Parse(HubVersion.ToString(3)))
            throw new InvalidOperationException("Your Hub installation changed. Check again before updating.");
        if (staged.Portable)
        {
            await staged.StartPortableAsync();
            pendingHub = null;
            return;
        }
        var installer = staged.InstallCommand();
        // Keep the verified package read-only until the engine has exited and the window is closed.
        var verified = await staged.OpenVerifiedAsync();
        pendingHub = null;
        Closed += (_, _) =>
        {
            try { using var process = Process.Start(installer); }
            catch (System.ComponentModel.Win32Exception error)
            {
                MessageBox(0, $"Windows Installer could not start. Check for Hub updates again.\n\n{error.Message}", "Rusty Hub", 0x10);
            }
            finally { verified.Dispose(); }
        };
    }
}
