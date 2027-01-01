using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly ComboBox managedTheme = new() { Items = { "Dark", "Light" }, SelectedIndex = 0 };
    private readonly ToggleSwitch managedCompact = new();
    private readonly StackPanel managedOptions = new() { Spacing = 10 };
    private readonly TextBlock profileState = Hint("");
    private readonly Panel profileActions = RustyUi.Toolbar();
    private HashSet<string> isolatedApps = [];
    private bool loadedProfiles;
    private bool savedLight, savedCompact;

    private StackPanel ManagedAppearanceCard()
    {
        managedOptions.Children.Add(SettingsCard(
            Setting("\uE790", "App theme", "Use one theme for compatible apps opened from Hub.", managedTheme),
            Setting("\uE700", "Compact sidebar", "Start with a smaller navigation pane.", managedCompact)));
        managedOptions.Children.Add(Hint("Applying these settings uses separate local profiles. Reset to use your usual app data again. Bar, Pulse and Hub keep their own appearance."));
        return Stack(Heading("Managed app appearance"), managedOptions, Row(new Grid(), profileState, profileActions));
    }

    private void ShowManagedAppearance(JsonElement profiles, string? issue)
    {
        profileActions.Children.Clear();
        managedOptions.Visibility = Visibility.Collapsed;
        isolatedApps.Clear();
        if (issue != null) profileState.Text = $"Reset the managed profile selection to open apps: {issue}";
        else
        {
            isolatedApps = profiles.GetProperty("apps").EnumerateArray().Select(a => a.ToString()).ToHashSet();
            savedLight = profiles.GetProperty("light").GetBoolean();
            savedCompact = profiles.GetProperty("compact").GetBoolean();
            if (!loadedProfiles)
            {
                managedTheme.SelectedIndex = savedLight ? 1 : 0;
                managedCompact.IsOn = savedCompact;
                loadedProfiles = true;
            }
            var supported = apps.Where(a => a.Version != null && a.SupportsTheme).ToArray();
            int active = supported.Count(a => isolatedApps.Contains(a.Name));
            managedOptions.Visibility = ShowIf(supported.Length > 0);
            profileState.Text = supported.Length > 0
                ? $"{active} of {supported.Length} compatible managed apps use separate profiles."
                : "Install a compatible app to set its appearance.";
            if (supported.Length > 0)
                profileActions.Children.Add(ActionButton("Apply to apps…", () => ExclusiveAsync(async () =>
                {
                    bool light = managedTheme.SelectedIndex == 1;
                    bool compact = managedCompact.IsOn;
                    if (!await ConfirmAsync($"Apply to {supported.Length} apps?",
                        $"{(light ? "Light" : "Dark")} theme · {(compact ? "Compact" : "Expanded")} sidebar\n\nClose the apps first. On next launch from Hub, these apps and processes they start will see a separate LOCALAPPDATA folder under Hub.WinUI\\ManagedProfiles. Their usual data won’t be copied, moved or deleted.", "Apply")) return;
                    var targets = supported.Select(a => new { name = a.Name, from = a.Version }).ToArray();
                    var count = await CallAsync(new { op = "managedAppearance", targets, light, compact, approved = true });
                    await ReadLibraryAsync();
                    Notify($"Appearance saved for {count} apps. Reopen from Hub to use it.", InfoBarSeverity.Success);
                })));
        }
        if (issue != null || isolatedApps.Count > 0)
            profileActions.Children.Add(ActionButton("Reset profiles…", () => ExclusiveAsync(async () =>
            {
                if (!await ConfirmAsync("Use the usual app profiles again?",
                    "On the next launch, apps will use their original local app data folders. Files in the separate Hub profiles remain on this PC.", "Reset")) return;
                await CallAsync(new { op = "managedAppearance", reset = true, approved = true });
                loadedProfiles = false;
                await ReadLibraryAsync();
                Notify("Managed apps will use their usual local app data folders.");
            })));
    }
}
