using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource closingWorkspace = new();
    private readonly Dictionary<string, long> packageSizes = [];
    private int activityGeneration;

    private async Task StartWorkspaceFeaturesAsync()
    {
        var current = HubVersion.ToString(3);
        bool upgraded = Version.TryParse(profile.LastHubVersion, out var previous) && previous < Version.Parse(current);
        if (upgraded) AddHistory(new(DateTimeOffset.Now, "Updated", "Hub", profile.LastHubVersion, current));
        if (profile.LastHubVersion != current)
        {
            profile.LastHubVersion = current;
            await SaveWorkspaceAsync();
        }
        planTimer.Tick += async (_, _) => await GuardAsync(() => RunNextPlanAsync());
        planTimer.Start();
        SyncFloatingWindows();
        StartFolderRules();
        await CheckFollowingAsync();
        if (upgraded) await WhatsNewTourAsync();
    }

    private void StopWorkspaceFeatures()
    {
        closingWorkspace.Cancel();
        closingWorkspace.Dispose();
        planTimer.Stop();
        StopFolderRules();
        CloseFloatingWindows();
    }

    private void RecordLaunch(string name)
    {
        if (!preferences.RememberActivity) return;
        profile.LastOpened[name] = DateTimeOffset.Now;
        int prior = profile.Launches.GetValueOrDefault(name);
        if (prior < int.MaxValue) profile.Launches[name] = prior + 1;
    }

    private async void ObserveExit(string name, int pid)
    {
        if (!preferences.RememberActivity || pid <= 0) return;
        int generation = activityGeneration;
        int code;
        try
        {
            using var process = Process.GetProcessById(pid);
            await process.WaitForExitAsync(closingWorkspace.Token);
            code = process.ExitCode;
        }
        catch (OperationCanceledException) when (hostClosing) { return; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Some Store or single-instance activations have already handed off and exited.
            return;
        }
        if (hostClosing || code == 0 || !preferences.RememberActivity || generation != activityGeneration) return;
        await GuardAsync(async () =>
        {
            profile.Crashes.Insert(0, new(DateTimeOffset.Now, name, $"0x{code:X8}"));
            if (profile.Crashes.Count > 50) profile.Crashes.RemoveAt(50);
            await SaveWorkspaceAsync();
            if (hostIndex == Pages.MyApps) RenderLibrary();
        });
    }

    private FrameworkElement HealthCenter(Product[] issues)
    {
        var body = Stack(Hint("Check required runtime files, package integrity and portable links. Close managed apps before verifying."),
            RustyUi.Toolbar(ActionButton("Verify packages", VerifyAllAsync),
                ActionButton("Usage & cleanup", UsageInsightsAsync), Jump("Manage hidden apps", ShowHidden)));
        if (measured) body.Children.Add(Hint($"{SizeOf(sharedBytes)} of runtime files match across packages. Copies stay separate so repairs and removals are independent."));
        foreach (var app in issues)
            body.Children.Add(Row(IconFor(app.Name), Stack(Label(app.Title),
                Hint(problems.GetValueOrDefault(app.Name) ?? app.Issue ?? measurementIssues.GetValueOrDefault(app.Name)
                    ?? "An app shortcut or portable link is unavailable.")), Jump("Review", () => ShowApp(app))));
        if (profile.Crashes.Count > 0)
        {
            var exits = Stack(Hint("Nonzero exits observed while Hub was running may indicate a crash or cancellation."));
            foreach (var crash in profile.Crashes.Take(12))
            {
                var app = FindApp(crash.App);
                exits.Children.Add(Row(IconFor(app.Name, 28),
                    AppLabel(app.Title, $"{crash.Time.LocalDateTime:g} · {crash.Code}"), Jump("Details", () => ShowApp(app))));
            }
            body.Children.Add(Fold($"Unexpected exits ({profile.Crashes.Count})", exits));
        }
        return Fold("App Health Center", body, issues.Length > 0);
    }

    private Task UsageInsightsAsync() => ExclusiveAsync(async () =>
    {
        await MeasureAsync(refreshing: true);
        var cutoff = DateTimeOffset.Now.AddDays(-30);
        bool Candidate(Product app) => preferences.RememberActivity && app.Version != null && !app.Pinned &&
            app.Created is long created && created < cutoff.ToFileTime() && packageSizes.ContainsKey(app.Name) &&
            PendingPlan(app) == null && profile.LastOpened.GetValueOrDefault(app.Name) < cutoff;
        var selected = new Dictionary<Product, CheckBox>();
        var summary = Hint("");
        Product[] Chosen() => selected.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToArray();
        void Update()
        {
            var chosen = Chosen();
            summary.Text = $"{chosen.Length} selected · {SizeOf(chosen.Sum(a => packageSizes[a.Name]))} in active packages";
        }
        var list = Stack(Hint(preferences.RememberActivity
            ? "Launches recorded by Hub only. Select older, unpinned managed copies not opened here in 30 days for cleanup. Nothing is preselected."
            : "Activity is off. Turn it on in Settings to track Hub launches and get cleanup suggestions."));
        bool usage = false;
        foreach (var app in apps.Where(a => a.Available).OrderByDescending(Candidate)
            .ThenByDescending(a => profile.Launches.GetValueOrDefault(a.Name)).ThenBy(a => a.Title))
        {
            if (!Candidate(app) && !usage) { usage = true; list.Children.Add(Heading("Other apps")); }
            else if (!usage && selected.Count == 0) list.Children.Add(Heading("Review for cleanup"));
            var last = profile.LastOpened.TryGetValue(app.Name, out var time) ? $"Last {time.LocalDateTime:d}" : "No recorded launches";
            var size = packageSizes.TryGetValue(app.Name, out var bytes) ? SizeOf(bytes) : app.Source;
            string text = $"{profile.Launches.GetValueOrDefault(app.Name)} launches · {last} · {size}";
            if (usage) list.Children.Add(Row(IconFor(app.Name, 28), AppLabel(app.Title, text)));
            else
            {
                var choice = AppChoice(app, text, false);
                choice.Click += (_, _) => Update();
                selected[app] = choice;
                list.Children.Add(choice);
            }
        }
        Update();
        if (!await AskAsync("Usage & smart cleanup", list, selected.Count == 0 ? "Done" : "Review removal",
            selected.Count == 0 ? "" : "Cancel", fixedHeader: summary, preferCancel: selected.Count != 0)) return;
        var chosen = Chosen();
        if (chosen.Length == 0 || !await ConfirmAsync($"Remove {chosen.Length} managed copies?",
            $"{string.Join(", ", chosen.Select(a => a.Title))}\n\nOnly these packages and Hub shortcuts will be removed. Settings and other copies stay on this PC.{ReviewWarning}",
            "Remove", preferCancel: true)) return;
        await ClearReviewAsync();
        var skipped = new List<string>();
        try
        {
            foreach (var app in chosen)
            {
                try { await RemoveManagedAsync(app); }
                catch (PreviewException e) when (!e.Disconnected) { skipped.Add($"{app.Title}: {Friendly(e.Message)}"); }
            }
        }
        finally { await ReadLibraryAsync(); }
        if (skipped.Count > 0) await AskAsync("Skipped during cleanup", Note(string.Join("\n", skipped)), "Done", "");
        Notify($"Removed {chosen.Length - skipped.Count} of {chosen.Length} managed copies.");
    });
}
