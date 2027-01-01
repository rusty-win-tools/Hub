using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record RouteSample(string Label, string Extension, int Count, string[] Apps);
    private RouteSample[] routeSamples = [];
    private RouteSample? routeExample;
    private bool stackedRoutes;
    private Button? dropTarget;

    private Task OpenWithAsync()
    {
        if (routeExample == null) return ShowRoutesAsync(new { op = "routes" });
        RenderRoutes();
        return Task.CompletedTask;
    }

    private ScrollViewer OpenWithLayout(Panel inputs)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        var view = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new());
        FrameworkElement[] left = [selectionCount, inputs, Scroll(handoff)];
        FrameworkElement[] right = [routeHeading, RustyUi.SearchField(routeQuery), Scroll(routeRows)];
        for (int i = 0; i < 6; i++) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
        for (int i = 0; i < left.Length; i++)
        {
            Grid.SetRow(left[i], i);
            Grid.SetRow(right[i], i);
            Grid.SetColumn(right[i], 1);
            if (i < 2) left[i].Margin = right[i].Margin = new(0, 0, 8, 10);
            grid.Children.Add(left[i]);
            grid.Children.Add(right[i]);
        }
        view.SizeChanged += (_, args) =>
        {
            bool stacked = args.NewSize.Width < 700;
            if (stacked == stackedRoutes) return;
            stackedRoutes = stacked;
            if (dropTarget != null) dropTarget.Visibility = ShowIf(!stacked || routeExample == null);
            view.VerticalScrollBarVisibility = stacked ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            grid.RowDefinitions[2].Height = stacked ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            left[2].MaxHeight = stacked ? 340 : double.PositiveInfinity;
            routeHeading.Margin = new(0, stacked ? 12 : 0, 8, 10);
            for (int i = 0; i < right.Length; i++)
            {
                Grid.SetColumnSpan(left[i], stacked ? 2 : 1);
                Grid.SetColumnSpan(right[i], stacked ? 2 : 1);
                Grid.SetColumn(right[i], stacked ? 0 : 1);
                Grid.SetRow(right[i], stacked ? i + 3 : i);
            }
        };
        return view;
    }

    private static StackPanel OpenWithPrompt(string glyph, string style, string title, string description)
    {
        var heading = Heading(title);
        var hint = Hint(description);
        heading.TextWrapping = TextWrapping.Wrap;
        heading.TextAlignment = hint.TextAlignment = TextAlignment.Center;
        var message = Stack(RustyUi.Mark(glyph, style, 50), heading, hint);
        message.MaxWidth = 300;
        message.Spacing = 10;
        message.VerticalAlignment = VerticalAlignment.Center;
        return message;
    }

    private FrameworkElement EmptySelection()
    {
        var drop = Tile("Choose local files", OpenWithPrompt("\uE8B7", "SkyGlyph", "Drop files or folders here",
            "Choose up to 64 items. Review them before opening anything."), () => AddPathAsync(false));
        dropTarget = drop;
        drop.MinHeight = 188;
        var samples = RustyUi.Toolbar();
        var guidance = Hint("Explore compatible apps without using your own files.");
        var reset = SectionAction("Clear sample", () => ShowRoutesAsync(new { op = "routes" }));
        reset.Visibility = Visibility.Collapsed;
        foreach (var example in routeSamples.Where(s => s.Extension is ".pdf" or ".jpg" || s is { Extension: "", Count: 2 }))
        {
            string glyph = example.Extension switch { ".pdf" => "\uEA90", ".jpg" => "\uEB9F", _ => "\uE8B7" };
            var button = ActionButton(example.Label, () =>
            {
                routeExample = example;
                drop.Visibility = ShowIf(!stackedRoutes);
                foreach (var sample in samples.Children.OfType<Button>())
                {
                    bool selected = ReferenceEquals(sample.Tag, example);
                    sample.Style = StyleFor(selected ? "AccentButtonStyle" : "DefaultButtonStyle");
                    AutomationProperties.SetItemStatus(sample, selected ? "Selected" : "");
                }
                guidance.Text = "Preview only. Choose an app to see its details. No files will open.";
                reset.Visibility = Visibility.Visible;
                routeQuery.Text = "";
                routeMatches = null;
                RenderRoutes();
                return Task.CompletedTask;
            }, glyph: glyph);
            button.Tag = example;
            samples.Children.Add(button);
        }
        var panel = Stack(drop, RustyUi.Section("Try a sample", reset), samples, guidance);
        panel.Spacing = 12;
        return panel;
    }

    private void ShowExampleRoutes(RouteSample sample)
    {
        var shown = sample.Apps.Where(name => routeMatches == null || routeMatches.ContainsKey(name))
            .Select(FindApp).Where(app => !Hidden(app)).OrderBy(app => routeMatches?.GetValueOrDefault(app.Name))
            .ThenByDescending(app => PreferredRoute(app.Name, sample.Extension, sample.Count))
            .ThenBy(app => app.Title).ToArray();
        routeHeading.Text = $"{sample.Label} sample  ·  {shown.Length} compatible {(shown.Length == 1 ? "app" : "apps")}";
        foreach (var app in shown)
        {
            var row = Row(IconFor(app.Name, 36), Stack(Label(RouteTitle(app.Name, app.Title)), Hint(app.Handoff)),
                new FontIcon { Glyph = "\uE76C", FontSize = 14 });
            routeRows.Children.Add(Tile($"View {app.Title} details", row, () => { ShowApp(app); return Task.CompletedTask; }));
        }
        if (shown.Length == 0) routeRows.Children.Add(NoVisibleRoutes());
    }

    private FrameworkElement NoVisibleRoutes() => routeMatches == null
        ? RustyUi.Empty("\uE8C8", "Compatible apps are hidden", "Show an app to use it here.", Jump("Manage hidden", ShowHidden))
        : RustyUi.Empty("\uE721", "No matching apps", "Try another app name or file type.", ClearSearchButton(routeQuery));

    private static string[] SelectedPaths(JsonElement data) => data.ValueKind == JsonValueKind.Object
        ? data.GetProperty("selected").EnumerateArray().Select(path => path.ToString()).ToArray() : [];

    private static int PreferredRoute(string name, string extension, int count)
    {
        return (extension, name) switch
        {
            (".pdf", "Fit") => 5,
            (".pdf", "Paper") => 4,
            (".pdf", "Print") => 3,
            (".jpeg" or ".jpg" or ".png" or ".webp", "ImageConverter" or "Fit" or "Canvas") => 3,
            (".zip" or ".7z" or ".rar", "Unpack") => 3,
            (_, "Delta") when count == 2 => 2,
            (_, "Relay" or "Shelf") => 1,
            _ => 0
        };
    }

    private static string RouteTitle(string name, string title) => name switch
    {
        "Fit" => "Compress · Fit",
        "Paper" => "Edit & sign · Paper",
        "ImageConverter" => "Resize & convert · Image Converter",
        "FileCompressor" => "Create archive · File Compressor",
        "Relay" => "Share · Relay",
        "Shelf" => "Collect · Shelf",
        "Delta" => "Compare · Delta",
        _ => title
    };

    private Task PasteShelfAsync() => SmartClipboardAsync();

    private DataTransferManager? shareManager;
    private IReadOnlyList<IStorageItem>? shareItems;

    private static async Task<List<IStorageItem>> StorageItemsAsync(string[] paths)
    {
        if (!LocalInputPaths(paths)) throw new InvalidOperationException("Select local files or folders first.");
        var items = new List<IStorageItem>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) items.Add(await StorageFolder.GetFolderFromPathAsync(path));
            else items.Add(await StorageFile.GetFileFromPathAsync(path));
        }
        return items;
    }

    private static async Task CopyFilesAsync(string[] paths)
    {
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetStorageItems(await StorageItemsAsync(paths), true);
        Clipboard.SetContent(package);
    }

    private async Task ShareFilesAsync(string[] paths)
    {
        if (!DataTransferManager.IsSupported())
            throw new InvalidOperationException("Windows Share isn’t available. Use Copy files or Show folder instead.");
        var items = await StorageItemsAsync(paths);
        if (hostClosing) return;
        if (shareManager == null)
        {
            shareManager = DataTransferManagerInterop.GetForWindow(Hwnd);
            shareManager.DataRequested += SupplyShare;
        }
        shareItems = items;
        DataTransferManagerInterop.ShowShareUIForWindow(Hwnd);
    }

    private void SupplyShare(DataTransferManager sender, DataRequestedEventArgs args)
    {
        var items = shareItems;
        shareItems = null;
        if (items == null)
        {
            args.Request.FailWithDisplayText("Choose Share on a result in Rusty Hub.");
            return;
        }
        args.Request.Data.Properties.Title = items.Count == 1 ? items[0].Name : $"{items.Count} files from Rusty Hub";
        args.Request.Data.SetStorageItems(items, true);
    }

    private Task SendToShelfAsync() => ExclusiveAsync(async () =>
    {
        if (SelectedPaths(selection).Length == 0) { Notify("Select files or folders for Shelf first."); return; }
        await SendSelectionAsync("Shelf", selection.GetProperty("selected"));
    });

    private async Task SendSelectionAsync(string name, JsonElement selected)
    {
        string[] paths = selected.EnumerateArray().Select(p => p.ToString()).ToArray();
        await SendFilesAsync(name, paths, workflow: false);
        await ShowRoutesAsync(new { op = "routes" });
    }

    private async Task<bool> SendFilesAsync(string name, string[] paths, bool workflow)
    {
        var app = FindApp(name);
        async Task<string?> DestinationAsync()
        {
            var snapshot = workflow
                ? await CallAsync(new { op = "workflowRoutes", paths })
                : await CallAsync(new { op = "routes" });
            if (!SelectedPaths(snapshot).SequenceEqual(paths)) throw new InvalidOperationException("The selection changed.");
            foreach (var route in snapshot.GetProperty("routes").EnumerateArray())
                if (route.GetProperty("name").ToString() == name) return route.GetProperty("source").GetString();
            throw new InvalidOperationException($"{app.Title} can’t open all of these items. Try a different selection.");
        }

        var source = await DestinationAsync();
        if (source == null)
        {
            if (app.Issue != null) { ShowApp(app); return false; }
            if (!await ReviewInstallAsync(app, "open")) return false;
            source = await DestinationAsync() ?? throw new InvalidOperationException(
                $"The current version of {app.Title} can’t open this selection.");
        }
        var reply = await CallAsync(new { op = workflow ? "sendWorkflow" : "send", name, paths, source, approved = true });
        ObserveExit(name, reply.GetProperty("pid").GetInt32());
        var message = $"Opened {paths.Length} {(paths.Length == 1 ? "item" : "items")} with {app.Title}";
        await RememberAsync(message, name, launched: true);
        Notify(message, InfoBarSeverity.Success);
        return true;
    }
}
