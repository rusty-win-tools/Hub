using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private Product? compareWith;
    private readonly Dictionary<string, string> problems = [];
    private readonly Dictionary<string, string> measurementIssues = [];

    private async Task MeasureAsync(bool refreshing = false)
    {
        if ((busy && !refreshing) || !profileLoaded) return;
        var health = await CallAsync(new { op = "health" });
        packageSizes.Clear();
        foreach (var size in health.GetProperty("sizes").EnumerateObject()) packageSizes[size.Name] = size.Value.GetInt64();
        usedBytes = packageSizes.Values.Sum();
        sharedBytes = health.GetProperty("duplicateRuntimeBytes").GetInt64();
        measurementIssues.Clear();
        foreach (var issue in health.GetProperty("issues").EnumerateObject())
            measurementIssues[issue.Name] = issue.Value.ToString();
        measured = true;
    }

    private void RenderLibrary()
    {
        myApps.Children.Clear();
        var installed = apps.Where(a => a.Available).ToArray();
        var unseen = installed.Count(a => !profile.LastOpened.TryGetValue(a.Name, out var last) || last < DateTimeOffset.Now.AddDays(-30));
        var issues = apps.Where(a => a.Issue != null || problems.ContainsKey(a.Name) || measurementIssues.ContainsKey(a.Name) ||
            a.Copies.Any(c => c.Version == null) || (a.Shortcut != null && a.Version == null)).ToArray();
        if (installed.Length == 0 && issues.Length == 0)
        {
            myApps.Children.Add(RustyUi.Empty("\uE71D", "Add your first app",
                "Browse individual apps in Discover or choose a bundle below. You’ll review each download before installing.", BrowseAppsButton()));
            var starters = Bundles.Where(b => b != SuperBundle && !BundleApps(b).Any(Hidden))
                .OrderByDescending(b => BundleApps(b).Count(app => preferences.Interests.Contains(app.Group)))
                .Take(3).Prepend(SuperBundle);
            myApps.Children.Add(Stack(RustyUi.Section("Start with a bundle", RustyUi.Toolbar(
                    SectionAction("All bundles", ShowBundlesAsync),
                    SectionAction("Install offline pack", ImportPackAsync, "\uE896"))),
                RustyUi.Tiles(starters.Select(b => CollectionTile(b.Title, b.Names, () => ShowBundlesAsync(b))), 270, 2)));
            myApps.Children.Add(Fold("Already have a Rusty app?", Stack(
                Note("Choose Refresh to find installed copies. For portable apps, find the app in Discover and open Installation & recovery."),
                Hint("Link a portable copy to open it where it is, or import a release ZIP to let Hub manage updates."))));
            return;
        }
        myApps.Children.Add(RustyUi.Tiles(new FrameworkElement[] {
            RustyUi.Metric("Installed", $"{installed.Length}", $"{apps.Count(a => a.Version != null)} managed by Hub"),
            RustyUi.Metric("Updates", listings.Count > 0 ? $"{apps.Count(Newer)}" : "Not checked", "Known newer releases"),
            RustyUi.Metric("Managed storage", measured ? SizeOf(usedBytes) : "Not measured",
                measurementIssues.Count == 0 ? "Active packages" : "Excludes incomplete packages"),
            RustyUi.Metric("Needs attention", $"{issues.Length}", preferences.RememberActivity ? $"{unseen} not opened here in 30 days" : "Activity off")
        }, 172));
        myApps.Children.Add(HealthCenter(issues));
        var visible = installed.Where(app => !Hidden(app)).OrderByDescending(app => app.Pinned).ThenBy(app => app.Title).ToList();
        if (visible.Count == 0)
            myApps.Children.Add(installed.Length == 0
                ? RustyUi.Empty("\uE71D", "Your apps appear here",
                    "Browse the catalog or link a portable copy from the app’s details.", BrowseAppsButton())
                : RustyUi.Empty("\uE71D", "All your installed apps are hidden",
                    "Choose which apps to show in your library.", Jump("Manage hidden", ShowHidden)));
        foreach (var app in visible)
        {
            var sources = app.Copies.Where(c => c.Version != null).Select(c => $"{c.Source} {c.Version}").ToList();
            if (app.Version != null) sources.Insert(0, $"Hub {app.DisplayVersion}");
            var details = string.Join("   ·   ", sources);
            var used = profile.LastOpened.TryGetValue(app.Name, out var last) ? $"Opened {last:g}" : "No recorded launches";
            var note = sources.Count > 1 ? $"Multiple copies. Opens {app.Source}." : used;
            var actions = RustyUi.Toolbar(Jump("Details", () => ShowApp(app)));
            if (Newer(app)) actions.Children.Add(ActionButton("Update", () => ExclusiveAsync(() => ReviewOneAsync(app))));
            actions.Children.Add(ActionButton("Open", () => UseAppAsync(app), true));
            myApps.Children.Add(Card(Row(IconFor(app.Name, 40), Stack(Label(app.Title), Hint($"{details}  ·  {note}")), actions)));
        }
    }

    private Task VerifyAllAsync() => ExclusiveAsync(async () =>
    {
        problems.Clear();
        foreach (var app in apps.Where(a => a.Version != null))
        {
            Notify($"Verifying {app.Title}…");
            try { await CallAsync(new { op = "verify", name = app.Name }); }
            catch (PreviewException e) when (!e.Disconnected) { problems[app.Name] = Friendly(e.Message); }
        }
        RenderLibrary();
        Notify(problems.Count == 0 ? "Verification finished. No problems found in the checked packages." :
            $"Review {problems.Count} apps. Close running copies before verifying.", problems.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    });

    private void RenderFavorites()
    {
        favorites.Children.Clear();
        if (preferences.PinnedTasks.Count > 0) favorites.Children.Add(PinnedTasks());
        foreach (var app in VisibleApps.Where(a => a.Pinned).OrderBy(FavoriteRank).ThenBy(a => a.Title)) favorites.Children.Add(AppRow(app));
        if (favorites.Children.Count == 0)
        {
            favorites.Children.Add(RustyUi.Empty("\uE734", "Keep your go-to apps and tasks together",
                "Select a star to pin an app here and on Home, or pin a task or workflow in Tools.", BrowseAppsButton()));
            var picks = SuggestedApps(includeInstalled: true);
            if (picks.Length > 0)
                favorites.Children.Add(Stack(RustyUi.Section("Suggested for you"), RustyUi.Tiles(picks.Select(Suggestion), 192)));
        }
    }

    private async Task ShowActivityAsync()
    {
        if (profile.Activity.Count == 0)
        {
            var empty = preferences.RememberActivity
                ? RustyUi.Empty("\uE81C", "No recent activity", "Apps you launch and tasks you complete in Hub will appear here.")
                : RustyUi.Empty("\uE81C", "Activity history is off", "To keep recent activity on this PC, turn it on in Settings → General.");
            await AskAsync("Recent activity", empty, "Done", "");
            return;
        }
        ContentDialog? dialog = null;
        Func<Task>? next = null;
        Task ContinueWith(Func<Task> action)
        {
            next = action;
            dialog?.Hide();
            return Task.CompletedTask;
        }
        var items = Stack(Hint("Output links are kept only during this session. Clearing history will not delete any files."));
        foreach (var entry in profile.Activity)
        {
            var actions = RustyUi.Toolbar();
            if (entry.App != null && KnownApps.Contains(entry.App))
                actions.Children.Add(ActionButton("View app", () => ContinueWith(() =>
                {
                    ShowApp(FindApp(entry.App));
                    return Task.CompletedTask;
                })));
            if (entry.Task != null && (ToolNames.ContainsKey(entry.Task) || preferences.Routines.Any(r => "routine:" + r.Name == entry.Task)))
                actions.Children.Add(ActionButton("Repeat…", () => ContinueWith(() => ShowTool(entry.Task))));
            FrameworkElement icon = entry.App != null && icons.ContainsKey(entry.App)
                ? IconFor(entry.App, 34)
                : RustyUi.Mark(entry.Task == null ? "\uE8A9" : ToolGlyph(entry.Task), "MintGlyph", 34);
            var title = Label(entry.Action);
            title.TextWrapping = TextWrapping.Wrap;
            var description = Stack(title, Hint(entry.Time.ToLocalTime().ToString("g")));
            description.Spacing = 2;
            var item = Stack(Row(icon, description, actions));
            if (recentFiles.TryGetValue(entry, out var files)) item.Children.Add(OutputCommands(files, ContinueWith));
            items.Children.Add(Card(item));
        }
        var answer = await AskAsync("Recent activity", items, "Clear history", "Done", preferCancel: true,
            configure: prompt => dialog = prompt);
        if (next != null) { await next(); return; }
        if (!answer || !await ConfirmAsync("Clear Hub activity?", "This clears your recent list and launch dates on this PC.", "Clear", preferCancel: true)) return;
        await ClearActivityAsync();
    }

    private async Task ClearActivityAsync()
    {
        profile.Activity.Clear();
        activityGeneration++;
        profile.Launches.Clear();
        profile.Crashes.Clear();
        profile.LastOpened.Clear();
        recentFiles.Clear();
        await SaveWorkspaceAsync();
        RefreshWorkspace();
    }

    private void ShowHidden()
    {
        ResetFilters(6);
        GoTo(Pages.Discover);
    }

    private async Task ToggleHiddenAsync(Product app, bool category)
    {
        var values = category ? preferences.HiddenGroups : preferences.Hidden;
        var key = category ? app.Group : app.Name;
        if (!values.Remove(key)) values.Add(key);
        await SaveWorkspaceAsync();
        ShowCatalog();
        Notify("Visibility saved. Use Discover → Hidden to bring apps back.");
    }

    private async Task LinkAsync(Product app, bool remove)
    {
        string? path = null;
        if (!remove)
        {
            path = await OpenFileAsync(".exe");
            if (path == null) return;
            if (!await ConfirmAsync($"Link this copy of {app.Title}?",
                $"{path}\n\nOnly link a launcher you trust. Product and version checks do not identify its publisher. Hub can open this copy but will not modify it.", "Link")) return;
        }
        await CallAsync(new { op = "link", name = app.Name, path, approved = true });
        await ReadLibraryAsync();
    }

    private MenuFlyout ProductMenu(Product app)
    {
        var menu = new MenuFlyout();
        var compare = new MenuFlyoutItem { Text = compareWith == null ? "Compare…" : $"Compare with {compareWith.Title}" };
        compare.Click += async (_, _) => await GuardAsync(() => CompareAsync(app));
        menu.Items.Add(compare);
        menu.Items.Add(new MenuFlyoutSeparator());
        void VisibilityOption(bool category, bool hidden, string name)
        {
            var item = new MenuFlyoutItem { Text = $"{(hidden ? "Show" : "Hide")} {name}" };
            item.Click += async (_, _) => await GuardAsync(() => ToggleHiddenAsync(app, category));
            menu.Items.Add(item);
        }
        VisibilityOption(false, preferences.Hidden.Contains(app.Name), "app");
        VisibilityOption(true, preferences.HiddenGroups.Contains(app.Group), app.Group);
        return menu;
    }

    private void ProductExtras(Product app, StackPanel library)
    {
        var manage = RustyUi.Toolbar(ActionButton("Link portable copy…", () => ExclusiveAsync(() => LinkAsync(app, false))));
        foreach (var copy in app.Copies)
        {
            var copyRow = Stack(Label($"{copy.Source}  ·  {copy.Version ?? "Unavailable"}"),
                Hint(copy.Path ?? "Microsoft Store manages this installation."));
            var buttons = RustyUi.Toolbar();
            if (copy.Version != null)
                buttons.Children.Add(ActionButton($"Open {copy.Source}", () => ExclusiveAsync(() => LaunchAsync(app, copy.Source))));
            if (copy.Source == "Portable")
                buttons.Children.Add(ActionButton("Unlink", () => ExclusiveAsync(() => LinkAsync(app, true))));
            library.Children.Add(Stack(copyRow, buttons));
        }
        if (app.Version != null || app.Issue != null)
            manage.Children.Add(ActionButton("Repair…", () => ExclusiveAsync(() => ReviewInstallAsync(app, "repair"))));
        if (app.Previous is string old && Version.TryParse(old, out var prev) &&
            Version.TryParse(app.Version, out var current) && prev < current)
            manage.Children.Add(ActionButton($"Restore {old}…", () => ExclusiveAsync(async () =>
            {
                if (!await ConfirmAsync($"Restore {app.Title} {old}?", "Close the app and turn off automatic updates first. Hub verifies both packages. Personal files and preferences stay in place.", "Restore", preferCancel: true)) return;
                await CallAsync(new { op = "rollback", name = app.Name, previous = old, from = app.Version, created = app.Created, approved = true });
                await LogInstallAsync("Restored", app, old);
                await ClearReviewAsync();
                await ReadLibraryAsync();
                await RememberAsync($"Restored {app.Title} {old}", app.Name);
            })));
        library.Children.Add(manage);
        var explore = Stack(Heading("Explore"));
        var hint = app.Handoff == app.Detail ? TaskHint(app) : app.Handoff;
        if (hint != app.Detail) explore.Children.Add(Hint(hint));
        var preview = RustyUi.Toolbar();
        preview.Children.Add(SectionAction("Take a tour", () => AppTourAsync(app)));
        if (HasSample(app)) preview.Children.Add(ActionButton("Try a sample", () => TrySampleAsync(app), glyph: "\uE768"));
        preview.Children.Add(SectionAction("Preview & release notes", () => PreviewAsync(app), "\uE946"));
        explore.Children.Add(preview);
        if (compareWith != null && compareWith.Name != app.Name)
            explore.Children.Add(ActionButton($"Compare with {compareWith.Title}", () => CompareAsync(app)));
        detail.Children.Add(Card(explore));
        detail.Children.Add(Fold("Privacy & requirements", PrivacyCard(app)));
        detail.Children.Add(Fold("Installation & recovery", library,
            app.Issue != null || problems.ContainsKey(app.Name) || measurementIssues.ContainsKey(app.Name)));
        var similar = VisibleApps.Where(a => a.Name != app.Name && a.Group == app.Group)
            .OrderByDescending(a => Similarity(app, a)).ThenBy(a => a.Title).Take(3).ToArray();
        if (similar.Length > 0)
            detail.Children.Add(Stack(Heading("Related apps"), RustyUi.Toolbar(similar.Select(a =>
            {
                var button = Jump(a.Title, () => ShowApp(a));
                button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { IconFor(a.Name, 24), RustyUi.Cell(a.Title) } };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"View {a.Title} details");
                ToolTipService.SetToolTip(button, a.Detail);
                return button;
            }).ToArray())));
    }

    private static int Similarity(Product first, Product other)
    {
        static IEnumerable<string> Words(Product p) => p.Detail.ToLowerInvariant().Split(' ', ',', '.').Where(w => w.Length > 3);
        return Words(first).Intersect(Words(other)).Count();
    }

    private static string TaskHint(Product app) => app.Name switch
    {
        "Fit" => "Choose this when a photo, video or PDF is too large for an upload.",
        "FileCompressor" => "Choose this to put many files into a single archive.",
        "ImageConverter" => "Choose this to change a picture’s format or dimensions.",
        "Pulse" => "Check what is using the CPU or memory when your PC feels slow.",
        "SpeedTest" => "Compare upload and download speeds, latency and network performance.",
        "Extend" => "Choose this for extra desktop space. To show the same content on both screens, use Mirror.",
        "Cam" => "Use a phone in place of a webcam. To style video from an existing camera, use Webcam.",
        "Glide" => "Move a pointer between paired computers. To send just a file, use Relay.",
        "Scrub" => "Remove hidden details from a copy. To cover visible text in a screenshot, use Mask.",
        "Origin" => "Search your own collection for a matching image instead of guessing a filename.",
        "Relay" => "Choose Phone or browser and scan the QR code. Apple devices can share received files via AirDrop where supported. Your PC does not appear in AirDrop.",
        _ => app.Handoff
    };

    private static string? SetupNote(Product app) => app.Name switch
    {
        "Extend" => "A second desktop needs a compatible Virtual Display Driver (MttVDD). Extend does not install it.",
        "Cam" => "Preview works on its own. Calls need OBS Virtual Camera for video and a virtual audio cable for the microphone.",
        "Cue" => "Voice following needs microphone access and a Windows desktop speech language. Timed reading works without a microphone.",
        "Deck" => "PDF pages and screenshots need a Windows OCR language. You can also use text or paste notes.",
        "Jump" => "Works with standard Open and Save dialogs that expose an English Windows address bar. Enable the shortcut in Jump.",
        "Books" => "Read-aloud needs an installed Windows voice. Books opens DRM-free files only.",
        "Translate" => "Use Windows OCR to read text. Translation needs LibreTranslate with language models running on this PC.",
        "Inbox" => "The ZIP and MSI support local feeds and history. Live Windows notifications require a registered MSIX and notification access.",
        "Arcade" => "Keyboard controls work without a driver. Virtual gamepads need compatible ViGEmBus and ViGEmClient components.",
        "Focus" => "Website blocking needs the included browser extension for Edge or Chrome. Keep Focus open for scheduled sessions.",
        "Island" => "Call status needs a connected Call State provider or a live status file from your calling app.",
        _ => null
    };

    private static StackPanel PrivacyCard(Product app)
    {
        var connectivity = app.Name switch
        {
            "SpeedTest" => "Internet for online tests; local network for LAN tests in supported versions.",
            "Relay" or "LocalNetworkChatter" or "Mirror" or "Portal" => "Uses your network for connected devices.",
            "Chorus" or "Forms" or "Hearth" or "Arcade" or "Booth" or "Extend" or "Director" or "Cam" =>
                "Start a room to connect browsers on a trusted local network. Keep its QR code private. Stop the room to revoke access.",
            "Glide" => "Shares controls with a paired computer on your local network.",
            "Fetch" or "Reader" or "Radio" or "Patch" => "Online services are needed for remote content.",
            "Fit" or "Peek" or "Delta" or "DevTools" or "FileCompressor" or "ImageConverter" or "Paper" or "Print" or
                "Origin" or "Scrub" or "Savepoint" or "Books" or "Stitch" or "Studio" or "Jump" or "Cue" or
                "Crate" or "Floorplan" or "Deck" or "Chord" =>
                "Core file tasks work offline.",
            _ => "Network requirements depend on the selected feature. Check the app guide."
        };
        var card = Stack(Note(connectivity), Hint(app.Name == "Pulse" ? "Can keep monitoring in the tray until you exit." :
            "Hub does not enable background activity or request elevation on this app’s behalf."),
            Hint("App settings stay on this PC. Package removal does not erase them. Review the app guide for data, permissions and background features."),
            app.Preview?.Contains("-local.", StringComparison.Ordinal) == true
                ? Hint("Local preview. Open the app and press Ctrl+Alt+J to search its offline guide.")
                : ActionButtonForGuide(app));
        if (SetupNote(app) is string setup) card.Children.Insert(0, Note(setup));
        return card;
    }

    private static HyperlinkButton ActionButtonForGuide(Product app) => new()
    {
        Content = "App guide on GitHub", NavigateUri = new Uri($"https://github.com/rusty-win-tools/{app.Name}#readme")
    };

    private async Task CompareAsync(Product app)
    {
        if (compareWith == null)
        {
            compareWith = app;
            ShowProduct();
            Notify($"Select another app, then choose Compare with {app.Title}.");
            return;
        }
        var first = FindApp(compareWith.Name);
        compareWith = null;
        ShowProduct();
        if (first.Name == app.Name) return;
        FrameworkElement Column(Product p) => Stack(IconFor(p.Name, 46), Heading(p.Title),
            Hint(p.Status), Note(p.Detail), Hint(TaskHint(p)), PrivacyCard(p));
        await AskAsync("Compare apps", RustyUi.Cells((Column(first), 1), (Column(app), 1)), "Done", "");
    }
}
