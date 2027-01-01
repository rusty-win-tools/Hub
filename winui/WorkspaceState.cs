using System.Text.Json;
using System.Text.Json.Serialization;

namespace RustyPreview;

internal sealed record WindowSlot(int X, int Y, int Width, int Height)
{
    internal bool Valid => Width is >= 100 and <= 32000 && Height is >= 100 and <= 32000 &&
        X is >= -100000 and <= 100000 && Y is >= -100000 and <= 100000;
}
internal sealed record AppSpace(string Name, string[] Apps, Dictionary<string, WindowSlot> Positions);
internal sealed record Routine(string Name, string Action, int Width, int Quality, bool Archive,
    string[] Destinations, bool Share = false);
internal sealed record HubEvent(DateTimeOffset Time, string Action, string? App = null, string? Task = null);
internal sealed record PersonalBundle(string Title, string[] Apps);
internal sealed record FlowStep(string Kind, int Width = 1080, int Quality = 82, string? App = null, bool ChooseResults = false);
internal sealed record Flow(string Name, FlowStep[] Steps);
internal sealed record FolderRule(string Source, string Output, string Action);
internal sealed record PlannedDownload(string Name, string? From, string Version, string Tag, long Size,
    string Digest, DateTimeOffset Due, string? Group, bool Wait, bool Beta, bool Held = false, long? FromCreated = null);
internal sealed record InstallEvent(DateTimeOffset Time, string Action, string Name, string? From, string? Version,
    string? Group = null, long? Created = null);
internal sealed record CrashEvent(DateTimeOffset Time, string App, string Code);

internal sealed class WorkspaceState
{
    public bool Welcomed { get; set; }
    public HashSet<string> Interests { get; set; } = [];
    public HashSet<string> Hidden { get; set; } = [];
    public HashSet<string> HiddenGroups { get; set; } = [];
    public List<string> PinnedTasks { get; set; } = [];
    public List<AppSpace> Spaces { get; set; } = [];
    public List<Routine> Routines { get; set; } = [];
    public List<PersonalBundle> Bundles { get; set; } = [];
    public List<Flow> Flows { get; set; } = [];
    public List<string> Dashboard { get; set; } = [.. Sections];
    public List<string> FavoriteOrder { get; set; } = [];
    public List<string> Toolbox { get; set; } = ["clipboard", "qr", "resize", "zip", "color"];
    internal static readonly string[] Sections = ["Favorites & recent", "Pinned tasks", "Quick actions", "Feature of the day",
        "Suggested for you", "Your library"];
    public string Accent { get; set; } = "Violet";
    public bool Notifications { get; set; } = true;
    public bool RememberActivity { get; set; } = true;

    internal static readonly Dictionary<string, string> Tools = new()
    {
        ["qr"] = "Make a QR code", ["resize"] = "Resize images", ["jpeg"] = "Compress photos",
        ["email"] = "Photos for email", ["zip"] = "Create a ZIP", ["checksum"] = "Check SHA-256", ["units"] = "Convert units",
        ["color"] = "Pick a color", ["send"] = "Open in several apps", ["pdf"] = "Compress a PDF",
        ["speed"] = "Test network speed", ["clean"] = "Clean temporary files"
    };
    public static readonly string[] Accents = ["Violet", "Ocean", "Jade", "Rose"];

    public void Validate(HashSet<string> ids, HashSet<string> groups)
    {
        static bool Name(string value) => !string.IsNullOrWhiteSpace(value) &&
            value.Length <= 56 && !value.Any(char.IsControl);
        static bool Distinct(IEnumerable<string> items) =>
            items.All(Name) && items.Distinct(StringComparer.OrdinalIgnoreCase).Count() == items.Count();
        bool Apps(string[] names, int limit) => names != null && names.Length <= limit &&
            names.All(ids.Contains) && Distinct(names);
        if (Interests == null || !Interests.IsSubsetOf(groups) || Hidden == null || !Hidden.IsSubsetOf(ids)
            || HiddenGroups == null || !HiddenGroups.IsSubsetOf(groups) || !Accents.Contains(Accent)
            || Spaces == null || Spaces.Count > 32 || Spaces.Any(space => space == null ||
                !Apps(space.Apps, 16) || space.Apps.Length == 0 || space.Positions == null ||
                space.Positions.Any(entry => !space.Apps.Contains(entry.Key) ||
                    entry.Value is not { Valid: true }))
            || !Distinct(Spaces.Select(s => s.Name))
            || Routines == null || Routines.Count > 32 || Routines.Any(flow => flow == null ||
                flow.Action is not ("resize" or "jpeg" or "zip" or "send") ||
                flow.Width is < 32 or > 8192 || flow.Quality is < 10 or > 100 ||
                (flow.Archive && flow.Action is not ("jpeg" or "resize")) ||
                !Apps(flow.Destinations, 6) || (flow.Action == "send" && (flow.Destinations.Length == 0 || flow.Share)))
            || !Distinct(Routines.Select(r => r.Name))
            || Bundles == null || Bundles.Count > 32 || Bundles.Any(b => b == null || !Apps(b.Apps, ids.Count) || b.Apps.Length == 0)
            || !Distinct(Bundles.Select(b => b.Title))
            || Flows == null || Flows.Count > 32 || Flows.Any(f => f == null || f.Steps is not { Length: >= 1 and <= 12 }
                || f.Steps.Any(s => s == null || s.Kind is not ("resize" or "jpeg" or "zip" or "app")
                    || s.Width is < 32 or > 8192 || s.Quality is < 10 or > 100
                    || (s.Kind == "app" ? s.App == null || !ids.Contains(s.App) : s.App != null || s.ChooseResults)))
            || !Distinct(Flows.Select(f => f.Name))
            || Dashboard == null || Dashboard.Count == 0 || !Distinct(Dashboard) || Dashboard.Except(Sections).Any()
            || FavoriteOrder == null || !Distinct(FavoriteOrder) || FavoriteOrder.Any(n => !ids.Contains(n))
            || Toolbox == null || Toolbox.Count is < 1 or > 8 || !Distinct(Toolbox)
            || Toolbox.Any(k => k != "clipboard" && !Tools.ContainsKey(k))
            || PinnedTasks == null || PinnedTasks.Distinct().Count() != PinnedTasks.Count ||
                PinnedTasks.Any(key => key == null || !Tools.ContainsKey(key) &&
                !Routines.Any(r => key == "routine:" + r.Name)))
            throw new InvalidDataException("This setup has unknown apps, duplicate names or unsupported settings.");
    }
}

internal sealed class HubProfile
{
    public WorkspaceState Workspace { get; set; } = new();
    public bool Tray { get; set; }
    public string Launcher { get; set; } = "Off";
    public bool CheckHub { get; set; }
    public string? AnnouncedHubVersion { get; set; }
    public bool UpdateHub { get; set; }
    public string? PortableUpdatesAt { get; set; }
    public bool BetaUpdates { get; set; }
    public bool DeferUpdates { get; set; } = true;
    public HashSet<string> LockedApps { get; set; } = [];
    public List<PlannedDownload> Pending { get; set; } = [];
    public List<InstallEvent> History { get; set; } = [];
    public Dictionary<string, string[]> Following { get; set; } = [];
    public Dictionary<string, string[]> Capsules { get; set; } = [];
    public List<FolderRule> Folders { get; set; } = [];
    public string? LastHubVersion { get; set; }
    public bool FloatingTools { get; set; }
    public bool EdgeDrop { get; set; }
    public Dictionary<string, int> Launches { get; set; } = [];
    public List<CrashEvent> Crashes { get; set; } = [];
    public List<HubEvent> Activity { get; set; } = [];
    public Dictionary<string, DateTimeOffset> LastOpened { get; set; } = [];

    internal void Validate(HashSet<string> ids, HashSet<string> groups)
    {
        if (Workspace == null || LastOpened == null || Launches == null || Activity == null || LockedApps == null ||
            Activity.Count > 80 || Activity.Any(e => e == null || string.IsNullOrWhiteSpace(e.Action)) ||
            !LastOpened.Keys.All(ids.Contains) || !LockedApps.IsSubsetOf(ids) ||
            Launches.Any(p => p.Value < 0 || !ids.Contains(p.Key)) ||
            Crashes == null || Crashes.Count > 50 || Crashes.Any(c => c == null || !ids.Contains(c.App)) ||
            History == null || History.Count > 500 || History.Any(e => e == null || e.Name != "Hub" && !ids.Contains(e.Name)) ||
            Following == null || Following.Any(p => p.Value == null || p.Value.Any(string.IsNullOrEmpty)) ||
            Capsules == null || Capsules.Any(p => p.Value == null || !MainWindow.StoredInputPaths(p.Value)) ||
            Folders == null || Folders.Count > 16 || Folders.Any(f => f == null || f.Action is not ("resize" or "jpeg" or "zip")
                || !MainWindow.StoredInputPaths([f.Source, f.Output])) ||
            Pending == null || Pending.Count > ids.Count || Pending.Any(p => p == null || !ids.Contains(p.Name) ||
                p.Size is < 70 or > 536870912 || p.Digest is not { Length: 64 } || !p.Digest.All(char.IsAsciiHexDigit) ||
                !Version.TryParse(p.Version, out _) || string.IsNullOrWhiteSpace(p.Tag)) ||
            Pending.Select(p => p.Name).Distinct().Count() != Pending.Count)
            throw new InvalidDataException("Hub could not load the workspace. Your saved files have not been changed.");
        Workspace.Validate(ids, groups);
    }
}

internal sealed record TransferSetup(int Format, WorkspaceState Workspace, string[] Managed,
    string[] Pins, Dictionary<string, string> Keys, WindowPreferences Window, string[] ThemedApps,
    bool Light, bool Compact)
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal void Validate(HashSet<string> ids, HashSet<string> groups)
    {
        bool Valid(string[] names) => names != null && names.Length <= ids.Count &&
            names.Distinct().Count() == names.Length && names.All(ids.Contains);
        if (Format != 1 || Workspace == null || !Valid(Managed) || !Valid(Pins) || !Valid(ThemedApps)
            || Keys == null || Keys.Any(pair => !ids.Contains(pair.Key) || pair.Value is not { Length: 1 }
                || !"ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Contains(pair.Value[0]))
            || Keys.Values.Distinct().Count() != Keys.Count
            || Window?.Theme is not ("System" or "Light" or "Dark"))
            throw new InvalidDataException("Choose a valid Rusty Hub setup with unique shortcuts and known apps.");
        Workspace.Validate(ids, groups);
    }
}
