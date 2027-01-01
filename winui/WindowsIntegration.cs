using Microsoft.Win32;

namespace RustyPreview;

internal static class WindowsIntegration
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupName = "Rusty Hub";
    private static readonly string[] Verbs = [@"Software\Classes\*\shell\RustyHub", @"Software\Classes\Directory\shell\RustyHub"];
    private static string Executable => Environment.ProcessPath ?? throw new InvalidOperationException("Hub’s location is unavailable.");
    private static string StartupCommand => $"\"{Executable}\" --startup";
    private static string ExplorerCommand => $"\"{Executable}\" --handoff \"%1\"";

    private static string? Read(string path, string? value = null)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue(value, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
    }

    private static bool Matches(string? actual, string expected) => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    internal static bool AtLogin => Matches(Read(Run, StartupName), StartupCommand);
    internal static bool InExplorer => Verbs.All(key => Matches(Read(key + @"\command"), ExplorerCommand));

    internal static void SetStartup(bool enable)
    {
        var existing = Read(Run, StartupName);
        if (existing != null && !Matches(existing, StartupCommand))
            throw new InvalidOperationException("Another copy of Hub is registered at sign-in. Disable it there first.");
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        if (enable) run.SetValue(StartupName, StartupCommand);
        else run.DeleteValue(StartupName, false);
    }

    internal static void SetExplorer(bool enable)
    {
        foreach (var path in Verbs)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(path);
            if (existing != null && !Matches(Read(path + @"\command"), ExplorerCommand))
                throw new InvalidOperationException("Another installation owns the Rusty Tools menu. Remove it there first.");
        }
        foreach (var path in Verbs)
        {
            if (enable)
            {
                using var verb = Registry.CurrentUser.CreateSubKey(path);
                using var command = verb.CreateSubKey("command");
                command.SetValue(null, ExplorerCommand);
                verb.SetValue(null, "Rusty Tools");
                verb.SetValue("Icon", $"\"{Executable}\",0");
                verb.SetValue("MultiSelectModel", "Single");
            }
            else
            {
                using var verb = Registry.CurrentUser.OpenSubKey(path, true);
                if (verb == null) continue;
                using (var command = verb.OpenSubKey("command", true))
                {
                    if (command == null || !Matches(command.GetValue(null)?.ToString(), ExplorerCommand)) continue;
                    command.DeleteValue("");
                    if (command.ValueCount == 0 && command.SubKeyCount == 0) verb.DeleteSubKey("command");
                }
                foreach (var name in new[] { "", "Icon", "MultiSelectModel" }) verb.DeleteValue(name, false);
                if (verb.ValueCount == 0 && verb.SubKeyCount == 0) Registry.CurrentUser.DeleteSubKey(path);
            }
        }
    }
}
