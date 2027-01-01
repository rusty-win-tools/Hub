using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private const string ShortcutKeys = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const uint HotKeyMessage = 0x0312;
    private const uint ControlAltShiftNoRepeat = 0x4007;
    private const nuint ShortcutSubclass = 0x485542;
    private readonly StackPanel shortcutRows = new() { Spacing = 8 };
    private readonly Dictionary<int, string> activeShortcuts = [];
    private ShortcutProcedure? shortcutProcedure;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint ShortcutProcedure(nint window, uint message, nuint parameter, nint data, nuint id, nuint state);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint window, ShortcutProcedure proc, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint window, ShortcutProcedure proc, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint parameter, nint data);
    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);

    private nint ShortcutMessage(nint window, uint message, nuint parameter, nint data, nuint id, nuint state)
    {
        if (DesktopMessage(message, parameter, data)) return 0;
        if (message != HotKeyMessage || !activeShortcuts.TryGetValue((int)parameter, out string? name))
            return DefSubclassProc(window, message, parameter, data);
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (!busy && !hostDialog && !hostCheckingClose && activeShortcuts.GetValueOrDefault((int)parameter) == name)
                await GuardAsync(() => OpenProductAsync(name));
        });
        return 0;
    }

    private static int ShortcutId(char key) => 0x4800 + key;

    private bool EnsureShortcutHandler()
    {
        if (shortcutProcedure != null) return true;
        ShortcutProcedure handler = ShortcutMessage;
        if (!SetWindowSubclass(Hwnd, handler, ShortcutSubclass, 0)) return false;
        shortcutProcedure = handler;
        return true;
    }

    private bool RegisterShortcut(string name, char key)
    {
        if (!ShortcutKeys.Contains(key)) return false;
        int id = ShortcutId(key);
        if (activeShortcuts.TryGetValue(id, out string? owner)) return owner == name;
        if (!EnsureShortcutHandler() || !RegisterHotKey(Hwnd, id, ControlAltShiftNoRepeat, key)) return false;
        activeShortcuts[id] = name;
        return true;
    }

    private void ReleaseShortcut(int id)
    {
        UnregisterHotKey(Hwnd, id);
        activeShortcuts.Remove(id);
    }

    private void ReleaseShortcuts()
    {
        foreach (int id in activeShortcuts.Keys.ToArray()) ReleaseShortcut(id);
        if (shortcutProcedure != null) RemoveWindowSubclass(Hwnd, shortcutProcedure, ShortcutSubclass);
        shortcutProcedure = null;
    }

    private async Task AssignShortcutAsync(Product app, string? key)
    {
        bool added = key != null && !activeShortcuts.ContainsKey(ShortcutId(key[0]));
        if (key != null && !RegisterShortcut(app.Name, key[0]))
            throw new InvalidOperationException("Shortcut already in use. Choose another letter or digit.");
        try { await CallAsync(new { op = "shortcut", name = app.Name, key }); }
        catch (PreviewException)
        {
            if (added && key != null) ReleaseShortcut(ShortcutId(key[0]));
            throw;
        }
        await ReadLibraryAsync();
    }

    private static Grid KeyboardGuide()
    {
        static Grid Shortcut(string description, string keys)
        {
            var chord = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            foreach (var part in keys.Split(' '))
            {
                if (part == "/") { chord.Children.Add(Hint("/")); continue; }
                var key = Note(part);
                key.FontSize = 12;
                key.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                key.HorizontalAlignment = HorizontalAlignment.Center;
                chord.Children.Add(new Border { Style = StyleFor("Keycap"), Child = key });
            }
            var text = Note(description);
            text.VerticalAlignment = VerticalAlignment.Center;
            var row = Row(new Grid(), text, chord);
            row.ColumnSpacing = 6;
            AutomationProperties.SetName(row, $"{description}: {keys.Replace(" ", " + ").Replace("+ / +", "or")}");
            return row;
        }
        return RustyUi.Pair(
            SettingsGroup("Navigation",
                Shortcut("Switch pages", "Ctrl 1–9"),
                Shortcut("Focus search", "Ctrl F"),
                Shortcut("Open Mini Hub", "Ctrl K"),
                Shortcut("Toggle sidebar", "Ctrl B"),
                Shortcut("Worksets and guide", "Ctrl Alt J"),
                Shortcut("Move forward or back", "Tab / Shift Tab")),
            SettingsGroup("Actions",
                Shortcut("Open selected Home result", "Enter"),
                Shortcut("Open selected app in Discover", "Ctrl Enter"),
                Shortcut("Quick Look in Discover", "Space"),
                Shortcut("Smart Clipboard", "Ctrl Shift V"),
                Shortcut("Choose files", "Ctrl O"),
                Shortcut("Check managed apps for updates", "Ctrl U"),
                Shortcut("Review a full catalog check", "F5"),
                Shortcut("Go back from app details", "Alt Left"),
                Shortcut("Leave Mini Hub, clear Home search or go back", "Esc")), 800);
    }

    private void RefreshShortcuts()
    {
        foreach (var (id, name) in activeShortcuts.ToArray())
            if (!apps.Any(app => app.Name == name && app.Version != null &&
                app.Shortcut is { Length: 1 } key && ShortcutId(key[0]) == id))
                ReleaseShortcut(id);

        shortcutRows.Children.Clear();
        var rows = new List<UIElement>();
        foreach (var app in apps.Where(a => a.Version != null || a.Shortcut != null))
        {
            bool active = app.Version != null && app.Shortcut is { Length: 1 } key && RegisterShortcut(app.Name, key[0]);
            var choose = new ComboBox { Items = { "Off" }, Width = 86 };
            if (app.Version != null)
                foreach (char letter in ShortcutKeys) choose.Items.Add(letter.ToString());
            choose.SelectedIndex = app.Version != null && app.Shortcut is { Length: 1 } selected
                ? ShortcutKeys.IndexOf(selected[0]) + 1 : 0;
            AutomationProperties.SetName(choose, $"Ctrl+Alt+Shift shortcut for {app.Title}");
            var save = ActionButton("Apply", () => ExclusiveAsync(() =>
                AssignShortcutAsync(app, choose.SelectedIndex > 0 ? choose.SelectedItem.ToString() : null)));
            AutomationProperties.SetName(save, $"Apply shortcut for {app.Title}");
            string state = app.Shortcut == null ? "Off" : active ? $"Ctrl+Alt+Shift+{app.Shortcut}"
                : app.Version == null ? "App not installed. Apply Off to forget." : "Unavailable. Retry or choose another key.";
            var text = Stack(RustyUi.Cell(app.Title), Hint(state));
            text.Spacing = 2;
            var actions = RustyUi.Toolbar(choose, save);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            rows.Add(Row(IconFor(app.Name, 28), text, actions));
        }
        if (rows.Count == 0)
            rows.Add(Setting("\uE765", "Launch an app from anywhere", "Install or import an app to give it a shortcut.",
                Jump("Discover apps", () => GoTo(Pages.Discover))));
        else shortcutRows.Children.Add(Hint("Press Ctrl+Alt+Shift and the chosen key while Hub is running. Only managed apps can have launch shortcuts."));
        shortcutRows.Children.Insert(0, Heading("App shortcuts"));
        shortcutRows.Children.Add(SettingsCard(rows.ToArray()));
    }
}
