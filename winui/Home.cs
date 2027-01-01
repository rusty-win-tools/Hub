using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private HubProfile profile = new();
    private WorkspaceState preferences => profile.Workspace;
    private bool profileLoaded;
    private readonly HomeSpotlight spotlight = new();
    private TextBox homeSearch => spotlight.Search;
    private readonly StackPanel home = new() { Spacing = 20 };
    private readonly ListView homeResults = new() { IsItemClickEnabled = true, Visibility = Visibility.Collapsed };
    private readonly ScrollViewer homeView = new() { Padding = new(0, 0, 8, 8) };
    private readonly StackPanel myApps = new() { Spacing = 14 };
    private readonly StackPanel favorites = new() { Spacing = 14 };
    private readonly StackPanel homeCommands = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Dictionary<HubEvent, string[]> recentFiles = [];
    private int queryToken;
    private long usedBytes, sharedBytes;
    private bool measured;

    private static ScrollViewer Scroll(UIElement content) => new() { Content = content, Padding = new(0, 0, 8, 8) };
    private Product FindApp(string name) => apps.FirstOrDefault(a => a.Name == name)
        ?? throw new InvalidOperationException("This app isn’t in the current library.");
    private bool Hidden(Product app) => preferences.Hidden.Contains(app.Name) || preferences.HiddenGroups.Contains(app.Group);
    private IEnumerable<Product> VisibleApps => apps.Where(app => !Hidden(app));
    private HashSet<string> KnownApps => apps.Select(app => app.Name).ToHashSet();
    private HashSet<string> Groups => apps.Select(app => app.Group).ToHashSet();

    private static Dictionary<string, int> Ranks(JsonElement response) =>
        response.EnumerateArray().Select((id, rank) => (Name: id.ToString(), Rank: rank)).ToDictionary(x => x.Name, x => x.Rank);

    private async Task LoadWorkspaceAsync()
    {
        if (profileLoaded) return;
        var stored = await bridge.ReadAsync<HubProfile>(new { op = "workspace" });
        stored.Validate(KnownApps, Groups);
        profile = stored;
        profileLoaded = true;
        InitDesktop();
        ApplyAccent();
        BuildDesktopSettings();
        await StartWorkspaceFeaturesAsync();
    }

    private async Task SaveWorkspaceAsync()
    {
        if (!profileLoaded) throw new InvalidOperationException("Wait for the local library to load.");
        profile.Validate(KnownApps, Groups);
        await CallAsync(new { op = "workspace", save = profile });
    }

    private async Task RememberAsync(string action, string? app = null, string? task = null, string[]? files = null,
        bool launched = false)
    {
        if (!preferences.RememberActivity) return;
        var entry = new HubEvent(DateTimeOffset.Now, action, app, task);
        if (app != null && launched) RecordLaunch(app);
        profile.Activity.Insert(0, entry);
        if (files is { Length: > 0 }) recentFiles[entry] = files;
        while (profile.Activity.Count > 80)
        {
            recentFiles.Remove(profile.Activity[^1]);
            profile.Activity.RemoveAt(profile.Activity.Count - 1);
        }
        await SaveWorkspaceAsync();
        RefreshWorkspace();
    }

    private async Task<int> LaunchAsync(Product app, string? source = null)
    {
        var response = await CallAsync(new { op = "open", name = app.Name, source = source ?? app.Source });
        var pid = response.GetProperty("pid").GetInt32();
        ObserveExit(app.Name, pid);
        await RememberAsync($"Opened {app.Title}", app.Name, launched: true);
        return pid;
    }

    private Task UseAppAsync(Product app) => ExclusiveAsync(async () =>
    {
        var current = FindApp(app.Name);
        if (!current.Available)
        {
            if (current.Issue != null) { ShowApp(current); return; }
            if (!await ReviewInstallAsync(current, "open")) return;
            current = FindApp(app.Name);
        }
        await LaunchAsync(current);
    });

    private void ShowApp(Product app)
    {
        int origin = hostIndex == Pages.Discover ? catalogOrigin : hostIndex;
        if (hostIndex != Pages.Discover) GoTo(Pages.Discover);
        ResetFilters(Hidden(app) ? 6 : 0);
        var target = catalog.Items.OfType<ListViewItem>().FirstOrDefault(item => (item.Tag as Product)?.Name == app.Name);
        if (target == null) return;
        catalog.SelectedItem = target;
        catalogOrigin = origin;
        SetCatalogView(origin >= 0 ? CatalogView.LinkedApp : CatalogView.Selection);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (hostIndex != Pages.Discover || !ReferenceEquals(catalog.SelectedItem, target)) return;
            if (compactCatalog)
            {
                catalogBack.Focus(FocusState.Programmatic);
                return;
            }
            catalog.UpdateLayout();
            catalog.ScrollIntoView(target, ScrollIntoViewAlignment.Leading);
            target.Focus(FocusState.Programmatic);
        });
    }

    private Button Jump(string title, Action action) => ActionButton(title, () =>
    {
        action();
        return Task.CompletedTask;
    });

    private async Task<bool> AskAsync(string title, UIElement content, string accept, string cancel = "Cancel",
        Func<string?>? validate = null, bool preferCancel = false, FrameworkElement? fixedHeader = null,
        Action<ContentDialog>? configure = null)
    {
        if (hostDialog || hostClosing) return false;
        hostDialog = true;
        try
        {
            double height = Math.Clamp(Root.ActualHeight - 245, 150, 510);
            var scroll = new ScrollViewer { Padding = new(3, 3, 12, 3), Margin = new(-3, -3, -12, -3) };
            FrameworkElement body = scroll;
            if (fixedHeader == null) scroll.MaxHeight = height;
            else
            {
                body = Body(fixedHeader, scroll);
                body.Height = height;
            }
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = title,
                Content = body,
                PrimaryButtonText = accept, CloseButtonText = cancel,
                DefaultButton = preferCancel ? ContentDialogButton.Close : ContentDialogButton.Primary
            };
            if (validate == null) scroll.Content = content;
            else
            {
                var error = new InfoBar { Severity = InfoBarSeverity.Warning };
                scroll.Content = Stack(error, content);
                dialog.PrimaryButtonClick += (_, args) =>
                {
                    if (validate() is not string message) return;
                    args.Cancel = true;
                    error.Message = message;
                    error.IsOpen = true;
                    scroll.ChangeView(null, 0, null, true);
                };
            }
            configure?.Invoke(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { hostDialog = false; }
    }

    private static Expander Fold(string title, UIElement body, bool expanded = false) => new()
    {
        Header = title, Content = body, IsExpanded = expanded, HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private void BuildHome()
    {
        homeView.Content = home;
        homeResults.ItemContainerStyle = StyleFor("ResultItem");
        AutomationProperties.SetName(homeResults, "Matching tasks and apps");
        homeResults.ItemClick += async (_, args) =>
        {
            if (args.ClickedItem is FrameworkElement { Tag: Func<Task> open }) await GuardAsync(open);
        };
        homeSearch.TextChanged += async (_, _) => await GuardAsync(SearchHomeAsync);
        homeSearch.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key is VirtualKey.Down or VirtualKey.Up && homeResults.Items.Count > 0)
            {
                e.Handled = true;
                int next = homeResults.SelectedIndex + (e.Key == VirtualKey.Down ? 1 : -1);
                homeResults.SelectedIndex = Math.Clamp(next, 0, homeResults.Items.Count - 1);
                homeResults.ScrollIntoView(homeResults.SelectedItem);
                return;
            }
            if (e.Key != VirtualKey.Enter || string.IsNullOrWhiteSpace(homeSearch.Text)) return;
            e.Handled = true;
            await GuardAsync(async () =>
            {
                if (homeResults.Items.Count == 0) await SearchHomeAsync(immediate: true);
                if (hostIndex == Pages.Home && homeResults.SelectedItem is FrameworkElement { Tag: Func<Task> open }) await open();
            });
        };
        var layout = Body(spotlight, new Grid { Children = { homeView, homeResults } });
        layout.RowSpacing = 16;
        layout.SizeChanged += (_, args) => spotlight.SetCompact(miniMode || args.NewSize.Height < 400);
        AddPage("Home", "\uE80F", layout, async () =>
        {
            await EnsureLibraryAsync();
            RenderHome();
        }, homeCommands);
        HomeCommands();
    }

    private void HomeCommands()
    {
        homeCommands.Children.Clear();
        if (!miniMode) homeCommands.Children.Add(ExploreMenu());
        homeCommands.Children.Add(miniMode ? SectionAction("Open files", () => AddPathAsync(false), "\uE8B7")
            : SectionAction("What's new", LoadNewsAsync, "\uE895"));
        var mode = Jump(miniMode ? "Full Hub" : "Mini Hub", () => SetMini(!miniMode));
        ToolTipService.SetToolTip(mode, miniMode ? "Return to full Hub (Esc)" : "Open the compact launcher (Ctrl+K)");
        homeCommands.Children.Add(mode);
    }

    private void BuildLibraryPages()
    {
        AddPage("My Apps", "\uE8F1", Scroll(myApps), async () =>
        {
            await EnsureLibraryAsync();
            await MeasureAsync();
            RenderLibrary();
        }, RustyUi.Toolbar(SectionAction("Activity", ShowActivityAsync, "\uE81C"), ActionButton("Refresh", RefreshAsync, glyph: "\uE72C"),
            ManagedUpdatesButton("\uE895")));
        AddPage("Favorites", "\uE734", Scroll(favorites), () =>
        {
            RenderFavorites();
            return Task.CompletedTask;
        }, SectionAction("All tools", () => { GoTo(Pages.Tools); return Task.CompletedTask; }, "\uE90F"));
    }

    private void FocusHome()
    {
        homeSearch.Focus(FocusState.Keyboard);
        homeSearch.SelectAll();
    }

    private Button ClearSearchButton(TextBox field) => Jump("Clear search", () =>
    {
        field.Text = "";
        field.Focus(FocusState.Keyboard);
    });

    private void RefreshWorkspace()
    {
        if (!profileLoaded) return;
        switch (hostIndex)
        {
            case Pages.Home: RenderHome(); break;
            case Pages.MyApps: RenderLibrary(); break;
            case Pages.Favorites: RenderFavorites(); break;
            case Pages.Spaces: RenderSpaces(); break;
            case Pages.Settings: BuildDesktopSettings(); break;
        }
    }

    private Task SearchHomeAsync() => SearchHomeAsync(immediate: false);

    private async Task SearchHomeAsync(bool immediate)
    {
        int revision = ++queryToken;
        var query = homeSearch.Text.Trim();
        int selected = immediate ? homeResults.SelectedIndex : 0;
        homeResults.Items.Clear();
        homeResults.Header = null;
        homeResults.Visibility = ShowIf(query.Length != 0);
        homeView.Visibility = ShowIf(query.Length == 0);
        if (query.Length == 0) { RenderHome(); return; }
        if (!immediate) await Task.Delay(130);
        if (revision != queryToken) return;
        var ranks = Ranks(await CallAsync(new { op = "matches", query }));
        if (revision != queryToken || !profileLoaded) return;
        var found = VisibleApps.Where(a => ranks.ContainsKey(a.Name)).OrderBy(a => ranks[a.Name]).ToArray();
        var exact = found.FirstOrDefault(a => a.Title.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            a.Name.Equals(query, StringComparison.OrdinalIgnoreCase));
        void AddApp(Product app)
        {
            var action = app.Available ? "Open" : app.Issue != null ? "Review" : "Install & open…";
            var details = IconButton("\uE946", $"View {app.Title} details");
            var row = AddMatch(IconFor(app.Name, 38), app.Title, app.Detail, action, () => UseAppAsync(app), details);
            details.Click += (_, _) =>
            {
                homeResults.SelectedItem = row;
                ShowApp(app);
            };
        }
        if (exact != null) AddApp(exact);
        AddTaskResults(query);
        foreach (var app in found.Where(a => a != exact).Take(miniMode ? 8 : 10)) AddApp(app);
        if (homeResults.Items.Count == 0)
            homeResults.Header = RustyUi.Empty("\uE721", "No matching apps or tasks",
                "Try a file type or task like “compare folders”. Hidden apps stay in Discover → Hidden.", ClearSearchButton(homeSearch));
        else
        {
            var actions = RustyUi.Toolbar();
            if (!miniMode || found.Length == 0)
                actions.Children.Add(Hint(miniMode ? "↑ ↓  Select     Enter  Open" : "↑ ↓  Select     Enter  Open     Esc  Clear"));
            if (found.Length > 0)
                actions.Children.Add(SectionAction($"Show in Discover ({found.Length})", () =>
                {
                    ResetFilters();
                    search.Text = homeSearch.Text;
                    GoTo(Pages.Discover);
                    catalogOrigin = Pages.Home;
                    FitCatalog();
                    return Task.CompletedTask;
                }, "\uE71D"));
            var header = RustyUi.Section("Results", actions);
            header.Margin = new(0, 0, 8, 8);
            homeResults.Header = header;
            homeResults.SelectedIndex = Math.Clamp(selected, 0, homeResults.Items.Count - 1);
            homeResults.ScrollIntoView(homeResults.SelectedItem);
        }
    }

    private Grid AddMatch(FrameworkElement icon, string title, string description, string verb, Func<Task> open, Button? details = null)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (details != null) actions.Children.Add(details);
        actions.Children.Add(Hint(verb));
        var row = Row(icon, AppLabel(title, description), actions);
        row.Tag = open;
        AutomationProperties.SetName(row, $"{title}, {description}, {verb}");
        homeResults.Items.Add(row);
        return row;
    }

    private void AddTaskResults(string query)
    {
        string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Matches(string text) => words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
        void Add(string title, string type, Action action)
        {
            Task Open()
            {
                action();
                return Task.CompletedTask;
            }
            var glyph = type switch { "Space" => "\uE8A9", "Workflow" => "\uE8B1", _ => "\uE90F" };
            AddMatch(RustyUi.Mark(glyph, "MintGlyph", 38), title, type, "Open", Open);
        }
        foreach (var workflow in preferences.Routines.Where(r => Matches(r.Name)))
            Add(workflow.Name, "Workflow", () => OpenTools("routine:" + workflow.Name));
        foreach (var flow in preferences.Flows.Where(f => Matches(f.Name)))
            AddMatch(RustyUi.Mark("\uE8B1", "MintGlyph", 38), flow.Name, "Workflow Builder", "Run…", () => RunFlowAsync(flow));
        foreach (var (other, id) in Alternatives.Where(pair => query.Length >= 3 && Matches(pair.Other)))
        {
            var app = FindApp(id);
            if (!Hidden(app)) AddMatch(IconFor(id, 38), app.Title, $"Alternative for {other} · {app.Detail}", "Tour", () => AppTourAsync(app));
        }
        foreach (var (title, action) in WorkspaceActions().Where(pair => Matches(pair.Key)))
            AddMatch(RustyUi.Mark("\uE90F", "SkyGlyph", 38), title, "Hub action", "Open", action);
        foreach (var space in preferences.Spaces.Where(s => Matches(s.Name)))
            Add(space.Name, "Space", () => ShowSpace(space));
        bool lookingForBundle = query.Contains("bundle", StringComparison.OrdinalIgnoreCase);
        foreach (var bundle in Bundles)
        {
            if (!query.Equals(bundle.Title, StringComparison.OrdinalIgnoreCase) &&
                !(lookingForBundle && Matches($"{bundle.Title} app bundles")) &&
                !(bundle == SuperBundle && (query.Equals("super", StringComparison.OrdinalIgnoreCase) ||
                    query.Equals("all apps", StringComparison.OrdinalIgnoreCase)))) continue;
            int size = bundle.Names?.Length ?? apps.Count;
            AddMatch(RustyUi.Mark("\uE8F1", "ActionGlyph", 38), bundle.Title, $"App bundle  ·  {size} apps",
                "Customize", () => ShowBundlesAsync(bundle));
        }
        foreach (var (key, title) in ToolNames)
        {
            var aliases = key switch
            {
                "checksum" => "checksum hash sha256",
                "color" => "colour picker hex",
                "qr" => "generate qrcode",
                "resize" => "1080p pictures photos",
                "jpeg" => "jpg jpeg pictures",
                "email" => "zip pictures send by mail",
                "zip" => "archive files",
                "pdf" => "5 MB limit reduce size shrink",
                "speed" => "test my wi-fi wifi internet",
                _ => ""
            };
            if (!Matches(title + " " + aliases)) continue;
            if (GuidedTasks.TryGetValue(key, out var guide) && Hidden(FindApp(guide.App))) continue;
            Add(title, guide.App == null ? "Quick action" : $"Task with {FindApp(guide.App).Title}", () => OpenTools(key));
        }
    }

    private Button AppTile(Product app)
    {
        var verb = app.Available ? "Open" : app.Issue != null ? "Review" : "Install & open…";
        var tile = Tile($"{app.Title}, {verb}", Row(IconFor(app.Name, 40), AppLabel(app.Title, verb),
            new FontIcon { Glyph = app.Available ? "\uE76C" : "\uE896", FontSize = 13 }), () => UseAppAsync(app));
        ToolTipService.SetToolTip(tile, app.Detail);
        tile.ContextFlyout = AppMenu(app);
        return tile;
    }

    private FrameworkElement AppRow(Product app)
    {
        var details = Jump("Details", () => ShowApp(app));
        var action = ActionButton(app.Available ? "Open" : app.Issue != null ? "Review" : "Install & open…",
            () => UseAppAsync(app), app.Available);
        AutomationProperties.SetName(action, $"{action.Content} {app.Title}");
        AutomationProperties.SetName(details, $"{app.Title} details");
        return Card(Row(IconFor(app.Name, 36), Stack(Label(app.Title), Hint(app.Detail)),
            RustyUi.Toolbar(details, action)));
    }

    private void RenderHome()
    {
        if (!profileLoaded) return;
        spotlight.SetCompact(miniMode || PageSurface.ActualHeight < 400);
        if (!miniMode)
        {
            var featured = VisibleApps.Where(app => app.Name is "Shelf" or "Paper" or "SpeedTest" or "Canvas").Take(4);
            spotlight.ShowApps(featured.Select(app =>
            {
                var icon = Tile($"View {app.Title} details", IconFor(app.Name, 36), () => { ShowApp(app); return Task.CompletedTask; });
                ToolTipService.SetToolTip(icon, $"{app.Title} · {app.Detail}");
                return icon;
            }));
        }
        if (homeSearch.Text.Trim().Length > 0) { RefreshSearch(); return; }
        home.Children.Clear();
        homeView.ChangeView(null, 0, null, true);
        var sections = new Dictionary<string, UIElement>();
        var frequent = VisibleApps.Where(a => a.Pinned || a.Available && profile.LastOpened.ContainsKey(a.Name))
            .OrderByDescending(a => a.Pinned).ThenBy(FavoriteRank).ThenByDescending(a => profile.LastOpened.GetValueOrDefault(a.Name)).Take(8).ToArray();
        if (frequent.Length > 0)
            sections["Favorites & recent"] = Stack(RustyUi.Section("Favorites & recent", PageLink("All favorites", Pages.Favorites)),
                RustyUi.Tiles(frequent.Select(AppTile), 193));
        if (preferences.PinnedTasks.Count > 0) sections["Pinned tasks"] = PinnedTasks();
        sections["Quick actions"] = Stack(RustyUi.Section("Quick actions", PageLink("All tools", Pages.Tools)),
            RustyUi.Tiles(QuickActions(), 192));
        if (miniMode)
        {
            foreach (var item in sections.Values) home.Children.Add(item);
            return;
        }
        sections["Feature of the day"] = DailyFeature();
        var picks = SuggestedApps();
        if (picks.Length > 0)
        {
            var customize = RustyUi.Toolbar(SectionAction(preferences.Welcomed ? "Personalize" : "Choose interests", InterestsAsync, "\uE771"));
            if (!preferences.Welcomed)
                customize.Children.Add(SectionAction("Not now", async () =>
                {
                    preferences.Welcomed = true;
                    await SaveWorkspaceAsync();
                    RenderHome();
                }));
            sections["Suggested for you"] = Stack(RustyUi.Section("Suggested for you", customize), RustyUi.Tiles(picks.Select(Suggestion), 192));
        }
        var count = apps.Count(Newer);
        var library = Stack(Heading("Your library"), Hint($"{apps.Count(a => a.Available)} on this PC · {VisibleApps.Count()} in Discover"));
        library.Spacing = 3;
        var links = RustyUi.Toolbar(PageLink("My Apps", Pages.MyApps), PageLink("Browse apps", Pages.Discover));
        if (count > 0) links.Children.Add(ActionButton($"Review updates ({count})", CheckManagedAsync, true));
        sections["Your library"] = Card(Row(RustyUi.Mark("\uE71D", "SkyGlyph"), library, links));
        foreach (var key in preferences.Dashboard)
            if (sections.TryGetValue(key, out var content)) home.Children.Add(content);
        if (home.Children.Count == 0) home.Children.Add(RustyUi.Empty("\uE713", "Your dashboard is empty",
            "Pin an app or choose another section.", ActionButton("Customize Home", CustomizeHomeAsync)));
    }

    private Product[] SuggestedApps(bool includeInstalled = false)
    {
        var installedGroups = apps.Where(a => a.Available).Select(a => a.Group).ToHashSet();
        return VisibleApps.Where(a => (includeInstalled || !a.Available) && !a.Pinned && a.Issue == null)
            .OrderByDescending(a => a.Available)
            .ThenByDescending(a => preferences.Interests.Contains(a.Group))
            .ThenByDescending(a => installedGroups.Contains(a.Group))
            .ThenByDescending(a => a.Name is "Fit" or "Pulse" or "Peek" or "Relay")
            .Take(4).ToArray();
    }

    private Button PageLink(string title, int page) => SectionAction(title, () =>
    {
        GoTo(page);
        return Task.CompletedTask;
    });

    private Button BrowseAppsButton() => ActionButton("Browse apps", () =>
    {
        ResetFilters();
        GoTo(Pages.Discover);
        return Task.CompletedTask;
    }, true, "\uE71D");

    private Task ShowTool(string key)
    {
        OpenTools(key);
        return Task.CompletedTask;
    }

    private IEnumerable<Button> QuickActions()
    {
        if (!miniMode)
            yield return QuickTile("\uE8B7", "SkyGlyph", "Open files", "Or drop anywhere", () => AddPathAsync(false));
        (string Key, string Style, string Summary)[] options = [
            ("units", "SkyGlyph", "Length, size and more"),
            ("qr", "MintGlyph", "From text or a link"),
            ("email", "SunGlyph", "Resize and zip"),
            ("zip", "ActionGlyph", "Collect files"),
            ("color", "SkyGlyph", "Copy a hex value"),
            ("checksum", "MintGlyph", "Calculate a hash"),
            ("resize", "SunGlyph", "Change dimensions"),
            ("jpeg", "ActionGlyph", "Create smaller copies")
        ];
        var tools = options.Skip(miniMode ? 0 : 1).Where(option => !preferences.PinnedTasks.Contains(option.Key))
            .Take(miniMode ? 4 : 2).ToArray();
        foreach (var (key, style, summary) in tools)
            yield return QuickTile(ToolGlyph(key), style, ToolNames[key], summary, () => ShowTool(key));
        if (!miniMode || tools.Length == 0)
            yield return QuickTile("\uE8F1", "ActionGlyph", "App bundles", "Includes Super Bundle", ShowBundlesAsync);
    }

    private Button QuickTile(string glyph, string style, string title, string summary, Func<Task> action)
    {
        var text = AppLabel(title, summary);
        text.VerticalAlignment = VerticalAlignment.Center;
        var tile = Tile($"{title}. {summary}", Row(RustyUi.Mark(glyph, style), text), action);
        tile.Padding = new(14, 15, 12, 15);
        return tile;
    }

    private async void RefreshSearch() => await GuardAsync(() => SearchHomeAsync(immediate: true));

    private FrameworkElement Suggestion(Product app)
    {
        var heading = Row(IconFor(app.Name, 42), AppLabel(app.Title, app.Group), new Grid { Width = 21 });
        var content = Stack(heading, Hint(app.Detail));
        content.Spacing = 12;
        var button = Tile($"{app.Title}. {app.Detail}. View details.", content,
            () => { ShowApp(app); return Task.CompletedTask; });
        button.VerticalContentAlignment = VerticalAlignment.Top;
        button.ContextFlyout = AppMenu(app);
        var pin = IconButton("\uE734", $"Pin {app.Title} to Favorites");
        pin.HorizontalAlignment = HorizontalAlignment.Right;
        pin.VerticalAlignment = VerticalAlignment.Top;
        pin.Margin = new(0, 8, 8, 0);
        pin.Click += async (_, _) => await GuardAsync(() => PinAsync(app));
        return new Grid { Children = { button, pin } };
    }

    private async Task InterestsAsync()
    {
        var choices = Groups.Order().Select(group => new CheckBox { Content = group, IsChecked = preferences.Interests.Contains(group) }).ToArray();
        if (!await AskAsync("What do you use this PC for?", Stack(Hint("Choose interests for suggestions on Home. They stay on this PC and can be changed in Settings."),
            RustyUi.Tiles(choices, 145, 2)), "Personalize Home")) return;
        preferences.Interests = choices.Where(c => c.IsChecked == true).Select(c => (string)c.Content).ToHashSet();
        preferences.Welcomed = true;
        await SaveWorkspaceAsync();
        RefreshWorkspace();
    }
}
