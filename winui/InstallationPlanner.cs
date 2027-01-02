using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer planTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly StackPanel plansPanel = new() { Spacing = 8 };
    private readonly HashSet<string> resumeOnRestart = [];

    private PlannedDownload? PendingPlan(Product app) => profile.Pending.Find(p => p.Name == app.Name);

    private static long? AvailableSpace(string location)
    {
        try { return new DriveInfo(Path.GetPathRoot(location) ?? location).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed class InstallPlan
    {
        private readonly CheckBox later = new() { Content = "Schedule for later" };
        private readonly CalendarDatePicker day = new() { Header = "Local date", MinDate = DateTimeOffset.Now.Date };
        private readonly TimePicker time = new() { Header = "Start time", Time = TimeSpan.FromHours(23) };
        private readonly long? available;
        private readonly long download;
        internal StackPanel Panel { get; }
        internal DateTimeOffset? Due => later.IsChecked == true && day.Date is { } date
            ? new DateTimeOffset(date.Date + time.Time) : null;

        internal InstallPlan(string location, IReadOnlyList<Offer> offers, bool schedule = true, bool pack = false)
        {
            download = offers.Sum(o => o.Size);
            var largest = offers.Max(o => o.Size);
            // One staging copy at a time; the expanded size isn't known until the ZIP is verified.
            long estimate = pack ? download : download * 3 + largest * 2;
            available = AvailableSpace(location);
            var free = available is long bytes ? SizeOf(bytes) : "Unknown";
            var duration = Hint("");
            var speed = new Slider { Minimum = 5, Maximum = 500, StepFrequency = 5, Value = 50 };
            void Estimate()
            {
                var seconds = download * 8 / (speed.Value * 1000000) + (pack ? 0 : 8 * offers.Count);
                var durationText = seconds < 60 ? $"{Math.Ceiling(seconds):N0} seconds" : $"{Math.Ceiling(seconds / 60):N0} minutes";
                speed.Header = $"Example connection: {speed.Value:N0} Mbps";
                duration.Text = $"About {durationText} at this speed" + (pack ? "." : ", including estimated unpacking time.");
            }
            speed.ValueChanged += (_, _) => Estimate();
            Estimate();
            Panel = Stack(Heading("Installation planner"),
                Hint($"{SizeOf(download)} download  ·  {free} free on {Path.GetPathRoot(location)}"),
                Hint($"{SizeOf(estimate)} estimated space {(pack ? "for the pack" : "including staging")}. Actual size may vary."),
                duration, Fold("Adjust connection speed", speed));
            if (available < estimate) Panel.Children.Add(Note("Storage is tight. Free up space or select fewer apps."));
            if (!schedule) return;
            day.Date = DateTime.Today.AddDays(DateTime.Now.Hour >= 23 ? 1 : 0);
            var when = Stack(day, time, Hint("Hub must be running. Missed downloads start next time Hub opens."));
            when.Visibility = Visibility.Collapsed;
            later.Click += (_, _) => when.Visibility = ShowIf(later.IsChecked == true);
            Panel.Children.Add(later);
            Panel.Children.Add(when);
            Panel.Children.Add(Hint("If interrupted, Hub resumes only these approved versions. Manage or cancel in Updates."));
        }

        internal string? Validate()
        {
            if (available < download) return "There isn’t enough free space for this download.";
            if (later.IsChecked != true) return null;
            if (Due is not { } due || due <= DateTimeOffset.Now || TimeZoneInfo.Local.IsInvalidTime(due.DateTime))
                return "Choose a future local date and time.";
            return null;
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    private string? UpdateDelayReason()
    {
        if (!profile.DeferUpdates) return null;
        if (SHQueryUserNotificationState(out int state) >= 0 && state is 2 or 3 or 4)
            return state == 4 ? "a presentation" : "a game or full-screen activity";
        try
        {
            var cost = NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
            if (cost == null) return "no network connection";
            if (cost.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable ||
                cost.Roaming || cost.OverDataLimit || cost.ApproachingDataLimit) return "a metered connection";
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { return "network cost unavailable"; }
        return null;
    }

    private async Task<bool> PlanDownloadsAsync(IReadOnlyList<Offer> offers, DateTimeOffset? due, string? group, bool wait,
        PlannedDownload? replace = null)
    {
        var conflict = offers.FirstOrDefault(o => PendingPlan(o.App) is { } pending && pending != replace);
        if (conflict != null)
            throw new InvalidOperationException($"{conflict.App.Title} is already in Updates. Cancel its queued download first.");
        var when = due ?? DateTimeOffset.Now;
        var plans = offers.Select(o => new PlannedDownload(o.App.Name, o.App.Version, o.Latest, o.Tag,
            o.Size, o.Digest, when, group, wait, profile.BetaUpdates, FromCreated: o.App.Created)).ToArray();
        if (replace != null && !profile.Pending.Remove(replace))
            throw new InvalidOperationException("The queued download changed. Review it in Updates.");
        profile.Pending.AddRange(plans);
        try { await SaveWorkspaceAsync(); }
        catch
        {
            profile.Pending.RemoveAll(plans.Contains);
            if (replace != null) profile.Pending.Add(replace);
            throw;
        }
        if (replace != null)
        {
            resumeOnRestart.Remove(replace.Name);
            if (replace.Digest != plans[0].Digest) await DiscardPartialAsync(replace);
        }
        ShowPlans();
        if (due == null) return true;
        Notify($"Scheduled {plans.Length} download(s) for {due:g}. Manage them in Updates.", InfoBarSeverity.Success);
        return false;
    }

    private Task CancelRemainingAsync() =>
        CancelPlansAsync(p => queue.Contains(p.Name) && !resumeOnRestart.Contains(p.Name));

    private Task DiscardPartialAsync(PlannedDownload plan) =>
        CallAsync(new { op = "discardPartial", name = plan.Name, digest = plan.Digest });

    private async Task CancelPlansAsync(Predicate<PlannedDownload> match)
    {
        var cancelled = profile.Pending.FindAll(match);
        if (cancelled.Count == 0) return;
        profile.Pending.RemoveAll(match);
        try { await SaveWorkspaceAsync(); }
        catch { profile.Pending.AddRange(cancelled); throw; }
        resumeOnRestart.ExceptWith(cancelled.Select(p => p.Name));
        ShowPlans();
        foreach (var plan in cancelled) await DiscardPartialAsync(plan);
    }

    private void ShowPlans()
    {
        plansPanel.Children.Clear();
        plansPanel.Children.Add(RustyUi.Toolbar(SectionAction("Update history", ShowHistoryAsync, "\uE81C"),
            SectionAction("Offline packs", OfflinePacksAsync, "\uE896"),
            SectionAction("Update settings", () => { settingsTabs.SelectedItem = updatesTab; GoTo(Pages.Settings); return Task.CompletedTask; }, "\uE713")));
        var plans = profile.Pending.Where(p => !queue.Contains(p.Name)).OrderBy(p => p.Due).ToArray();
        if (plans.Length == 0) return;
        var reason = UpdateDelayReason();
        var list = Stack(Hint(reason == null ? "Approved downloads resume while Hub is running." : $"Waiting because of {reason}."));
        foreach (var plan in plans)
        {
            var app = FindApp(plan.Name);
            var paused = resumeOnRestart.Contains(plan.Name);
            var status = paused ? "Next Hub launch" : plan.Held ? "Needs review" :
                plan.Due > DateTimeOffset.Now ? $"{plan.Due.LocalDateTime:g}" : "Ready to resume";
            var actions = RustyUi.Toolbar(ActionButton("Cancel", () => ExclusiveAsync(() => CancelPlansAsync(p => p == plan))));
            if (paused) actions.Children.Insert(0, ActionButton("Resume", () => RunNextPlanAsync(plan)));
            if (plan.Held) actions.Children.Insert(0, ActionButton("Review", () => ExclusiveAsync(async () =>
            {
                await ReadLibraryAsync();
                await ReviewInstallAsync(FindApp(plan.Name), "install");
            })));
            list.Children.Add(Row(IconFor(app.Name, 28), Stack(Label($"{app.Title} {plan.Tag}"), Hint($"{status} · {SizeOf(plan.Size)}")), actions));
        }
        plansPanel.Children.Add(Fold($"Scheduled & interrupted ({plans.Length})", list, true));
    }

    private async Task RunNextPlanAsync(PlannedDownload? requested = null)
    {
        if (busy || hostClosing || hostCheckingClose || hostDialog || changingAutomatic || updates.Count != 0)
        {
            if (requested != null) Notify("Finish the current action or dismiss the update review first.");
            return;
        }
        var plan = requested ?? profile.Pending.Where(p => !p.Held && !resumeOnRestart.Contains(p.Name)
            && p.Due <= DateTimeOffset.Now).MinBy(p => p.Due);
        if (plan == null || !profile.Pending.Contains(plan)) return;
        if (requested == null && UpdateDelayReason() != null) { if (hostIndex == Pages.Updates) ShowPlans(); return; }
        await ExclusiveAsync(async () =>
        {
            await ReadLibraryAsync();
            var app = FindApp(plan.Name);
            resumeOnRestart.Remove(plan.Name);
            try
            {
                if (plan.Beta != profile.BetaUpdates || app.Version != plan.From || app.Created != plan.FromCreated ||
                    app.Issue != null || plan.Group != null && plan.From == null && app.Available)
                    throw new PreviewException("The installation or channel changed. Review the download again.");
                var offer = await ReviewAsync(app);
                if (offer == null || offer.Latest != plan.Version || offer.Tag != plan.Tag || offer.Size != plan.Size ||
                    offer.Digest != plan.Digest)
                    throw new PreviewException("The release changed. Review the download again.");
                queue.Add(app.Name);
                ShowPlans();
                if (await ApplyAsync(offer, whenClosed: plan.Wait))
                    UpdateNotice($"{app.Title} {offer.DisplayVersion} installed.", InfoBarSeverity.Success);
            }
            catch (PreviewException e)
            {
                if (profile.Pending.Contains(plan)) await DeferPlanAsync(app.Name, e);
                UpdateNotice($"{app.Title}: {Friendly(e.Message)}", InfoBarSeverity.Warning);
            }
            finally
            {
                queue.Remove(app.Name);
                await ClearReviewAsync();
                await ReadLibraryAsync();
                ShowPlans();
            }
        });
    }

    private async Task DeferPlanAsync(string name, PreviewException error)
    {
        int i = profile.Pending.FindIndex(p => p.Name == name);
        if (i < 0) return;
        var plan = profile.Pending[i];
        if (error.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase))
        {
            await CancelPlansAsync(p => p == plan);
            return;
        }
        bool retry = error.Disconnected || error.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
            error.Message.Contains("error sending request", StringComparison.OrdinalIgnoreCase);
        profile.Pending[i] = plan with { Held = !retry, Due = DateTimeOffset.Now.AddMinutes(5) };
        await SaveWorkspaceAsync();
        ShowPlans();
    }
}
