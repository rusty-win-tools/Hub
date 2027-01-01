using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private const int LauncherId = 0x4701;
    private const uint TrayCallback = 0x8000 + 124;
    private static readonly Dictionary<string, uint> LauncherKeys = new()
    {
        ["Off"] = 0, ["Alt+Space"] = 1, ["Ctrl+Alt+Space"] = 3, ["Ctrl+Shift+Space"] = 6
    };
    private bool miniMode, trayVisible, wasMaximized;
    private RectInt32 fullBounds;
    private string registeredLauncher = "Off";
    private nint trayIcon;
    private uint taskbarCreated;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrayData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, Mask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref TrayData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint instance, string path, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointInt32 point);
    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint owner, nint rect);
    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint menu);

    private void InitDesktop()
    {
        taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        if (profile.Tray && !SetTray(true)) Notify("Couldn’t add the Hub tray icon. Hub will stay visible.", InfoBarSeverity.Warning);
        if (!SetLauncher(profile.Launcher)) Notify("Launcher shortcut unavailable. Choose another in Settings.", InfoBarSeverity.Warning);
        StartHubChecks();
    }

    private void CloseDesktop()
    {
        if (shareManager != null) shareManager.DataRequested -= SupplyShare;
        trialTimer.Stop();
        hubCheckTimer.Stop();
        SetLauncher("Off");
        SetTray(false);
        if (trayIcon != 0) DestroyIcon(trayIcon);
        foreach (var process in spaceProcesses.Values) process.Dispose();
    }

    private bool SetLauncher(string key)
    {
        if (key == registeredLauncher) return true;
        if (!LauncherKeys.TryGetValue(key, out uint modifiers)) return false;
        var old = registeredLauncher;
        if (old != "Off") UnregisterHotKey(Hwnd, LauncherId);
        registeredLauncher = "Off";
        if (modifiers == 0) return true;
        if (!EnsureShortcutHandler() || !RegisterHotKey(Hwnd, LauncherId, modifiers | 0x4000, 0x20))
        {
            if (old != "Off") SetLauncher(old);
            return false;
        }
        registeredLauncher = key;
        return true;
    }

    private TrayData Tray(string info = "") => new()
    {
        Size = (uint)Marshal.SizeOf<TrayData>(), Window = Hwnd, Id = 1,
        Flags = info.Length == 0 ? 7u : 16u, Callback = TrayCallback, Icon = trayIcon,
        Tip = "Rusty Hub", Title = "Rusty Hub", Info = info, InfoFlags = 1
    };

    private bool SetTray(bool enabled)
    {
        if (trayVisible == enabled) return true;
        if (enabled && !EnsureShortcutHandler()) return false;
        if (enabled && trayIcon == 0)
            trayIcon = LoadImage(0, Path.Combine(AppContext.BaseDirectory, "App.ico"), 1, 0, 0, 0x50);
        var data = Tray();
        if (trayIcon == 0 || !Shell_NotifyIcon(enabled ? 0u : 2u, ref data)) return false;
        trayVisible = enabled;
        return true;
    }

    private void UpdateNotice(string message, InfoBarSeverity severity)
    {
        if (!preferences.Notifications) return;
        Notify(message, severity);
        if (trayVisible && !AppWindow.IsVisible)
        {
            var data = Tray(message[..Math.Min(250, message.Length)]);
            Shell_NotifyIcon(1, ref data);
        }
    }

    private bool DesktopMessage(uint message, nuint parameter, nint data)
    {
        if (hostClosing) return false;
        if (message == HotKeyMessage && parameter == LauncherId)
            return DispatcherQueue.TryEnqueue(() => ShowLauncher(true));
        if (trayVisible && taskbarCreated != 0 && message == taskbarCreated)
        {
            return DispatcherQueue.TryEnqueue(() =>
            {
                trayVisible = false;
                if (!SetTray(true)) RevealWindow();
            });
        }
        if (!trayVisible || message != TrayCallback || parameter != 1) return false;
        if (data == 0x202) DispatcherQueue.TryEnqueue(() => ShowLauncher(false));
        else if (data == 0x205) DispatcherQueue.TryEnqueue(ShowTrayMenu);
        return true;
    }

    private void RevealWindow()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        SetForegroundWindow(Hwnd);
    }

    private void ShowLauncher(bool mini)
    {
        if (hostClosing) return;
        RevealWindow();
        if (hostDialog || hostCheckingClose) return;
        SetMini(mini);
        GoTo(Pages.Home);
        FocusHome();
    }

    private void SetMini(bool mini)
    {
        if (mini == miniMode || AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var scale = Root.XamlRoot.RasterizationScale;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        miniMode = mini;
        if (mini)
        {
            wasMaximized = presenter.State == OverlappedPresenterState.Maximized;
            if (wasMaximized) presenter.Restore();
            fullBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        }
        presenter.PreferredMinimumWidth = Math.Min((int)((mini ? 460 : 810) * scale), area.Width - 32);
        presenter.PreferredMinimumHeight = Math.Min((int)((mini ? 320 : 540) * scale), area.Height - 32);
        presenter.IsAlwaysOnTop = mini;
        if (mini)
        {
            Navigation.IsPaneOpen = false;
            Navigation.PaneDisplayMode = NavigationViewPaneDisplayMode.LeftMinimal;
            int width = Math.Min((int)(610 * scale), area.Width - 32), height = Math.Min((int)(520 * scale), area.Height - 32);
            AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 3, width, height));
        }
        else
        {
            AppWindow.MoveAndResize(fullBounds);
            if (wasMaximized) presenter.Maximize();
            Navigation.PaneDisplayMode = NavigationViewPaneDisplayMode.Left;
            hostAppearance.Fit(AppWindow.Size.Width / scale < NarrowWidth);
        }
        FitHeader();
        UpdatePageHeading();
        HomeCommands();
        RenderHome();
        if (mini) FocusHome();
    }

    private void ShowTrayMenu()
    {
        if (hostClosing || !GetCursorPos(out var cursor)) return;
        nint menu = CreatePopupMenu();
        if (menu == 0) return;
        var commands = new List<Action>();
        void Add(string title, Action action)
        {
            commands.Add(action);
            AppendMenu(menu, 0, (nuint)commands.Count, title.Replace("&", "&&"));
        }
        try
        {
            Add("Open Hub", () => ShowLauncher(false));
            Add("Mini Hub", () => ShowLauncher(true));
            foreach (var app in VisibleApps.Where(a => a.Available && (a.Pinned || profile.LastOpened.ContainsKey(a.Name)))
                .OrderByDescending(a => a.Pinned).ThenByDescending(a => profile.LastOpened.GetValueOrDefault(a.Name)).Take(8))
                Add($"{(app.Pinned ? "Favorite" : "Recent")}: {app.Title}", async () =>
                {
                    if (busy || hostDialog) { RevealWindow(); return; }
                    await GuardAsync(() => UseAppAsync(app));
                    if (HostMessage.IsOpen && HostMessage.Severity == InfoBarSeverity.Error) RevealWindow();
                });
            Add("Updates", () => { RevealWindow(); if (!hostDialog) GoTo(Pages.Updates); });
            Add("Exit Hub", RequestExit);
            SetForegroundWindow(Hwnd);
            uint selected = TrackPopupMenu(menu, 0x182, cursor.X, cursor.Y, 0, Hwnd, 0);
            if (selected > 0 && selected <= commands.Count) commands[(int)selected - 1]();
        }
        finally { DestroyMenu(menu); }
    }

    private async void RequestExit()
    {
        RevealWindow();
        await GuardAsync(ExitHubAsync);
    }
}
