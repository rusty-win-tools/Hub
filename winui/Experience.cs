using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private static class Pages
    {
        internal const int Home = 0, Discover = 1, MyApps = 2, Favorites = 3, OpenWith = 4,
            Tools = 5, Spaces = 6, Updates = 7, Settings = 8;
    }

    private sealed record CopyInfo(string Source, string? Version, string? Path);
    private sealed record Product(string Name, string Title, string Group, string Detail,
        string? Version, string? Issue, bool Pinned, string? Shortcut, bool SupportsTheme,
        string Handoff, CopyInfo[] Copies, string? Previous, bool InStore, long? Created, string? Preview)
    {
        internal CopyInfo? External => Copies.FirstOrDefault(c => c.Version != null);
        internal bool Available => Version != null || External != null;
        internal string Source => Version != null ? "Hub" : External?.Source ?? "Hub";
        internal string? DisplayVersion => Preview?.TrimStart('v') ?? Version;
        internal string Status => Version != null ? $"Hub · {DisplayVersion}" :
            External is { } copy ? $"{copy.Source} · {copy.Version}" : Issue != null ? "Needs attention" : "Not installed";
    }
    private sealed record Offer(Product App, string Latest, long Size, long Ticket, string Tag, string Digest)
    {
        internal string DisplayVersion => Tag.TrimStart('v');
    }

    private readonly TextBox search = new() { PlaceholderText = "Search names, features or file types" };
    private readonly ComboBox group = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox collection = new() { Items = { "All apps", "Managed", "Favorites", "Updates", "Ready to install", "Unavailable", "Hidden" },
        SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListView catalog = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
    private readonly TextBlock libraryCount = Hint("Reading the offline catalog…");
    private readonly Border catalogList = new();
    private readonly Border catalogFilters = new();
    private readonly Button catalogBack = new() { Content = "Back to results", Style = StyleFor("SectionAction") };
    private readonly ScrollViewer catalogEmpty = new() { Visibility = Visibility.Collapsed };
    private enum CatalogView { Results, Selection, LinkedApp }
    private CatalogView catalogView;
    private bool compactCatalog, resettingFilters;
    private bool BackToResults => compactCatalog && catalogView == CatalogView.Selection;
    private int catalogOrigin = -1;
    private readonly StackPanel detail = new() { Spacing = 12 };
    private readonly ScrollViewer inspector = new();
    private readonly Dictionary<string, BitmapImage> icons = [];
    private readonly List<Product> apps = [];
    private readonly List<Offer> updates = [];
    private readonly StackPanel results = new() { Spacing = 8 };
    private readonly List<Button> managedUpdatesButtons = [];
    private readonly Panel batchActions = RustyUi.Toolbar();
    private readonly TextBlock updateState = Note("Check GitHub for all managed copies, including apps outside your filters. Review versions and total download size before installing.");
    private readonly ProgressBar progress = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel handoff = new() { Spacing = 10 };
    private readonly Dictionary<string, CheckBox> itemChecks = [];
    private readonly TextBlock selectionCount = Heading("Local items");
    private readonly Button selectionActions = IconButton("\uE712", "Selection options");
    private readonly MenuFlyoutItem copySelection = new() { Text = "Copy files" };
    private readonly Panel outputActions = RustyUi.Toolbar();
    private readonly TextBlock routeHeading = Heading("Compatible apps");
    private readonly StackPanel routeRows = new() { Spacing = 8 };
    private readonly TextBox routeQuery = new() { PlaceholderText = "Search apps or file types", VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<string, (string? Version, string? Issue)> listings = [];
    private readonly StackPanel scanBar = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock scanMessage = Hint("");
    private JsonElement selection;
    private Dictionary<string, int>? matches, routeMatches;
    private string arch = "", folder = "";
    private bool busy, stopAfterCurrent, catalogStopping, manualReport;
    private int searchRevision, routeRevision, selectionRevision;

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Hint(string text)
    {
        var hint = Caption(text);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        hint.VerticalAlignment = VerticalAlignment.Center;
        return hint;
    }

    private static StackPanel Stack(params UIElement[] items)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    private static Border TableHead(Grid columns)
    {
        var head = RustyUi.Inset(columns);
        head.Padding = new(10, 6, 10, 6);
        return head;
    }

    private static Grid TableRow(Grid row)
    {
        row.Margin = new(10, 3, 10, 3);
        return row;
    }

    private static StackPanel AppLabel(string title, string? category = null)
    {
        var name = RustyUi.Cell(title);
        name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var label = Stack(name);
        label.Spacing = 2;
        if (!string.IsNullOrWhiteSpace(category)) label.Children.Add(RustyUi.Cell(category, muted: true));
        return label;
    }

    private void FitCatalog()
    {
        bool empty = catalog.Items.Count == 0;
        bool detailsOnly = !empty && compactCatalog && catalogView != CatalogView.Results;
        catalogFilters.Visibility = ShowIf(!detailsOnly);
        bool returning = catalogOrigin >= 0 && !BackToResults;
        catalogBack.Visibility = ShowIf(detailsOnly || returning);
        catalogBack.Content = returning ? $"Back to {hostPages[catalogOrigin].Item.Content}" : "Back to results";
        ToolTipService.SetToolTip(catalogBack, $"{catalogBack.Content} (Alt+Left or Esc)");
        catalogList.Visibility = ShowIf(!empty && !detailsOnly);
        inspector.Visibility = ShowIf(!empty && (!compactCatalog || detailsOnly));
        catalogEmpty.Visibility = ShowIf(empty);
        Grid.SetColumnSpan(catalogList, compactCatalog ? 2 : 1);
        Grid.SetColumn(inspector, compactCatalog ? 0 : 1);
        Grid.SetColumnSpan(inspector, compactCatalog ? 2 : 1);
    }

    private void SetCatalogView(CatalogView view, bool focus = false)
    {
        catalogView = view;
        FitCatalog();
        if (!focus || !compactCatalog || catalog.SelectedItem is not ListViewItem selected) return;
        if (view != CatalogView.Results) catalogBack.Focus(FocusState.Programmatic);
        else
        {
            catalog.ScrollIntoView(selected);
            selected.Focus(FocusState.Programmatic);
        }
    }

    private void BackFromProduct()
    {
        if (hostIndex != Pages.Discover) return;
        if (BackToResults)
        {
            SetCatalogView(CatalogView.Results, focus: true);
            return;
        }
        if (catalogOrigin < 0) return;
        int origin = catalogOrigin;
        catalogOrigin = -1;
        GoTo(origin);
        if (origin == Pages.Home && homeSearch.Text.Length > 0) FocusHome();
        if (origin == Pages.OpenWith && routeQuery.IsEnabled) routeQuery.Focus(FocusState.Keyboard);
    }

    private static Grid Body(FrameworkElement header, FrameworkElement content)
    {
        var grid = new Grid { RowSpacing = 12 };
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new());
        grid.Children.Add(header);
        Grid.SetRow(content, 1);
        grid.Children.Add(content);
        return grid;
    }

    private void BuildPages()
    {
        CanClosePreviewAsync = async () =>
        {
            if (busy || changingAutomatic) Notify(automaticRunning
                ? "Stop automatic updates after the current app in Settings, then close Hub."
                : "Wait for the current action to finish. You can stop a batch on the Updates page.");
            if (busy || changingAutomatic) return false;
            if (trialTimer.IsEnabled && await CheckTrialsAsync())
            {
                Notify("Close temporary apps before exiting Hub so their packages can be removed.");
                return false;
            }
            await PrepareHubExitAsync();
            return true;
        };
        ReceivePathsAsync = AcceptItemsAsync;
        Root.AllowDrop = true;
        Root.DragOver += (_, args) =>
        {
            if (!hostDialog && !busy && profileLoaded && args.DataView.Contains(StandardDataFormats.StorageItems))
            {
                args.AcceptedOperation = DataPackageOperation.Copy;
                DropGuide.Visibility = Visibility.Visible;
            }
        };
        Root.DragLeave += (_, _) => DropGuide.Visibility = Visibility.Collapsed;
        Root.Drop += async (_, args) =>
        {
            DropGuide.Visibility = Visibility.Collapsed;
            if (hostDialog || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = args.GetDeferral();
            try
            {
                await GuardAsync(async () =>
                {
                    var items = await args.DataView.GetStorageItemsAsync();
                    if (items.Count is < 1 or > 64) throw new InvalidOperationException("Choose up to 64 local files or folders.");
                    await AcceptItemsAsync(items.Select(i => i.Path).ToArray());
                });
            }
            finally { deferral.Complete(); }
        };
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            if (hostIndex == Pages.OpenWith)
            {
                routeQuery.Focus(FocusState.Keyboard);
                routeQuery.SelectAll();
                return;
            }
            if (hostIndex == Pages.Home)
            {
                FocusHome();
                return;
            }
            if (hostIndex == Pages.Discover) SetCatalogView(CatalogView.Results);
            else GoTo(Pages.Discover);
            search.Focus(FocusState.Keyboard);
            search.SelectAll();
        });
        AddAccelerator(VirtualKey.F5, VirtualKeyModifiers.None, async () => await GuardAsync(ScanCatalogAsync));
        AddAccelerator(VirtualKey.K, VirtualKeyModifiers.Control, () => ShowLauncher(true));
        AddAccelerator(VirtualKey.V, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, async () => await GuardAsync(SmartClipboardAsync));
        AddAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (miniMode) SetMini(false);
            else if (hostIndex == Pages.Home) homeSearch.Text = "";
            else BackFromProduct();
        });
        AddAccelerator(VirtualKey.Left, VirtualKeyModifiers.Menu, BackFromProduct);
        AddAccelerator(VirtualKey.U, VirtualKeyModifiers.Control, async () => await GuardAsync(CheckManagedAsync));
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control, async () => await GuardAsync(() => AddPathAsync(false)));
        AddAccelerator(VirtualKey.Enter, VirtualKeyModifiers.Control, async () =>
        {
            if (hostIndex == Pages.Discover && catalog.SelectedItem is ListViewItem { Tag: Product selected })
                await GuardAsync(() => UseAppAsync(selected));
        });
        BuildHome();
        AutomationProperties.SetName(search, "Search the app catalog");
        AutomationProperties.SetName(group, "App category");
        AutomationProperties.SetName(collection, "Library filter");
        AutomationProperties.SetName(catalog, "Available Rusty apps");
        AutomationProperties.SetName(inspector, "Selected app and package actions");
        ToolTipService.SetToolTip(search, "Search by app, feature or file type (Ctrl+F)");
        search.TextChanged += async (_, _) =>
        {
            if (!resettingFilters) await GuardAsync(SearchAsync);
        };
        search.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Down || catalog.SelectedItem is not ListViewItem selected) return;
            e.Handled = true;
            catalog.ScrollIntoView(selected);
            selected.Focus(FocusState.Keyboard);
        };
        group.SelectionChanged += (_, _) => ShowCatalog();
        collection.SelectionChanged += (_, _) => ShowCatalog();
        catalog.SelectionChanged += (_, _) => ShowProduct();
        catalog.PreviewKeyDown += async (_, args) =>
        {
            if (args.Key != VirtualKey.Space || hostDialog || args.KeyStatus.WasKeyDown ||
                catalog.SelectedItem is not ListViewItem { Tag: Product selected }) return;
            args.Handled = true;
            await GuardAsync(() => QuickLookAsync(selected));
        };
        catalog.ItemClick += (_, args) =>
        {
            catalog.SelectedItem = args.ClickedItem;
            SetCatalogView(CatalogView.Selection, focus: true);
        };
        catalogBack.Click += (_, _) => BackFromProduct();
        inspector.Content = detail;
        inspector.Padding = new(0, 0, 8, 8);
        var status = RustyUi.Cell("Library status", muted: true);
        status.TextAlignment = TextAlignment.Right;
        var showDetails = Jump("View details", () => SetCatalogView(CatalogView.Selection, focus: true));
        showDetails.Style = StyleFor("SectionAction");
        showDetails.HorizontalAlignment = HorizontalAlignment.Right;
        showDetails.Visibility = Visibility.Collapsed;
        var column = RustyUi.Cell("App / category", muted: true);
        var entries = Body(TableHead(CatalogColumns(column, new Grid { Children = { status, showDetails } })), catalog);
        entries.RowSpacing = 4;
        catalogList.Child = entries;
        var split = RustyUi.Cells((catalogList, 1.07), (inspector, 1));
        Grid.SetColumnSpan(catalogEmpty, 2);
        split.Children.Add(catalogEmpty);
        split.SizeChanged += (_, args) =>
        {
            bool compact = args.NewSize.Width < 770;
            if (compactCatalog == compact) return;
            compactCatalog = compact;
            showDetails.Visibility = ShowIf(compact);
            status.Visibility = ShowIf(!compact);
            FitCatalog();
        };
        scanBar.Children.Add(Row(new ProgressRing { IsActive = true, Width = 22, Height = 22 }, scanMessage,
            ActionButton("Stop after current", () =>
            {
                catalogStopping = true;
                scanMessage.Text = "Finishing the current release check…";
                return Task.CompletedTask;
            })));
        catalogFilters.Child = Stack(RustyUi.Pair(RustyUi.SearchField(search), RustyUi.Cells((group, 1.1), (collection, 1)), 640, 1.15),
            RustyUi.Pair(libraryCount, AutomaticBar(), 700, 1.18));
        var tools = Stack(catalogBack, catalogFilters, scanBar);
        tools.Margin = new(0, 0, 8, 0);
        AddPage("Discover", "\uE71D", Body(tools, split), () =>
        {
            catalogOrigin = -1;
            SetCatalogView(CatalogView.Results);
            return EnsureLibraryAsync();
        },
            RustyUi.Toolbar(SectionAction("App bundles", ShowBundlesAsync, "\uE8F1"),
                ActionButton("Refresh library", RefreshAsync, glyph: "\uE72C"), ActionButton("Check releases…", ScanCatalogAsync, glyph: "\uE895")));
        BuildLibraryPages();

        BuildOpenWith();
        BuildTools();
        BuildSpaces();

        AutomationProperties.SetName(progress, "Apps processed");
        var intro = Stack(RustyUi.Pair(updateState, AutomaticBar(), 760, 1.22), progress, batchActions);
        var overview = Card(intro);
        overview.Margin = new(0, 0, 8, 0);
        AddPage("Updates", "\uE895", Body(overview, Scroll(Stack(plansPanel, downloadsPanel, newsPanel, results))),
            () => { ShowPlans(); ShowDownloads(); ShowNews(); return Task.CompletedTask; },
            RustyUi.Toolbar(SectionAction("What's new", LoadNewsAsync, "\uE895"),
                ActionButton("Check Hub", () => CheckHubAsync(false), glyph: "\uE8F1"),
                ManagedUpdatesButton("\uE72C")));
        BuildSettings();
        BuildTransferBar();
    }

    private void BuildOpenWith()
    {
        AutomationProperties.SetName(routeQuery, "Search compatible destinations");
        ToolTipService.SetToolTip(routeQuery, "Search compatible apps (Ctrl+F)");
        routeQuery.TextChanged += async (_, _) => await GuardAsync(FilterRoutesAsync);
        var menu = new MenuFlyout();
        void Command(string text, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += async (_, _) => await GuardAsync(action);
            menu.Items.Add(item);
        }
        Command("Select all", () => ShowRoutesAsync(new { op = "chooseAll", selected = true }));
        Command("Select none", () => ShowRoutesAsync(new { op = "chooseAll", selected = false }));
        copySelection.Click += async (_, _) => await GuardAsync(() => CopyFilesAsync(SelectedPaths(selection)));
        menu.Items.Add(copySelection);
        Command("Clear list", () => ShowRoutesAsync(new { op = "clear" }));
        selectionActions.Flyout = menu;
        selectionActions.Visibility = Visibility.Collapsed;
        outputActions.Children.Add(Jump("Quick tools", () => OpenTools("zip", files: SelectedPaths(selection))));
        outputActions.Children.Add(ActionButton("Send to Shelf", SendToShelfAsync));
        outputActions.Visibility = Visibility.Collapsed;
        var inputs = RustyUi.Toolbar(ActionButton("Add files", () => AddPathAsync(false), true, "\uE710"),
            ActionButton("Add folder", () => AddPathAsync(true)), ActionButton("Paste", PasteShelfAsync), selectionActions);
        inputs.VerticalAlignment = VerticalAlignment.Center;
        AddPage("Open With", "\uE8C8", OpenWithLayout(inputs), OpenWithAsync, outputActions);
    }

    private async Task ExclusiveAsync(Func<Task> work)
    {
        if (hostCheckingClose || hostClosing) return;
        if (busy || changingAutomatic) { Notify("Finish the current Hub action first."); return; }
        busy = true;
        inspector.IsEnabled = false;
        try { await work(); }
        finally { busy = false; inspector.IsEnabled = true; }
    }

    private Task RefreshAsync() => busy ? Task.CompletedTask : ExclusiveAsync(ReadLibraryAsync);
    private Task EnsureLibraryAsync() => apps.Count == 0 ? RefreshAsync() : Task.CompletedTask;

    private Button ManagedUpdatesButton(string glyph)
    {
        var button = ActionButton("Check updates", CheckManagedAsync, true, glyph);
        button.Visibility = Visibility.Collapsed;
        managedUpdatesButtons.Add(button);
        return button;
    }

    private async Task ReadLibraryAsync()
    {
        var data = await CallAsync(new { op = "library", icons = icons.Count == 0 });
        var samples = data.GetProperty("samples");
        if (samples.ValueKind == JsonValueKind.Array)
            routeSamples = samples.Deserialize<RouteSample[]>(JsonSerializerOptions.Web) ?? [];
        arch = data.GetProperty("arch").ToString();
        folder = data.GetProperty("folder").ToString();
        if (group.Items.Count == 0)
        {
            foreach (var name in data.GetProperty("groups").EnumerateArray()) group.Items.Add(name.ToString());
            group.SelectedIndex = 0;
        }
        apps.Clear();
        foreach (var row in data.GetProperty("entries").EnumerateArray())
        {
            var name = row.GetProperty("name").ToString();
            if (row.GetProperty("icon").GetString() is string png)
            {
                using var memory = new MemoryStream(Convert.FromBase64String(png));
                using var stream = memory.AsRandomAccessStream();
                var bitmap = new BitmapImage();
                bitmap.SetSource(stream);
                icons[name] = bitmap;
            }
            apps.Add(new Product(name, row.GetProperty("title").ToString(), row.GetProperty("group").ToString(),
                row.GetProperty("detail").ToString(), row.GetProperty("version").GetString(),
                row.GetProperty("issue").GetString(), row.GetProperty("pinned").GetBoolean(), row.GetProperty("shortcut").GetString(),
                row.GetProperty("theme").GetBoolean(), row.GetProperty("handoff").ToString(),
                row.GetProperty("copies").Deserialize<CopyInfo[]>(JsonSerializerOptions.Web) ?? [],
                row.GetProperty("previous").GetString(), row.GetProperty("store").GetBoolean(),
                row.GetProperty("created").Deserialize<long?>(), row.GetProperty("preview").GetString()));
        }
        await LoadWorkspaceAsync();
        var canUpdate = ShowIf(apps.Any(app => app.Version != null));
        foreach (var button in managedUpdatesButtons) button.Visibility = canUpdate;
        measured = false;
        measurementIssues.Clear();
        if (hostIndex == Pages.MyApps) await MeasureAsync(refreshing: true);
        if (!automaticRunning && !changingAutomatic) ScheduleAutomatic(data.GetProperty("automatic"));
        ShowManagedAppearance(data.GetProperty("profiles"), data.GetProperty("profileIssue").GetString());
        RefreshShortcuts();
        ShowCatalog();
        if (!manualReport) ShowManagedCopies();
        RefreshWorkspace();
    }

    private async Task SearchAsync()
    {
        int revision = ++searchRevision;
        var query = search.Text.Trim();
        if (query.Length == 0) matches = null;
        else
        {
            await Task.Delay(160);
            if (revision != searchRevision) return;
            var found = await CallAsync(new { op = "matches", query });
            if (revision != searchRevision) return;
            matches = Ranks(found);
        }
        ShowCatalog();
    }

    private Image IconFor(string name, int size = 36) =>
        new() { Source = icons.GetValueOrDefault(name), Width = size, Height = size };

    private bool Newer(Product app)
    {
        var release = listings.GetValueOrDefault(app.Name).Version;
        if (release == null || !Version.TryParse(app.Version, out var installed)) return false;
        var parts = release.Split('-', 2);
        if (!Version.TryParse(parts[0], out var available)) return false;
        if (available != installed) return available > installed;
        if (app.Preview == null) return false;
        if (parts.Length == 1) return true;
        // Windows ProductVersion omits the preview suffix. Match the engine's numeric tag ordering.
        var last = app.Preview[(app.Preview.IndexOf('-') + 1)..].Split('.');
        var next = parts[1].Split('.');
        for (int i = 0; i < Math.Min(last.Length, next.Length); i++)
        {
            if (last[i] == next[i]) continue;
            bool numeric = next[i].All(char.IsAsciiDigit);
            if (numeric != last[i].All(char.IsAsciiDigit)) return !numeric;
            if (numeric && last[i].Length != next[i].Length) return next[i].Length > last[i].Length;
            return string.CompareOrdinal(next[i], last[i]) > 0;
        }
        return next.Length > last.Length;
    }

    private async Task ScanCatalogAsync()
    {
        if (busy) return;
        if (!await ConfirmAsync("Check the whole catalog?", "Check the latest GitHub releases, including apps you haven’t installed. This can use your GitHub CLI sign-in. No app will download or install.", "Check releases")) return;
        await ExclusiveAsync(async () =>
        {
            if (hostIndex != Pages.Discover) GoTo(Pages.Discover);
            catalogStopping = false;
            scanBar.Visibility = Visibility.Visible;
            scanMessage.Text = "Reading GitHub release metadata…";
            int done = 0, failed = 0;
            try
            {
                await ReadLibraryAsync();
                await CallAsync(new { op = "startCatalog", approved = true, beta = profile.BetaUpdates });
                listings.Clear();
                foreach (var app in apps)
                {
                    if (catalogStopping) break;
                    scanMessage.Text = $"{app.Title}   ·   {done + 1} of {apps.Count}";
                    try
                    {
                        var latest = await CallAsync(new { op = "catalogEntry", name = app.Name });
                        listings[app.Name] = (latest.GetString(), null);
                    }
                    catch (PreviewException error) when (!error.Disconnected)
                    {
                        listings[app.Name] = (null, error.Message);
                        failed++;
                    }
                    done++;
                }
                Notify($"{(catalogStopping ? "Stopped. " : "")}{done} checked   ·   {apps.Count(Newer)} updates   ·   {failed} unavailable.");
            }
            finally
            {
                scanBar.Visibility = Visibility.Collapsed;
                ShowCatalog();
                if (!manualReport) ShowManagedCopies();
                await CallAsync(new { op = "endCatalog" });
            }
        });
    }

    private static Grid CatalogColumns(FrameworkElement app, FrameworkElement state) =>
        RustyUi.Cells((app, 1.8), (state, 1));

    private void ResetFilters(int filter = 0)
    {
        if (search.Text.Length == 0 && matches == null && group.SelectedIndex == 0 && collection.SelectedIndex == filter) return;
        resettingFilters = true;
        try
        {
            searchRevision++;
            matches = null;
            search.Text = "";
            group.SelectedIndex = 0;
            collection.SelectedIndex = filter;
        }
        finally { resettingFilters = false; }
        ShowCatalog();
    }

    private FrameworkElement EmptyCatalog()
    {
        bool uncheckedReleases = listings.Count == 0 && collection.SelectedIndex is 3 or 4 or 5;
        var (title, hint) = collection.SelectedIndex switch
        {
            _ when uncheckedReleases => ("No release checks yet", "Check releases to see which packages are available from GitHub."),
            1 => ("No managed apps here", "Clear your filters to find an app to install or import."),
            2 => ("No pinned apps here", "Pin an app from its details to keep it at the top of the catalog."),
            3 => ("No updates in this view", "Check managed apps to compare your installed versions with the latest releases."),
            _ => ("No matching apps", "Try a different name, feature or file type, or clear your filters.")
        };
        var actions = RustyUi.Toolbar(ActionButton("Clear filters", () =>
        {
            ResetFilters();
            search.Focus(FocusState.Keyboard);
            return Task.CompletedTask;
        }));
        if (uncheckedReleases) actions.Children.Add(ActionButton("Check releases…", ScanCatalogAsync));
        return RustyUi.Empty("\uE721", title, hint, actions);
    }

    private void ShowCatalog()
    {
        if (resettingFilters) return;
        var selected = ((catalog.SelectedItem as ListViewItem)?.Tag as Product)?.Name;
        catalog.Items.Clear();
        int index = -1;
        foreach (var app in apps.OrderBy(a => matches?.GetValueOrDefault(a.Name, int.MaxValue) ?? 0)
            .ThenByDescending(a => a.Pinned).ThenBy(a => a.Title))
        {
            var listing = listings.GetValueOrDefault(app.Name);
            if ((matches != null && !matches.ContainsKey(app.Name)) ||
                (collection.SelectedIndex == 6) != Hidden(app) ||
                (group.SelectedIndex > 0 && group.SelectedItem?.ToString() != app.Group) ||
                (collection.SelectedIndex == 1 && app.Version == null) ||
                (collection.SelectedIndex == 2 && !app.Pinned) ||
                (collection.SelectedIndex == 3 && !Newer(app)) ||
                (collection.SelectedIndex == 4 && (app.Available || listing.Version == null || app.Issue != null)) ||
                (collection.SelectedIndex == 5 && listing.Issue == null && app.Issue == null)) continue;
            string state = app.Status;
            string? release = listing.Issue != null ? "Check failed" : Newer(app) ? $"Update to v{listing.Version}" :
                !app.Available && listing.Version != null && app.Issue == null ? $"Get v{listing.Version}" : null;
            var status = Stack(RustyUi.Cell(state, numeric: true, muted: app.Version == null && app.Issue == null));
            status.Spacing = 2;
            status.VerticalAlignment = VerticalAlignment.Center;
            if (release != null) status.Children.Add(RustyUi.Cell(release, numeric: true, muted: app.Version != null));
            var pin = new FontIcon { Glyph = "\uE735", Style = StyleFor("ActionGlyph"), FontSize = 14, Visibility = ShowIf(app.Pinned) };
            var item = new ListViewItem
            {
                Content = CatalogColumns(Row(IconFor(app.Name, 32), AppLabel(app.Title, app.Group), pin), status),
                Tag = app, Padding = new(10, 7, 10, 7), Style = StyleFor("ResultItem")
            };
            AutomationProperties.SetName(item, $"{app.Title}, {app.Group}, {state} {release}{(app.Pinned ? ", pinned" : "")}");
            item.ContextFlyout = AppMenu(app, showDetails: false);
            if (app.Available) item.DoubleTapped += async (_, _) =>
            {
                if (!compactCatalog) await GuardAsync(() => OpenProductAsync(app.Name));
            };
            if (app.Name == selected) index = catalog.Items.Count;
            catalog.Items.Add(item);
        }
        int newer = apps.Count(Newer);
        hostPages[Pages.Updates].Item.InfoBadge = newer > 0 ? new InfoBadge { Value = newer } : null;
        var count = catalog.Items.Count == apps.Count ? $"{apps.Count}" : $"{catalog.Items.Count} of {apps.Count}";
        libraryCount.Text = $"{count} apps  ·  {apps.Count(a => a.Version != null)} managed  ·  Windows {arch}"
            + (listings.Count > 0 ? $"  ·  {listings.Count} checked" : "");
        bool empty = catalog.Items.Count == 0;
        if (index < 0) catalogView = CatalogView.Results;
        FitCatalog();
        catalogEmpty.Content = empty ? EmptyCatalog() : null;
        if (empty) return;
        catalog.SelectedIndex = Math.Max(index, 0);
        if (catalogList.Visibility == Visibility.Visible) catalog.ScrollIntoView(catalog.SelectedItem);
    }

    private MenuFlyout AppMenu(Product app, bool showDetails = true)
    {
        var menu = new MenuFlyout();
        if (showDetails)
        {
            var details = new MenuFlyoutItem { Text = "View details", Icon = new FontIcon { Glyph = "\uE946" } };
            details.Click += (_, _) => ShowApp(app);
            menu.Items.Add(details);
        }
        var preview = new MenuFlyoutItem { Text = "Quick Look", KeyboardAcceleratorTextOverride = "Space" };
        preview.Click += async (_, _) => await GuardAsync(() => QuickLookAsync(app));
        menu.Items.Add(preview);
        var pin = new MenuFlyoutItem
        {
            Text = app.Pinned ? "Unpin from Favorites" : "Pin to Favorites",
            Icon = new FontIcon { Glyph = app.Pinned ? "\uE735" : "\uE734" }
        };
        pin.Click += async (_, _) => await GuardAsync(() => PinAsync(app));
        menu.Items.Add(pin);
        if (app.Issue == null)
        {
            var check = new MenuFlyoutItem { Text = "Check release…", Icon = new FontIcon { Glyph = "\uE895" } };
            check.Click += async (_, _) => await GuardAsync(() => ExclusiveAsync(() => ReviewOneAsync(app)));
            menu.Items.Add(check);
        }
        return menu;
    }

    private Task OpenProductAsync(string name) => ExclusiveAsync(() => LaunchAsync(FindApp(name)));

    private Task PinAsync(Product app) => ExclusiveAsync(async () =>
    {
        await CallAsync(new { op = "pin", name = app.Name, value = !app.Pinned });
        await ReadLibraryAsync();
    });

    private void ShowProduct()
    {
        detail.Children.Clear();
        if ((catalog.SelectedItem as ListViewItem)?.Tag is not Product app) return;
        inspector.ChangeView(null, 0, null, true);
        var pin = IconButton(app.Pinned ? "\uE735" : "\uE734", app.Pinned ? $"Unpin {app.Title}" : $"Pin {app.Title} to Favorites");
        pin.Click += async (_, _) => await GuardAsync(() => PinAsync(app));
        var more = IconButton("\uE712", $"More options for {app.Title}");
        more.Flyout = ProductMenu(app);
        var title = Heading(app.Title);
        title.FontSize = 21;
        title.TextWrapping = TextWrapping.Wrap;
        var name = Stack(title, Hint(app.Group));
        name.Spacing = 2;
        name.VerticalAlignment = VerticalAlignment.Center;
        var listing = listings.GetValueOrDefault(app.Name);
        var installed = app.Issue != null ? "Unavailable" : app.DisplayVersion ?? "Not installed";
        var latest = listing.Issue != null ? "Check failed" : listing.Version ?? "Not checked";
        var versions = RustyUi.Cells(
            (RustyUi.Cell("Managed copy", muted: true), 1), (RustyUi.Cell(installed, numeric: true), 1));
        var release = RustyUi.Cells(
            (RustyUi.Cell(profile.BetaUpdates ? "Beta channel" : "Stable release", muted: true), 1), (RustyUi.Cell(latest, numeric: true), 1));
        var sheet = Stack(Row(IconFor(app.Name, 56), name, RustyUi.Toolbar(pin, more)), Note(app.Detail));
        if (!app.Available && SetupNote(app) is string setup) sheet.Children.Add(Hint(setup));
        if (app.Version != null || listing.Version != null) sheet.Children.Add(RustyUi.Inset(Stack(versions, release)));
        sheet.Spacing = 12;
        if (listing.Issue != null) sheet.Children.Add(Note(Friendly(listing.Issue)));
        if (app.Issue != null) sheet.Children.Add(Note(Friendly(app.Issue)));
        else
        {
            var actions = RustyUi.Toolbar();
            if (app.Available)
                actions.Children.Add(ActionButton("Open", () => OpenProductAsync(app.Name), true, "\uE8A7"));
            if (app.Version == null && app.External is { } external)
                sheet.Children.Add(Hint($"{external.Source} {external.Version} is already installed. No extra copy needed."));
            actions.Children.Add(ActionButton(app.Version == null ? app.Available ? "Install another copy…" : "Install…" :
                Newer(app) ? "Review update…" : "Check for update",
                () => ExclusiveAsync(() => ReviewOneAsync(app)), !app.Available, "\uE896"));
            if (!app.Available)
            {
                if (CanInstall(app))
                    actions.Children.Add(ActionButton("From offline pack…", () => ImportPackAsync(app.Name)));
                actions.Children.Add(ActionButton("Run once…", () => ExclusiveAsync(() => ReviewInstallAsync(app, "once"))));
            }
            sheet.Children.Add(actions);
            if (app.Version != null && isolatedApps.Contains(app.Name))
                sheet.Children.Add(Hint("Uses a separate app profile when opened from Hub."));
        }
        detail.Children.Add(RustyUi.Feature(sheet));
        var where = Note(folder);
        where.IsTextSelectionEnabled = true;
        var library = Stack(Heading("Managed library"), where, Hint("Hub installs each complete ZIP as a folder. Original files, classic Hub, Store and MSI installations stay separate."));
        if (app.Issue == null)
        {
            library.Children.Add(Hint("To import a ZIP, put the release’s SHA256SUMS.txt in the same folder as the ZIP."));
            var local = RustyUi.Toolbar(ActionButton("Import ZIP or legacy EXE…", () => ExclusiveAsync(() => ImportAsync(app))));
            if (app.Version != null) local.Children.Add(ActionButton("Remove…", () => ExclusiveAsync(() => RemoveAsync(app))));
            library.Children.Add(local);
        }
        library.Children.Add(Hint("Release checks and approved manual or automatic downloads contact GitHub."));
        ProductExtras(app, library);
    }

    private async Task ImportAsync(Product app)
    {
        var path = await OpenFileAsync(".zip", ".exe");
        if (path == null) return;
        var format = Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase)
            ? "Hub requires the release’s SHA256SUMS.txt beside the ZIP and installs the complete package as a folder."
            : "Hub imports this legacy EXE as a standalone app.";
        if (!await ConfirmAsync($"Import {app.Title}?", $"{path}\n\n{format} Only choose a file you trust. Hub checks product, version and Windows {arch}, not the publisher.\n\nClose the app first. Only the managed copy can be replaced.{ReviewWarning}", "Import")) return;
        await ClearReviewAsync();
        var version = await CallAsync(new { op = "import", name = app.Name, from = app.Version, created = app.Created, path, approved = true });
        await LogInstallAsync("Imported", app, version.ToString());
        await ReadLibraryAsync();
        Notify($"Imported {app.Title} {version}.", InfoBarSeverity.Success);
    }

    private async Task RemoveAsync(Product app)
    {
        if (!await ConfirmAsync($"Remove {app.Title} {app.Version}?", $"Close the app first. Only its managed package and Hub shortcut will be removed. Your original files and preferences stay on this PC.{ReviewWarning}", "Remove", preferCancel: true)) return;
        await ClearReviewAsync();
        await RemoveManagedAsync(app);
        await ReadLibraryAsync();
        Notify($"Removed the managed copy of {app.Title}.");
    }

    private static string SizeOf(long size) => size >= 1L << 30 ? $"{size / (double)(1L << 30):N2} GiB" :
        size >= 1048576 ? $"{size / 1048576.0:N1} MiB" : $"{size:N0} bytes";
    private static string Change(Offer offer) =>
        (offer.App.Version is null ? "" : $"{offer.App.DisplayVersion} → ") + $"{offer.DisplayVersion}  ·  {SizeOf(offer.Size)}";
    private string Checks => $"Windows {arch}  ·  GitHub / rusty-win-tools\n\nClose affected apps first. Hub checks SHA-256, size, product, version and architecture before replacing any managed copy. Each complete ZIP is installed as a folder.";

    private async Task<Offer?> ReviewAsync(Product app, bool batch = false, string mode = "install")
    {
        var data = await CallAsync(new { op = "review", name = app.Name, from = app.Version, created = app.Created,
            batch, mode, beta = profile.BetaUpdates });
        listings[app.Name] = (data.TryGetProperty("tag", out var tag) ? tag.ToString().TrimStart('v') :
            data.GetProperty("latest").GetString(), null);
        return data.GetProperty("ticket").ValueKind == JsonValueKind.Null ? null :
            new Offer(app, data.GetProperty("latest").ToString(), data.GetProperty("size").GetInt64(),
                data.GetProperty("ticket").GetInt64(), tag.ToString(), data.GetProperty("digest").ToString());
    }

    private string ReviewWarning => updates.Count == 0 ? "" : "\n\nThis also clears the pending update review.";

    private async Task<bool> BeginReviewAsync()
    {
        if (updates.Count > 0 && !await ConfirmAsync("Replace the pending review?",
            $"The current {updates.Count} update offers will be discarded without installing them.", "Check again", preferCancel: true)) return false;
        await ClearReviewAsync();
        return true;
    }

    private Task ReviewOneAsync(Product app) => ReviewInstallAsync(app, "install");

    private async Task ClearReviewAsync()
    {
        await CallAsync(new { op = "discardReview" });
        updates.Clear();
        batchActions.Children.Clear();
        manualReport = false;
        ShowManagedCopies();
    }

    private static Grid VersionColumns(FrameworkElement app, string from, string to, string? size, bool header = false)
    {
        var current = RustyUi.Cell(from, numeric: true, muted: header);
        var latest = RustyUi.Cell(to, numeric: true, muted: header);
        return size == null
            ? RustyUi.Cells((app, 2.3), (current, 1), (latest, 1))
            : RustyUi.Cells((app, 2.3), (current, 1), (latest, 1), (RustyUi.Cell(size, numeric: true, muted: header), 1.2));
    }

    private static Border VersionHead(string from, string to, bool download = false) =>
        TableHead(VersionColumns(RustyUi.Cell("App", muted: true), from, to, download ? "Download" : null, header: true));

    private UIElement VersionRow(string name, string title, string state, string? from, string? to,
        string? size = null, string? issue = null)
    {
        var label = Row(IconFor(name, 28), AppLabel(title, state), new Grid());
        var row = TableRow(VersionColumns(label, from ?? "—", to ?? "—", size));
        if (issue == null) return row;
        var message = Note(Friendly(issue));
        message.IsTextSelectionEnabled = true;
        message.Margin = new(10, 0, 10, 4);
        return Stack(row, message);
    }

    private void ShowManagedCopies()
    {
        results.Children.Clear();
        if (!apps.Any(app => app.Version != null))
        {
            updateState.Text = "Only apps in Hub’s managed library are checked for updates.";
            results.Children.Add(RustyUi.Empty("\uE895", "No managed apps",
                "Install an app from GitHub or import a package from your PC to check for updates here.", BrowseAppsButton()));
            return;
        }
        updateState.Text = "Check GitHub for all managed copies, including apps outside your filters. Review versions and total download size before installing.";
        results.Children.Add(VersionHead("Installed", "Last check"));
        foreach (var app in apps.Where(a => a.Version != null).OrderBy(a => a.Title))
        {
            var listing = listings.GetValueOrDefault(app.Name);
            string state = PendingPlan(app) != null ? "Already queued" :
                listing.Issue != null ? "Check failed" : listing.Version == null ? "Not checked" :
                Newer(app) ? "Update available" : "Up to date";
            if (profile.LockedApps.Contains(app.Name)) state += " · Locked";
            results.Children.Add(VersionRow(app.Name, app.Title, state, app.DisplayVersion, listing.Version, issue: listing.Issue));
        }
    }

    private Task CheckManagedAsync() => ExclusiveAsync(async () =>
    {
        if (!await BeginReviewAsync()) return;
        if (hostIndex != Pages.Updates) GoTo(Pages.Updates);
        await ReadLibraryAsync();
        var managed = apps.Where(a => a.Version != null).ToArray();
        if (managed.Length == 0) return;
        if (managed.All(a => PendingPlan(a) != null))
        {
            updateState.Text = "All managed apps already have downloads in Scheduled & interrupted.";
            return;
        }
        await BatchAsync(managed, false);
        if (updates.Count > 0)
        {
            batchActions.Children.Add(ActionButton("Update all…", () => ExclusiveAsync(ApplyAllAsync), true));
            batchActions.Children.Add(ActionButton("Dismiss review", () => ExclusiveAsync(ClearReviewAsync)));
        }
        ShowCatalog();
    });

    private async Task<bool> ConfirmUpdatesAsync()
    {
        if (hostDialog || hostClosing || updates.Count == 0) return false;
        var list = new StackPanel { Spacing = 8 };
        foreach (var offer in updates)
            list.Children.Add(Row(IconFor(offer.App.Name, 28), AppLabel(offer.App.Title, $"{offer.App.DisplayVersion} → {offer.DisplayVersion}"),
                RustyUi.Cell(SizeOf(offer.Size), numeric: true)));
        var review = Stack(Note(updateState.Text), list, Note(Checks),
            Hint("Only the listed copies will be updated. Unavailable or changed copies are skipped."));
        review.Spacing = 12;
        var plan = new InstallPlan(folder, updates);
        review.Children.Insert(0, plan.Panel);
        if (!await AskAsync(updates.Count == 1 ? "Update one app?" : $"Update {updates.Count} apps?", review,
            "Confirm updates", validate: plan.Validate, preferCancel: true)) return false;
        if (await PlanDownloadsAsync(updates, plan.Due, InstallGroup("App updates"), true)) return true;
        await ClearReviewAsync();
        return false;
    }

    private async Task ApplyAllAsync()
    {
        if (!await ConfirmUpdatesAsync()) return;
        queue.AddRange(updates.Select(u => u.App.Name));
        ShowDownloads();
        try { await BatchAsync(updates.Select(u => u.App).ToArray(), true); }
        finally
        {
            if (stopAfterCurrent) await CancelRemainingAsync();
            queue.Clear();
            ShowPlans();
            ShowDownloads();
            updates.Clear();
            await CallAsync(new { op = "discardReview" });
        }
        await ReadLibraryAsync();
    }

    private void StartBatch(int count)
    {
        stopAfterCurrent = false;
        progress.Visibility = Visibility.Visible;
        progress.Maximum = count;
        progress.Value = 0;
        batchActions.Children.Clear();
        batchActions.Children.Add(ActionButton("Stop after this app", () =>
        {
            stopAfterCurrent = true;
            updateState.Text = "Finishing the current app…";
            return Task.CompletedTask;
        }));
    }

    private void EndBatch()
    {
        progress.Visibility = Visibility.Collapsed;
        batchActions.Children.Clear();
    }

    private async Task BatchAsync(Product[] managed, bool applying)
    {
        manualReport = true;
        results.Children.Clear();
        results.Children.Add(VersionHead(applying ? "Before" : "Installed", applying ? "After" : "Release", download: true));
        StartBatch(managed.Length);
        int done = 0, failed = 0;
        try
        {
            if (!applying)
            {
                updateState.Text = "Checking releases on GitHub for managed apps…";
                await CallAsync(new { op = "startCatalog", approved = true, beta = profile.BetaUpdates });
            }
            foreach (var app in managed)
            {
                if (stopAfterCurrent) break;
                updateState.Text = $"{(applying ? "Updating" : "Checking")} {app.Title}  ·  {done + 1} of {managed.Length}";
                try
                {
                    if (applying)
                    {
                        if (!await ApplyAsync(updates[done])) break;
                        results.Children.Add(VersionRow(app.Name, app.Title, "Updated", app.DisplayVersion, updates[done].DisplayVersion,
                            SizeOf(updates[done].Size)));
                    }
                    else if (PendingPlan(app) is { } pending)
                    {
                        results.Children.Add(VersionRow(app.Name, app.Title, "Already queued", app.DisplayVersion,
                            pending.Tag.TrimStart('v'), SizeOf(pending.Size)));
                    }
                    else if (await ReviewAsync(app, true) is Offer offer)
                    {
                        updates.Add(offer);
                        results.Children.Add(VersionRow(app.Name, app.Title, "Update available", app.DisplayVersion, offer.DisplayVersion,
                            SizeOf(offer.Size)));
                    }
                    else results.Children.Add(VersionRow(app.Name, app.Title, "Up to date", app.DisplayVersion, listings[app.Name].Version, "—"));
                }
                catch (PreviewException error) when (!error.Disconnected)
                {
                    if (!applying) listings[app.Name] = (null, error.Message);
                    failed++;
                    results.Children.Add(VersionRow(app.Name, app.Title, "Skipped", app.Version, null, "—", error.Message));
                }
                progress.Value = ++done;
            }
            var summary = applying ? $"{done - failed} updated" : $"{updates.Count} updates  ·  {SizeOf(updates.Sum(u => u.Size))}";
            updateState.Text = $"{summary}  ·  {failed} skipped  ·  {done} of {managed.Length} processed" +
                (done < managed.Length ? "  ·  Stopped" : "");
        }
        catch (PreviewException)
        {
            if (!applying) updates.Clear();
            updateState.Text = $"Interrupted after {done} of {managed.Length}. Check again to review the current library.";
            throw;
        }
        finally
        {
            EndBatch();
            if (!applying) await CallAsync(new { op = "endCatalog" });
        }
    }

    private async Task AddPathAsync(bool folder)
    {
        if (folder)
        {
            if (await OpenFolderAsync() is string path) await AcceptItemsAsync([path]);
            return;
        }
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        picker.FileTypeFilter.Add("*");
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count != 0) await AcceptItemsAsync(files.Select(i => i.Path).ToArray());
    }

    private async Task AcceptItemsAsync(string[] paths)
    {
        if (busy || !profileLoaded) throw new InvalidOperationException("Finish the current Hub action before adding files.");
        if (!LocalInputPaths(paths)) throw new InvalidOperationException("Choose up to 64 local files or folders.");
        routeQuery.Text = "";
        routeMatches = null;
        await ShowRoutesAsync(new { op = "addMany", paths });
        if (hostIndex != Pages.OpenWith) GoTo(Pages.OpenWith);
    }

    private async Task FilterRoutesAsync()
    {
        int token = ++routeRevision;
        await Task.Delay(170);
        if (token != routeRevision) return;
        var query = routeQuery.Text.Trim();
        var names = await CallAsync(new { op = "matches", handoff = true, query });
        if (token != routeRevision) return;
        routeMatches = query.Length == 0 ? null : Ranks(names);
        RenderRoutes();
    }

    private async Task ShowRoutesAsync(object request)
    {
        int token = ++selectionRevision;
        var response = await CallAsync(request);
        if (token != selectionRevision) return;
        selection = response;
        routeExample = null;
        var paths = selection.GetProperty("paths").EnumerateArray().Select(p => p.ToString()).ToArray();
        var chosen = selection.GetProperty("selected").EnumerateArray().Select(p => p.ToString()).ToHashSet();
        selectionCount.Text = paths.Length == 0 ? "Local items" : $"Local items  ·  {chosen.Count} of {paths.Length} selected";
        selectionActions.Visibility = ShowIf(paths.Length > 0);
        copySelection.IsEnabled = chosen.Count > 0;
        outputActions.Visibility = ShowIf(chosen.Count > 0);
        if (paths.Length == 0)
        {
            routeQuery.Text = "";
            routeMatches = null;
            itemChecks.Clear();
            handoff.Children.Clear();
            handoff.Children.Add(EmptySelection());
        }
        else if (!itemChecks.Keys.SequenceEqual(paths))
        {
            dropTarget = null;
            itemChecks.Clear();
            handoff.Children.Clear();
            foreach (var path in paths)
            {
                var remove = IconButton("\uE711", $"Remove {path} from the list");
                remove.Click += async (_, _) => await GuardAsync(() => ShowRoutesAsync(new { op = "forget", path }));
                var choice = new CheckBox { MinWidth = 28 };
                AutomationProperties.SetName(choice, $"Include {path}");
                choice.Click += async (_, _) => await GuardAsync(() => ShowRoutesAsync(new { op = "choose", path, selected = choice.IsChecked == true }));
                itemChecks.Add(path, choice);
                var full = Path.TrimEndingDirectorySeparator(path);
                var name = Path.GetFileName(full);
                var label = AppLabel(name.Length == 0 ? full : name, Path.GetDirectoryName(full));
                ToolTipService.SetToolTip(label, path);
                var item = Card(Row(choice, label, remove));
                item.Padding = new(10, 12, 10, 12);
                handoff.Children.Add(item);
            }
        }
        foreach (var (path, choice) in itemChecks) choice.IsChecked = chosen.Contains(path);
        RenderRoutes();
    }

    private void RenderRoutes()
    {
        if (selection.ValueKind != JsonValueKind.Object) return;
        routeRows.Children.Clear();
        var routes = selection.GetProperty("routes");
        var paths = selection.GetProperty("selected");
        routeHeading.Text = "Compatible apps";
        routeQuery.IsEnabled = paths.GetArrayLength() > 0 || routeExample != null;
        if (routeExample is { } example)
        {
            ShowExampleRoutes(example);
            return;
        }
        if (paths.GetArrayLength() == 0)
        {
            var empty = Card(OpenWithPrompt("\uE8C8", "ActionGlyph", "Find the right app",
                "Select items to see apps that can open the entire selection."));
            empty.MinHeight = 188;
            routeRows.Children.Add(empty);
            return;
        }
        var extension = Path.GetExtension(paths[0].ToString()).ToLowerInvariant();
        foreach (var route in routes.EnumerateArray().OrderBy(r =>
            routeMatches?.GetValueOrDefault(r.GetProperty("name").ToString(), int.MaxValue) ?? 0)
            .ThenByDescending(r => r.GetProperty("ready").GetBoolean())
            .ThenByDescending(r => PreferredRoute(r.GetProperty("name").ToString(), extension, paths.GetArrayLength())))
        {
            var name = route.GetProperty("name").ToString();
            if (routeMatches != null && !routeMatches.ContainsKey(name) || Hidden(FindApp(name))) continue;
            var title = route.GetProperty("title").ToString();
            var ready = route.GetProperty("ready").GetBoolean();
            var managed = route.GetProperty("managed").GetBoolean();
            var text = Stack(AppLabel(RouteTitle(name, title), ready ? route.GetProperty("source").GetString() : managed ? "Update needed" : "Not installed"),
                Hint(route.GetProperty("detail").ToString()));
            text.Spacing = 4;
            var action = ActionButton(ready ? "Open" : managed ? "Update & open…" : "Install & open…",
                () => ExclusiveAsync(() => SendSelectionAsync(name, paths)), ready);
            AutomationProperties.SetName(action, $"{action.Content} selection with {title}");
            routeRows.Children.Add(Card(Row(IconFor(name, 32), text, action)));
        }
        if (routeRows.Children.Count != 0) routeHeading.Text += $"  ·  {routeRows.Children.Count}";
        else if (routes.GetArrayLength() == 0)
            routeRows.Children.Add(RustyUi.Empty("\uE8C8", "No app accepts this selection", "Try fewer items or select files of the same type."));
        else routeRows.Children.Add(NoVisibleRoutes());
    }

}
