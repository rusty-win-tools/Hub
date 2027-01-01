using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly Dictionary<FolderRule, FileSystemWatcher> watchers = [];
    private readonly Dictionary<FolderRule, string> ruleStatus = [];
    private readonly Dictionary<string, (FolderRule Rule, DateTimeOffset Seen, long Size)> incoming = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer folderTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private static bool ImageFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp";

    private static bool OriginalDirectory(string path)
    {
        if (!LocalInputPaths([path])) return false;
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    private static bool Overlap(string left, string right)
    {
        string Normalize(string path) => Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var a = Normalize(left);
        var b = Normalize(right);
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
    }

    private void StartFolderRules()
    {
        folderTimer.Tick += ProcessFolderTick;
        foreach (var rule in profile.Folders) WatchFolder(rule);
    }

    private void StopFolderRules()
    {
        folderTimer.Stop();
        folderTimer.Tick -= ProcessFolderTick;
        foreach (var watcher in watchers.Values) watcher.Dispose();
        watchers.Clear();
        incoming.Clear();
    }

    private void WatchFolder(FolderRule rule)
    {
        if (watchers.ContainsKey(rule)) return;
        try
        {
            if (!OriginalDirectory(rule.Source) || !OriginalDirectory(rule.Output) || Overlap(rule.Source, rule.Output) ||
                profile.Folders.Any(other => other != rule && (Overlap(rule.Source, other.Output) || Overlap(rule.Output, other.Source))))
                throw new IOException("Choose separate local folders without links.");
            var watcher = new FileSystemWatcher(rule.Source)
            {
                NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = false
            };
            void Enqueue(string path)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (hostClosing || watchers.GetValueOrDefault(rule) != watcher ||
                        rule.Action != "zip" && !ImageFile(path)) return;
                    if (incoming.Count >= 256)
                    {
                        ruleStatus[rule] = "Queue full. Some new files were skipped.";
                        return;
                    }
                    incoming[path] = (rule, DateTimeOffset.Now, -1);
                    if (!folderTimer.IsEnabled) folderTimer.Start();
                });
            }
            watcher.Created += (_, e) => Enqueue(e.FullPath);
            watcher.Renamed += (_, e) => Enqueue(e.FullPath);
            watcher.Error += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (watchers.GetValueOrDefault(rule) != watcher) return;
                Unwatch(rule);
                ruleStatus[rule] = "Monitoring stopped. Check the drive and restart this rule.";
                Notify("One Smart Folder stopped watching. Open Smart Folders to restart it.", InfoBarSeverity.Warning);
            });
            watchers.Add(rule, watcher);
            watcher.EnableRaisingEvents = true;
            ruleStatus[rule] = "Watching for new files";
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Unwatch(rule);
            ruleStatus[rule] = $"Not watching · {e.Message}";
        }
    }

    private void Unwatch(FolderRule rule)
    {
        if (watchers.Remove(rule, out var watcher)) watcher.Dispose();
        foreach (var key in incoming.Where(p => p.Value.Rule == rule).Select(p => p.Key).ToArray()) incoming.Remove(key);
    }

    private async void ProcessFolderTick(object? sender, object args)
    {
        if (busy || hostDialog || hostClosing || hostCheckingClose || changingAutomatic) return;
        if (incoming.Count == 0) { folderTimer.Stop(); return; }
        foreach (var (path, pending) in incoming.ToArray())
        {
            var rule = pending.Rule;
            if (DateTimeOffset.Now - pending.Seen > TimeSpan.FromMinutes(10))
            {
                ruleStatus[rule] = "A file didn’t finish copying within 10 minutes. It was skipped.";
                incoming.Remove(path);
                continue;
            }
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden |
                    FileAttributes.System | FileAttributes.Temporary)) != 0)
                {
                    incoming.Remove(path);
                    continue;
                }
                if (file.Length != pending.Size || DateTimeOffset.Now - pending.Seen < TimeSpan.FromSeconds(2))
                {
                    incoming[path] = (rule, pending.Seen, file.Length);
                    continue;
                }
                using var stable = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
                incoming.Remove(path);
                await GuardAsync(() => ExclusiveAsync(async () =>
                {
                    try
                    {
                        var result = await CallAsync(new { op = "quick", task = rule.Action, folder = rule.Output, approved = true, watched = true,
                            paths = new[] { path }, width = 1080, quality = 82 });
                        var saved = result.GetProperty("outputs")[0].ToString();
                        ruleStatus[rule] = $"Last saved {DateTime.Now:t} · {Path.GetFileName(saved)}";
                        await RememberAsync($"Smart Folder · {ToolNames[rule.Action]}", files: [saved]);
                    }
                    catch (PreviewException e)
                    {
                        ruleStatus[rule] = Friendly(e.Message);
                        Notify($"Smart Folder skipped a file: {ruleStatus[rule]}", InfoBarSeverity.Warning);
                    }
                }));
                break;
            }
            catch (IOException) { /* A producer can still hold the file open. */ }
            catch (UnauthorizedAccessException)
            {
                incoming.Remove(path);
                ruleStatus[rule] = "Skipped a file that Hub could not read.";
            }
        }
    }

    private async Task SmartFoldersAsync()
    {
        var body = Stack(Hint("Process new files while Hub is running. Existing files and subfolders are ignored. Originals stay in place."));
        var task = new ComboBox { Header = "New rule", Items = { "Resize images to 1080px", "JPEG · 1080px, 82% quality", "Create a ZIP per file" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        body.Children.Add(task);
        ContentDialog? dialog = null;
        FolderRule? delete = null;
        foreach (var rule in profile.Folders)
        {
            var status = Hint(ruleStatus.GetValueOrDefault(rule) ?? "Not watching");
            var actions = RustyUi.Toolbar(Jump("Remove…", () => { delete = rule; dialog?.Hide(); }));
            if (!watchers.ContainsKey(rule)) actions.Children.Add(Jump("Restart", () => { WatchFolder(rule); status.Text = ruleStatus[rule]; }));
            body.Children.Add(Card(Stack(Label(ToolNames[rule.Action]), Hint(rule.Source + "\n→ " + rule.Output), status, actions)));
        }
        if (!await AskAsync("Smart Folders", body, "Choose folders", "Done", configure: prompt => dialog = prompt))
        {
            if (delete != null && await ConfirmAsync("Stop watching this folder?", delete.Source + "\nExisting files will stay in place.", "Remove rule"))
            {
                Unwatch(delete);
                ruleStatus.Remove(delete);
                profile.Folders.Remove(delete);
                await SaveWorkspaceAsync();
            }
            return;
        }
        if (profile.Folders.Count >= 16) throw new InvalidOperationException("Remove a rule before adding another.");
        if (await OpenFolderAsync() is not string source) return;
        if (!await ConfirmAsync("Choose an output folder", $"Watching: {source}\nChoose a different local folder to receive new copies.", "Choose output")) return;
        if (await OpenFolderAsync() is not string output) return;
        if (!OriginalDirectory(source) || !OriginalDirectory(output) || Overlap(source, output) ||
            profile.Folders.Any(f => Overlap(f.Source, source) || Overlap(f.Source, output) || Overlap(f.Output, source)))
            throw new InvalidOperationException("Choose separate local folders that do not overlap a watched folder or its output.");
        var next = new FolderRule(source, output, task.SelectedIndex switch { 1 => "jpeg", 2 => "zip", _ => "resize" });
        if (!await ConfirmAsync("Start automatic processing?", $"{task.SelectedItem}\nFrom: {source}\nTo: {output}\n\nHub will save new copies without prompting while running, including after a restart.", "Start watching", preferCancel: true)) return;
        profile.Folders.Add(next);
        try { await SaveWorkspaceAsync(); }
        catch { profile.Folders.Remove(next); throw; }
        WatchFolder(next);
        Notify(ruleStatus[next], watchers.ContainsKey(next) ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }
}
