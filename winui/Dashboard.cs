using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private int FavoriteRank(Product app)
    {
        int rank = app.Pinned ? preferences.FavoriteOrder.IndexOf(app.Name) : -1;
        return rank >= 0 ? rank : int.MaxValue;
    }

    private Dictionary<string, Func<Task>> WorkspaceActions() => new()
    {
        ["Smart Clipboard"] = SmartClipboardAsync,
        ["Smart Folders"] = SmartFoldersAsync,
        ["Workflow Builder"] = () => EditFlowAsync(null),
        ["Project Capsules"] = () => { GoTo(Pages.Spaces); return Task.CompletedTask; },
        ["Usage & smart cleanup"] = UsageInsightsAsync,
        ["App Health Center"] = () => { GoTo(Pages.MyApps); return Task.CompletedTask; },
        ["Offline packs"] = OfflinePacksAsync,
        ["Update history"] = ShowHistoryAsync,
        ["App alternatives"] = AlternativesAsync,
        ["Customize Home"] = CustomizeHomeAsync,
        ["Create custom bundle"] = () => EditBundleAsync(null, []),
        ["Interactive playground"] = PlaygroundAsync,
        ["Surprise me"] = SurpriseAsync,
        ["What’s new tour"] = WhatsNewTourAsync,
        ["Request a feature"] = RequestFeatureAsync,
        ["Community voting"] = VoteAsync
    };

    private static (StackPanel Panel, Func<List<string>> Selected) OrderEditor(IEnumerable<string> items,
        Func<string, string> title, IEnumerable<string>? enabled = null)
    {
        var keys = items.Distinct().ToList();
        var visible = enabled?.ToHashSet();
        var panel = Stack();
        void Render()
        {
            panel.Children.Clear();
            foreach (var key in keys)
            {
                var label = title(key);
                FrameworkElement name = Note(label);
                if (visible != null)
                {
                    var check = new CheckBox { Content = label, IsChecked = visible.Contains(key) };
                    check.Click += (_, _) =>
                    {
                        if (check.IsChecked == true) visible.Add(key);
                        else visible.Remove(key);
                    };
                    name = check;
                }
                Button Move(int direction)
                {
                    int index = keys.IndexOf(key);
                    int target = index + direction;
                    var button = IconButton(direction < 0 ? "\uE70E" : "\uE70D", $"Move {label} {(direction < 0 ? "up" : "down")}");
                    button.IsEnabled = target >= 0 && target < keys.Count;
                    button.Click += (_, _) =>
                    {
                        (keys[index], keys[target]) = (keys[target], keys[index]);
                        Render();
                    };
                    return button;
                }
                panel.Children.Add(Row(new Grid(), name, RustyUi.Toolbar(Move(-1), Move(1))));
            }
        }
        Render();
        return (panel, () => keys.Where(k => visible == null || visible.Contains(k)).ToList());
    }

    private async Task CustomizeHomeAsync()
    {
        var layout = OrderEditor(preferences.Dashboard.Concat(WorkspaceState.Sections), key => key, preferences.Dashboard);
        var favorites = OrderEditor(apps.Where(a => a.Pinned).OrderBy(FavoriteRank).ThenBy(a => a.Title).Select(a => a.Name),
            key => FindApp(key).Title);
        var shortcuts = OrderEditor(preferences.PinnedTasks, key => ToolNames.GetValueOrDefault(key) ?? key["routine:".Length..]);
        var body = Stack(Hint("Choose sections and use the arrows to arrange them. Empty sections stay hidden."), layout.Panel);
        if (favorites.Panel.Children.Count > 0) body.Children.Add(Fold("Favorite order", favorites.Panel));
        if (shortcuts.Panel.Children.Count > 0) body.Children.Add(Fold("Pinned task order", shortcuts.Panel));
        if (!await AskAsync("Customize Home", body, "Save layout", validate: () =>
            layout.Selected().Count == 0 ? "Choose at least one section." : null)) return;
        preferences.Dashboard = layout.Selected();
        preferences.FavoriteOrder = favorites.Selected();
        preferences.PinnedTasks = shortcuts.Selected();
        await SaveWorkspaceAsync();
        RefreshWorkspace();
    }

    private async Task PlaygroundAsync()
    {
        var examples = new ComboBox { Header = "Try a tool", Items = { "Resize & compress", "Estimate download time",
            "Make a QR code", "Convert units", "Pick a color" }, HorizontalAlignment = HorizontalAlignment.Stretch };
        var sample = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var photo = await PhotoSampleAsync();
        var qr = new TextBox { Header = "Sample text", Text = "Hello from Rusty Hub", MaxLength = 300 };
        var result = Stack();
        var code = Stack(qr, result);
        int token = 0;
        async Task ShowCodeAsync()
        {
            int request = ++token;
            await Task.Delay(140);
            if (token != request || !code.IsLoaded) return;
            result.Children.Clear();
            if (string.IsNullOrWhiteSpace(qr.Text)) return;
            var reply = await CallAsync(new { op = "quick", task = "qr", sample = true, text = qr.Text });
            if (token == request) result.Children.Add(PreviewImage(reply.GetProperty("preview")));
        }
        qr.TextChanged += async (_, _) => await GuardAsync(ShowCodeAsync);
        code.Loaded += async (_, _) => await GuardAsync(ShowCodeAsync);
        examples.SelectionChanged += (_, _) => sample.Content = examples.SelectedIndex switch
        {
            1 => SpeedSample(), 2 => code, 3 => UnitsPanel(), 4 => ColorPanel(), _ => photo
        };
        examples.SelectedIndex = 0;
        await AskAsync("Interactive playground", Stack(Hint("Local examples. No app installation or personal files needed."),
            examples, RustyUi.Inset(sample)), "Done", "");
    }
}
