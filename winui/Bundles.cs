using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Bundle(string Title, string Description, string[]? Names);

    private static readonly Bundle SuperBundle = new("Super Bundle",
        "Every app in Hub, including new apps as they join the catalog.", null);
    private IEnumerable<Bundle> Bundles => BuiltInBundles.Concat(preferences.Bundles.Select(b => new Bundle(
        b.Title, "Your collection. Edit or share it from the bundle menu.", b.Apps)));
    private static readonly Bundle[] BuiltInBundles =
    [
        new("Windows essentials", "Preview, collect, compress and share everyday files.",
            ["Peek", "Fit", "Relay", "Shelf", "Unpack"]),
        SuperBundle,
        new("Rusty Connect", "Use a phone or tablet with your computer, share files and control another PC.",
            ["Relay", "Mirror", "Portal", "Extend", "Glide", "Cam"]),
        new("Live production", "Switch cameras, follow a script, present and collect audience feedback.",
            ["Director", "Cam", "Cue", "Spotlight", "Stage", "Forms"]),
        new("Family and home", "Organize chores, belongings and rooms, and play music together.",
            ["Hearth", "Crate", "Floorplan", "Chorus", "Booth"]),
        new("Study and focus", "Read, translate, practice shortcuts and review flashcards without distractions.",
            ["Books", "Translate", "Deck", "Chord", "Focus"]),
        new("Game night", "Connect phone controllers, protect saves and share the action.",
            ["Arcade", "Savepoint", "Replay", "Mirror"]),
        new("Desktop shortcuts", "Reach project folders, type templates and catch up on notifications.",
            ["Jump", "Expand", "Inbox", "Island"]),
        new("Developer toolkit", "Work in a terminal, manage repositories and monitor performance.",
            ["Terminal", "DevTools", "Fleet", "Pulse"]),
        new("Photo and video studio", "Pick the best shots, edit clips and clean up audio.",
            ["Photos", "Canvas", "ImageConverter", "Cut", "Wave", "Frame", "Studio", "Origin"]),
        new("PC maintenance", "Find slowdowns, investigate crashes and free up storage.",
            ["Pulse", "Boot", "Crash", "SpeedTest", "Clear"]),
        new("Office productivity", "Plan the day, take notes and finish documents.",
            ["Notes", "Agenda", "Clock", "Shelf", "Paper", "Print"]),
        new("Files and backup", "Organize folders, compare copies and recover earlier versions.",
            ["Commander", "Batch", "Delta", "Sync", "Rewind", "FileCompressor"]),
        new("Home network", "Check Wi-Fi, measure speed and share files across devices.",
            ["Network", "SpeedTest", "LocalNetworkExplorer", "Relay", "LocalNetworkChatter"]),
        new("Meetings and presentations", "Plan calls, present a window and review meeting notes.",
            ["Zones", "Preflight", "Webcam", "Stage", "Captions", "Minutes"]),
        new("PDF and scanning", "Scan pages, extract text, mark up PDFs and print.",
            ["Scanner", "Lens", "Carbon", "Paper", "Print"]),
        new("Writing and research", "Compare sources, outline ideas and publish a draft.",
            ["Reader", "Evidence", "Notes", "Outline", "MarkdownEditor", "Writer"]),
        new("Money and invoices", "Track purchases, recurring charges and billable hours.",
            ["Receipts", "Ledger", "Hours", "Tally", "Grid"]),
        new("Desktop setup", "Organize windows, displays, the taskbar and backgrounds.",
            ["PowerToys", "Orbit", "Dock", "Tray", "Bar", "Scenes"]),
        new("Laptop essentials", "Check battery health, sleep activity and paired devices.",
            ["Battery", "Sleep", "Awake", "Bluetooth", "Dock"]),
        new("Screen capture", "Record a window, annotate screenshots and hide sensitive details.",
            ["Replay", "Canvas", "Mask", "Lens", "Ghost", "Stitch", "Scrub"]),
        new("Data and logs", "Explore spreadsheets, query SQLite and inspect logs.",
            ["Grid", "Query", "Bench", "LogViewer", "Diagram"])
    ];

    private bool CanInstall(Product app) => !app.Available && app.Issue == null && PendingPlan(app) == null;

    private IEnumerable<Product> BundleApps(Bundle bundle) =>
        bundle.Names is { } names ? names.Select(FindApp) :
            apps.OrderByDescending(CanInstall).ThenBy(Hidden).ThenBy(app => app.Title);

    private Button CollectionTile(string title, string[]? names, Func<Task> action)
    {
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        string summary;
        if (names == null)
        {
            icons.Children.Add(RustyUi.Mark("\uE8F1", size: 28));
            icons.Children.Add(RustyUi.Badge($"{apps.Count} apps"));
            summary = SuperBundle.Description;
        }
        else
        {
            foreach (string id in names.Take(4)) icons.Children.Add(IconFor(id, 28));
            if (names.Length > 4) icons.Children.Add(RustyUi.Badge($"+{names.Length - 4}"));
            summary = string.Join(", ", names.Select(n => FindApp(n).Title));
        }
        var next = new FontIcon { Glyph = "\uE76C", Style = StyleFor("ActionGlyph"), FontSize = 15 };
        var body = Stack(Row(icons, new Grid(), next), Heading(title), Hint(summary));
        var tile = Tile($"Customize {title}: {summary}", body, action);
        tile.VerticalContentAlignment = VerticalAlignment.Top;
        ToolTipService.SetToolTip(tile, $"Customize the {title} collection");
        return tile;
    }

    private Task ShowBundlesAsync() => ShowBundlesAsync(BuiltInBundles[0]);

    private async Task ShowBundlesAsync(Bundle bundle)
    {
        bool compact = Root.ActualHeight < 480;
        var bundles = Bundles.ToArray();
        var selector = new ComboBox { ItemsSource = bundles.Select(b => b.Title).ToList(),
            HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(selector, "Choose a bundle");
        var description = Hint("");
        var total = Hint("");
        var filter = new TextBox { PlaceholderText = "Search this bundle by app, category or task" };
        AutomationProperties.SetName(filter, "Search this bundle");
        var empty = Hint("No matches. Try another app, category or task.");
        var list = Stack(empty);
        list.Spacing = 5;
        var count = Hint("");
        var guidance = Hint("");
        var choices = new Dictionary<Product, CheckBox>();
        var selections = new Dictionary<string, HashSet<string>>();
        var select = new Button { Style = StyleFor("SectionAction") };
        var clear = new Button { Style = StyleFor("SectionAction") };
        ContentDialog? dialog = null;
        Func<Task>? after = null;
        var more = IconButton("\uE712", "Create, share or save a bundle offline");
        var follow = IconButton("\uE7F4", "Follow bundle");
        void ShowOptions(Bundle current)
        {
            var menu = new MenuFlyout();
            void Option(string title, Func<Task> action)
            {
                var item = new MenuFlyoutItem { Text = title };
                item.Click += (_, _) => { after = action; dialog?.Hide(); };
                menu.Items.Add(item);
            }
            var personal = preferences.Bundles.Find(b => b.Title == current.Title);
            Option("Create custom bundle…", () => EditBundleAsync(null, []));
            if (personal != null)
            {
                Option("Edit collection…", () => EditBundleAsync(personal, personal.Apps));
                Option("Remove collection…", () => DeleteBundleAsync(personal));
            }
            Option("Share app list…", () => ExportBundleAsync(current));
            Option("Import app list…", ImportBundleAsync);
            menu.Items.Add(new MenuFlyoutSeparator());
            Option("Save offline pack…", () => CreatePackAsync(BundleApps(current).Where(a => !Hidden(a)).Select(a => a.Name).ToArray()));
            Option("Install offline pack…", ImportPackAsync);
            more.Flyout = menu;
            bool following = profile.Following.ContainsKey(current.Title);
            follow.Content = new FontIcon { Glyph = following ? "\uE73E" : "\uE7F4", FontSize = 15 };
            var title = following ? "Unfollow bundle" : "Follow bundle for new apps";
            AutomationProperties.SetName(follow, title);
            ToolTipService.SetToolTip(follow, title);
            description.Text = current.Description + (following ? "  ·  Following" : "");
        }
        follow.Click += async (_, _) => await GuardAsync(async () =>
        {
            var current = bundles[selector.SelectedIndex];
            if (!profile.Following.Remove(current.Title))
                profile.Following[current.Title] = BundleApps(current).Select(a => a.Name).ToArray();
            ShowOptions(current);
            await SaveWorkspaceAsync();
        });

        IEnumerable<string> Selected() => choices.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key.Name);

        void Update()
        {
            bool filtered = !string.IsNullOrWhiteSpace(filter.Text);
            int shown = choices.Values.Count(c => c.Visibility == Visibility.Visible);
            int available = choices.Values.Count(c => c.IsEnabled);
            int selected = Selected().Count();
            count.Text = available == 0 ? "No new apps to install." : $"{selected} of {available} selected";
            if (filtered) count.Text += $"  ·  {shown} shown";
            empty.Visibility = ShowIf(shown == 0);
            select.Content = filtered ? "Select shown" : "Select all";
            clear.Content = filtered ? "Clear shown" : "Clear selection";
            select.IsEnabled = choices.Any(pair => pair.Value.Visibility == Visibility.Visible &&
                pair.Value.IsEnabled && pair.Value.IsChecked != true && !Hidden(pair.Key));
            clear.IsEnabled = choices.Values.Any(c => c.Visibility == Visibility.Visible && c.IsChecked == true);
            if (dialog != null) dialog.IsPrimaryButtonEnabled = selected > 0;
        }

        void SelectShown(bool value)
        {
            foreach (var (app, box) in choices)
                if (box.Visibility == Visibility.Visible && box.IsEnabled && (!value || !Hidden(app)))
                    box.IsChecked = value;
            Update();
        }

        void Filter()
        {
            var words = filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var (app, box) in choices)
                box.Visibility = ShowIf(MatchesAppFilter(app, words));
            Update();
            if (!compact && list.IsLoaded) list.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
        }

        select.Click += (_, _) => SelectShown(true);
        clear.Click += (_, _) => SelectShown(false);
        filter.TextChanged += (_, _) => Filter();
        selector.SelectionChanged += (_, args) =>
        {
            if (selector.SelectedIndex < 0) return;
            if (args.RemovedItems.FirstOrDefault() is string previous) selections[previous] = Selected().ToHashSet();
            var selection = bundles[selector.SelectedIndex];
            var saved = selections.GetValueOrDefault(selection.Title);
            ShowOptions(selection);
            choices.Clear();
            list.Children.Clear();
            list.Children.Add(empty);
            filter.Text = "";
            foreach (var app in BundleApps(selection))
            {
                bool hidden = Hidden(app), canInstall = CanInstall(app);
                var choice = AppChoice(app, hidden ? $"Hidden  ·  {app.Detail}" : app.Detail, showStatus: !canInstall);
                choice.IsEnabled = canInstall;
                choice.IsChecked = canInstall && (saved?.Contains(app.Name) ?? !hidden);
                choice.Click += (_, _) => Update();
                list.Children.Add(choice);
                choices.Add(app, choice);
            }
            total.Text = $"{choices.Count} apps";
            guidance.Text = choices.Keys.Any(app => CanInstall(app) && Hidden(app))
                ? "Select hidden apps individually. You’ll review downloads first."
                : "Check GitHub for versions and sizes before downloading.";
            Filter();
        };
        selector.SelectedItem = bundle.Title;
        var selectionBar = Row(new Grid(), count, RustyUi.Toolbar(select, clear));
        selectionBar.ColumnSpacing = 0;
        var header = Stack(Row(RustyUi.Mark("\uE8F1", size: 32), selector, RustyUi.Toolbar(total, follow, more)), description,
            RustyUi.SearchField(filter), selectionBar, guidance);
        if (Root.ActualHeight < 600) header.Spacing = 4;
        if (!await AskAsync("App bundles", compact ? Stack(header, list) : list, "Check releases",
            fixedHeader: compact ? null : header,
            configure: prompt =>
            {
                dialog = prompt;
                prompt.DefaultButton = ContentDialogButton.None;
                if (prompt.Content is FrameworkElement body) body.Width = Math.Min(448, Root.ActualWidth - 104);
                Update();
            }))
        {
            if (after != null) await after();
            return;
        }
        await InstallGroupAsync(Selected().ToArray(), bundles[selector.SelectedIndex].Title);
    }

    private async Task<List<Offer>> CheckGroupAsync(Product[] missing, StackPanel review, bool pack = false)
    {
        var offers = new List<Offer>();
        StartBatch(missing.Length);
        try
        {
            updateState.Text = "Checking GitHub releases for the selected apps…";
            await CallAsync(new { op = "startCatalog", approved = true, beta = profile.BetaUpdates });
            for (int i = 0; i < missing.Length && !stopAfterCurrent; i++)
            {
                var app = missing[i];
                updateState.Text = $"Checking {app.Title}  ·  {i + 1} of {missing.Length}";
                try
                {
                    if (await ReviewAsync(app, batch: true, mode: pack ? "pack" : "bundle") is Offer offer)
                    {
                        offers.Add(offer);
                        review.Children.Add(Row(IconFor(app.Name, 32), Label(app.Title),
                            Hint(pack ? $"{offer.DisplayVersion} · {SizeOf(offer.Size)}" : Change(offer))));
                    }
                }
                catch (PreviewException e) when (!e.Disconnected)
                {
                    listings[app.Name] = (null, e.Message);
                    review.Children.Add(Hint($"{app.Title} skipped: {Friendly(e.Message)}"));
                    ReportDownload(app, Friendly(e.Message), pack ? null : "install");
                }
                progress.Value = i + 1;
            }
            return offers;
        }
        finally
        {
            EndBatch();
            await CallAsync(new { op = "endCatalog" });
        }
    }

    private Task InstallGroupAsync(string[] names, string title = "App bundle") => ExclusiveAsync(async () =>
    {
        var missing = names.Distinct().Select(FindApp).Where(CanInstall).ToArray();
        if (missing.Length == 0) { Notify("No new installations selected."); return; }
        if (!await BeginReviewAsync()) return;
        GoTo(Pages.Updates);
        results.Children.Clear();
        try
        {
            var review = Stack(Hint($"Windows {arch}  ·  GitHub / rusty-win-tools"),
                Hint("Hub verifies the size, SHA-256 checksum, app identity, version and architecture before installing each package."));
            var offers = await CheckGroupAsync(missing, review);
            if (stopAfterCurrent)
            {
                Notify("Release check stopped. No packages downloaded.");
                return;
            }
            if (offers.Count == 0)
            {
                Notify("No packages were available. Review Downloads to retry.", InfoBarSeverity.Warning);
                return;
            }
            var count = offers.Count == 1 ? "1 app" : $"{offers.Count} apps";
            int skipped = missing.Length - offers.Count;
            var total = SizeOf(offers.Sum(o => o.Size));
            updateState.Text = $"{count} ready for review  ·  {total}";
            if (skipped > 0) review.Children.Insert(0, Hint($"{skipped} unavailable and skipped."));
            var plan = new InstallPlan(folder, offers);
            review.Children.Insert(0, plan.Panel);
            if (!await AskAsync($"Install {count} · {total}?", review, "Confirm installation", validate: plan.Validate, preferCancel: true))
            {
                Notify("No packages downloaded.");
                return;
            }
            if (!await PlanDownloadsAsync(offers, plan.Due, InstallGroup(title), false)) return;
            queue.AddRange(offers.Select(o => o.App.Name));
            ShowPlans();
            ShowDownloads();
            StartBatch(offers.Count);
            int completed = 0;
            for (int i = 0; i < offers.Count && !stopAfterCurrent; i++)
            {
                var offer = offers[i];
                updateState.Text = $"Installing {offer.App.Title}  ·  {i + 1} of {offers.Count}";
                try
                {
                    if (!await ApplyAsync(offer)) return;
                    completed++;
                }
                catch (PreviewException e) when (!e.Disconnected) { Notify(Friendly(e.Message), InfoBarSeverity.Warning); }
                progress.Value = i + 1;
            }
            Notify($"Installed {completed} of {count}. See Update history to undo this bundle.");
        }
        finally
        {
            EndBatch();
            if (stopAfterCurrent) await CancelRemainingAsync();
            queue.Clear();
            ShowPlans();
            ShowDownloads();
            await ClearReviewAsync();
            await ReadLibraryAsync();
        }
    });
}
