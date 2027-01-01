using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private async Task EditBundleAsync(PersonalBundle? old, string[] initial, string? suggested = null)
    {
        if (old == null && preferences.Bundles.Count >= 32)
            throw new InvalidOperationException("Remove a custom collection before adding another.");
        var name = new TextBox { Header = "Bundle name", Text = old?.Title ?? suggested ?? "", MaxLength = 56 };
        var choices = AppChoices(apps.Where(a => !Hidden(a) || initial.Contains(a.Name)), initial, apps.Count);
        string? Validate()
        {
            var title = name.Text.Trim();
            if (title.Length is < 1 or > 56 || title.Any(char.IsControl)) return "Enter a name for your bundle.";
            if (Bundles.Any(b => b.Title != old?.Title && b.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
                return "This bundle name is already in use.";
            return choices.Selected().Length == 0 ? "Select one or more apps." : null;
        }
        if (!await AskAsync(old != null ? "Edit bundle" : suggested != null ? "Review shared bundle" : "New bundle",
            choices.List, "Save collection", validate: Validate, fixedHeader: Stack(name,
                Hint("Only app names are saved. Nothing will be installed."), choices.Filter))) return;
        var bundle = new PersonalBundle(name.Text.Trim(), choices.Selected());
        if (old != null)
        {
            preferences.Bundles.Remove(old);
            if (profile.Following.Remove(old.Title)) profile.Following[bundle.Title] = [.. bundle.Apps];
        }
        preferences.Bundles.Add(bundle);
        await SaveWorkspaceAsync();
        RefreshWorkspace();
        await ShowBundlesAsync(Bundles.First(b => b.Title == bundle.Title));
    }

    private async Task DeleteBundleAsync(PersonalBundle bundle)
    {
        if (!await ConfirmAsync($"Remove {bundle.Title}?", "This removes the collection, not the apps or pending downloads.",
            "Remove", preferCancel: true)) return;
        preferences.Bundles.Remove(bundle);
        profile.Following.Remove(bundle.Title);
        await SaveWorkspaceAsync();
        RefreshWorkspace();
    }

    private async Task ExportBundleAsync(Bundle bundle)
    {
        var share = new PersonalBundle(bundle.Title, BundleApps(bundle).Select(a => a.Name).ToArray());
        if (await SaveFileAsync("Rusty app collection", ".json") is not string path) return;
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(share, TransferSetup.Options));
        Notify("Saved the current app list. Share the JSON file to let someone review it in App bundles.", InfoBarSeverity.Success);
    }

    private async Task ImportBundleAsync()
    {
        if (await OpenFileAsync(".json") is not string path) return;
        await using var input = File.OpenRead(path);
        if (input.Length is 0 or > 65536) throw new InvalidDataException("Choose a Rusty Hub bundle under 64 KiB.");
        PersonalBundle bundle;
        try
        {
            bundle = await JsonSerializer.DeserializeAsync<PersonalBundle>(input, TransferSetup.Options)
                ?? throw new InvalidDataException("Empty app collection.");
        }
        catch (JsonException) { throw new InvalidDataException("This isn’t a Rusty Hub app list."); }
        new WorkspaceState { Bundles = [bundle] }.Validate(KnownApps, Groups);
        var title = Bundles.Any(b => b.Title.Equals(bundle.Title, StringComparison.OrdinalIgnoreCase))
            ? bundle.Title[..Math.Min(49, bundle.Title.Length)] + " (copy)" : bundle.Title;
        await EditBundleAsync(null, bundle.Apps, title);
    }

    private async Task CheckFollowingAsync()
    {
        var changes = new List<string>();
        bool changed = false;
        foreach (var bundle in Bundles)
        {
            if (!profile.Following.TryGetValue(bundle.Title, out var previous)) continue;
            var current = BundleApps(bundle).Select(a => a.Name).ToArray();
            var added = current.Except(previous).Select(FindApp).Where(a => !Hidden(a)).ToArray();
            if (added.Length > 0) changes.Add($"{bundle.Title}: {string.Join(", ", added.Select(a => a.Title))}");
            if (current.ToHashSet().SetEquals(previous)) continue;
            profile.Following[bundle.Title] = current;
            changed = true;
        }
        if (changed) await SaveWorkspaceAsync();
        if (changes.Count != 0)
            UpdateNotice("New in your bundles · " + string.Join(" · ", changes), InfoBarSeverity.Informational);
    }
}
