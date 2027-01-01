using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private string StepTitle(FlowStep step) => step.Kind switch
    {
        "app" => $"Open in {FindApp(step.App ?? "").Title}" + (step.ChooseResults ? " · pick results" : ""),
        "jpeg" => $"JPEG · {step.Width}px · {step.Quality}%",
        "resize" => $"Resize · {step.Width}px",
        _ => "Make ZIP"
    };

    private Border FlowCard(Flow flow) => Card(Stack(Label(flow.Name), Hint(string.Join(" → ", flow.Steps.Select(StepTitle))),
        RustyUi.Toolbar(ActionButton("Run…", () => RunFlowAsync(flow), true), ActionButton("Edit", () => EditFlowAsync(flow)),
            ActionButton("Delete…", async () =>
            {
                if (!await ConfirmAsync($"Delete {flow.Name}?", "This removes only the saved steps.", "Delete", preferCancel: true)) return;
                preferences.Flows.Remove(flow);
                await SaveWorkspaceAsync();
                RenderRoutines();
            }))));

    private async Task EditFlowAsync(Flow? existing)
    {
        var name = new TextBox { Header = "Workflow name", Text = existing?.Name ?? "", MaxLength = 56 };
        var steps = existing?.Steps.ToList() ?? [];
        var supported = routeSamples.SelectMany(s => s.Apps).ToHashSet();
        var recipients = apps.Where(a => supported.Contains(a.Name) && !Hidden(a) || steps.Any(s => s.App == a.Name))
            .OrderByDescending(a => a.Available).ThenBy(a => a.Title).ToArray();
        var pipeline = Stack();
        var picker = new ComboBox { Items = { "Resize images", "Convert to JPEG", "Create ZIP", "Open in app" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var add = new Button { Content = "Add step", Style = StyleFor("AccentButtonStyle") };
        void Render()
        {
            pipeline.Children.Clear();
            add.IsEnabled = steps.Count < 12 && (picker.SelectedIndex != 3 || recipients.Length > 0);
            pipeline.Children.Add(RustyUi.Badge("Choose input files"));
            for (int i = 0; i < steps.Count; i++)
            {
                int index = i;
                var step = steps[index];
                var up = IconButton("\uE70E", $"Move step {i + 1} up");
                var down = IconButton("\uE70D", $"Move step {i + 1} down");
                var remove = IconButton("\uE711", $"Remove step {i + 1}");
                up.IsEnabled = index > 0;
                down.IsEnabled = index + 1 < steps.Count;
                void Move(int to)
                {
                    (steps[index], steps[to]) = (steps[to], steps[index]);
                    Render();
                }
                up.Click += (_, _) => Move(index - 1);
                down.Click += (_, _) => Move(index + 1);
                remove.Click += (_, _) => { steps.RemoveAt(index); Render(); };
                var title = step.Kind == "app" ? "Open in app" : ToolNames[step.Kind];
                var options = Stack(Row(RustyUi.Mark(ToolGlyph(step.Kind), "MintGlyph", 30),
                    Label($"{index + 1}. {title}"), RustyUi.Toolbar(up, down, remove)));
                if (step.Kind == "app")
                {
                    var app = new ComboBox { ItemsSource = recipients.Select(a => $"{a.Title} · {a.Status}").ToArray(),
                        SelectedIndex = Array.FindIndex(recipients, a => a.Name == step.App), HorizontalAlignment = HorizontalAlignment.Stretch };
                    app.SelectionChanged += (_, _) =>
                    {
                        if (app.SelectedIndex >= 0) steps[index] = steps[index] with { App = recipients[app.SelectedIndex].Name };
                    };
                    var results = new CheckBox { Content = "Pause to choose edited output files", IsChecked = step.ChooseResults };
                    results.Click += (_, _) => steps[index] = steps[index] with { ChooseResults = results.IsChecked == true };
                    options.Children.Add(Stack(app, results));
                }
                else if (step.Kind != "zip")
                {
                    var width = new NumberBox { Header = "Longest edge (px)", Minimum = 32, Maximum = 8192, Value = step.Width };
                    var quality = new NumberBox { Header = "Quality (%)", Minimum = 10, Maximum = 100, Value = step.Quality };
                    width.ValueChanged += (_, _) => steps[index] = steps[index] with { Width = (int)width.Value };
                    quality.ValueChanged += (_, _) => steps[index] = steps[index] with { Quality = (int)quality.Value };
                    options.Children.Add(step.Kind == "jpeg" ? RustyUi.Cells((width, 1), (quality, 1)) : width);
                }
                pipeline.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 14 });
                pipeline.Children.Add(Card(options));
            }
        }
        add.Click += (_, _) =>
        {
            steps.Add(picker.SelectedIndex switch
            {
                1 => new("jpeg"), 2 => new("zip"), 3 => new("app", App: recipients[0].Name), _ => new("resize")
            });
            Render();
            pipeline.Children[^1].StartBringIntoView();
        };
        picker.SelectionChanged += (_, _) => Render();
        Render();
        string? Validate()
        {
            var title = name.Text.Trim();
            if (title.Length == 0 || title.Any(char.IsControl)) return "Give this workflow a name.";
            if (existing == null && preferences.Flows.Count == 32) return "Remove a workflow before saving another.";
            if (preferences.Flows.Any(f => f != existing && f.Name.Equals(title, StringComparison.OrdinalIgnoreCase))
                || preferences.Routines.Any(r => r.Name.Equals(title, StringComparison.OrdinalIgnoreCase))) return "Choose a unique workflow name.";
            if (steps.Count == 0) return "Add at least one step.";
            bool zip = false;
            foreach (var step in steps)
            {
                if (step.Width is < 32 or > 8192 || step.Quality is < 10 or > 100) return "Enter a valid image size and quality.";
                if (zip && step.Kind is "resize" or "jpeg") return "Move image steps before the ZIP, or pick edited files from another app first.";
                if (step.Kind == "zip") zip = true;
                if (step.ChooseResults) zip = false;
            }
            return null;
        }
        var help = Hint("Each tool passes its results forward. App steps open the current files; enable Pause to hand edited copies to the next step.");
        if (!await AskAsync("Workflow Builder", Stack(help, pipeline), "Save workflow", validate: Validate,
            fixedHeader: Stack(name, Row(new Grid(), picker, add)))) return;
        if (existing != null) preferences.Flows.Remove(existing);
        preferences.Flows.Add(new(name.Text.Trim(), [.. steps]));
        await SaveWorkspaceAsync();
        RenderRoutines();
        Notify("Workflow saved in Tools.", InfoBarSeverity.Success);
    }

    private Task RunFlowAsync(Flow flow, string[]? inputs = null) => ExclusiveAsync(async () =>
    {
        var files = inputs ?? await PickWorksetInputsAsync(false);
        if (files.Length == 0) return;
        if (!LocalInputPaths(files)) throw new InvalidOperationException("Choose up to 64 local files.");
        string? output = null;
        if (flow.Steps.Any(s => s.Kind != "app") && (output = await OpenFolderAsync()) == null) return;
        var review = Stack(Note(string.Join(" → ", flow.Steps.Select(StepTitle))), Hint(string.Join("\n", files)));
        if (output != null) review.Children.Add(Hint($"Each transformation saves new copies under {output}. Earlier results are kept."));
        review.Children.Add(Hint("App steps open the current selection. Missing apps require a separate installation review."));
        if (!await AskAsync($"Run {flow.Name}?", review, "Run workflow", preferCancel: true)) return;
        int stepNumber = 0;
        foreach (var step in flow.Steps)
        {
            Notify($"{++stepNumber} of {flow.Steps.Length} · {StepTitle(step)}");
            if (step.App is string target)
            {
                if (!await SendFilesAsync(target, files, workflow: true)) return;
                if (step.ChooseResults)
                {
                    if (!await ConfirmAsync("Continue with edited files?", "Save your work in the app first, then choose the files for the next step.", "Choose results")) return;
                    files = await PickWorksetInputsAsync(false);
                    if (files.Length == 0) return;
                }
            }
            else
            {
                var reply = await CallAsync(new { op = "quick", task = step.Kind, paths = files, folder = output,
                    approved = true, width = step.Width, quality = step.Quality });
                files = reply.GetProperty("outputs").Deserialize<string[]>() ?? [];
                if (files.Length == 0) throw new InvalidDataException("No files were produced.");
            }
        }
        await RememberAsync($"Ran {flow.Name}", files: output == null ? null : files);
        Notify($"Completed {flow.Name} · {files.Length} items.", InfoBarSeverity.Success);
        if (output != null) await AskAsync(flow.Name, Stack(Heading("Workflow complete"), Hint(string.Join("\n", files)),
            ActionButton("Show output folder", async () => { await Windows.System.Launcher.LaunchFolderPathAsync(output); })), "Done", "");
    });
}
