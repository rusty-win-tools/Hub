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
    private readonly TextBlock automaticSchedule = Hint("Reading update settings…");
    private readonly Grid scheduleRow = new();
    private readonly TextBlock lastAutomatic = Hint("");
    private readonly StackPanel automaticResults = new() { Spacing = 8 };
    private readonly Expander automaticReport = new()
    {
        Header = "Automatic update results", HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed
    };
    private readonly Panel automaticCommands = RustyUi.Toolbar();
    private bool syncingAutomatic, automaticEnabled, changingAutomatic, automaticRunning, automaticStopping;

    private Grid AutomaticBar()
    {
        var status = Caption("Automatic updates: off");
        status.VerticalAlignment = VerticalAlignment.Center;
        var stop = ActionButton("Stop after current", StopAutomaticAsync);
        stop.Visibility = Visibility.Collapsed;
        automaticBars.Add((status, stop));
        var settings = IconButton("\uE713", "Automatic update settings");
        settings.Click += (_, _) => { settingsTabs.SelectedItem = updatesTab; GoTo(Pages.Settings); };
        return Row(new FontIcon { Glyph = "\uE895", FontSize = 15 }, status, RustyUi.Toolbar(stop, settings));
    }

    private StackPanel AutomaticSettings()
    {
        AutomationProperties.SetName(automaticSwitch, "Automatically update apps managed by Hub");
        automaticSwitch.Toggled += async (_, _) =>
        {
            if (!syncingAutomatic) await GuardAsync(ChangeAutomaticAsync);
        };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Stop();
            await GuardAsync(() => StartAutomaticAsync(false));
        };
        automaticReport.Content = automaticResults;
        var settings = SettingsGroup("Managed apps",
            Setting("\uE895", "Automatic updates", "Check GitHub at startup and every six hours. Install verified updates when managed apps close.", automaticSwitch),
            notificationSettings);
        automaticSchedule.VerticalAlignment = VerticalAlignment.Center;
        automaticCommands.HorizontalAlignment = HorizontalAlignment.Right;
        scheduleRow.Children.Add(Row(new Grid(), automaticSchedule, automaticCommands));
        settings.Children.Add(scheduleRow);
        lastAutomatic.Visibility = Visibility.Collapsed;
        settings.Children.Add(lastAutomatic);
        return settings;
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
        scheduleRow.Visibility = ShowIf(status != "Automatic updates: off");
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
            ShowAutomatic($"Automatic updates are off. Repair automatic-updates.json in the Hub profile: {error}");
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
                "Hub will check public GitHub releases and replace managed apps with newer verified versions without another prompt, including imported copies. Complete ZIPs install as folders. Checks run now, at startup and every six hours while Hub is open.", "Turn on"))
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
        if (!now && UpdateDelayReason() is string reason)
        {
            ShowAutomatic($"Automatic updates waiting: {reason}. Checking again in 5 minutes.");
            ArmTimer(300000);
            return;
        }
        if (busy || hostCheckingClose || hostDialog || changingAutomatic || updates.Count > 0)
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
            ShowAutomatic("Checking the managed library…");
            try
            {
                var start = await CallAsync(new { op = "startAutomatic", now });
                if (!start.TryGetProperty("count", out var size)) return;
                int total = size.GetInt32(), checkedApps = 0, updated = 0, failed = 0;
                automaticResults.Children.Clear();
                automaticReport.Visibility = Visibility.Collapsed;
                async Task OutcomeAsync(JsonElement row)
                {
                    var name = row.GetProperty("name").ToString();
                    var error = row.GetProperty("issue").GetString();
                    string state;
                    if (error != null)
                    {
                        failed++;
                        state = "Skipped";
                    }
                    else if (row.GetProperty("updated").GetBoolean())
                    {
                        updated++;
                        listings.Remove(name);
                        state = "Updated";
                        await LogInstallAsync("Auto-updated", FindApp(name), row.GetProperty("version").GetString());
                    }
                    else state = "Up to date";
                    if (automaticResults.Children.Count == 0)
                    {
                        automaticResults.Children.Add(VersionHead("Before", "After"));
                        automaticReport.Visibility = Visibility.Visible;
                    }
                    var title = apps.FirstOrDefault(a => a.Name == name)?.Title ?? name;
                    if (state != "Up to date")
                        ReportDownload(FindApp(name), error == null ? $"Automatically updated {title}" : Friendly(error),
                            error == null ? null : "install");
                    automaticResults.Children.Add(VersionRow(name, title, state,
                        row.TryGetProperty("from", out var from) ? FindApp(name).DisplayVersion ?? from.GetString() : null,
                        row.TryGetProperty("version", out var version) ? version.GetString() : null, issue: error));
                }
                foreach (var row in start.GetProperty("skipped").EnumerateArray()) await OutcomeAsync(row);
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
                                StartProgress(current.ToString(), null);
                                if (!automaticStopping) ShowAutomatic($"Automatic updates: {current}   ·   {checkedApps + 1} of {total}");
                            }
                            else { EndProgress(); await OutcomeAsync(row); checkedApps++; }
                        }
                        if (!poll.GetProperty("done").GetBoolean() && (transferClock.IsRunning || currentPhase == "Paused"))
                            RenderTransfer(poll.GetProperty("transfer"));
                        if (!poll.GetProperty("done").GetBoolean()) continue;
                        stopped = poll.GetProperty("stopped").GetBoolean();
                        break;
                    }
                }
                string result = total == 0 && failed == 0 ? "No managed apps to update." :
                    $"{checkedApps} of {total} checked   ·   {updated} updated   ·   {failed} skipped" + (stopped ? "   ·   Stopped" : "");
                lastAutomatic.Text = $"{DateTimeOffset.Now:g}   ·   {result}";
                lastAutomatic.Visibility = Visibility.Visible;
                if (updated > 0 || failed > 0)
                    UpdateNotice($"Automatic updates: {result}. See Settings for details.", failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
                await ReadLibraryAsync();
            }
            catch (PreviewException error)
            {
                lastAutomatic.Text = $"Automatic check failed: {error.Message}";
                lastAutomatic.Visibility = Visibility.Visible;
                throw;
            }
            finally
            {
                EndProgress();
                automaticRunning = false;
                ScheduleAutomatic(await CallAsync(new { op = "automaticStatus" }));
            }
        });
    }

    partial void OnPreviewClosed()
    {
        updateTimer.Stop();
        StopWorkspaceFeatures();
        CloseDesktop();
        ReleaseShortcuts();
    }
}
