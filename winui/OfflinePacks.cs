using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record PackItem(string Name, string Tag, string Digest, long Size, long? Expanded);

    private static long? RequiredSpace(IEnumerable<PackItem> selected)
    {
        long installed = 0, peak = 0;
        foreach (var item in selected)
        {
            if (item.Expanded is not long bytes) return null;
            installed += bytes;
            // Each package is staged next to the library only until its install finishes.
            peak = Math.Max(peak, installed + item.Size);
        }
        return peak;
    }

    private async Task OfflinePacksAsync()
    {
        var choice = new ComboBox
        {
            Header = "Action", Items = { "Save apps to a folder", "Install from a folder" }, SelectedIndex = 0,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch
        };
        if (!await AskAsync("Offline packs", Stack(choice,
            Hint($"Save verified Windows {arch} packages to a drive for another PC, or install a trusted pack without connecting to GitHub.")),
            "Continue")) return;
        if (choice.SelectedIndex == 0) await CreatePackAsync([]);
        else await ImportPackAsync();
    }

    private Task CreatePackAsync(string[] initial) => ExclusiveAsync(async () =>
    {
        var appsToPack = AppChoices(VisibleApps, initial, apps.Count);
        if (!await AskAsync("Build offline pack", appsToPack.List, "Choose folder",
            validate: () => appsToPack.Selected().Length == 0 ? "Choose at least one app." : null,
            fixedHeader: Stack(Hint("Include installed or missing apps. Nothing on this PC will be installed."), appsToPack.Filter))) return;
        if (await OpenFolderAsync() is not string destination || !await BeginReviewAsync()) return;
        var selected = appsToPack.Selected().Select(FindApp).ToArray();
        GoTo(Pages.Updates);
        try
        {
            var review = Stack(Note(destination), Hint($"Windows {arch} · GitHub / rusty-win-tools · Existing files won’t be overwritten."));
            var offers = await CheckGroupAsync(selected, review, pack: true);
            if (stopAfterCurrent || offers.Count == 0)
            {
                Notify("No packages saved. Review Downloads for details.");
                return;
            }
            var plan = new InstallPlan(destination, offers, schedule: false, pack: true);
            review.Children.Insert(0, plan.Panel);
            if (!await AskAsync($"Save {offers.Count} packages?", review, "Save pack", validate: plan.Validate, preferCancel: true)) return;
            StartBatch(offers.Count);
            int saved = 0;
            foreach (var offer in offers)
            {
                if (stopAfterCurrent) break;
                var app = offer.App;
                updateState.Text = $"Saving {app.Title} to the offline pack…";
                StartProgress(app.Title, offer.Ticket);
                try
                {
                    await CallAsync(new { op = "savePack", name = app.Name, folder = destination, ticket = offer.Ticket, approved = true });
                    await PollDownloadAsync(offer.Ticket);
                    ReportDownload(app, $"Saved {offer.Tag} to the offline pack.");
                    saved++;
                }
                catch (PreviewException e) when (!e.Disconnected) { ReportDownload(app, Friendly(e.Message)); }
                finally { EndProgress(); }
                progress.Value++;
            }
            Notify($"Saved {saved} of {offers.Count} packages in {destination}.", saved == offers.Count ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        }
        finally
        {
            EndBatch();
            await ClearReviewAsync();
        }
    });

    private Task ImportPackAsync() => ImportPackAsync(null);

    private Task ImportPackAsync(string? onlyApp) => ExclusiveAsync(async () =>
    {
        if (await OpenFolderAsync() is not string source || !await BeginReviewAsync()) return;
        try
        {
            await ReadLibraryAsync();
            var contents = await CallAsync(new { op = "packContents", folder = source });
            long ticket = contents.GetProperty("ticket").GetInt64();
            var items = contents.GetProperty("items").Deserialize<PackItem[]>(JsonSerializerOptions.Web) ?? [];
            if (items.Length == 0) throw new InvalidDataException("Choose the folder containing the pack’s app folders.");
            if (onlyApp != null)
            {
                items = items.Where(item => item.Name == onlyApp).ToArray();
                if (items.Length == 0) throw new InvalidDataException($"This pack does not contain {FindApp(onlyApp).Title}.");
                if (!CanInstall(FindApp(onlyApp))) throw new InvalidDataException("This app is already installed, queued or needs attention. Refresh your library.");
            }
            var review = Stack(Note(source), Hint($"Windows {arch} · Choose only packs you trust. Hub verifies local checksums and product details, not the publisher. Existing apps are skipped."));
            if (!profile.BetaUpdates && items.Any(item => item.Tag.Contains('-')))
                review.Children.Add(Hint("Preview versions start unchecked on Stable. Select a preview to include it without changing your update channel."));
            var empty = Hint("No matching apps. Try a shorter search.");
            review.Children.Add(empty);
            var filter = new TextBox { PlaceholderText = "Find an app, category or task" };
            AutomationProperties.SetName(filter, "Filter offline apps");
            var count = Hint("");
            var available = AvailableSpace(folder);
            string drive = Path.GetPathRoot(folder) ?? folder;
            var select = new Button { Style = StyleFor("SectionAction"), Content = "Select shown" };
            var clear = new Button { Style = StyleFor("SectionAction"), Content = "Clear all" };
            ContentDialog? dialog = null;
            var choices = new Dictionary<PackItem, (Product App, StackPanel Row, CheckBox Box)>();
            foreach (var item in items.OrderBy(item => FindApp(item.Name).Title))
            {
                var app = FindApp(item.Name);
                var detail = $"{item.Tag} · {SizeOf(item.Size)} package";
                if (item.Expanded is long bytes) detail += $" · {SizeOf(bytes)} unpacked";
                var box = AppChoice(app, Hidden(app) ? $"Hidden · {detail}" : detail, !CanInstall(app));
                box.IsEnabled = CanInstall(app);
                box.IsChecked = box.IsEnabled && !Hidden(app) && (!item.Tag.Contains('-') || profile.BetaUpdates);
                box.Click += (_, _) => Update();
                var row = Stack(box, Note(app.Detail));
                if (SetupNote(app) is string setup) row.Children.Add(Hint(setup));
                row.Children.Add(Fold("SHA-256", new TextBlock { Text = item.Digest,
                    TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }));
                choices.Add(item, (app, row, box));
                review.Children.Add(row);
            }
            PackItem[] Selected() => choices.Where(p => p.Value.Box.IsChecked == true).Select(p => p.Key).ToArray();
            IEnumerable<CheckBox> Selectable() => choices.Values.Where(c => c.Row.Visibility == Visibility.Visible &&
                c.Box.IsEnabled && !Hidden(c.App)).Select(c => c.Box);
            void Update()
            {
                var chosen = Selected();
                int visible = choices.Values.Count(c => c.Row.Visibility == Visibility.Visible);
                int outside = choices.Values.Count(c => c.Row.Visibility != Visibility.Visible && c.Box.IsChecked == true);
                empty.Visibility = ShowIf(visible == 0);
                count.Text = $"{chosen.Length} selected · {SizeOf(chosen.Sum(i => i.Size))} in packages · {visible} shown";
                if (outside > 0) count.Text += $" · {outside} selected outside this search";
                if (chosen.Length > 0)
                {
                    var needed = RequiredSpace(chosen);
                    count.Text += needed is long size ? $"\nAbout {SizeOf(size)} with staging" : "\nUnpacked size unknown";
                    if (available is long free) count.Text += $" · {SizeOf(free)} free on {drive}";
                    if (available < needed) count.Text += "\nNot enough space. Choose fewer apps or free up space.";
                }
                select.IsEnabled = Selectable().Any(box => box.IsChecked != true);
                clear.IsEnabled = chosen.Length > 0;
                if (dialog != null) dialog.IsPrimaryButtonEnabled = chosen.Length > 0;
            }
            bool compact = Root.ActualHeight < 520;
            filter.TextChanged += (_, _) =>
            {
                var words = filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                foreach (var (app, row, _) in choices.Values)
                    row.Visibility = ShowIf(MatchesAppFilter(app, words));
                Update();
                if (!compact && review.IsLoaded) review.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            };
            select.Click += (_, _) =>
            {
                foreach (var box in Selectable()) box.IsChecked = true;
                Update();
            };
            clear.Click += (_, _) =>
            {
                foreach (var entry in choices.Values) entry.Box.IsChecked = false;
                Update();
            };
            FrameworkElement controls = items.Length == 1 ? count : Stack(RustyUi.SearchField(filter), count, RustyUi.Toolbar(select, clear));
            string title = onlyApp == null ? "Install offline pack?" : $"Install {FindApp(onlyApp).Title} offline?";
            if (!await AskAsync(title, compact ? Stack(controls, review) : review, "Install selected",
                validate: () =>
                {
                    available = AvailableSpace(folder);
                    Update();
                    return available < RequiredSpace(Selected()) ? $"Free up space on {drive} or select fewer apps." : null;
                },
                preferCancel: true, fixedHeader: compact ? null : controls,
                configure: prompt => { dialog = prompt; Update(); })) return;
            var selected = Selected();
            var batch = InstallGroup("Offline pack");
            GoTo(Pages.Updates);
            StartBatch(selected.Length);
            int imported = 0;
            foreach (var item in selected)
            {
                if (stopAfterCurrent) break;
                var app = FindApp(item.Name);
                updateState.Text = $"Verifying and installing {app.Title}…";
                try
                {
                    var result = await CallAsync(new { op = "importPack", name = app.Name, ticket, approved = true });
                    await LogInstallAsync("Offline install", app, item.Tag.TrimStart('v'), batch, result.GetProperty("created").GetInt64());
                    ReportDownload(app, $"Installed {item.Tag} offline.");
                    imported++;
                }
                catch (PreviewException e) when (!e.Disconnected) { ReportDownload(app, Friendly(e.Message)); }
                progress.Value++;
            }
            Notify($"Installed {imported} of {selected.Length}. See Update history to undo.");
        }
        finally
        {
            EndBatch();
            await ClearReviewAsync();
            await ReadLibraryAsync();
        }
    });
}
