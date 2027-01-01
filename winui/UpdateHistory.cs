using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private StackPanel ReleaseSettings()
    {
        var channel = new ComboBox { Items = { "Stable", "Beta" }, SelectedIndex = profile.BetaUpdates ? 1 : 0 };
        channel.SelectionChanged += async (_, _) =>
        {
            bool beta = channel.SelectedIndex == 1;
            if (beta == profile.BetaUpdates) return;
            channel.IsEnabled = false;
            await GuardAsync(async () =>
            {
                if (busy || changingAutomatic || updates.Count != 0 || profile.Pending.Count > 0)
                    throw new InvalidOperationException("Finish or cancel pending downloads and reviews before changing channels.");
                if (beta && !await ConfirmAsync("Include beta releases?",
                    "Checks and automatic updates for managed apps will include prereleases from GitHub. Returning to Stable will not downgrade installed apps.",
                    "Use Beta", preferCancel: true)) return;
                profile.BetaUpdates = beta;
                try { await SaveWorkspaceAsync(); }
                catch { profile.BetaUpdates = !beta; throw; }
                listings.Clear();
                releaseNotes.Clear();
                ShowCatalog();
                ShowManagedCopies();
            });
            channel.SelectedIndex = profile.BetaUpdates ? 1 : 0;
            channel.IsEnabled = true;
        };
        return SettingsGroup("Update preferences",
            Setting("\uE8AB", "Managed app channel", "Stable is recommended. Beta also checks for newer previews. Hub itself stays on Stable.", channel),
            Setting("\uE72E", "Version lock", $"Skip automatic updates for {profile.LockedApps.Count} apps. You can still update them manually.",
                ActionButton("Choose apps", ChooseLocksAsync)),
            Setting("\uE823", "Intelligent updates", "Wait to start background downloads on metered connections, during presentations or while Windows reports a full-screen game.",
                Switch(profile.DeferUpdates, async value => { profile.DeferUpdates = value; await SaveWorkspaceAsync(); })));
    }

    private async Task ChooseLocksAsync()
    {
        if (busy || changingAutomatic) throw new InvalidOperationException("Finish the current action first.");
        var choices = AppChoices(apps.Where(a => a.Version != null || profile.LockedApps.Contains(a.Name)),
            [.. profile.LockedApps], apps.Count);
        if (!await AskAsync("Version lock", choices.List, "Save locks",
            fixedHeader: Stack(Hint("Checked apps stay on their current version during automatic updates."), choices.Filter))) return;
        var old = profile.LockedApps;
        profile.LockedApps = choices.Selected().ToHashSet();
        try { await SaveWorkspaceAsync(); }
        catch { profile.LockedApps = old; throw; }
        BuildDesktopSettings();
        if (!manualReport) ShowManagedCopies();
    }

    private static string InstallGroup(string title) => $"{Guid.NewGuid():N}:{title}";
    private static string GroupTitle(string? group) => group is { Length: > 33 } ? group[33..] : "Bundle";

    private void AddHistory(InstallEvent entry)
    {
        profile.History.Insert(0, entry);
        if (profile.History.Count > 500) profile.History.RemoveAt(500);
    }

    private async Task LogInstallAsync(string action, Product app, string? version, string? group = null, long? created = null)
    {
        AddHistory(new(DateTimeOffset.Now, action, app.Name, app.DisplayVersion, version, group, created));
        var pending = PendingPlan(app);
        if (pending != null) profile.Pending.Remove(pending);
        resumeOnRestart.Remove(app.Name);
        if (version == null) profile.LockedApps.Remove(app.Name);
        await SaveWorkspaceAsync();
        if (hostIndex == Pages.Updates) ShowPlans();
        if (pending != null && action is not ("Installed" or "Updated")) await DiscardPartialAsync(pending);
    }

    private async Task RemoveManagedAsync(Product app)
    {
        if (app.Created is not long created) throw new InvalidOperationException("Refresh this installation first.");
        await CallAsync(new { op = "remove", name = app.Name, from = app.Version, created, approved = true });
        await LogInstallAsync("Removed", app, null);
    }

    private Product[] UndoCandidates(string group) => profile.History.GroupBy(e => e.Name).Select(g => g.First())
        .Where(e => e.Group == group && e.From == null && e.Created != null && e.Version != null && e.Name != "Hub")
        .Select(e => (App: FindApp(e.Name), Event: e))
        .Where(x => x.App.Created == x.Event.Created && x.App.DisplayVersion == x.Event.Version && x.App.Issue == null)
        .Select(x => x.App).ToArray();

    private async Task ShowHistoryAsync()
    {
        var filter = new TextBox { PlaceholderText = "Search apps, versions, bundles or actions" };
        AutomationProperties.SetName(filter, "Search update history");
        var rows = Stack();
        ContentDialog? dialog = null;
        string? undo = null;
        int limit = 40;
        void Render()
        {
            rows.Children.Clear();
            var seen = new HashSet<string>();
            var entries = profile.History.ToArray();
            int shown = 0;
            foreach (var entry in entries)
            {
                var title = entry.Name == "Hub" ? "Rusty Hub" : FindApp(entry.Name).Title;
                string versions = string.Join(" → ", new[] { entry.From, entry.Version }.OfType<string>());
                string group = entry.Group == null ? "" : $" · {GroupTitle(entry.Group)}";
                var line = $"{entry.Time.LocalDateTime:g} · {entry.Action} {versions}{group}";
                if (!$"{title} {line}".Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (++shown > limit)
                {
                    rows.Children.Add(Jump("Show more", () => { limit += 40; Render(); }));
                    break;
                }
                Button? button = null;
                if (entry.Group is string id && seen.Add(id) && UndoCandidates(id).Length > 0)
                    button = Jump("Undo bundle…", () => { undo = id; dialog?.Hide(); });
                var icon = entry.Name == "Hub" ? (FrameworkElement)RustyUi.Mark("\uE8F1", size: 32) : IconFor(entry.Name, 32);
                rows.Children.Add(Row(icon, Stack(Label(title), Hint(line)), button));
            }
            if (shown == 0) rows.Children.Add(Hint(entries.Length == 0 ? "No installation changes yet." : "No matching changes."));
        }
        filter.TextChanged += (_, _) => { limit = 40; Render(); };
        Render();
        await AskAsync("Update history", rows, "Done", "", fixedHeader: Stack(RustyUi.SearchField(filter),
            Hint("Last 500 changes on this PC. Undo applies only to unchanged copies installed by a bundle.")),
            configure: prompt => dialog = prompt);
        if (undo is string selected) await ExclusiveAsync(() => UndoGroupAsync(selected));
    }

    private async Task UndoGroupAsync(string group)
    {
        await ReadLibraryAsync();
        var targets = UndoCandidates(group);
        if (targets.Length == 0) { Notify("No unchanged apps from this bundle remain."); return; }
        var list = Stack(Note($"Remove {targets.Length} managed copies and cancel remaining downloads in this bundle?"),
            Hint("Close these apps first. Existing apps, later updates, other installations and personal settings will stay in place." + ReviewWarning));
        foreach (var app in targets) list.Children.Add(Row(IconFor(app.Name, 28), Label(app.Title), Hint(app.Status)));
        if (!await AskAsync($"Undo {GroupTitle(group)}?", list, "Undo installation", preferCancel: true)) return;
        await ClearReviewAsync();
        await CancelPlansAsync(p => p.Group == group);
        var skipped = new List<string>();
        try
        {
            foreach (var app in targets)
            {
                try { await RemoveManagedAsync(app); }
                catch (PreviewException e) when (!e.Disconnected) { skipped.Add($"{app.Title}: {Friendly(e.Message)}"); }
            }
        }
        finally { await ReadLibraryAsync(); }
        if (skipped.Count > 0) await AskAsync("Apps left in place", Note(string.Join("\n", skipped)), "Done", "");
        Notify($"Removed {targets.Length - skipped.Count} of {targets.Length} managed copies.");
    }
}
