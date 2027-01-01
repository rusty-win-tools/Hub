using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record PackItem(string Name, string Tag, string Digest, long Size);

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

    private Task ImportPackAsync() => ExclusiveAsync(async () =>
    {
        if (await OpenFolderAsync() is not string source || !await BeginReviewAsync()) return;
        try
        {
            await ReadLibraryAsync();
            var contents = await CallAsync(new { op = "packContents", folder = source });
            long ticket = contents.GetProperty("ticket").GetInt64();
            var items = contents.GetProperty("items").Deserialize<PackItem[]>(JsonSerializerOptions.Web) ?? [];
            if (items.Length == 0) throw new InvalidDataException("Choose the folder containing the pack’s app folders.");
            var review = Stack(Note(source), Hint($"Windows {arch} · Choose only packs you trust. Hub verifies local checksums and product details, not the publisher. Existing apps are skipped."));
            var choices = new Dictionary<PackItem, CheckBox>();
            foreach (var item in items)
            {
                var app = FindApp(item.Name);
                var box = AppChoice(app, $"{item.Tag} · {SizeOf(item.Size)}", !CanInstall(app));
                box.IsEnabled = CanInstall(app);
                box.IsChecked = box.IsEnabled && !Hidden(app) && (!item.Tag.Contains('-') || profile.BetaUpdates);
                choices.Add(item, box);
                review.Children.Add(Stack(box, Fold("SHA-256", new TextBlock { Text = item.Digest,
                    TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, IsTextSelectionEnabled = true })));
            }
            PackItem[] Selected() => choices.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToArray();
            if (!await AskAsync("Install offline pack?", review, "Install selected", preferCancel: true,
                validate: () => Selected().Length == 0 ? "Choose at least one missing app." : null)) return;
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
