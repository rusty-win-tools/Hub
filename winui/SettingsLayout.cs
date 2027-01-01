using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly SelectorBar settingsTabs = new();
    private readonly SelectorBarItem updatesTab = new() { Text = "Updates" };
    private readonly StackPanel generalSettings = new() { Spacing = 18 };
    private readonly StackPanel desktopSettings = new() { Spacing = 18 };
    private readonly StackPanel hubSettings = new() { Spacing = 18 };
    private readonly StackPanel notificationSettings = new();

    private static FrameworkElement Setting(string glyph, string title, string description, FrameworkElement control)
    {
        var label = Note(title);
        label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var copy = Stack(label);
        copy.Spacing = 3;
        copy.VerticalAlignment = VerticalAlignment.Center;
        if (description.Length > 0) copy.Children.Add(Hint(description));
        var icon = new FontIcon { Glyph = glyph, Style = StyleFor("SettingsIcon") };
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        if (control is ComboBox or Button) control.MinWidth = 168;
        if (control is ToggleSwitch) control.MinWidth = 82;
        if (control is ComboBox or ToggleSwitch)
        {
            AutomationProperties.SetName(control, title);
            AutomationProperties.SetHelpText(control, description);
        }
        var row = Row(icon, copy, control);
        row.ColumnSpacing = 14;
        row.MinHeight = 40;
        return row;
    }

    private static Border SettingsCard(params UIElement[] rows)
    {
        var items = new StackPanel();
        foreach (var row in rows)
        {
            var line = new Border { Style = StyleFor("SettingsDivider"), Child = row };
            if (items.Children.Count == 0) line.BorderThickness = new(0);
            items.Children.Add(line);
        }
        var card = Card(items);
        card.Padding = new(16, 1, 16, 1);
        return card;
    }

    private static StackPanel SettingsGroup(string title, params UIElement[] rows)
    {
        var heading = Heading(title);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return Stack(heading, SettingsCard(rows));
    }

    private void BuildSettings()
    {
        var content = new Grid();
        var general = new SelectorBarItem { Text = "General" };
        void Add(SelectorBarItem tab, params UIElement[] sections)
        {
            var panel = Stack(sections);
            panel.Spacing = 18;
            panel.Margin = new(1, 2, 4, 16);
            var view = Scroll(panel);
            view.Visibility = Visibility.Collapsed;
            tab.Tag = view;
            settingsTabs.Items.Add(tab);
            content.Children.Add(view);
        }

        AutomationProperties.SetName(settingsTabs, "Settings categories");
        Add(general, generalSettings, ManagedAppearanceCard());
        Add(new() { Text = "Desktop" }, desktopSettings);
        Add(updatesTab, AutomaticSettings(), automaticReport, hubSettings);
        Add(new() { Text = "Shortcuts" }, KeyboardGuide(), shortcutRows);
        Add(new() { Text = "Backup" }, BackupSettings());
        void ShowCategory()
        {
            foreach (var item in content.Children) item.Visibility = ShowIf(ReferenceEquals(item, settingsTabs.SelectedItem?.Tag));
        }
        settingsTabs.SelectionChanged += (_, _) => ShowCategory();
        settingsTabs.SelectedItem = general;
        ShowCategory();
        hostAppearance.ThemeChanged += theme => { if (hubTheme != null) hubTheme.SelectedItem = theme; };
        var layout = Body(settingsTabs, content);
        layout.RowSpacing = 14;
        AddPage("Settings", "\uE713", layout);
    }

    private StackPanel BackupSettings() => Stack(
        SettingsGroup("Move to a new PC",
            Setting("\uE74E", "Export setup", "Save your app list and preferences to a JSON file.",
                ActionButton("Export setup…", () => ExclusiveAsync(ExportSetupAsync))),
            Setting("\uE8E5", "Restore setup", "Review a saved setup and choose whether to install missing apps.",
                ActionButton("Restore setup…", ImportSetupAsync))),
        SettingsGroup("What travels with you",
            Setting("\uE8FB", "Included", "App lists, custom bundles, favorites, shortcuts, dashboard, toolbox, appearance, interests, hidden apps, spaces and workflows.", new Grid()),
            Setting("\uE72E", "Stays on this PC", "Files, capsule and workset paths, Smart Folders, usage, portable links, desktop integration, update settings, history and approved downloads.", new Grid())));
}
