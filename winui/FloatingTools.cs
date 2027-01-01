using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private Window? toolboxWindow, dropWindow;

    private static string ToolboxTitle(string key) => key == "clipboard" ? "Smart Clipboard" : ToolNames[key];

    private StackPanel DesktopToolSettings() => SettingsGroup("Desktop tools",
        Setting("\uE8B7", "Rusty Drop", "Drag files to the right edge of your desktop to see suggested actions.",
            Switch(profile.EdgeDrop, enabled => SetFloatingAsync(true, enabled))),
        Setting("\uE90F", "Floating Toolbox", "Keep your favorite tools above other windows while Hub is running.",
            Switch(profile.FloatingTools, enabled => SetFloatingAsync(false, enabled))),
        Setting("\uE713", "Toolbox buttons", "Choose up to eight tools and arrange their shortcuts.", ActionButton("Customize", EditToolboxAsync)),
        Setting("\uE77F", "Smart Clipboard", "Suggest actions for the current clipboard only when you ask. Ctrl+Shift+V in Hub.",
            ActionButton("Paste now", SmartClipboardAsync)),
        Setting("\uE838", "Smart Folders", "Automatically save copies of incoming files while Hub is running.", ActionButton("Manage rules", SmartFoldersAsync)));

    private async Task SetFloatingAsync(bool drop, bool enabled)
    {
        if (drop) profile.EdgeDrop = enabled;
        else profile.FloatingTools = enabled;
        try
        {
            SyncFloatingWindows();
            await SaveWorkspaceAsync();
        }
        catch
        {
            if (drop) profile.EdgeDrop = !enabled;
            else profile.FloatingTools = !enabled;
            SyncFloatingWindows();
            throw;
        }
    }

    private async Task EditToolboxAsync()
    {
        var keys = preferences.Toolbox.Append("clipboard").Concat(ToolNames.Keys);
        var order = OrderEditor(keys, ToolboxTitle, preferences.Toolbox);
        if (!await AskAsync("Floating Toolbox", Stack(Hint("Select one to eight shortcuts. Use the arrows to arrange them."), order.Panel),
            "Save", validate: () => order.Selected().Count is < 1 or > 8 ? "Select one to eight shortcuts." : null)) return;
        preferences.Toolbox = order.Selected();
        await SaveWorkspaceAsync();
        RefreshToolbox();
    }

    private void CloseFloatingWindows()
    {
        var tools = toolboxWindow;
        var drop = dropWindow;
        toolboxWindow = dropWindow = null;
        tools?.Close();
        drop?.Close();
    }

    private void RefreshToolbox()
    {
        var previous = toolboxWindow;
        var position = previous?.AppWindow.Position;
        toolboxWindow = null;
        previous?.Close();
        SyncFloatingWindows();
        if (position is PointInt32 point) toolboxWindow?.AppWindow.Move(point);
    }

    private void SyncFloatingWindows()
    {
        if (profile.FloatingTools) toolboxWindow ??= CreateFloating(false);
        else toolboxWindow?.Close();
        if (profile.EdgeDrop) dropWindow ??= CreateFloating(true);
        else dropWindow?.Close();
        ThemeFloatingWindows();
    }

    private void ThemeFloatingWindows()
    {
        if (dropWindow?.Content is FrameworkElement edge) edge.RequestedTheme = Root.RequestedTheme;
        if (toolboxWindow?.Content is not FrameworkElement tools) return;
        tools.RequestedTheme = Root.RequestedTheme;
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var bar = toolboxWindow.AppWindow.TitleBar;
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        bar.BackgroundColor = bar.InactiveBackgroundColor = dark ? AccentColor(0x1B2028) : AccentColor(0xF8F9FB);
        bar.ForegroundColor = bar.InactiveForegroundColor = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = bar.BackgroundColor;
        bar.ButtonForegroundColor = bar.ButtonInactiveForegroundColor = bar.ForegroundColor;
    }

    private Window CreateFloating(bool drop)
    {
        var window = new Window { Title = drop ? "Rusty Drop" : "Rusty Toolbox" };
        var app = window.AppWindow;
        app.SetIcon(Path.Combine(AppContext.BaseDirectory, "App.ico"));
        app.IsShownInSwitchers = false;
        if (app.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
            if (drop) presenter.SetBorderAndTitleBar(false, false);
            presenter.PreferredMinimumWidth = 1;
            presenter.PreferredMinimumHeight = 1;
        }
        var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = Root.XamlRoot.RasterizationScale;
        int Px(double value) => (int)Math.Round(value * scale);
        if (drop)
        {
            var glyph = new FontIcon { Glyph = "\uE8B7", FontSize = 20, Style = StyleFor("ActionGlyph") };
            var hint = Hint("Drop to choose an action");
            var details = Stack(Heading("Rusty Drop"), hint);
            var surface = new Button { Style = StyleFor("TileButton"), AllowDrop = true, Padding = new(6), CornerRadius = new(0),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(surface, "Rusty Drop · drop files or choose local files");
            ToolTipService.SetToolTip(surface, "Rusty Drop · choose files or drop here");
            var layout = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { glyph, details } };
            surface.Content = layout;
            window.Content = surface;
            void Expand(bool expand)
            {
                details.Visibility = ShowIf(expand);
                var width = Px(expand ? 260 : 36);
                var height = Px(expand ? 216 : 136);
                // Borderless edge targets must be narrower than the system's caption-button minimum.
                const uint noActivateOrReorder = 0x0010 | 0x0004, noSendChanging = 0x0400;
                SetWindowPos(WinRT.Interop.WindowNative.GetWindowHandle(window), 0,
                    screen.X + screen.Width - width, screen.Y + (screen.Height - height) / 2, width, height,
                    noActivateOrReorder | noSendChanging);
            }
            Expand(false);
            surface.Loaded += (_, _) => Expand(false);
            surface.Click += async (_, _) => await GuardAsync(async () =>
            {
                RevealWindow();
                if (!busy && !hostDialog && await PickWorksetInputsAsync(false) is { Length: > 0 } files)
                    await DropActionsAsync(files);
            });
            surface.DragOver += (_, args) =>
            {
                if (hostDialog || busy || hostCheckingClose || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
                args.AcceptedOperation = DataPackageOperation.Copy;
                args.DragUIOverride.Caption = "Choose an action in Hub";
                if (details.Visibility != Visibility.Visible) Expand(true);
            };
            surface.DragEnter += async (_, args) =>
            {
                if (busy || hostDialog || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
                hint.Text = "Drop to choose an action";
                Expand(true);
                var deferral = args.GetDeferral();
                try
                {
                    var items = await args.DataView.GetStorageItemsAsync();
                    if (items.Count > 0)
                    {
                        var actions = items.All(i => ImageFile(i.Path)) ? "Resize · Compress · ZIP · Share" : "Open With · Share · More";
                        hint.Text = $"{items.Count} items\n{actions}\nDrop to review";
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                {
                    hint.Text = "Drop to see compatible tools";
                }
                finally { deferral.Complete(); }
            };
            surface.DragLeave += (_, _) => Expand(false);
            surface.Drop += async (_, args) =>
            {
                Expand(false);
                if (hostDialog || busy || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
                var deferral = args.GetDeferral();
                try
                {
                    await GuardAsync(async () =>
                    {
                        var items = await args.DataView.GetStorageItemsAsync();
                        RevealWindow();
                        await DropActionsAsync(items.Select(i => i.Path).ToArray());
                    });
                }
                finally { deferral.Complete(); }
            };
        }
        else
        {
            var shortcuts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var key in preferences.Toolbox)
            {
                var button = IconButton(key == "clipboard" ? "\uE77F" : ToolGlyph(key), ToolboxTitle(key));
                button.Click += async (_, _) => await GuardAsync(async () =>
                {
                    RevealWindow();
                    if (hostDialog || hostCheckingClose) return;
                    if (key == "clipboard") await SmartClipboardAsync();
                    else OpenTools(key);
                });
                shortcuts.Children.Add(button);
            }
            var card = Card(shortcuts);
            card.Padding = new(6);
            card.CornerRadius = new(0);
            window.Content = card;
            int width = Px(Math.Max(174, 38 * preferences.Toolbox.Count + 16));
            app.ResizeClient(new SizeInt32(width, Px(52)));
            app.Move(new PointInt32(screen.X + (screen.Width - width) / 2, screen.Y + Px(36)));
        }
        if (window.Content is FrameworkElement root) root.RequestedTheme = Root.RequestedTheme;
        window.Closed += async (_, _) =>
        {
            if (hostClosing || (drop ? dropWindow : toolboxWindow) != window) return;
            if (drop) { dropWindow = null; if (!profile.EdgeDrop) return; profile.EdgeDrop = false; }
            else { toolboxWindow = null; if (!profile.FloatingTools) return; profile.FloatingTools = false; }
            BuildDesktopSettings();
            await GuardAsync(SaveWorkspaceAsync);
        };
        app.Show(false);
        return window;
    }
}
