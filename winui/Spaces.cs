using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly StackPanel spaceList = new() { Spacing = 12 };
    private readonly Dictionary<string, Process> spaceProcesses = [];
    private static readonly Dictionary<string, string[]> Starters = new()
    {
        ["Developer"] = ["Terminal", "DevTools", "Fleet", "Pulse"],
        ["Creator"] = ["Canvas", "Cut", "Wave", "Frame"],
        ["Troubleshooting"] = ["Pulse", "Boot", "Crash", "SpeedTest"],
        ["Productivity"] = ["Notes", "Agenda", "Clock", "Shelf"]
    };

    private void BuildSpaces()
    {
        AddPage("Spaces", "\uE8A9", Scroll(spaceList), () =>
        {
            RenderSpaces();
            return Task.CompletedTask;
        }, ActionButton("Create space", () => EditSpaceAsync(null), true, "\uE710"));
    }

    private void ShowSpace(AppSpace space)
    {
        GoTo(Pages.Spaces);
        var index = preferences.Spaces.IndexOf(space);
        if (index >= 0) spaceList.Children[index + 1].StartBringIntoView();
    }

    private void RenderSpaces()
    {
        spaceList.Children.Clear();
        spaceList.Children.Add(RustyUi.Feature(Row(RustyUi.Mark("\uE8A9", "ActionGlyph", 46),
            Stack(Heading("Open a group of apps together"),
                Hint("Save your window layout. Add local files or folders to a space to turn it into a Project Capsule.")))));
        foreach (var space in preferences.Spaces)
        {
            var products = space.Apps.Select(FindApp).ToArray();
            var attachments = profile.Capsules.GetValueOrDefault(space.Name) ?? [];
            var missing = products.Where(p => !p.Available).ToArray();
            var actions = RustyUi.Toolbar();
            if (missing.Length > 0) actions.Children.Add(ActionButton($"Install missing ({missing.Length})…",
                () => InstallGroupAsync(missing.Select(a => a.Name).ToArray())));
            if (missing.Length < products.Length || attachments.Length > 0) actions.Children.Add(ActionButton(attachments.Length > 0 ? "Open capsule" : missing.Length == 0 ? "Launch space" : "Launch available",
                () => ExclusiveAsync(() => LaunchSpaceAsync(space)), true));
            if (products.Any(p => p.Available))
                actions.Children.Add(ActionButton("Save layout", () => ExclusiveAsync(() => CaptureSpaceAsync(space))));
            actions.Children.Add(ActionButton("Edit", () => EditSpaceAsync(space)));
            actions.Children.Add(ActionButton("Remove…", async () =>
            {
                if (!await ConfirmAsync($"Remove {space.Name}?", "This removes the collection, layout and saved links, not any apps or files.", "Remove", preferCancel: true)) return;
                preferences.Spaces.Remove(space);
                profile.Capsules.Remove(space.Name);
                await SaveWorkspaceAsync();
                RenderSpaces();
            }));
            var links = RustyUi.Toolbar(products.Select(app =>
            {
                var button = Jump("", () => ShowApp(app));
                button.Content = Row(IconFor(app.Name, 26), Label(app.Title), Hint(app.Available ? "" : "Not installed"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{app.Title} · {app.Status}");
                return button;
            }).ToArray());
            var info = $"{space.Positions.Count} window positions saved";
            if (attachments.Length > 0) info += $" · Project Capsule · {attachments.Length} linked items";
            spaceList.Children.Add(Card(Stack(Heading(space.Name), links, Hint(info), actions)));
        }
        spaceList.Children.Add(RustyUi.Section("Start with a collection"));
        spaceList.Children.Add(RustyUi.Tiles(Starters.Select(pair =>
            CollectionTile(pair.Key, pair.Value, () => EditSpaceAsync(null, pair.Key))), 270, 2));
    }

    private async Task EditSpaceAsync(AppSpace? old, string? template = null)
    {
        if (old == null && preferences.Spaces.Count >= 32) { Notify("Remove a space before adding another."); return; }
        bool Taken(string title) => preferences.Spaces.Any(s => s != old && s.Name.Equals(title, StringComparison.OrdinalIgnoreCase));
        var suggested = old?.Name ?? template ?? "";
        for (int suffix = 2; template != null && Taken(suggested); suffix++) suggested = $"{template} {suffix}";
        var name = new TextBox { Header = "Name", MaxLength = 56, Text = suggested };
        var initial = old?.Apps ?? (template == null ? [] : Starters[template]);
        var choices = AppChoices(apps.Where(a => !Hidden(a) || initial.Contains(a.Name)), initial, 16);
        string? Validate()
        {
            var title = name.Text.Trim();
            if (title.Length == 0 || title.Any(char.IsControl)) return "Enter a name for this space.";
            if (Taken(title)) return "You already have a space with this name. Choose a different name.";
            return choices.Selected().Length is < 1 or > 16 ? "Choose 1–16 apps for this space." : null;
        }
        var links = new List<string>(profile.Capsules.GetValueOrDefault(old?.Name ?? "") ?? []);
        var files = Stack();
        var capsule = Fold("Project Capsule", files, links.Count > 0);
        void RenderFiles()
        {
            files.Children.Clear();
            capsule.Header = $"Project Capsule · {links.Count} linked items";
            async Task Pick(bool directory)
            {
                var added = await PickWorksetInputsAsync(directory);
                if (added.Length == 0) return;
                var next = links.Concat(added).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (!LocalInputPaths(next)) { files.Children.Add(Hint("Choose up to 64 local items.")); return; }
                links = [.. next];
                RenderFiles();
            }
            files.Children.Add(Hint("Attach files and folders to open in Hub with this space. Links stay on this PC and are excluded from setup exports."));
            files.Children.Add(RustyUi.Toolbar(ActionButton("Add files…", () => Pick(false)), ActionButton("Add folder…", () => Pick(true))));
            foreach (var link in links)
            {
                var remove = IconButton("\uE711", $"Remove link to {link}");
                remove.Click += (_, _) => { links.Remove(link); RenderFiles(); };
                files.Children.Add(Row(new FontIcon { Glyph = "\uE8B7", FontSize = 15 }, Hint(link), remove));
            }
        }
        RenderFiles();
        var header = Stack(name, Hint("Saving a space won’t install or launch apps."), choices.Filter);
        if (!await AskAsync(old == null ? "New space" : "Edit space", Stack(capsule, choices.List), "Save", validate: Validate, fixedHeader: header)) return;
        var title = name.Text.Trim();
        var names = choices.Selected();
        var positions = old?.Positions.Where(pair => names.Contains(pair.Key)).ToDictionary() ?? [];
        var space = new AppSpace(title, names, positions);
        if (old != null) profile.Capsules.Remove(old.Name);
        if (links.Count > 0) profile.Capsules[title] = [.. links];
        if (old == null) preferences.Spaces.Add(space);
        else preferences.Spaces[preferences.Spaces.IndexOf(old)] = space;
        await SaveWorkspaceAsync();
        RenderSpaces();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint owner);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint window);

    private nint SpaceWindow(string name)
    {
        if (!spaceProcesses.TryGetValue(name, out var process) || process.HasExited) return 0;
        process.Refresh();
        var handle = process.MainWindowHandle;
        if (handle == 0 || IsIconic(handle) || IsZoomed(handle)) return 0;
        GetWindowThreadProcessId(handle, out uint owner);
        return owner == process.Id && !process.HasExited ? handle : 0;
    }

    private async Task CaptureSpaceAsync(AppSpace space)
    {
        var positions = new Dictionary<string, WindowSlot>(space.Positions);
        int saved = 0;
        foreach (var name in space.Apps)
        {
            var window = SpaceWindow(name);
            if (window == 0 || !GetWindowRect(window, out var bounds)) continue;
            var slot = new WindowSlot(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
            if (!slot.Valid) continue;
            positions[name] = slot;
            saved++;
        }
        if (saved == 0) { Notify("Launch this space first. Restore minimized or maximized windows before saving."); return; }
        preferences.Spaces[preferences.Spaces.IndexOf(space)] = space with { Positions = positions };
        await SaveWorkspaceAsync();
        RenderSpaces();
        Notify($"Saved {saved} window positions. Other positions are unchanged.");
    }

    private async Task<bool> PlaceWindowAsync(string name, WindowSlot slot)
    {
        for (int attempt = 0; attempt < 40 && !hostClosing; attempt++)
        {
            var window = SpaceWindow(name);
            if (window != 0)
            {
                var area = DisplayArea.GetFromRect(new RectInt32(slot.X, slot.Y, slot.Width, slot.Height), DisplayAreaFallback.Nearest).WorkArea;
                int width = Math.Min(area.Width, slot.Width), height = Math.Min(area.Height, slot.Height);
                return SetWindowPos(window, 0, Math.Clamp(slot.X, area.X, area.X + area.Width - width),
                    Math.Clamp(slot.Y, area.Y, area.Y + area.Height - height), width, height, 0x14);
            }
            await Task.Delay(200);
        }
        return false;
    }

    private async Task LaunchSpaceAsync(AppSpace space)
    {
        var links = profile.Capsules.GetValueOrDefault(space.Name) ?? [];
        if (links.Length > 0)
        {
            var review = Stack(Note("Launch available apps, restore windows and replace your Open With selection with these items?"),
                Hint("The files won’t be sent to apps until you choose a destination."));
            foreach (var path in links) review.Children.Add(Hint(path));
            if (!await AskAsync($"Open {space.Name}?", review, "Open capsule")) return;
            await ShowRoutesAsync(new { op = "replaceSelection", paths = links });
            routeQuery.Text = "";
            routeMatches = null;
            GoTo(Pages.OpenWith);
        }
        var failed = new List<string>();
        var moves = new List<Task<bool>>();
        int launched = 0;
        foreach (var app in space.Apps.Select(FindApp).Where(a => a.Available))
        {
            try
            {
                var reply = await CallAsync(new { op = "open", name = app.Name, source = app.Source });
                launched++;
                RecordLaunch(app.Name);
                ObserveExit(app.Name, reply.GetProperty("pid").GetInt32());
                if (spaceProcesses.Remove(app.Name, out var previous)) previous.Dispose();
                var process = Process.GetProcessById(reply.GetProperty("pid").GetInt32());
                spaceProcesses[app.Name] = process;
                if (space.Positions.TryGetValue(app.Name, out var slot)) moves.Add(PlaceWindowAsync(app.Name, slot));
            }
            catch (ArgumentException) { failed.Add($"{app.Title}: no window to arrange."); }
            catch (PreviewException error) when (!error.Disconnected) { failed.Add($"{app.Title}: {Friendly(error.Message)}"); }
        }
        var positioned = await Task.WhenAll(moves);
        if (positioned.Any(ok => !ok)) failed.Add("Some windows manage their own position or could not be restored.");
        string result = $"Opened {launched} apps in {space.Name}.";
        await RememberAsync(result);
        Notify(result + " " + string.Join(" ", failed), failed.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
    }
}
