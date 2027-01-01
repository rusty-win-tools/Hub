using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using Windows.UI;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private ComboBox? hubTheme;

    private static (int Dark, int Light) AccentColors(string name) => name switch
    {
        "Jade" => (0x69E0BC, 0x006B52),
        "Ocean" => (0x7ECAFF, 0x005F9E),
        "Rose" => (0xFFADCF, 0xA91A5E),
        _ => (0xB89FFF, 0x7248BB)
    };

    private static Color AccentColor(int rgb, byte alpha = 255) =>
        Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private void ApplyAccent()
    {
        if (!profileLoaded) return;
        var colors = AccentColors(preferences.Accent);
        foreach (var dictionary in Application.Current.Resources.MergedDictionaries)
        {
            foreach (var (theme, rgb) in new[] { ("Default", colors.Dark), ("Light", colors.Light) })
            {
                if (!dictionary.ThemeDictionaries.TryGetValue(theme, out var source) ||
                    source is not ResourceDictionary palette || !palette.ContainsKey("SuiteAccent")) continue;
                foreach (var key in new[] { "PreviewAccent", "NavigationViewSelectionIndicatorForeground", "AccentFillColorDefaultBrush",
                    "AccentTextFillColorPrimaryBrush", "ToggleButtonBackgroundChecked", "AccentButtonBackground",
                    "AccentButtonBackgroundPointerOver", "AccentButtonBackgroundPressed",
                    "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked", "ListViewItemSelectionIndicatorBrush",
                    "PreviewTint", "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver" })
                {
                    if (!palette.TryGetValue(key, out var value) || value is not SolidColorBrush brush) continue;
                    brush.Color = AccentColor(rgb, brush.Color.A);
                }
            }
        }
    }

    private ToggleSwitch Switch(bool enabled, Func<bool, Task> change)
    {
        var toggle = new ToggleSwitch { IsOn = enabled };
        bool restoring = false;
        toggle.Toggled += async (_, _) =>
        {
            if (restoring) return;
            bool requested = toggle.IsOn;
            toggle.IsEnabled = false;
            bool saved = false;
            await GuardAsync(async () => { await change(requested); saved = true; });
            restoring = true;
            if (!saved) toggle.IsOn = !requested;
            restoring = false;
            toggle.IsEnabled = true;
        };
        return toggle;
    }

    private ComboBox AccentPicker()
    {
        var accent = new ComboBox();
        foreach (string name in WorkspaceState.Accents)
        {
            var swatch = new Border { Width = 16, Height = 16, CornerRadius = new(8) };
            void Paint()
            {
                var colors = AccentColors(name);
                swatch.Background = new SolidColorBrush(AccentColor(Root.ActualTheme == ElementTheme.Light ? colors.Light : colors.Dark));
            }
            Paint();
            accent.ActualThemeChanged += (_, _) => Paint();
            var item = new ComboBoxItem { Tag = name, Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10, Children = { swatch, Note(name) }
            } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, name);
            accent.Items.Add(item);
            if (preferences.Accent == name) accent.SelectedItem = item;
        }
        accent.SelectionChanged += async (_, _) => await GuardAsync(async () =>
        {
            if (accent.SelectedItem is not ComboBoxItem { Tag: string color }) return;
            preferences.Accent = color;
            ApplyAccent();
            await SaveWorkspaceAsync();
        });
        return accent;
    }

    private void BuildDesktopSettings()
    {
        generalSettings.Children.Clear();
        var theme = new ComboBox { Items = { "System", "Light", "Dark" }, SelectedItem = hostAppearance.Current.Theme };
        theme.SelectionChanged += async (_, _) =>
        {
            if (theme.SelectedItem is string value) await GuardAsync(() => hostAppearance.SetThemeAsync(value));
        };
        hubTheme = theme;
        generalSettings.Children.Add(SettingsGroup("Appearance",
            Setting("\uE790", "Hub theme", "Follow Windows or choose light or dark.", theme),
            Setting("\uE771", "Accent color", "Highlight selected items and primary actions.", AccentPicker())));
        generalSettings.Children.Add(SettingsGroup("Home & discovery",
            Setting("\uE80F", "Home layout", "Show and reorder sections, favorite apps and pinned tasks.", ActionButton("Customize Home", CustomizeHomeAsync)),
            Setting("\uE734", "Interests", preferences.Interests.Count == 0 ? "Personalize suggestions on Home." :
                string.Join(", ", preferences.Interests.Order()), ActionButton("Choose interests", InterestsAsync)),
            Setting("\uED1A", "Hidden apps", "Show or hide apps and categories without uninstalling them.", Jump("Manage hidden", ShowHidden))));
        var activity = new List<UIElement> {
            Setting("\uE81C", "Keep recent activity on this PC", "Turning this off clears tasks, launch counts and exit reports. Installation history stays separate.",
            Switch(preferences.RememberActivity, async remember =>
            {
                preferences.RememberActivity = remember;
                if (!remember) await ClearActivityAsync();
                else { await SaveWorkspaceAsync(); RefreshWorkspace(); }
            }))
        };
        if (preferences.RememberActivity)
            activity.Add(Setting("\uE8A9", "Activity history", "Review completed tasks and reopen recent results.",
                ActionButton("View or clear", ShowActivityAsync)));
        generalSettings.Children.Add(SettingsGroup("Privacy", activity.ToArray()));

        desktopSettings.Children.Clear();
        var launcher = new ComboBox { ItemsSource = LauncherKeys.Keys.ToArray(), SelectedItem = registeredLauncher };
        launcher.SelectionChanged += async (_, _) => await GuardAsync(async () =>
        {
            if (launcher.SelectedItem is not string key || key == registeredLauncher) return;
            if (!SetLauncher(key))
            {
                launcher.SelectedItem = registeredLauncher;
                throw new InvalidOperationException("Windows or another app is using that shortcut. Choose another.");
            }
            profile.Launcher = key;
            await SaveWorkspaceAsync();
        });
        desktopSettings.Children.Add(SettingsGroup("Quick access",
            Setting("\uE765", "Mini Hub shortcut", "Open the launcher from anywhere while Hub is running.", launcher),
            Setting("\uE971", "Keep Hub in the tray when closed", "Right-click the tray icon for favorites, recent apps, updates and Exit Hub.",
            Switch(trayVisible, async enabled =>
            {
                if (!SetTray(enabled)) throw new InvalidOperationException("Windows could not change the tray icon.");
                profile.Tray = enabled;
                await SaveWorkspaceAsync();
            }))));
        desktopSettings.Children.Add(DesktopToolSettings());
        notificationSettings.Children.Clear();
        notificationSettings.Children.Add(Setting("\uE7ED", "Update notifications", "Show update results in Hub or in the tray.",
            Switch(preferences.Notifications, async value =>
            {
                preferences.Notifications = value;
                await SaveWorkspaceAsync();
            })));

        try
        {
            var windows = SettingsGroup("Windows integration",
                Setting("\uE7E8", "Start Hub at sign-in", "Open this copy of Hub when you sign in to Windows.",
                    Switch(WindowsIntegration.AtLogin, enabled => { WindowsIntegration.SetStartup(enabled); return Task.CompletedTask; })),
                Setting("\uE8B7", "Add Rusty Tools to File Explorer", "Right-click a file or folder, then choose Show more options → Rusty Tools.",
                    Switch(WindowsIntegration.InExplorer, enabled => { WindowsIntegration.SetExplorer(enabled); return Task.CompletedTask; })));
            windows.Children.Add(Hint("For this Windows account only. Turn these options off before moving a portable copy."));
            desktopSettings.Children.Add(windows);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            desktopSettings.Children.Add(Hint("Windows integration is unavailable for this account."));
        }
        hubSettings.Children.Clear();
        hubSettings.Children.Add(ReleaseSettings());
        hubSettings.Children.Add(HubUpdateSettings());
    }

    private async Task ExportSetupAsync()
    {
        var setup = new TransferSetup(1, preferences, apps.Where(a => a.Version != null).Select(a => a.Name).ToArray(),
            apps.Where(a => a.Pinned).Select(a => a.Name).ToArray(),
            apps.Where(a => a.Shortcut != null).ToDictionary(a => a.Name, a => a.Shortcut ?? ""),
            hostAppearance.Current, isolatedApps.ToArray(), savedLight, savedCompact);
        setup.Validate(KnownApps, Groups);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(setup, TransferSetup.Options);
        if (await SaveFileAsync("Rusty Hub setup", ".json") is not string file) return;
        await File.WriteAllBytesAsync(file, bytes);
        Notify("Setup exported. You can restore it from Settings on another PC.", InfoBarSeverity.Success);
    }

    private async Task ImportSetupAsync()
    {
        if (busy || !profileLoaded) { Notify("Finish the current action before restoring a setup."); return; }
        if (await OpenFileAsync(".json") is not string file) return;
        TransferSetup setup;
        try
        {
            await using var stream = File.OpenRead(file);
            if (stream.Length is 0 or > 524288) throw new InvalidDataException("Choose a Hub setup smaller than 512 KiB.");
            setup = await JsonSerializer.DeserializeAsync<TransferSetup>(stream, TransferSetup.Options)
                ?? throw new InvalidDataException("This setup is empty.");
            setup.Validate(KnownApps, Groups);
        }
        catch (JsonException) { throw new InvalidDataException("This is not a supported Hub setup file."); }
        var missing = setup.Managed.Select(FindApp).Where(a => !a.Available && a.Issue == null).ToArray();
        var preview = Stack(Note($"{setup.Pins.Length} favorites · {setup.Keys.Count} shortcuts · {setup.Workspace.Spaces.Count} spaces · {setup.Workspace.Routines.Count + setup.Workspace.Flows.Count} workflows · {setup.Workspace.Bundles.Count} custom bundles"),
            Hint("Replaces your workspace, capsule links, pins, app shortcuts and window appearance. No app will launch or be removed. Startup and update permissions stay unchanged."),
            Hint(string.Join(", ", setup.Managed.Select(n => FindApp(n).Title))));
        var install = new CheckBox { Content = $"Review downloads for {missing.Length} missing apps", Visibility = ShowIf(missing.Length > 0) };
        var appearance = new CheckBox { Content = "Apply separate Hub appearance profiles to compatible managed apps", Visibility = ShowIf(setup.ThemedApps.Length > 0) };
        preview.Children.Add(install);
        preview.Children.Add(appearance);
        if (setup.ThemedApps.Length > 0) preview.Children.Add(Hint("This switches those apps to separate local data folders the next time Hub opens them. Close them first."));
        if (!await AskAsync("Restore setup?", preview, "Restore", preferCancel: true)) return;
        bool restored = false;
        await ExclusiveAsync(async () =>
        {
            await CallAsync(new { op = "restoreKeys", pins = setup.Pins, keys = setup.Keys, approved = true });
            profile.Workspace = setup.Workspace;
            profile.Capsules.Clear();
            RefreshToolbox();
            if (!preferences.RememberActivity) await ClearActivityAsync();
            else await SaveWorkspaceAsync();
            await hostAppearance.RestoreSetupAsync(setup.Window);
            ApplyAccent();
            SelectTool("qr");
            RenderRoutines();
            await ReadLibraryAsync();
            restored = true;
            Notify("Restored Hub setup.", InfoBarSeverity.Success);
        });
        if (!restored) return;
        if (install.IsChecked == true) await InstallGroupAsync(missing.Select(a => a.Name).ToArray());
        if (appearance.IsChecked == true)
            await ExclusiveAsync(async () =>
            {
                var targets = setup.ThemedApps.Select(FindApp).Where(a => a.SupportsTheme && a.Version != null)
                    .Select(a => new { name = a.Name, from = a.Version }).ToArray();
                if (targets.Length == 0) { Notify("No compatible managed apps were available for separate profiles."); return; }
                await CallAsync(new { op = "managedAppearance", targets, light = setup.Light, compact = setup.Compact, approved = true });
                loadedProfiles = false;
                await ReadLibraryAsync();
            });
    }
}
