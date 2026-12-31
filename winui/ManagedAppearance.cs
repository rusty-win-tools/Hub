using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly ComboBox managedTheme = new() { Header = "App theme", Items = { "Dark", "Light" }, SelectedIndex = 0 };
    private readonly CheckBox managedCompact = new() { Content = "Compact sidebar", VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock profileState = Note("");
    private readonly StackPanel profileActions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private HashSet<string> isolatedApps = [];
    private bool loadedProfiles;

    private Border ManagedAppearanceCard() => Card(new StackPanel { Spacing = 10, Children =
    {
        Heading("Appearance for managed apps"),
        Note("Apply one theme and sidebar size on next launch. Bar, Pulse and Hub have their own appearance."),
        Note("To protect your existing data, opted-in apps use a separate local app data folder when opened through this preview, including by shortcut and handoff. Reset to use their usual profiles again."),
        Line(managedTheme, managedCompact), profileState, profileActions
    } });

    private void ShowManagedAppearance(JsonElement profiles, string? issue)
    {
        profileActions.Children.Clear();
        isolatedApps.Clear();
        if (issue != null) profileState.Text = $"Reset the managed profile selection to open apps: {issue}";
        else
        {
            isolatedApps = profiles.GetProperty("apps").EnumerateArray().Select(a => a.ToString()).ToHashSet();
            if (!loadedProfiles)
            {
                managedTheme.SelectedIndex = profiles.GetProperty("light").GetBoolean() ? 1 : 0;
                managedCompact.IsChecked = profiles.GetProperty("compact").GetBoolean();
                loadedProfiles = true;
            }
            var supported = apps.Where(a => a.Version != null && a.SupportsTheme).ToArray();
            int active = supported.Count(a => isolatedApps.Contains(a.Name));
            profileState.Text = supported.Length > 0
                ? $"{active} of {supported.Length} compatible managed apps use separate preview profiles."
                : "Install a compatible app to set its appearance.";
            if (supported.Length > 0)
                profileActions.Children.Add(ActionButton("Apply to apps…", () => ExclusiveAsync(async () =>
                {
                    bool light = managedTheme.SelectedIndex == 1;
                    bool compact = managedCompact.IsChecked == true;
                    if (!await ConfirmAsync($"Apply to {supported.Length} apps?",
                        $"{(light ? "Light" : "Dark")} theme · {(compact ? "Compact" : "Expanded")} sidebar\n\nClose the apps first. On next launch from Hub, these apps and processes they start will see a separate LOCALAPPDATA folder under Hub.WinUI\\ManagedProfiles. Their usual data won’t be copied, moved or deleted.", "Apply")) return;
                    var targets = supported.Select(a => new { name = a.Name, from = a.Version }).ToArray();
                    var count = await CallAsync(new { op = "managedAppearance", targets, light, compact, approved = true });
                    await ReadLibraryAsync();
                    Notify($"Appearance saved for {count} apps. Reopen from this Hub preview to use it.", InfoBarSeverity.Success);
                })));
        }
        if (issue != null || isolatedApps.Count > 0)
            profileActions.Children.Add(ActionButton("Reset profiles…", () => ExclusiveAsync(async () =>
            {
                if (!await ConfirmAsync("Use the usual app profiles again?",
                    "On the next launch, apps will use their original local app data folders. Files in the separate preview profiles remain on this PC.", "Reset")) return;
                await CallAsync(new { op = "managedAppearance", reset = true, approved = true });
                loadedProfiles = false;
                await ReadLibraryAsync();
                Notify("Managed apps will use their usual local app data folders.");
            })));
    }
}
