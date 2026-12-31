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
    private readonly ComboBox group = new();
    private readonly ComboBox collection = new() { Items = { "All apps", "Managed", "Pinned", "Updates", "Ready to install", "Unavailable" }, SelectedIndex = 0 };
    private readonly ListView catalog = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly TextBlock libraryCount = Caption("Reading the offline catalog…");
    private readonly StackPanel detail = new() { Spacing = 12 };
    private readonly ScrollViewer inspector = new();
    private readonly Dictionary<string, BitmapImage> icons = [];
    private readonly List<Product> apps = [];
    private readonly List<Offer> updates = [];
    private readonly StackPanel results = new() { Spacing = 8 };
    private readonly StackPanel batchActions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBlock updateState = Note("Check GitHub for all managed copies, including those hidden by your filters. Review manual updates before installing.");
    private readonly ProgressBar progress = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel handoff = new() { Spacing = 10 };
    private readonly StackPanel routeRows = new() { Spacing = 8 };
    private readonly TextBox routeQuery = new() { PlaceholderText = "Search compatible destinations and file types" };
    private readonly Dictionary<string, (string? Version, string? Issue)> listings = [];
    private readonly StackPanel scanBar = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock scanMessage = Caption("");
    private JsonElement selection;
    private HashSet<string>? matches, routeMatches;
    private string arch = "", folder = "";
    private bool busy, stopAfterCurrent, catalogStopping;
    private int searchRevision, routeRevision, selectionRevision;

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static StackPanel Line(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in items) row.Children.Add(item);
        return row;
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
        search.TextChanged += async (_, _) => await GuardAsync(SearchAsync);
        group.SelectionChanged += (_, _) => ShowCatalog();
        collection.SelectionChanged += (_, _) => ShowCatalog();
        catalog.SelectionChanged += (_, _) => ShowProduct();
        var split = new Grid { ColumnSpacing = 14 };
        split.ColumnDefinitions.Add(new() { Width = new(5, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new() { Width = new(6, GridUnitType.Star) });
        split.Children.Add(catalog);
        inspector.Content = detail;
        Grid.SetColumn(inspector, 1);
        split.Children.Add(inspector);
        scanBar.Children.Add(Row(new ProgressRing { IsActive = true, Width = 22, Height = 22 }, scanMessage,
            ActionButton("Stop after current", () =>
            {
                catalogStopping = true;
                scanMessage.Text = "Finishing the current release check…";
                return Task.CompletedTask;
            })));
        var tools = new StackPanel { Spacing = 8, Children = { Row(group, search, collection), libraryCount, AutomaticBar(), scanBar } };
        AddPage("Apps", "\uE71D", Body(tools, split), RefreshAsync,
            Line(ActionButton("Refresh library", RefreshAsync), ActionButton("Rescan all…", ScanCatalogAsync),
                ActionButton("Update all…", CheckManagedAsync, true)));

        var intro = new StackPanel { Spacing = 10, Children =
        {
            Heading("Managed updates"), updateState, progress, batchActions, AutomaticBar()
        }};
        AddPage("Updates", "\uE895", Body(Card(intro), new ScrollViewer { Content = results }),
            commands: ActionButton("Check managed apps", CheckManagedAsync, true));

        AutomationProperties.SetName(routeQuery, "Search compatible destinations");
        routeQuery.TextChanged += async (_, _) => await GuardAsync(FilterRoutesAsync);
        AddPage("Handoff", "\uE8C8", Body(routeQuery, new ScrollViewer { Content = handoff }),
            () => ShowRoutesAsync(new { op = "routes" }),
            Line(ActionButton("Add files", () => AddPathAsync(false), true),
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
                await CallAsync(new { op = "endCatalog" });
            }
        });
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
            var subtitle = app.Group + (app.Version != null ? $"  ·  v{app.Version}" :
                app.Issue != null ? "  ·  Needs attention" : "");
            if (Newer(app)) subtitle += "  ·  Update available";
            else if (listing.Issue != null) subtitle += "  ·  Check failed";
            else if (app.Version == null && listing.Version != null) subtitle += $"  ·  Get v{listing.Version}";
            var text = new StackPanel { Spacing = 2, Children = { Label(app.Title), Caption(subtitle) } };
            var pin = new FontIcon { Glyph = "\uE718", FontSize = 14, Visibility = ShowIf(app.Pinned) };
            var item = new ListViewItem
            {
                Content = Row(IconFor(app.Name), text, pin), Tag = app, Padding = new(10, 9, 10, 9),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(item, $"{app.Title}, {subtitle}{(app.Pinned ? ", pinned" : "")}");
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
        libraryCount.Text = $"{catalog.Items.Count} shown  ·  {apps.Count(a => a.Version != null)} managed  ·  Windows {arch}"
            + (listings.Count > 0 ? $"  ·  {apps.Count(Newer)} updates in {listings.Count} checks" : "");
        if (catalog.Items.Count > 0) catalog.SelectedIndex = index;
        else ShowProduct();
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
        if ((catalog.SelectedItem as ListViewItem)?.Tag is not Product app)
        {
            detail.Children.Add(Card(Note("No matching apps. Clear search or change your library filters.")));
            return;
        }
        var pin = ActionButton(app.Pinned ? "Unpin" : "Pin", () => PinAsync(app));
        var title = Heading(app.Title);
        title.TextWrapping = TextWrapping.Wrap;
        var sheet = new StackPanel { Spacing = 12, Children =
        {
            Row(IconFor(app.Name, 50), title, pin), Note(app.Detail),
            Caption(app.Version is null ? app.Group : $"Managed copy  ·  v{app.Version}")
        }};
        if (listings.TryGetValue(app.Name, out var listing))
            sheet.Children.Add(Note(listing.Issue ?? $"Latest stable release: {listing.Version}"));
        if (app.Version != null && isolatedApps.Contains(app.Name))
            sheet.Children.Add(Caption("Uses a separate app profile when opened from this Hub preview."));
        if (app.Issue != null) sheet.Children.Add(Note(app.Issue));
        else
        {
            if (app.Version != null)
                sheet.Children.Add(ActionButton("Open", () => OpenProductAsync(app.Name), true));
            sheet.Children.Add(ActionButton(app.Version == null ? "Review install from GitHub" : "Check for update",
                () => ExclusiveAsync(() => ReviewOneAsync(app)), app.Version == null));
            var local = Line(ActionButton("Import EXE", () => ExclusiveAsync(() => ImportAsync(app))));
            if (app.Version != null) local.Children.Add(ActionButton("Remove", () => ExclusiveAsync(() => RemoveAsync(app))));
            sheet.Children.Add(local);
        }
        detail.Children.Add(Card(sheet));
        var where = Note(folder);
        where.IsTextSelectionEnabled = true;
        detail.Children.Add(Card(new StackPanel { Spacing = 7, Children =
        {
            Label("Preview library"), where, Note("Separate from classic Hub, Store and MSI copies. Release checks and approved manual or automatic downloads contact GitHub.")
        }}));
    }

    private async Task ImportAsync(Product app)
    {
        var path = await OpenFileAsync(".exe");
        if (path == null || !await ConfirmAsync($"Import {app.Title}?", $"{path}\n\nOnly choose a file you trust. Hub checks product, version and Windows {arch}, not the publisher. This replaces only the managed preview copy. Close the app first.{ReviewWarning}", "Import")) return;
        await ClearReviewAsync();
        var version = await CallAsync(new { op = "import", name = app.Name, from = app.Version, path, approved = true });
        await ReadLibraryAsync();
        Notify($"Imported {app.Title} {version}.", InfoBarSeverity.Success);
    }

    private async Task RemoveAsync(Product app)
    {
        if (!await ConfirmAsync($"Remove {app.Title} {app.Version}?", $"Close the app first. Only its managed preview executable and Hub shortcut will be removed. Your original files and preferences stay on this PC.{ReviewWarning}", "Remove")) return;
        await ClearReviewAsync();
        await CallAsync(new { op = "remove", name = app.Name, from = app.Version, approved = true });
        await ReadLibraryAsync();
        Notify($"Removed the managed copy of {app.Title}.");
    }

    private static string SizeOf(long size) => size >= 1048576 ? $"{size / 1048576.0:N1} MiB" : $"{size:N0} bytes";
    private static string Change(Offer offer) =>
        (offer.App.Version is null ? "" : $"{offer.App.Version} → ") + $"{offer.Latest}  ·  {SizeOf(offer.Size)}";
    private string Checks => $"Windows {arch}  ·  GitHub / rusty-win-tools\n\nClose these apps first. Hub checks SHA-256, size, product, version and architecture before replacing any managed copy.";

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
        finally { ShowCatalog(); }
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
        results.Children.Clear();
        batchActions.Children.Clear();
        updateState.Text = "Check all managed copies for updates. You’ll review the versions and total download before installing.";
    }

    private void Result(Product app, string message)
    {
        var text = new StackPanel { Spacing = 3, Children = { Label(app.Title), Note(message) } };
        results.Children.Add(Card(Row(IconFor(app.Name), text, Caption(app.Group))));
    }

    private Task CheckManagedAsync() => ExclusiveAsync(async () =>
    {
        if (!await BeginReviewAsync()) return;
        if (hostIndex != 1) GoTo(1);
        await ReadLibraryAsync();
        var managed = apps.Where(a => a.Version != null).ToArray();
        if (managed.Length == 0)
        {
            updateState.Text = "No managed apps yet. Import an EXE or install from the Apps page.";
            return;
        }
        await BatchAsync(managed, false);
        if (updates.Count > 0)
        {
            batchActions.Children.Add(ActionButton("Update all", () => ExclusiveAsync(ApplyAllAsync), true));
            batchActions.Children.Add(ActionButton("Dismiss review", () => ExclusiveAsync(ClearReviewAsync)));
        }
        ShowCatalog();
    });

    private async Task<bool> ConfirmUpdatesAsync()
    {
        if (hostDialog || hostClosing || updates.Count == 0) return false;
        var list = new StackPanel { Spacing = 8 };
        foreach (var offer in updates)
            list.Children.Add(Row(IconFor(offer.App.Name, 28), Label(offer.App.Title), Note(Change(offer))));
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = $"Update {updates.Count} apps?",
            Content = new StackPanel { Spacing = 12, Children =
            {
                Note(updateState.Text), new ScrollViewer { Content = list, MaxHeight = 214 },
                Note(Checks), Caption("Only the listed copies will be updated. Unavailable or changed copies are skipped.")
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
        results.Children.Clear();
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
                        Result(app, $"Updated to {version}");
                    }
                    else if (await ReviewAsync(app, true) is Offer offer)
                    {
                        updates.Add(offer);
                        Result(app, Change(offer));
                    }
                    else Result(app, $"Up to date  ·  {app.Version}");
                }
                catch (PreviewException error) when (!error.Disconnected)
                {
                    if (!applying) listings[app.Name] = (null, error.Message);
                    failed++;
                    Result(app, $"Skipped  ·  {error.Message}");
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
        var paths = selection.GetProperty("paths");
        var chosen = selection.GetProperty("selected").EnumerateArray().Select(p => p.ToString()).ToHashSet();
        handoff.Children.Clear();
        if (paths.GetArrayLength() == 0)
        {
            handoff.Children.Add(Card(Note("Add up to 64 local files or folders. Hub suggests apps that accept the whole selection. Nothing opens automatically.")));
            return;
        }
        var basket = new StackPanel { Spacing = 8 };
        basket.Children.Add(Row(Heading($"Selected  ·  {chosen.Count} of {paths.GetArrayLength()}"), new Grid(),
            Line(ActionButton("All", () => ShowRoutesAsync(new { op = "chooseAll", selected = true })),
                ActionButton("None", () => ShowRoutesAsync(new { op = "chooseAll", selected = false })),
                ActionButton("Clear", () => ShowRoutesAsync(new { op = "clear" })))));
        foreach (var path in paths.EnumerateArray().Select(p => p.ToString()))
        {
            var remove = ActionButton("Remove", () => ShowRoutesAsync(new { op = "forget", path }));
            AutomationProperties.SetName(remove, $"Remove {path} from selection");
            var choice = new CheckBox { IsChecked = chosen.Contains(path), MinWidth = 32 };
            AutomationProperties.SetName(choice, $"Include {path}");
            choice.Click += async (_, _) => await GuardAsync(() => ShowRoutesAsync(new { op = "choose", path, selected = choice.IsChecked == true }));
            basket.Children.Add(Row(choice, Note(path), remove));
        }
        handoff.Children.Add(Card(basket));
        handoff.Children.Add(Heading("Compatible destinations"));
        handoff.Children.Add(routeRows);
        RenderRoutes();
    }

    private void RenderRoutes()
    {
        if (selection.ValueKind != JsonValueKind.Object) return;
        routeRows.Children.Clear();
        var routes = selection.GetProperty("routes");
        var paths = selection.GetProperty("selected");
        foreach (var route in routes.EnumerateArray().OrderByDescending(r => r.GetProperty("ready").GetBoolean()))
        {
            var name = route.GetProperty("name").ToString();
            if (routeMatches != null && !routeMatches.Contains(name)) continue;
            var title = route.GetProperty("title").ToString();
            var text = new StackPanel { Spacing = 4, Children = { Label(title), Note(route.GetProperty("detail").ToString()) } };
            var ready = route.GetProperty("ready").GetBoolean();
            var action = ActionButton(ready ? "Open" : route.GetProperty("managed").GetBoolean() ? "Update" : "Find",
                async () =>
                {
                    if (ready)
                    {
                        await CallAsync(new { op = "send", name, paths });
                        Notify($"Asked {title} to open the selection.", InfoBarSeverity.Success);
                    }
                    else
                    {
                        group.SelectedIndex = collection.SelectedIndex = 0;
                        search.Text = "";
                        matches = null;
                        ShowCatalog();
                        GoTo(0);
                        var target = catalog.Items.OfType<ListViewItem>().FirstOrDefault(x => (x.Tag as Product)?.Name == name);
                        if (target != null)
                        {
                            catalog.SelectedItem = target;
                            catalog.ScrollIntoView(target);
                        }
                    }
                }, ready);
            AutomationProperties.SetName(action, $"{action.Content} {title}");
            routeRows.Children.Add(Card(Row(IconFor(name), text, action)));
        }
        if (routeRows.Children.Count == 0) routeRows.Children.Add(Note(paths.GetArrayLength() == 0
            ? "Select at least one item." : "No destination matches these inputs and search terms."));
    }

}
