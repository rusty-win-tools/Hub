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
    private sealed record Product(string Name, string Title, string Group, string Detail,
        string? Version, string? Issue, bool Pinned, string? Shortcut, bool SupportsTheme);
    private sealed record Offer(Product App, string Latest, long Size, long Ticket);

    private readonly TextBox search = new() { PlaceholderText = "Search names, features or file types" };
    private readonly ComboBox group = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox collection = new() { Items = { "All apps", "Managed", "Pinned", "Updates", "Ready to install", "Unavailable" },
        SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListView catalog = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly TextBlock libraryCount = Hint("Reading the offline catalog…");
    private readonly Border catalogLayout = new();
    private readonly ScrollViewer catalogEmpty = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel detail = new() { Spacing = 12 };
    private readonly ScrollViewer inspector = new();
    private readonly Dictionary<string, BitmapImage> icons = [];
    private readonly List<Product> apps = [];
    private readonly List<Offer> updates = [];
    private readonly StackPanel results = new() { Spacing = 8 };
    private readonly Panel batchActions = RustyUi.Toolbar();
    private readonly TextBlock updateState = Note("Check GitHub for all managed copies, including apps outside your filters. Review versions and total download size before installing.");
    private readonly ProgressBar progress = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel handoff = new() { Spacing = 10 };
    private readonly Dictionary<string, CheckBox> itemChecks = [];
    private readonly TextBlock selectionCount = Heading("Local items");
    private readonly Panel selectionActions = RustyUi.Toolbar();
    private readonly TextBlock routeHeading = Heading("Compatible apps");
    private readonly StackPanel routeRows = new() { Spacing = 8 };
    private readonly TextBox routeQuery = new() { PlaceholderText = "Search compatible destinations and file types" };
    private readonly Dictionary<string, (string? Version, string? Issue)> listings = [];
    private readonly StackPanel scanBar = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock scanMessage = Hint("");
    private JsonElement selection;
    private HashSet<string>? matches, routeMatches;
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

    private static ScrollViewer Workspace(FrameworkElement left, FrameworkElement right, double leftWeight)
    {
        const double breakpoint = 770;
        var view = new ScrollViewer { Content = RustyUi.Pair(left, right, breakpoint, leftWeight) };
        left.Height = right.Height = 420;
        view.SizeChanged += (_, args) =>
        {
            bool stacked = args.NewSize.Width < breakpoint;
            double height = Math.Max(240, Math.Floor(args.NewSize.Height) - 2);
            left.Height = stacked ? Math.Clamp(height * .56, 205, 320) : height;
            right.Height = stacked ? double.NaN : height;
        };
        return view;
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
        CanClosePreviewAsync = () =>
        {
            if (busy || changingAutomatic) Notify(automaticRunning
                ? "Stop automatic updates after the current app in Settings, then close Hub."
                : "Wait for the current action to finish. You can stop a batch on the Updates page.");
            return Task.FromResult(!busy && !changingAutomatic);
        };
        ReceivePathsAsync = AcceptItemsAsync;
        Root.AllowDrop = true;
        Root.DragOver += (_, args) =>
        {
            if (args.DataView.Contains(StandardDataFormats.StorageItems)) args.AcceptedOperation = DataPackageOperation.Copy;
        };
        Root.Drop += async (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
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
            if (hostIndex == 2)
            {
                routeQuery.Focus(FocusState.Keyboard);
                routeQuery.SelectAll();
                return;
            }
            GoTo(0);
            search.Focus(FocusState.Keyboard);
            search.SelectAll();
        });
        AddAccelerator(VirtualKey.F5, VirtualKeyModifiers.None, async () => await GuardAsync(ScanCatalogAsync));
        AutomationProperties.SetName(search, "Search the app catalog");
        AutomationProperties.SetName(group, "App category");
        AutomationProperties.SetName(collection, "Library filter");
        AutomationProperties.SetName(catalog, "Available Rusty apps");
        AutomationProperties.SetName(inspector, "Selected app and package actions");
        ToolTipService.SetToolTip(search, "Search by app, feature or file type (Ctrl+F)");
        search.TextChanged += async (_, _) => await GuardAsync(SearchAsync);
        group.SelectionChanged += (_, _) => ShowCatalog();
        collection.SelectionChanged += (_, _) => ShowCatalog();
        catalog.SelectionChanged += (_, _) => ShowProduct();
        inspector.Content = detail;
        inspector.Padding = new(0, 0, 6, 0);
        var status = RustyUi.Cell("Library status", muted: true);
        status.TextAlignment = TextAlignment.Right;
        var entries = Body(TableHead(CatalogColumns(RustyUi.Cell("App / category", muted: true), status)), catalog);
        entries.RowSpacing = 4;
        catalogLayout.Child = Workspace(entries, inspector, 1.07);
        var split = new Grid { Children = { catalogLayout, catalogEmpty } };
        scanBar.Children.Add(Row(new ProgressRing { IsActive = true, Width = 22, Height = 22 }, scanMessage,
            ActionButton("Stop after current", () =>
            {
                catalogStopping = true;
                scanMessage.Text = "Finishing the current release check…";
                return Task.CompletedTask;
            })));
        var tools = Stack(RustyUi.Pair(search, RustyUi.Cells((group, 1.1), (collection, 1)), 640, 1.15),
            RustyUi.Pair(libraryCount, AutomaticBar(), 700, 1.18), scanBar);
        AddPage("Apps", "\uE71D", Body(tools, split), RefreshAsync,
            RustyUi.Toolbar(ActionButton("Refresh library", RefreshAsync), ActionButton("Rescan all…", ScanCatalogAsync),
                ActionButton("Check updates", CheckManagedAsync, true)));

        AutomationProperties.SetName(progress, "Managed apps processed");
        var intro = Stack(RustyUi.Pair(updateState, AutomaticBar(), 760, 1.22), progress, batchActions);
        AddPage("Updates", "\uE895", Body(Card(intro), new ScrollViewer { Content = results }),
            commands: ActionButton("Check managed apps", CheckManagedAsync, true));

        AutomationProperties.SetName(routeQuery, "Search compatible destinations");
        ToolTipService.SetToolTip(routeQuery, "Search compatible apps (Ctrl+F)");
        routeQuery.TextChanged += async (_, _) => await GuardAsync(FilterRoutesAsync);
        selectionActions.Children.Add(ActionButton("Select all", () => ShowRoutesAsync(new { op = "chooseAll", selected = true })));
        selectionActions.Children.Add(ActionButton("Select none", () => ShowRoutesAsync(new { op = "chooseAll", selected = false })));
        selectionActions.Children.Add(ActionButton("Clear list", () => ShowRoutesAsync(new { op = "clear" })));
        selectionActions.Visibility = Visibility.Collapsed;
        var basket = Body(Stack(selectionCount, selectionActions), new ScrollViewer { Content = handoff, Padding = new(0, 0, 6, 0) });
        var destinations = Body(Stack(routeHeading, routeQuery), new ScrollViewer { Content = routeRows, Padding = new(0, 0, 6, 0) });
        AddPage("Handoff", "\uE8C8", Workspace(basket, destinations, .82),
            () => ShowRoutesAsync(new { op = "routes" }),
            RustyUi.Toolbar(ActionButton("Add files", () => AddPathAsync(false), true),
                 ActionButton("Add folder", () => AddPathAsync(true))));
        BuildSettings();
    }

    private async Task ExclusiveAsync(Func<Task> work)
    {
        if (busy || changingAutomatic) { Notify("Finish the current Hub action first."); return; }
        busy = true;
        inspector.IsEnabled = false;
        try { await work(); }
        finally { busy = false; inspector.IsEnabled = true; }
    }

    private Task RefreshAsync() => busy ? Task.CompletedTask : ExclusiveAsync(ReadLibraryAsync);

    private async Task ReadLibraryAsync()
    {
        var data = await CallAsync(new { op = "library", icons = icons.Count == 0 });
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
                row.GetProperty("theme").GetBoolean()));
        }
        if (!automaticRunning && !changingAutomatic) ScheduleAutomatic(data.GetProperty("automatic"));
        ShowManagedAppearance(data.GetProperty("profiles"), data.GetProperty("profileIssue").GetString());
        RefreshShortcuts();
        ShowCatalog();
        if (!manualReport) ShowManagedCopies();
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
            matches = found.EnumerateArray().Select(x => x.ToString()).ToHashSet();
        }
        ShowCatalog();
    }

    private Image IconFor(string name, int size = 36) =>
        new() { Source = icons.GetValueOrDefault(name), Width = size, Height = size };

    private bool Newer(Product app) => Version.TryParse(app.Version, out var installed)
        && Version.TryParse(listings.GetValueOrDefault(app.Name).Version, out var available) && available > installed;

    private async Task ScanCatalogAsync()
    {
        if (busy) return;
        if (!await ConfirmAsync("Check the whole catalog?", "Check the latest GitHub releases, including apps you haven’t installed. This can use your GitHub CLI sign-in. No app will download or install.", "Check releases")) return;
        await ExclusiveAsync(async () =>
        {
            if (hostIndex != 0) GoTo(0);
            catalogStopping = false;
            scanBar.Visibility = Visibility.Visible;
            scanMessage.Text = "Reading GitHub release metadata…";
            int done = 0, failed = 0;
            try
            {
                await ReadLibraryAsync();
                await CallAsync(new { op = "startCatalog", approved = true });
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

    private void ResetFilters()
    {
        matches = null;
        search.Text = "";
        group.SelectedIndex = collection.SelectedIndex = 0;
    }

    private StackPanel EmptyCatalog()
    {
        bool uncheckedReleases = listings.Count == 0 && collection.SelectedIndex is 3 or 4 or 5;
        var (title, hint) = collection.SelectedIndex switch
        {
            _ when uncheckedReleases => ("No release checks yet", "Rescan the catalog to see which packages are available from GitHub."),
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
        if (uncheckedReleases) actions.Children.Add(ActionButton("Rescan all…", ScanCatalogAsync));
        return Stack(RustyUi.Empty("\uE721", title, hint), actions);
    }

    private void ShowCatalog()
    {
        var selected = ((catalog.SelectedItem as ListViewItem)?.Tag as Product)?.Name;
        catalog.Items.Clear();
        int index = 0;
        foreach (var app in apps.OrderByDescending(a => a.Pinned).ThenBy(a => a.Title))
        {
            var listing = listings.GetValueOrDefault(app.Name);
            if ((matches != null && !matches.Contains(app.Name)) ||
                (group.SelectedIndex > 0 && group.SelectedItem?.ToString() != app.Group) ||
                (collection.SelectedIndex == 1 && app.Version == null) ||
                (collection.SelectedIndex == 2 && !app.Pinned) ||
                (collection.SelectedIndex == 3 && !Newer(app)) ||
                (collection.SelectedIndex == 4 && (app.Version != null || listing.Version == null || app.Issue != null)) ||
                (collection.SelectedIndex == 5 && listing.Issue == null && app.Issue == null)) continue;
            string state = app.Issue != null ? "Needs attention" : app.Version != null ? $"v{app.Version}" : "Not installed";
            string? release = listing.Issue != null ? "Check failed" : Newer(app) ? $"Update to v{listing.Version}" :
                app.Version == null && listing.Version != null && app.Issue == null ? $"Get v{listing.Version}" : null;
            var status = Stack(RustyUi.Cell(state, numeric: true, muted: app.Version == null && app.Issue == null));
            status.Spacing = 2;
            status.VerticalAlignment = VerticalAlignment.Center;
            if (release != null) status.Children.Add(RustyUi.Cell(release, numeric: true, muted: app.Version != null));
            var pin = new FontIcon { Glyph = "\uE718", FontSize = 14, Visibility = ShowIf(app.Pinned) };
            var item = new ListViewItem
            {
                Content = CatalogColumns(Row(IconFor(app.Name, 32), AppLabel(app.Title, app.Group), pin), status),
                Tag = app, Padding = new(10, 7, 10, 7), Style = StyleFor("ResultItem")
            };
            AutomationProperties.SetName(item, $"{app.Title}, {app.Group}, {state} {release}{(app.Pinned ? ", pinned" : "")}");
            var context = new MenuFlyout();
            var pinAction = new MenuFlyoutItem { Text = app.Pinned ? "Unpin" : "Pin" };
            pinAction.Click += async (_, _) => await GuardAsync(() => PinAsync(app));
            context.Items.Add(pinAction);
            if (app.Issue == null)
            {
                var check = new MenuFlyoutItem { Text = "Check release…" };
                check.Click += async (_, _) => await GuardAsync(() => ExclusiveAsync(() => ReviewOneAsync(app)));
                context.Items.Add(check);
            }
            item.ContextFlyout = context;
            if (app.Version != null) item.DoubleTapped += async (_, _) => await GuardAsync(() => OpenProductAsync(app.Name));
            if (app.Name == selected) index = catalog.Items.Count;
            catalog.Items.Add(item);
        }
        libraryCount.Text = $"{catalog.Items.Count} of {apps.Count} apps  ·  {apps.Count(a => a.Version != null)} managed  ·  Windows {arch}"
            + (listings.Count > 0 ? $"  ·  {apps.Count(Newer)} updates in {listings.Count} checks" : "");
        bool empty = catalog.Items.Count == 0;
        catalogLayout.Visibility = ShowIf(!empty);
        catalogEmpty.Visibility = ShowIf(empty);
        catalogEmpty.Content = empty ? EmptyCatalog() : null;
        if (empty) return;
        catalog.SelectedIndex = index;
        catalog.ScrollIntoView(catalog.SelectedItem);
    }

    private Task OpenProductAsync(string name) => ExclusiveAsync(async () => await CallAsync(new { op = "open", name }));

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
        var pin = ActionButton(app.Pinned ? "Unpin" : "Pin", () => PinAsync(app));
        AutomationProperties.SetName(pin, $"{pin.Content} {app.Title}");
        var title = Heading(app.Title);
        title.TextWrapping = TextWrapping.Wrap;
        var name = Stack(title, Hint(app.Group));
        name.Spacing = 2;
        var listing = listings.GetValueOrDefault(app.Name);
        var installed = app.Issue != null ? "Unavailable" : app.Version ?? "Not installed";
        var latest = listing.Issue != null ? "Check failed" : listing.Version ?? "Not checked";
        var versions = RustyUi.Cells(
            (RustyUi.Cell("Managed copy", muted: true), 1), (RustyUi.Cell(installed, numeric: true), 1));
        var release = RustyUi.Cells(
            (RustyUi.Cell("Stable release", muted: true), 1), (RustyUi.Cell(latest, numeric: true), 1));
        var sheet = Stack(Row(IconFor(app.Name, 44), name, pin), Note(app.Detail), RustyUi.Inset(Stack(versions, release)));
        sheet.Spacing = 12;
        if (listing.Issue != null) sheet.Children.Add(Note(listing.Issue));
        if (app.Issue != null) sheet.Children.Add(Note(app.Issue));
        else
        {
            var actions = RustyUi.Toolbar();
            if (app.Version != null)
                actions.Children.Add(ActionButton("Open", () => OpenProductAsync(app.Name), true));
            actions.Children.Add(ActionButton(app.Version == null ? "Review install from GitHub…" :
                Newer(app) ? "Review update…" : "Check for update",
                () => ExclusiveAsync(() => ReviewOneAsync(app)), app.Version == null));
            sheet.Children.Add(actions);
            if (app.Version != null && isolatedApps.Contains(app.Name))
                sheet.Children.Add(Hint("Uses a separate app profile when opened from Hub."));
        }
        detail.Children.Add(Card(sheet));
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
        detail.Children.Add(Card(library));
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
        var version = await CallAsync(new { op = "import", name = app.Name, from = app.Version, path, approved = true });
        await ReadLibraryAsync();
        Notify($"Imported {app.Title} {version}.", InfoBarSeverity.Success);
    }

    private async Task RemoveAsync(Product app)
    {
        if (!await ConfirmAsync($"Remove {app.Title} {app.Version}?", $"Close the app first. Only its managed package and Hub shortcut will be removed. Your original files and preferences stay on this PC.{ReviewWarning}", "Remove")) return;
        await ClearReviewAsync();
        await CallAsync(new { op = "remove", name = app.Name, from = app.Version, approved = true });
        await ReadLibraryAsync();
        Notify($"Removed the managed copy of {app.Title}.");
    }

    private static string SizeOf(long size) => size >= 1048576 ? $"{size / 1048576.0:N1} MiB" : $"{size:N0} bytes";
    private static string Change(Offer offer) =>
        (offer.App.Version is null ? "" : $"{offer.App.Version} → ") + $"{offer.Latest}  ·  {SizeOf(offer.Size)}";
    private string Checks => $"Windows {arch}  ·  GitHub / rusty-win-tools\n\nClose affected apps first. Hub checks SHA-256, size, product, version and architecture before replacing any managed copy. Each complete ZIP is installed as a folder.";

    private async Task<Offer?> ReviewAsync(Product app, bool batch = false)
    {
        var data = await CallAsync(new { op = "review", name = app.Name, from = app.Version, batch });
        listings[app.Name] = (data.GetProperty("latest").GetString(), null);
        return data.GetProperty("ticket").ValueKind == JsonValueKind.Null ? null :
            new Offer(app, data.GetProperty("latest").ToString(), data.GetProperty("size").GetInt64(),
                data.GetProperty("ticket").GetInt64());
    }

    private Task<JsonElement> ApplyAsync(Offer offer) =>
        CallAsync(new { op = "apply", name = offer.App.Name, ticket = offer.Ticket, approved = true });

    private string ReviewWarning => updates.Count == 0 ? "" : "\n\nThis also clears the pending update review.";

    private async Task<bool> BeginReviewAsync()
    {
        if (updates.Count > 0 && !await ConfirmAsync("Replace the pending review?",
            $"The current {updates.Count} update offers will be discarded without installing them.", "Check again")) return false;
        await ClearReviewAsync();
        return true;
    }

    private async Task ReviewOneAsync(Product app)
    {
        if (!await BeginReviewAsync()) return;
        Notify($"Checking the latest stable {app.Title} release on GitHub…");
        Offer? offer;
        try { offer = await ReviewAsync(app); }
        catch (PreviewException error)
        {
            listings[app.Name] = (null, error.Message);
            throw;
        }
        finally
        {
            ShowCatalog();
            if (!manualReport) ShowManagedCopies();
        }
        if (offer == null) { Notify($"{app.Title} is up to date."); return; }
        var verb = app.Version == null ? "Install" : "Update";
        if (!await ConfirmAsync($"{verb} {app.Title}?", $"{Change(offer)}\nGitHub: rusty-win-tools/{app.Name}\n{Checks}", verb))
        {
            await ClearReviewAsync();
            Notify("Cancelled. No download started.");
            return;
        }
        Notify($"Downloading and verifying {app.Title}…");
        await ApplyAsync(offer);
        await ReadLibraryAsync();
        Notify($"{app.Title} {offer.Latest} is ready.", InfoBarSeverity.Success);
    }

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
        var message = Note(issue);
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
            results.Children.Add(Stack(RustyUi.Empty("\uE895", "No managed apps",
                "Install an app from GitHub or import a package from your PC to check for updates here."),
                ActionButton("Browse apps", () =>
                {
                    ResetFilters();
                    GoTo(0);
                    return Task.CompletedTask;
                })));
            return;
        }
        updateState.Text = "Check GitHub for all managed copies, including apps outside your filters. Review versions and total download size before installing.";
        results.Children.Add(VersionHead("Installed", "Last check"));
        foreach (var app in apps.Where(a => a.Version != null).OrderBy(a => a.Title))
        {
            var listing = listings.GetValueOrDefault(app.Name);
            string state = listing.Issue != null ? "Check failed" : listing.Version == null ? "Not checked" :
                Newer(app) ? "Update available" : "Up to date";
            results.Children.Add(VersionRow(app.Name, app.Title, state, app.Version, listing.Version, issue: listing.Issue));
        }
    }

    private Task CheckManagedAsync() => ExclusiveAsync(async () =>
    {
        if (!await BeginReviewAsync()) return;
        if (hostIndex != 1) GoTo(1);
        await ReadLibraryAsync();
        var managed = apps.Where(a => a.Version != null).ToArray();
        if (managed.Length == 0) return;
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
            list.Children.Add(Row(IconFor(offer.App.Name, 28), AppLabel(offer.App.Title, $"{offer.App.Version} → {offer.Latest}"),
                RustyUi.Cell(SizeOf(offer.Size), numeric: true)));
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Title = updates.Count == 1 ? "Update one app?" : $"Update {updates.Count} apps?",
            Content = new StackPanel { Spacing = 12, Children =
            {
                Note(updateState.Text), new ScrollViewer { Content = list, MaxHeight = Math.Clamp(Root.ActualHeight - 430, 94, 248) },
                Note(Checks), Hint("Only the listed copies will be updated. Unavailable or changed copies are skipped.")
            } },
            PrimaryButtonText = "Update all", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        hostDialog = true;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary; }
        finally { hostDialog = false; }
    }

    private async Task ApplyAllAsync()
    {
        if (!await ConfirmUpdatesAsync()) return;
        try { await BatchAsync(updates.Select(u => u.App).ToArray(), true); }
        finally
        {
            updates.Clear();
            await CallAsync(new { op = "discardReview" });
        }
        await ReadLibraryAsync();
    }

    private async Task BatchAsync(Product[] managed, bool applying)
    {
        manualReport = true;
        results.Children.Clear();
        results.Children.Add(VersionHead(applying ? "Before" : "Installed", applying ? "After" : "Release", download: true));
        stopAfterCurrent = false;
        progress.Visibility = Visibility.Visible;
        progress.Maximum = managed.Length;
        progress.Value = 0;
        batchActions.Children.Clear();
        batchActions.Children.Add(ActionButton("Stop after this app", () =>
        {
            stopAfterCurrent = true;
            updateState.Text = "Finishing the current app…";
            return Task.CompletedTask;
        }));
        int done = 0, failed = 0;
        try
        {
            if (!applying)
            {
                updateState.Text = "Checking releases on GitHub for managed apps…";
                await CallAsync(new { op = "startCatalog", approved = true });
            }
            foreach (var app in managed)
            {
                if (stopAfterCurrent) break;
                updateState.Text = $"{(applying ? "Updating" : "Checking")} {app.Title}  ·  {done + 1} of {managed.Length}";
                try
                {
                    if (applying)
                    {
                        var version = await ApplyAsync(updates[done]);
                        results.Children.Add(VersionRow(app.Name, app.Title, "Updated", app.Version, version.ToString(),
                            SizeOf(updates[done].Size)));
                    }
                    else if (await ReviewAsync(app, true) is Offer offer)
                    {
                        updates.Add(offer);
                        results.Children.Add(VersionRow(app.Name, app.Title, "Update available", app.Version, offer.Latest,
                            SizeOf(offer.Size)));
                    }
                    else results.Children.Add(VersionRow(app.Name, app.Title, "Up to date", app.Version, listings[app.Name].Version, "—"));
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
            progress.Visibility = Visibility.Collapsed;
            batchActions.Children.Clear();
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
        await ShowRoutesAsync(new { op = "addMany", paths });
        if (hostIndex != 2) GoTo(2);
    }

    private async Task FilterRoutesAsync()
    {
        int token = ++routeRevision;
        await Task.Delay(170);
        if (token != routeRevision) return;
        var query = routeQuery.Text.Trim();
        var names = await CallAsync(new { op = "matches", handoff = true, query });
        if (token != routeRevision) return;
        routeMatches = query.Length == 0 ? null : names.EnumerateArray().Select(x => x.ToString()).ToHashSet();
        RenderRoutes();
    }

    private async Task ShowRoutesAsync(object request)
    {
        int token = ++selectionRevision;
        var response = await CallAsync(request);
        if (token != selectionRevision) return;
        selection = response;
        var paths = selection.GetProperty("paths").EnumerateArray().Select(p => p.ToString()).ToArray();
        var chosen = selection.GetProperty("selected").EnumerateArray().Select(p => p.ToString()).ToHashSet();
        selectionCount.Text = paths.Length == 0 ? "Local items" : $"Selected  ·  {chosen.Count} of {paths.Length}";
        selectionActions.Visibility = ShowIf(paths.Length > 0);
        if (paths.Length == 0)
        {
            itemChecks.Clear();
            handoff.Children.Clear();
            handoff.Children.Add(RustyUi.Empty("\uE8B7", "Add files or folders",
                "Drop up to 64 local items here or use the buttons above. You can change the selection before opening anything."));
        }
        else if (!itemChecks.Keys.SequenceEqual(paths))
        {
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
                handoff.Children.Add(Row(choice, label, remove));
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
        if (paths.GetArrayLength() == 0)
        {
            routeRows.Children.Add(RustyUi.Empty("\uE8C8", "Select at least one item",
                "Hub lists apps that accept the whole selection. Nothing opens automatically."));
            return;
        }
        foreach (var route in routes.EnumerateArray().OrderByDescending(r => r.GetProperty("ready").GetBoolean()))
        {
            var name = route.GetProperty("name").ToString();
            if (routeMatches != null && !routeMatches.Contains(name)) continue;
            var title = route.GetProperty("title").ToString();
            var ready = route.GetProperty("ready").GetBoolean();
            var managed = route.GetProperty("managed").GetBoolean();
            var text = Stack(AppLabel(title, ready ? null : managed ? "Update needed" : "Not installed"),
                Hint(route.GetProperty("detail").ToString()));
            text.Spacing = 4;
            var action = ActionButton(ready ? "Open" : "View app",
                async () =>
                {
                    if (ready)
                    {
                        await CallAsync(new { op = "send", name, paths });
                        Notify($"Asked {title} to open the selection.", InfoBarSeverity.Success);
                    }
                    else
                    {
                        ResetFilters();
                        GoTo(0);
                        var target = catalog.Items.OfType<ListViewItem>().FirstOrDefault(x => (x.Tag as Product)?.Name == name);
                        if (target != null)
                        {
                            catalog.SelectedItem = target;
                            catalog.ScrollIntoView(target);
                        }
                    }
                }, ready);
            AutomationProperties.SetName(action, ready ? $"Open selection with {title}" : $"View {title} in Apps");
            routeRows.Children.Add(Card(Row(IconFor(name, 32), text, action)));
        }
        if (routeRows.Children.Count != 0) routeHeading.Text += $"  ·  {routeRows.Children.Count}";
        else if (routes.GetArrayLength() == 0)
            routeRows.Children.Add(RustyUi.Empty("\uE8C8", "No app accepts this selection", "Try fewer items or select files of the same type."));
        else routeRows.Children.Add(Stack(RustyUi.Empty("\uE721", "No matching destinations",
            "Try another app name or file type."), ActionButton("Clear search", () =>
            {
                routeQuery.Text = "";
                routeQuery.Focus(FocusState.Keyboard);
                return Task.CompletedTask;
            })));
    }

}
