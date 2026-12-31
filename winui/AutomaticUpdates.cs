using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer updateTimer = new();
    private readonly ToggleSwitch automaticSwitch = new() { IsEnabled = false };
    private readonly List<(TextBlock Status, Button Stop)> automaticBars = [];
    private readonly TextBlock automaticSchedule = Note("Reading the preview update setting…");
    private readonly TextBlock lastAutomatic = Note("");
    private readonly StackPanel automaticResults = new() { Spacing = 8 };
    private readonly StackPanel automaticCommands = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private bool syncingAutomatic, automaticEnabled, changingAutomatic, automaticRunning, automaticStopping;

    private Grid AutomaticBar()
    {
        var status = Caption("Automatic updates: off");
        status.VerticalAlignment = VerticalAlignment.Center;
        var stop = ActionButton("Stop after current", StopAutomaticAsync);
        stop.Visibility = Visibility.Collapsed;
        automaticBars.Add((status, stop));
        return Row(new FontIcon { Glyph = "\uE895", FontSize = 15 }, status, Line(stop,
            ActionButton("Update settings", () => { GoTo(3); return Task.CompletedTask; })));
    }

    private void BuildSettings()
    {
        AutomationProperties.SetName(automaticSwitch, "Automatically update apps managed by this Hub preview");
        automaticSwitch.Toggled += async (_, _) =>
        {
            if (!syncingAutomatic) await GuardAsync(ChangeAutomaticAsync);
        };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Stop();
            await GuardAsync(() => StartAutomaticAsync(false));
        };
        var card = new StackPanel { Spacing = 10, Children =
        {
            Row(new FontIcon { Glyph = "\uE895" }, Heading("Automatic updates"), automaticSwitch),
            Note("Only newer public releases of apps installed or imported into this preview library. Hub checks GitHub now, at startup and every six hours while open. It never changes the original EXE, classic Hub, MSI or Store installations."),
            Note("Keep managed apps closed during updates. Each download is checked against the release SHA-256, size, Windows architecture, product and version."),
            automaticSchedule, automaticCommands, lastAutomatic
        }};
        var shortcuts = new StackPanel { Spacing = 10, Children =
        {
            Heading("Launch shortcuts"),
            Note("Press Ctrl+Alt+Shift and the chosen letter or digit while Hub is open. Shortcuts only open managed copies and are released on exit."),
            shortcutRows
        }};
        AddPage("Settings", "\uE713", new ScrollViewer { Content = new StackPanel { Spacing = 12, Children =
        {
            Card(card), ManagedAppearanceCard(), Card(shortcuts), automaticResults
        } } });
    }

    private void SetSwitch(bool enabled)
    {
        syncingAutomatic = true;
        try { automaticSwitch.IsOn = enabled; }
        finally { syncingAutomatic = false; }
    }

    private void ShowAutomatic(string status)
    {
        automaticSchedule.Text = status;
        foreach (var (line, stop) in automaticBars)
        {
            line.Text = status;
            ToolTipService.SetToolTip(line, status);
            stop.Visibility = ShowIf(automaticRunning && !automaticStopping);
        }
    }

    private void ArmTimer(long milliseconds)
    {
        updateTimer.Stop();
        updateTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(milliseconds, 750));
        updateTimer.Start();
    }

    private void ScheduleAutomatic(JsonElement status)
    {
        updateTimer.Stop();
        automaticEnabled = status.GetProperty("enabled").GetBoolean();
        SetSwitch(automaticEnabled);
        automaticSwitch.IsEnabled = true;
        if (automaticRunning) return;
        automaticCommands.Children.Clear();
        if (status.GetProperty("issue").GetString() is string error)
        {
            automaticSwitch.IsEnabled = false;
            ShowAutomatic($"Automatic updates are off. Repair automatic-updates.json in the preview profile: {error}");
            return;
        }
        if (!automaticEnabled)
        {
            ShowAutomatic("Automatic updates: off");
            return;
        }
        long delay = status.GetProperty("dueMs").GetInt64();
        ShowAutomatic(delay < 1000 ? "Automatic updates: check due now"
            : $"Automatic updates: on   ·   Next check {DateTimeOffset.Now.AddMilliseconds(delay):g}");
        automaticCommands.Children.Add(ActionButton("Check and update now", () => StartAutomaticAsync(true)));
        ArmTimer(delay);
    }

    private async Task ChangeAutomaticAsync()
    {
        bool enabled = automaticSwitch.IsOn;
        if (changingAutomatic || (enabled && busy))
        {
            SetSwitch(automaticEnabled);
            Notify("Finish the current Hub action first.");
            return;
        }
        changingAutomatic = true;
        automaticSwitch.IsEnabled = false;
        try
        {
            if (enabled && !await ConfirmAsync("Allow automatic updates?",
                "Hub will contact public GitHub releases and download and replace newer verified versions without another prompt, including for imported preview copies. Checks run now, at startup and every six hours while Hub is open.", "Turn on"))
                return;
            if (!enabled && automaticRunning)
            {
                automaticStopping = true;
                ShowAutomatic("Turning off automatic updates after the current app…");
            }
            var saved = await CallAsync(new { op = "setAutomatic", enabled, approved = enabled });
            ScheduleAutomatic(saved);
        }
        finally
        {
            SetSwitch(automaticEnabled);
            automaticSwitch.IsEnabled = true;
            changingAutomatic = false;
        }
    }

    private async Task StopAutomaticAsync()
    {
        if (!automaticRunning || automaticStopping) return;
        automaticStopping = true;
        ShowAutomatic("Stopping after the current app. Future checks remain scheduled.");
        await CallAsync(new { op = "stopAutomatic" });
    }

    private async Task StartAutomaticAsync(bool now)
    {
        if (!automaticEnabled || automaticRunning) return;
        if (busy || hostDialog || changingAutomatic || updates.Count > 0)
        {
            ShowAutomatic(updates.Count > 0 ? "Automatic check waiting: apply or dismiss the manual review on Updates."
                : "Automatic check waiting for the current action to finish.");
            ArmTimer(15000);
            return;
        }
        updateTimer.Stop();
        await ExclusiveAsync(async () =>
        {
            automaticRunning = true;
            automaticStopping = false;
            automaticCommands.Children.Clear();
            automaticCommands.Children.Add(ActionButton("Stop after current app", StopAutomaticAsync));
            ShowAutomatic("Checking the managed preview library…");
            try
            {
                var start = await CallAsync(new { op = "startAutomatic", now });
                if (!start.TryGetProperty("count", out var size)) return;
                int total = size.GetInt32(), checkedApps = 0, updated = 0, failed = 0;
                automaticResults.Children.Clear();
                void Outcome(JsonElement row)
                {
                    var name = row.GetProperty("name").ToString();
                    string message;
                    if (row.GetProperty("issue").GetString() is string error)
                    {
                        failed++;
                        message = "Skipped   ·   " + error;
                    }
                    else if (row.GetProperty("updated").GetBoolean())
                    {
                        updated++;
                        listings.Remove(name);
                        message = $"Updated   ·   {row.GetProperty("from")} → {row.GetProperty("version")}";
                    }
                    else message = $"Up to date   ·   {row.GetProperty("version")}";
                    automaticResults.Children.Add(Card(Row(IconFor(name), Note($"{name}\n{message}"), new Grid())));
                }
                foreach (var row in start.GetProperty("skipped").EnumerateArray()) Outcome(row);
                bool stopped = false;
                if (start.GetProperty("running").GetBoolean())
                {
                    while (true)
                    {
                        await Task.Delay(300);
                        var poll = await CallAsync(new { op = "pollAutomatic" });
                        foreach (var row in poll.GetProperty("events").EnumerateArray())
                        {
                            if (row.TryGetProperty("current", out var current))
                            {
                                if (!automaticStopping) ShowAutomatic($"Automatic updates: {current}   ·   {checkedApps + 1} of {total}");
                            }
                            else { Outcome(row); checkedApps++; }
                        }
                        if (!poll.GetProperty("done").GetBoolean()) continue;
                        stopped = poll.GetProperty("stopped").GetBoolean();
                        break;
                    }
                }
                string result = total == 0 && failed == 0 ? "No managed apps to update." :
                    $"{checkedApps} of {total} checked   ·   {updated} updated   ·   {failed} skipped" + (stopped ? "   ·   Stopped" : "");
                lastAutomatic.Text = $"{DateTimeOffset.Now:g}   ·   {result}";
                if (updated > 0 || failed > 0)
                    Notify($"Automatic updates: {result}. See Settings for details.", failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
                await ReadLibraryAsync();
            }
            catch (PreviewException error)
            {
                lastAutomatic.Text = $"Automatic check failed: {error.Message}";
                throw;
            }
            finally
            {
                automaticRunning = false;
                ScheduleAutomatic(await CallAsync(new { op = "automaticStatus" }));
            }
        });
    }

    partial void OnPreviewClosed()
    {
        updateTimer.Stop();
        ReleaseShortcuts();
    }
}
