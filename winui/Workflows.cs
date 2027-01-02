using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private FrameworkElement PinnedTasks() => Stack(Heading("Pinned tasks"),
        RustyUi.Toolbar(preferences.PinnedTasks.Select(key =>
            ActionButton(ToolNames.GetValueOrDefault(key) ?? key["routine:".Length..],
                () => ShowTool(key), glyph: ToolGlyph(key))).ToArray()));

    private Button PinTaskButton(string key)
    {
        string Title() => preferences.PinnedTasks.Contains(key) ? "Unpin task" : "Pin task to Home";
        var pin = new Button { Content = Title() };
        pin.Click += async (_, _) => await GuardAsync(async () =>
        {
            if (!preferences.PinnedTasks.Remove(key)) preferences.PinnedTasks.Add(key);
            await SaveWorkspaceAsync();
            pin.Content = Title();
            RenderRoutines();
        });
        return pin;
    }

    private Expander RecipientOptions()
    {
        var panel = Stack(Hint("Choose up to six apps. Hub checks compatibility and asks before opening files. No message or transfer is sent automatically."));
        var selected = Hint("");
        var fold = Fold("", panel, destinations.Length > 0 || CurrentTool == "send");
        var choose = ActionButton("Choose apps…", async () =>
        {
            var ids = KnownApps;
            if (CurrentTool != "send")
            {
                var output = zipPhotos.IsChecked == true ? "zip" : CurrentTool;
                var compatible = await bridge.ReadAsync<string[]>(new { op = "sampleRoutes", output, count = Math.Max(1, toolFiles.Length) });
                ids = compatible.ToHashSet();
            }
            else if (toolFiles.Length > 0)
            {
                var data = await CallAsync(new { op = "workflowRoutes", paths = toolFiles });
                ids = data.GetProperty("routes").EnumerateArray().Select(row => row.GetProperty("name").ToString()).ToHashSet();
            }
            var options = AppChoices(apps.Where(a => ids.Contains(a.Name) && (destinations.Contains(a.Name) || !Hidden(a))), destinations, 6);
            var header = Stack(Hint("Apps open in the order listed. Leave all unchecked to skip this step."), options.Filter);
            if (!await AskAsync("Open in these apps", options.List, "Use selection", fixedHeader: header)) return;
            destinations = options.Selected();
            Update();
        });
        void Update()
        {
            fold.Header = destinations.Length switch
            {
                0 => "Open in apps",
                1 => "Open in 1 app",
                _ => $"Open in {destinations.Length} apps"
            };
            selected.Text = destinations.Length == 0 ? "No apps selected" :
                string.Join(" → ", destinations.Select(n => FindApp(n).Title));
        }
        panel.Children.Add(selected);
        panel.Children.Add(choose);
        Update();
        return fold;
    }

    private CheckBox AppChoice(Product app, string detail, bool showStatus)
    {
        var status = !app.Available && PendingPlan(app) != null ? "Queued in Updates" : app.Status;
        var box = new CheckBox
        {
            Content = Row(IconFor(app.Name, 28), AppLabel(app.Title, detail), showStatus ? Hint(status) : null),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(box, showStatus ? $"{app.Title} · {status}" : app.Title);
        AutomationProperties.SetHelpText(box, detail);
        return box;
    }

    private static bool MatchesAppFilter(Product app, string[] words)
    {
        if (words.Length == 0) return true;
        string text = $"Rusty {app.Title} {app.Name} {app.Group} {app.Detail} {app.Handoff} {SetupNote(app)}";
        return words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private (StackPanel Filter, StackPanel List, Func<string[]> Selected) AppChoices(IEnumerable<Product> products, string[] selected, int limit)
    {
        var filter = new TextBox { PlaceholderText = "Search apps or categories" };
        AutomationProperties.SetName(filter, "Filter apps");
        var count = Hint("");
        var noResults = Hint("");
        var list = Stack(noResults);
        list.Spacing = 5;
        var choices = new Dictionary<Product, CheckBox>();
        int SelectionOrder(Product app)
        {
            int index = Array.IndexOf(selected, app.Name);
            return index < 0 ? int.MaxValue : index;
        }
        foreach (var app in products.OrderBy(SelectionOrder).ThenByDescending(a => a.Available).ThenBy(a => a.Title))
        {
            var box = AppChoice(app, app.Group, showStatus: true);
            box.IsChecked = selected.Contains(app.Name);
            box.Click += (_, _) => Update();
            choices.Add(app, box);
            list.Children.Add(box);
        }
        void Update()
        {
            int matches = 0, chosen = choices.Values.Count(b => b.IsChecked == true);
            var words = filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var (app, box) in choices)
            {
                bool show = MatchesAppFilter(app, words);
                box.Visibility = ShowIf(show);
                box.IsEnabled = box.IsChecked == true || chosen < limit;
                if (show) matches++;
            }
            count.Text = $"{chosen} of {limit} selected  ·  {matches} shown";
            noResults.Visibility = ShowIf(matches == 0);
            noResults.Text = choices.Count == 0 ? "No compatible apps are available." : "No matches. Try a different name or category.";
        }
        filter.TextChanged += (_, _) => Update();
        Update();
        return (Stack(RustyUi.SearchField(filter), count), list,
            () => choices.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key.Name).ToArray());
    }

    private async Task SaveRoutineAsync()
    {
        if (CurrentTool == "send" && destinations.Length == 0) { Notify("Choose the receiving apps first."); return; }
        var old = preferences.Routines.Find(r => taskKey == "routine:" + r.Name);
        var title = new TextBox { Header = "Workflow name", MaxLength = 56, Text = old?.Name ?? "" };
        var pin = new CheckBox { Content = "Pin to Home", IsChecked = old == null || preferences.PinnedTasks.Contains(taskKey) };
        Routine? Existing() => preferences.Routines.Find(r => r.Name.Equals(title.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        string? Validate()
        {
            if (string.IsNullOrWhiteSpace(title.Text) || title.Text.Any(char.IsControl)) return "Enter a workflow name.";
            var match = Existing();
            if (match != null && match != old || preferences.Flows.Any(f => f.Name.Equals(title.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                return "You already have a workflow with this name. Choose a different name.";
            return match == null && preferences.Routines.Count >= 32 ? "Remove a workflow before adding another." : null;
        }
        if (!await AskAsync("Save workflow", Stack(title, Hint("Save the steps, not your files. Use the same name to update this workflow."), pin),
            "Save", validate: Validate)) return;
        var name = title.Text.Trim();
        var existing = Existing();
        var flow = ToolSettings(name);
        if (existing != null)
        {
            preferences.Routines.Remove(existing);
            preferences.PinnedTasks.Remove("routine:" + existing.Name);
        }
        preferences.Routines.Add(flow);
        string key = "routine:" + name;
        if (pin.IsChecked == true) preferences.PinnedTasks.Add(key);
        await SaveWorkspaceAsync();
        SelectTool(key);
        RenderRoutines();
        Notify("Workflow saved.", InfoBarSeverity.Success);
    }

    private void RenderRoutines()
    {
        routineList.Children.Clear();
        routineList.Children.Add(RustyUi.Section("My workflows", SectionAction("Build workflow", () => EditFlowAsync(null), "\uE710")));
        foreach (var flow in preferences.Flows) routineList.Children.Add(FlowCard(flow));
        if (preferences.Routines.Count == 0 && preferences.Flows.Count == 0)
            routineList.Children.Add(RustyUi.Empty("\uE8B1", "Save steps you repeat",
                "Choose a photo, archive or multi-app action, then Save workflow. Run it later with different files."));
        foreach (var routine in preferences.Routines)
        {
            var key = "routine:" + routine.Name;
            var steps = routine.Action switch
            {
                "jpeg" => $"Resize to {routine.Width}px → JPEG {routine.Quality}%",
                "resize" => $"Resize to {routine.Width}px",
                _ => ToolNames[routine.Action]
            };
            if (routine.Archive) steps += " → ZIP";
            foreach (var name in routine.Destinations) steps += " → " + FindApp(name).Title;
            if (routine.Share) steps += " → Share";
            routineList.Children.Add(Card(Stack(Label(routine.Name), Hint(steps),
                RustyUi.Toolbar(Jump("Use", () => SelectTool(key)), PinTaskButton(key), ActionButton("Delete…", async () =>
                {
                    if (!await ConfirmAsync($"Delete {routine.Name}?", "This removes the saved steps and pin, not your files.", "Delete", preferCancel: true)) return;
                    preferences.Routines.Remove(routine);
                    preferences.PinnedTasks.Remove(key);
                    await SaveWorkspaceAsync();
                    if (taskKey == key) SelectTool("qr");
                    RenderRoutines();
                })))));
        }
    }

    private async Task<bool> RunDestinationsAsync(string[] paths, string[] names)
    {
        var data = await CallAsync(new { op = "workflowRoutes", paths });
        var routes = data.GetProperty("routes").EnumerateArray().Select(r => r.GetProperty("name").ToString()).ToHashSet();
        var incompatible = names.Where(name => !routes.Contains(name)).Select(name => FindApp(name).Title).ToArray();
        if (incompatible.Length > 0)
            throw new InvalidOperationException($"Cannot open this selection with {string.Join(", ", incompatible)}. Change the apps and try again.");
        var content = Stack(Note(string.Join(" → ", names.Select(n => FindApp(n).Title))),
            Hint("You’ll be asked before any installation. Each app receives the same selection."));
        foreach (var path in paths) content.Children.Add(Hint(path));
        if (!await AskAsync("Open these items?", content, "Open in apps")) return false;
        foreach (var name in names)
            if (!await SendFilesAsync(name, paths, workflow: true)) return false;
        return true;
    }
}
