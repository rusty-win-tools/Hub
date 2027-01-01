using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private static readonly Dictionary<string, string> ToolNames = WorkspaceState.Tools;
    private static readonly Dictionary<string, (string App, string Hint)> GuidedTasks = new()
    {
        ["pdf"] = ("Fit", "Choose a PDF, then set the limit (for example, 5 MB) in Fit and review the smaller copy."),
        ["speed"] = ("SpeedTest", "Start a test in Speed Test to measure download, upload and latency."),
        ["clean"] = ("Clear", "Inspect storage in Clear. Review the files there before removing anything.")
    };

    private readonly StackPanel toolEditor = new() { Spacing = 12 };
    private readonly ContentControl toolSurface = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ScrollViewer toolView = new() { Padding = new(0, 0, 8, 8) };
    private readonly StackPanel routineList = new() { Spacing = 10 };
    private readonly StackPanel toolResult = new() { Spacing = 10 };
    private readonly TextBox qrText = new()
    {
        Header = "Text or link", PlaceholderText = "Type or paste to see a preview", MaxLength = 1600,
        TextWrapping = TextWrapping.Wrap, MaxHeight = 120
    };
    private readonly StackPanel qrPreview = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
    private readonly Button qrSave = new() { Content = "Save PNG…", Style = StyleFor("AccentButtonStyle"), IsEnabled = false };
    private Grid? qrLayout;
    private int qrRevision;
    private readonly NumberBox longestEdge = new() { Header = "Longest side (px)", Minimum = 32, Maximum = 8192, Value = 1080 };
    private readonly NumberBox jpegQuality = new() { Header = "JPEG quality (%)", Minimum = 10, Maximum = 100, Value = 82 };
    private Grid? photoLayout;
    private readonly StackPanel photoPreview = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 6 };
    private int photoRevision;
    private bool livePhoto;
    private readonly CheckBox zipPhotos = new() { Content = "Pack the results into one ZIP" };
    private readonly CheckBox shareOutput = new() { Content = "Show Windows Share after saving" };
    private Button? useSelection;
    private readonly ComboBox chooseTool = new() { ItemsSource = ToolNames.Values.ToArray(), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListView toolPicker = new() { SelectionMode = ListViewSelectionMode.Single };
    private string[] toolFiles = [], destinations = [];
    private string taskKey = "qr";
    private bool changingTool;
    private string CurrentTool { get; set; } = "qr";

    private static string ToolGlyph(string key) => key switch
    {
        "qr" => "\uED14", "resize" => "\uE740", "jpeg" => "\uEB9F", "email" => "\uE715", "zip" => "\uE8B7",
        "checksum" => "\uE72E", "units" => "\uE8EF", "color" => "\uE790", "send" => "\uE8C8",
        "pdf" => "\uEA90", "speed" => "\uEC49", "clean" => "\uE74D", _ => "\uE8B1"
    };

    private void BuildTools()
    {
        AutomationProperties.SetName(chooseTool, "Quick action");
        AutomationProperties.SetName(toolPicker, "Tools and guided tasks");
        foreach (var (key, name) in ToolNames)
        {
            var glyph = RustyUi.Mark(ToolGlyph(key), GuidedTasks.ContainsKey(key) ? "SkyGlyph" : "ActionGlyph", 30);
            var item = new ListViewItem { Content = Row(glyph, RustyUi.Cell(name)), Style = StyleFor("ResultItem"), Padding = new(9, 5, 9, 5) };
            AutomationProperties.SetName(item, name);
            toolPicker.Items.Add(item);
        }
        void Choose(int index)
        {
            if (!changingTool && index >= 0) SelectTool(ToolNames.Keys.ElementAt(index));
        }
        chooseTool.SelectionChanged += (_, _) => Choose(chooseTool.SelectedIndex);
        toolPicker.SelectionChanged += (_, _) => Choose(toolPicker.SelectedIndex);
        qrText.TextChanged += async (_, _) => await GuardAsync(UpdateQrAsync);
        qrSave.Click += async (_, _) => await GuardAsync(RunToolAsync);
        var palette = Card(toolPicker);
        palette.Width = 238;
        palette.VerticalAlignment = VerticalAlignment.Top;
        palette.Padding = new(6);
        var editor = Stack(RustyUi.Feature(toolEditor), toolResult, routineList);
        editor.Spacing = 14;
        toolView.Content = editor;
        chooseTool.Margin = new(0, 0, 8, 0);
        var workspace = Body(chooseTool, toolView);
        var layout = Row(palette, workspace);
        layout.SizeChanged += (_, args) =>
        {
            bool compact = args.NewSize.Width < 726;
            palette.Visibility = ShowIf(!compact);
            chooseTool.Visibility = ShowIf(compact);
            layout.ColumnSpacing = compact ? 0 : 16;
            workspace.RowSpacing = compact ? 12 : 0;
        };
        toolSurface.Content = layout;
        toolSurface.VerticalContentAlignment = VerticalAlignment.Stretch;
        AddPage("Tools", "\uE90F", toolSurface,
            () =>
            {
                if (toolEditor.Children.Count == 0) SelectTool("qr");
                UpdateSelectionAction();
                RenderRoutines();
                return Task.CompletedTask;
            }, RustyUi.Toolbar(SectionAction("Smart Clipboard", SmartClipboardAsync, "\uE77F"),
                SectionAction("Smart Folders", SmartFoldersAsync, "\uE8B7"),
                SectionAction("Workflow Builder", () => EditFlowAsync(null), "\uE8B1"),
                SectionAction("Activity", ShowActivityAsync, "\uE81C")));
    }

    private void OpenTools(string key, string[]? files = null)
    {
        if (!toolSurface.IsEnabled) { Notify("Finish the current quick action first."); return; }
        if (files != null) toolFiles = files;
        GoTo(Pages.Tools);
        SelectTool(key);
    }

    private void SelectTool(string key)
    {
        var routine = preferences.Routines.Find(r => key == "routine:" + r.Name);
        if (routine == null && !ToolNames.ContainsKey(key)) key = "qr";
        bool email = key == "email";
        var action = routine?.Action ?? (email ? "jpeg" : key);
        livePhoto = false;
        photoRevision++;
        taskKey = key;
        CurrentTool = action;
        toolView.ChangeView(null, 0, null, true);
        changingTool = true;
        toolPicker.SelectedIndex = chooseTool.SelectedIndex = ToolNames.Keys.ToList().IndexOf(key);
        chooseTool.PlaceholderText = routine?.Name ?? "Choose a tool";
        changingTool = false;
        destinations = routine?.Destinations ?? [];
        longestEdge.Value = routine?.Width ?? 1080;
        jpegQuality.Value = routine?.Quality ?? 82;
        zipPhotos.IsChecked = routine?.Archive ?? email;
        shareOutput.IsChecked = routine?.Share ?? email;
        toolEditor.Children.Clear();
        toolResult.Children.Clear();
        useSelection = null;
        var title = Heading(routine?.Name ?? ToolNames[key]);
        title.FontSize = 20;
        title.TextWrapping = TextWrapping.Wrap;
        toolEditor.Children.Add(Row(RustyUi.Mark(ToolGlyph(routine?.Action ?? key), "MintGlyph"), title, PinTaskButton(key)));
        if (GuidedTasks.TryGetValue(action, out var guide))
        {
            var app = FindApp(guide.App);
            var start = action == "pdf" ? ActionButton("Choose PDF…", async () =>
            {
                if (await OpenFileAsync(".pdf") is string file)
                    await ExclusiveAsync(() => RunDestinationsAsync([file], [app.Name]));
            }, true) : ActionButton(app.Available ? $"Open {app.Title}" : $"Install & open {app.Title}…", () => UseAppAsync(app), true);
            var actions = RustyUi.Toolbar(start);
            if (action == "speed") actions.Children.Add(ActionButton("Estimate download time", () => TrySampleAsync(app)));
            toolEditor.Children.Add(Stack(Row(IconFor(app.Name, 40), AppLabel(app.Title, app.Status), Jump("Details", () => ShowApp(app))),
                Note(guide.Hint), actions));
        }
        else if (action == "units") toolEditor.Children.Add(UnitsPanel());
        else if (action == "color") toolEditor.Children.Add(ColorPanel());
        else if (action == "qr") toolEditor.Children.Add(qrLayout ??= QrPanel());
        else BuildFileTool(action, email);
    }

    private Grid QrPanel()
    {
        var input = Stack(qrText, Hint("Generated on this PC. Choose a folder to save the PNG."), qrSave);
        input.Spacing = 12;
        var frame = RustyUi.Inset(qrPreview);
        frame.MinHeight = 190;
        frame.Padding = new(8);
        ShowQrHint("Your QR code will appear here.");
        return RustyUi.Pair(input, frame, 400, 1.3);
    }

    private void ShowQrHint(string text)
    {
        qrPreview.Children.Clear();
        var hint = Hint(text);
        hint.TextAlignment = TextAlignment.Center;
        qrPreview.Children.Add(RustyUi.Mark(ToolGlyph("qr"), "SkyGlyph", 48));
        qrPreview.Children.Add(hint);
    }

    private async Task UpdateQrAsync()
    {
        int revision = ++qrRevision;
        string text = qrText.Text;
        qrSave.IsEnabled = false;
        toolResult.Children.Clear();
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowQrHint("Your QR code will appear here.");
            return;
        }
        ShowQrHint("Updating preview…");
        await Task.Delay(220);
        if (revision != qrRevision || hostClosing) return;
        try
        {
            var reply = await CallAsync(new { op = "quick", task = "qr", text });
            if (revision != qrRevision || hostClosing) return;
            var image = PreviewImage(reply.GetProperty("preview"));
            image.MaxHeight = 174;
            qrPreview.Children.Clear();
            qrPreview.Children.Add(image);
            qrSave.IsEnabled = true;
        }
        catch (PreviewException error) when (!error.Disconnected)
        {
            if (revision != qrRevision || hostClosing) return;
            ShowQrHint(Friendly(error.Message));
        }
    }

    private Grid PhotoPanel()
    {
        var fields = Stack(longestEdge, jpegQuality,
            Hint("JPEG, PNG, BMP or WebP. Only larger images shrink. Copies omit metadata."), zipPhotos);
        var frame = RustyUi.Inset(photoPreview);
        frame.MinHeight = 152;
        longestEdge.ValueChanged += async (_, _) => { if (livePhoto) await GuardAsync(PreviewPhotoAsync); };
        jpegQuality.ValueChanged += async (_, _) => { if (livePhoto) await GuardAsync(PreviewPhotoAsync); };
        return RustyUi.Pair(fields, frame, 420, 1.12);
    }

    private void PhotoPrompt()
    {
        livePhoto = false;
        photoRevision++;
        var preview = ActionButton(toolFiles.Length == 0 ? "Preview sample" : "Preview first image", PreviewPhotoAsync);
        preview.HorizontalAlignment = HorizontalAlignment.Center;
        var hint = Hint(toolFiles.Length == 0 ? "Try the settings without choosing a file." : "Preview changes before saving.");
        hint.TextAlignment = TextAlignment.Center;
        photoPreview.Children.Clear();
        photoPreview.Children.Add(RustyUi.Mark(ToolGlyph("resize"), "SkyGlyph", 44));
        photoPreview.Children.Add(hint);
        photoPreview.Children.Add(preview);
    }

    private async Task PreviewPhotoAsync()
    {
        int revision = ++photoRevision;
        if (livePhoto)
        {
            await Task.Delay(160);
            if (revision != photoRevision || hostClosing) return;
        }
        livePhoto = true;
        bool sample = toolFiles.Length == 0;
        try
        {
            var width = ToolNumber(longestEdge);
            var quality = ToolNumber(jpegQuality);
            photoPreview.Children.Clear();
            photoPreview.Children.Add(new ProgressRing { IsActive = true, Width = 28, Height = 28 });
            var reply = await CallAsync(new { op = "quick", task = CurrentTool, sample, paths = toolFiles.Take(1), width, quality });
            if (revision != photoRevision || hostClosing) return;
            var image = PreviewImage(reply.GetProperty("preview"));
            image.MaxHeight = 132;
            var dismiss = IconButton("\uE711", "Close preview");
            dismiss.Click += (_, _) => PhotoPrompt();
            var caption = Hint(reply.GetProperty("text").ToString());
            caption.TextAlignment = TextAlignment.Center;
            photoPreview.Children.Clear();
            photoPreview.Children.Add(RustyUi.Section(sample ? "Sample" : "First image", dismiss));
            photoPreview.Children.Add(image);
            photoPreview.Children.Add(caption);
        }
        catch (Exception error) when (error is PreviewException or InvalidOperationException)
        {
            if (revision != photoRevision || hostClosing) return;
            PhotoPrompt();
            throw;
        }
    }

    private void UpdateSelectionAction()
    {
        if (useSelection == null) return;
        int count = SelectedPaths(selection).Length;
        useSelection.Visibility = ShowIf(count > 0 && (CurrentTool != "checksum" || count == 1));
        useSelection.Content = $"Use Open With selection ({count})";
    }

    private void BuildFileTool(string action, bool email)
    {
        bool photos = action is "resize" or "jpeg";
        var summary = Hint("");
        var run = ActionButton(action switch
        {
            "checksum" => "Calculate", "send" => "Review & open…", _ => "Choose output folder…"
        }, RunToolAsync, true);
        var choose = new Button { Content = action == "checksum" ? "Choose file…" : "Choose files…" };
        var clear = new Button { Content = "Clear", Style = StyleFor("SectionAction") };
        clear.Click += (_, _) => SelectFiles([]);
        useSelection = Jump("", () => SelectFiles(SelectedPaths(selection)));
        UpdateSelectionAction();
        choose.Click += async (_, _) => await GuardAsync(async () =>
        {
            if (action == "checksum")
            {
                if (await OpenFileAsync() is string file) SelectFiles([file]);
                return;
            }
            var paths = await PickWorksetInputsAsync(false);
            if (paths.Length > 0) SelectFiles(paths);
        });
        void SelectFiles(string[] files)
        {
            if (files.Length != 0 && !LocalInputPaths(files)) throw new InvalidOperationException("Choose up to 64 local items.");
            toolFiles = files;
            run.IsEnabled = files.Length > 0 && (action != "checksum" || files.Length == 1);
            choose.Style = StyleFor(run.IsEnabled ? "DefaultButtonStyle" : "AccentButtonStyle");
            clear.Visibility = ShowIf(files.Length > 0);
            if (photos) PhotoPrompt();
            summary.Text = files.Length == 0 ? action == "checksum" ? "Choose one file to calculate its SHA-256 checksum." : "No files selected" :
                $"{files.Length} selected · " + string.Join(", ", files.Take(3).Select(Path.GetFileName)) + (files.Length > 3 ? "…" : "");
            if (action == "checksum" && files.Length > 1) summary.Text += " · Choose one file to check.";
            ToolTipService.SetToolTip(summary, files.Length == 0 ? null : string.Join("\n", files));
            toolResult.Children.Clear();
        }
        toolEditor.Children.Add(RustyUi.Toolbar(choose, useSelection, clear));
        toolEditor.Children.Add(summary);
        if (photos)
        {
            jpegQuality.Visibility = ShowIf(action == "jpeg");
            toolEditor.Children.Add(photoLayout ??= PhotoPanel());
        }
        var actions = RustyUi.Toolbar(run);
        if (action != "checksum")
        {
            if (action != "send") toolEditor.Children.Add(shareOutput);
            if (email) toolEditor.Children.Add(Hint("Choose your mail app in Windows Share or attach the saved ZIP yourself. Hub never sends a message."));
            toolEditor.Children.Add(RecipientOptions());
            actions.Children.Add(ActionButton("Save workflow…", SaveRoutineAsync));
        }
        toolEditor.Children.Add(actions);
        SelectFiles(toolFiles);
    }

    private static int ToolNumber(NumberBox input)
    {
        if (!double.IsFinite(input.Value) || input.Value != Math.Truncate(input.Value))
            throw new InvalidOperationException("Enter whole numbers for image size and quality.");
        return (int)input.Value;
    }

    private Routine ToolSettings(string name) => new(name, CurrentTool, ToolNumber(longestEdge), ToolNumber(jpegQuality),
        CurrentTool is "resize" or "jpeg" && zipPhotos.IsChecked == true, destinations,
        CurrentTool is "resize" or "jpeg" or "zip" && shareOutput.IsChecked == true);

    private Task RunToolAsync() => ExclusiveAsync(async () =>
    {
        var key = taskKey;
        var options = ToolSettings(ToolNames.GetValueOrDefault(key) ?? key["routine:".Length..]);
        var action = options.Action;
        var files = action == "qr" ? [] : toolFiles;
        var text = qrText.Text;
        if (action != "qr" && files.Length == 0) { Notify("Choose files or use your Open With selection first."); return; }
        if (action == "send" && options.Destinations.Length == 0) { Notify("Choose at least one app first."); return; }
        toolSurface.IsEnabled = false;
        try
        {
            if (action == "send")
            {
                if (await RunDestinationsAsync(files, options.Destinations))
                    await RememberAsync($"Opened {files.Length} items in {options.Destinations.Length} apps", task: key);
                return;
            }
            var folder = action == "checksum" ? null : await OpenFolderAsync();
            if (action != "checksum" && folder == null) return;
            toolResult.Children.Clear();
            Notify("Working locally…");
            var reply = await CallAsync(new
            {
                op = "quick", task = action, paths = files, folder, approved = folder != null,
                text = action == "qr" ? text : "", width = options.Width, quality = options.Quality, zip = options.Archive
            });
            var result = Stack(Heading(action == "checksum" ? "SHA-256 checksum" : "Saved successfully"));
            string summary = reply.GetProperty("text").ToString();
            if (summary.Length > 0)
            {
                var label = Note(summary);
                label.IsTextSelectionEnabled = true;
                result.Children.Add(label);
            }
            if (action == "checksum") result.Children.Add(Jump("Copy SHA-256", () => CopyText(summary)));
            var outputs = reply.TryGetProperty("outputs", out var saved)
                ? saved.Deserialize<string[]>() ?? [] : Array.Empty<string>();
            if (outputs.Length > 0)
            {
                result.Children.Add(Hint($"{outputs.Length} saved in {Path.GetDirectoryName(outputs[0])}"));
                result.Children.Add(OutputCommands(outputs));
            }
            var card = Card(result);
            toolResult.Children.Add(card);
            HostMessage.IsOpen = false;
            toolView.UpdateLayout();
            card.StartBringIntoView();
            await RememberAsync(options.Name, task: key, files: outputs);
            if (options.Destinations.Length > 0 && !await RunDestinationsAsync(outputs, options.Destinations)) return;
            if (options.Share) await ShareFilesAsync(outputs);
        }
        finally { toolSurface.IsEnabled = true; }
    });

    private Panel OutputCommands(string[] files, Func<Func<Task>, Task>? afterDialog = null)
    {
        Button Command(string label, Func<Task> action) =>
            ActionButton(label, () => afterDialog == null ? action() : afterDialog(action));
        return RustyUi.Toolbar(
            Command("Open result", async () =>
            {
                if (!await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(files[0])))
                    throw new IOException("Choose an app for this file type in Windows.");
            }),
            Command("Show folder", async () =>
            {
                if (Path.GetDirectoryName(files[0]) is not string path || !await Launcher.LaunchFolderPathAsync(path))
                    throw new IOException("The output folder isn’t available.");
            }),
            Command("Copy files", () => CopyFilesAsync(files)),
            Command("Share…", () => ShareFilesAsync(files)),
            Command("Open With…", () => AcceptItemsAsync(files)));
    }

    private static Image PreviewImage(JsonElement value)
    {
        using var memory = new MemoryStream(Convert.FromBase64String(value.ToString()));
        using var stream = memory.AsRandomAccessStream();
        var bitmap = new BitmapImage();
        bitmap.SetSource(stream);
        var image = new Image { Source = bitmap, MaxHeight = 280 };
        AutomationProperties.SetName(image, "Generated preview");
        return image;
    }

    private static void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private StackPanel ColorPanel(Windows.UI.Color? initial = null)
    {
        var picker = new ColorPicker { IsAlphaEnabled = false, IsMoreButtonVisible = false, IsColorSliderVisible = true,
            HorizontalAlignment = HorizontalAlignment.Center };
        if (initial is { } color) picker.Color = color;
        string Hex() => $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
        var value = Heading(Hex());
        var brush = new Microsoft.UI.Xaml.Media.SolidColorBrush(picker.Color);
        var swatch = new Border { Background = brush, Width = 32, Height = 32, CornerRadius = new(8) };
        picker.ColorChanged += (_, _) =>
        {
            value.Text = Hex();
            brush.Color = picker.Color;
        };
        var copy = ActionButton("Copy hex", async () =>
        {
            CopyText(Hex());
            await RememberAsync("Copied a color", task: "color");
            Notify("Color copied.", InfoBarSeverity.Success);
        });
        var panel = Stack(RustyUi.Inset(Row(swatch, value, copy)), picker);
        panel.Spacing = 16;
        panel.SizeChanged += (_, args) =>
            picker.Orientation = args.NewSize.Width >= 540 ? Orientation.Horizontal : Orientation.Vertical;
        return panel;
    }

    private StackPanel UnitsPanel()
    {
        var units = new Dictionary<string, (string Name, double Factor, double Offset)[]>
        {
            ["Distance"] = [("Meters", 1, 0), ("Kilometers", 1000, 0), ("Miles", 1609.344, 0), ("Feet", .3048, 0), ("Inches", .0254, 0)],
            ["Mass"] = [("Kilograms", 1, 0), ("Pounds", .45359237, 0), ("Grams", .001, 0), ("Ounces", .028349523125, 0)],
            ["Temperature"] = [("Celsius", 1, 0), ("Fahrenheit", 5d / 9, -32), ("Kelvin", 1, -273.15)],
            ["Storage"] = [("Bytes", 1, 0), ("KiB", 1024, 0), ("MiB", 1048576, 0), ("GiB", 1073741824, 0), ("MB", 1e6, 0), ("GB", 1e9, 0)]
        };
        var kind = new ComboBox { Header = "Quantity", ItemsSource = units.Keys.ToArray(), HorizontalAlignment = HorizontalAlignment.Stretch };
        var from = new ComboBox { Header = "From", HorizontalAlignment = HorizontalAlignment.Stretch };
        var to = new ComboBox { Header = "To", HorizontalAlignment = HorizontalAlignment.Stretch };
        var input = new NumberBox { Header = "Value", Value = 1 };
        var value = Heading("");
        value.FontSize = 22;
        value.TextWrapping = TextWrapping.Wrap;
        value.IsTextSelectionEnabled = true;
        var copy = ActionButton("Copy result", async () =>
        {
            CopyText(value.Text);
            await RememberAsync("Converted units", task: "units");
            Notify("Conversion copied.", InfoBarSeverity.Success);
        });
        void ConvertValue()
        {
            if (kind.SelectedItem is not string selected || from.SelectedIndex < 0 || to.SelectedIndex < 0) return;
            var a = units[selected][from.SelectedIndex];
            var b = units[selected][to.SelectedIndex];
            var result = (input.Value + a.Offset) * a.Factor / b.Factor - b.Offset;
            value.Text = double.IsFinite(result) ? $"{result:G12} {b.Name}" : "";
            copy.IsEnabled = value.Text.Length > 0;
        }
        kind.SelectionChanged += (_, _) =>
        {
            from.SelectedIndex = to.SelectedIndex = -1;
            var names = units[(string)kind.SelectedItem].Select(u => u.Name).ToArray();
            from.ItemsSource = to.ItemsSource = names;
            from.SelectedIndex = 0;
            to.SelectedIndex = 1;
        };
        from.SelectionChanged += (_, _) => ConvertValue();
        to.SelectionChanged += (_, _) => ConvertValue();
        input.ValueChanged += (_, _) => ConvertValue();
        kind.SelectedIndex = 0;
        var swap = IconButton("\uE8AB", "Swap units");
        swap.Click += (_, _) => (from.SelectedIndex, to.SelectedIndex) = (to.SelectedIndex, from.SelectedIndex);
        var fields = RustyUi.Cells((from, 1), (to, 1));
        fields.ColumnDefinitions.Insert(1, new() { Width = GridLength.Auto });
        Grid.SetColumn(to, 2);
        Grid.SetColumn(swap, 1);
        swap.VerticalAlignment = VerticalAlignment.Bottom;
        fields.Children.Add(swap);
        return Stack(RustyUi.Cells((kind, 1), (input, 1)), fields,
            RustyUi.Inset(Row(new Grid(), value, copy)));
    }
}
