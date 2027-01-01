using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Text.Json;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly StackPanel downloadsPanel = new() { Spacing = 8 };
    private readonly ProgressBar transferProgress = new() { Minimum = 0, Maximum = 1 };
    private readonly TextBlock transferTitle = Heading("");
    private readonly TextBlock transferDetails = Hint("");
    private readonly Panel transferCommands = RustyUi.Toolbar();
    private readonly Stopwatch transferClock = new();
    private readonly DispatcherTimer trialTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly List<(string Name, string Result, string? RetryMode)> downloads = [];
    private readonly List<string> queue = [];
    private long? activeTicket;
    private bool canSuspend;
    private string? currentPhase;
    private string currentDownload = "";
    private bool pollingTrials;

    private static string Friendly(string message)
    {
        bool Has(string value) => message.Contains(value, StringComparison.OrdinalIgnoreCase);
        if (Has("checksum") || Has("size mismatch") || Has("incomplete download"))
            return "The download is incomplete or couldn’t be verified. Check your connection and download it again. For imports, use the matching ZIP and SHA256SUMS.txt.";
        if (Has("close the app") || Has("sharing violation"))
            return "This app is still running. Exit it, including its tray icon, then retry.";
        if (Has("modified") || Has("incomplete winui") || Has("empty winui"))
            return "A required file is missing or has changed. Use Installation & recovery → Repair to keep a backup and reinstall.";
        if (Has("timed out") || Has("error sending request") || Has("name resolution"))
            return "Hub couldn’t reach GitHub. Check your connection and retry, or import a package offline.";
        if (Has("selection changed"))
            return "The selected files changed. Review the list and choose Open again.";
        if (Has("os error 112")) return "Not enough disk space. Free some space and try again.";
        return message;
    }

    private void BuildTransferBar()
    {
        AutomationProperties.SetName(transferProgress, "Current download");
        TransferBar.Content = Card(RustyUi.Pair(Stack(transferTitle, transferDetails, transferProgress), transferCommands, 620, 1.5));
        trialTimer.Tick += async (_, _) => await GuardAsync(async () => await CheckTrialsAsync());
    }

    private async Task<bool> CheckTrialsAsync()
    {
        if (pollingTrials) return true;
        pollingTrials = true;
        try
        {
            var state = await CallAsync(new { op = "trials" });
            bool active = state.GetProperty("active").GetInt32() > 0;
            if (!active) trialTimer.Stop();
            foreach (var path in state.GetProperty("retained").EnumerateArray())
                Notify($"The temporary copy changed. Your files are still at {path}.", InfoBarSeverity.Warning);
            return active;
        }
        finally { pollingTrials = false; }
    }

    private void ShowDownloads()
    {
        downloadsPanel.Children.Clear();
        if (queue.Count == 0 && downloads.Count == 0) return;
        var list = Stack();
        if (queue.Count > 0)
        {
            var next = string.Join(" → ", queue.Take(5).Select(n => FindApp(n).Title));
            list.Children.Add(Note("Queue: " + next + (queue.Count > 5 ? $"  ·  {queue.Count - 5} more" : "")));
        }
        foreach (var entry in downloads.Take(12))
        {
            var app = FindApp(entry.Name);
            var retry = entry.RetryMode;
            var actions = RustyUi.Toolbar(Jump("Details", () => ShowApp(app)));
            if (retry != null)
                actions.Children.Add(ActionButton("Retry…", () => ExclusiveAsync(() => ReviewInstallAsync(FindApp(app.Name), retry))));
            list.Children.Add(Row(IconFor(app.Name, 30), Stack(Label(app.Title), Hint(entry.Result)), actions));
        }
        downloadsPanel.Children.Add(Fold("Downloads this session", list, queue.Count > 0 || downloads.FirstOrDefault().RetryMode != null));
    }

    private void ReportDownload(Product app, string result, string? retryMode = null)
    {
        downloads.Insert(0, (app.Name, result, retryMode));
        if (downloads.Count > 50) downloads.RemoveAt(downloads.Count - 1);
        queue.Remove(app.Name);
        ShowDownloads();
    }

    private void StartProgress(string app, long? ticket, bool resumable = false)
    {
        activeTicket = ticket;
        canSuspend = resumable;
        currentDownload = app;
        currentPhase = null;
        transferClock.Restart();
    }

    private void EndProgress()
    {
        transferClock.Stop();
        currentPhase = null;
        activeTicket = null;
        TransferBar.Visibility = Visibility.Collapsed;
        transferCommands.Children.Clear();
    }

    private async Task ChangeTransferAsync(string control)
    {
        var status = activeTicket is long ticket
            ? await CallAsync(new { op = "transfer", ticket, control })
            : await CallAsync(new { op = "automaticControl", control });
        if (currentPhase != null) RenderTransfer(status);
    }

    private void RenderTransfer(JsonElement state)
    {
        string phase = state.GetProperty("phase").ToString();
        long size = state.GetProperty("size").GetInt64(), received = state.GetProperty("bytes").GetInt64();
        TransferBar.Visibility = Visibility.Visible;
        transferProgress.IsIndeterminate = size == 0;
        if (size > 0) transferProgress.Value = Math.Clamp((double)received / size, 0, 1);
        if (currentPhase != phase)
        {
            currentPhase = phase;
            var description = currentDownload == "Rusty Hub" && phase == "Verifying and installing" ? "Verifying installer" : phase;
            transferTitle.Text = $"{currentDownload}  ·  {description}";
            transferCommands.Children.Clear();
            if (phase is "Downloading" or "Paused")
            {
                bool paused = phase == "Paused";
                if (paused) transferClock.Stop(); else transferClock.Start();
                transferCommands.Children.Add(ActionButton(paused ? "Resume" : "Pause",
                    () => ChangeTransferAsync(paused ? "resume" : "pause")));
                if (paused && canSuspend)
                    transferCommands.Children.Add(ActionButton("Resume next launch", () => ChangeTransferAsync("suspend")));
            }
            if (phase is not ("Verifying and installing" or "Cancelling" or "Saving for restart") && activeTicket != null)
                transferCommands.Children.Add(ActionButton("Cancel", () => ChangeTransferAsync("cancel")));
            if (activeTicket == null) transferCommands.Children.Add(ActionButton("Stop after app", StopAutomaticAsync));
        }
        if (size == 0)
        {
            transferDetails.Text = phase.StartsWith("Waiting")
                ? "Exit the app, including its tray icon. Hub will continue automatically." : "Contacting GitHub…";
            return;
        }
        var offset = state.GetProperty("offset").GetInt64();
        transferDetails.Text = $"{SizeOf(received)} of {SizeOf(size)}";
        if (phase == "Downloading" && received > offset)
        {
            long speed = (long)((received - offset) / Math.Max(.1, transferClock.Elapsed.TotalSeconds));
            transferDetails.Text += $"   ·   {SizeOf(speed)}/s";
        }
        if (offset > 0) transferDetails.Text += $"   ·   {SizeOf(offset)} reused";
    }

    private async Task<JsonElement> PollDownloadAsync(long ticket)
    {
        while (true)
        {
            var reply = await CallAsync(new { op = "transfer", ticket });
            if (reply.TryGetProperty("done", out var result)) return result;
            RenderTransfer(reply);
            await Task.Delay(220);
        }
    }

    private async Task<bool> ApplyAsync(Offer offer, string mode = "install", bool whenClosed = true)
    {
        var app = offer.App;
        var plan = mode is "once" or "repair" ? null : PendingPlan(app);
        if (plan != null && !queue.Contains(app.Name)) queue.Add(app.Name);
        if (hostIndex == Pages.Updates) ShowPlans();
        StartProgress(app.Title, offer.Ticket, resumable: plan != null);
        try
        {
            await CallAsync(new { op = "beginDownload", name = app.Name, ticket = offer.Ticket, approved = true, whenClosed });
            var result = await PollDownloadAsync(offer.Ticket);
            if (result.TryGetProperty("suspended", out var suspended) && suspended.GetBoolean())
            {
                resumeOnRestart.UnionWith(queue);
                resumeOnRestart.Add(app.Name);
                if (plan?.Group is string group)
                    resumeOnRestart.UnionWith(profile.Pending.Where(p => !p.Held && p.Group == group).Select(p => p.Name));
                ReportDownload(app, "Saved for the next Hub launch");
                Notify("Hub will resume the remaining downloads next time it opens. Manage them in Updates.");
                return false;
            }
            if (mode == "once") trialTimer.Start();
            problems.Remove(app.Name);
            var outcome = mode switch
            {
                "once" => "Started temporary copy",
                "repair" => "Repaired",
                _ => app.Version == null ? "Installed" : "Updated"
            };
            var summary = $"{outcome} {app.Title} {offer.DisplayVersion}";
            if (result.TryGetProperty("retained", out var path))
                summary += $". Previous files: {path}";
            ReportDownload(app, summary);
            if (mode != "once")
            {
                await LogInstallAsync(outcome, app, offer.DisplayVersion, plan?.Group,
                    result.GetProperty("created").GetInt64());
            }
            await RememberAsync($"{outcome} {app.Title} {offer.DisplayVersion}", app.Name);
            Notify(summary, InfoBarSeverity.Success);
            return true;
        }
        catch (PreviewException e)
        {
            ReportDownload(app, Friendly(e.Message), mode is "once" or "repair" ? mode : "install");
            if (mode is not ("once" or "repair")) await DeferPlanAsync(app.Name, e);
            throw;
        }
        finally
        {
            EndProgress();
            queue.Remove(app.Name);
            if (hostIndex == Pages.Updates) ShowPlans();
        }
    }

    private async Task<bool> ReviewInstallAsync(Product app, string mode)
    {
        if (!await BeginReviewAsync()) return false;
        var replace = mode is "install" or "open" ? PendingPlan(app) : null;
        Notify($"Checking {app.Title} on GitHub…");
        Offer? offer;
        try { offer = await ReviewAsync(app, mode: mode); }
        catch (PreviewException error)
        {
            listings[app.Name] = (null, error.Message);
            ReportDownload(app, Friendly(error.Message), mode is "repair" or "once" ? mode : "install");
            throw;
        }
        finally
        {
            ShowCatalog();
            if (!manualReport) ShowManagedCopies();
        }
        if (offer == null) { Notify($"{app.Title} is up to date."); return false; }
        var verb = mode switch
        {
            "once" => "Run once",
            "repair" => "Repair",
            "open" => app.Version == null ? "Install & open" : "Update & open",
            _ => app.Version == null ? "Install" : "Update"
        };
        var note = mode switch
        {
            "once" => "Hub will launch a temporary copy and remove its verified package after you exit it. App preferences may remain. Save files outside its folder.",
            "repair" => "Hub will save the existing package in a recovery folder, including changed or extra files, before replacing it.",
            _ when app.Version == null && app.External != null => "You already have a separate copy. This installs another copy managed by Hub.",
            _ => "Hub will manage this app. Your preferences stay on this PC."
        };
        var package = RustyUi.Inset(Row(IconFor(app.Name, 40), AppLabel(app.Title, Change(offer)), Hint($"Windows {arch}")));
        var verification = Stack(Hint($"Source: GitHub · rusty-win-tools/{app.Name}"),
            Hint($"Before {(mode == "once" ? "running" : "installing")}, Hub will verify the download size, SHA-256 checksum, app identity, version and architecture."));
        verification.Spacing = 4;
        Offer[] selection = [offer];
        var plan = new InstallPlan(folder, selection, schedule: mode == "install");
        var review = Stack(package, Note(note), plan.Panel, verification);
        review.Spacing = 14;
        if (replace != null) review.Children.Add(Hint($"Confirm to replace the queued download for {replace.Tag}. Cancel keeps it unchanged."));
        var wait = new CheckBox { Content = "Wait for the app to close before updating", IsChecked = replace?.Wait ?? true };
        if (app.Version != null && mode != "repair") review.Children.Add(wait);
        HostMessage.IsOpen = false;
        if (!await AskAsync($"{verb} {app.Title}?", review, mode == "install" ? $"Confirm {verb.ToLowerInvariant()}" : verb,
            validate: plan.Validate))
        {
            await ClearReviewAsync();
            Notify("Cancelled. No download started.");
            return false;
        }
        if (mode is not ("once" or "repair") && !await PlanDownloadsAsync(selection, plan.Due, replace?.Group, wait.IsChecked == true, replace))
        {
            await ClearReviewAsync();
            return false;
        }
        if (!await ApplyAsync(offer, mode, wait.IsChecked == true)) return false;
        await ReadLibraryAsync();
        return true;
    }
}
