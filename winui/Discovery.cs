using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private static readonly (string Other, string Name)[] Alternatives =
    [
        ("7-Zip, WinRAR", "Unpack"), ("Adobe Acrobat", "Paper"), ("Audacity", "Wave"),
        ("Beyond Compare, WinMerge", "Delta"), ("Everything, Total Commander", "Commander"),
        ("Excel, Google Sheets", "Grid"), ("Greenshot, Snagit", "Canvas"), ("HandBrake", "Fit"),
        ("HWMonitor, Task Manager", "Pulse"), ("IrfanView, XnConvert", "ImageConverter"),
        ("AirDrop, LocalSend", "Relay"), ("Notepad, Sticky Notes", "Notes"), ("QuickLook", "Peek"),
        ("Speedtest by Ookla", "SpeedTest"), ("Typora", "MarkdownEditor"), ("WinZip", "FileCompressor")
    ];
    private readonly HashSet<string> surprised = [];

    private Button ExploreMenu()
    {
        var button = new Button { Content = "Explore", Style = StyleFor("SectionAction") };
        var menu = new MenuFlyout();
        void Add(string title, string glyph, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = title, Icon = new FontIcon { Glyph = glyph } };
            item.Click += async (_, _) => await GuardAsync(async () => { if (profileLoaded) await action(); });
            menu.Items.Add(item);
        }
        Add("Surprise me", "\uE8B1", SurpriseAsync);
        Add("App alternatives", "\uE8AB", AlternativesAsync);
        Add("Interactive playground", "\uE768", PlaygroundAsync);
        Add("What’s new tour", "\uE946", WhatsNewTourAsync);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Request a feature", "\uE8F2", RequestFeatureAsync);
        Add("Community voting", "\uE8E1", VoteAsync);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Customize Home", "\uE713", CustomizeHomeAsync);
        button.Flyout = menu;
        ToolTipService.SetToolTip(button, "Try samples, find alternatives and share feedback");
        return button;
    }

    private Task SurpriseAsync()
    {
        var eligible = VisibleApps.Where(a => CanInstall(a) && !profile.LastOpened.ContainsKey(a.Name)
            && !profile.History.Any(e => e.Name == a.Name)).ToArray();
        if (eligible.Length == 0) { Notify("You’ve explored all visible apps. Try the playground instead."); return Task.CompletedTask; }
        var choices = eligible.Where(a => !surprised.Contains(a.Name)).ToArray();
        if (choices.Length == 0) { surprised.Clear(); choices = eligible; }
        var pick = choices[Random.Shared.Next(choices.Length)];
        surprised.Add(pick.Name);
        return AppTourAsync(pick);
    }

    private FrameworkElement DailyFeature()
    {
        var available = VisibleApps.OrderBy(a => a.Name, StringComparer.Ordinal).ToArray();
        if (available.Length == 0) return RustyUi.Empty("\uE734", "Feature of the day", "Show an app to get daily tips.", Jump("Manage hidden", ShowHidden));
        var app = available[DateOnly.FromDateTime(DateTime.Today).DayNumber % available.Length];
        var copy = Stack(Hint("Feature of the day"), Heading(app.Title), Note(app.Detail));
        if (app.Handoff != app.Detail) copy.Children.Add(Hint(app.Handoff));
        var actions = RustyUi.Toolbar(SectionAction("Take a tour", () => AppTourAsync(app), "\uE768"),
            SectionAction("Surprise me", SurpriseAsync));
        return RustyUi.Feature(RustyUi.Pair(Row(IconFor(app.Name, 48), copy), actions, 644, 1.6));
    }

    private async Task AlternativesAsync()
    {
        var filter = new TextBox { PlaceholderText = "Try Acrobat, WinRAR or a task" };
        AutomationProperties.SetName(filter, "Find an alternative");
        var list = Stack();
        Product? selected = null;
        ContentDialog? dialog = null;
        void Render()
        {
            list.Children.Clear();
            foreach (var (other, name) in Alternatives)
            {
                var app = FindApp(name);
                if (Hidden(app) || !$"{other} {app.Title} {app.Detail}".Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                list.Children.Add(Tile($"Explore {app.Title} for {other}",
                    Row(IconFor(name, 36), Stack(Label(app.Title), Hint($"For {other} users · {app.Detail}"))),
                    () => { selected = app; dialog?.Hide(); return Task.CompletedTask; }));
            }
            if (list.Children.Count == 0) list.Children.Add(Hint("No matching alternatives. Try a task like compare or edit."));
        }
        Render();
        filter.TextChanged += (_, _) => Render();
        await AskAsync("App alternatives", list, "Done", "", fixedHeader: Stack(
            Hint("Find a Rusty app for a similar task. Features and file support may differ."), RustyUi.SearchField(filter)),
            configure: prompt => dialog = prompt);
        if (selected != null) ShowApp(selected);
    }

    private StackPanel StoreGallery(Product app)
    {
        var gallery = Stack(Hint("Microsoft Store screenshots may show a different edition."));
        gallery.Children.Add(ActionButton("Load Microsoft Store screenshots", async () =>
        {
            string[] urls;
            try { urls = await bridge.ReadAsync<string[]>(new { op = "screenshots", name = app.Name }); }
            catch (PreviewException e) { gallery.Children.Add(Hint(Friendly(e.Message))); return; }
            gallery.Children.Clear();
            gallery.Children.Add(Hint(urls.Length == 0 ? "No Store screenshots available." : "Microsoft Store edition"));
            foreach (var url in urls)
            {
                var shot = new Image { MaxHeight = 245, Source = new BitmapImage(new Uri(url)) };
                AutomationProperties.SetName(shot, $"{app.Title} Store screenshot");
                shot.ImageFailed += (_, _) => gallery.Children.Add(Hint("This screenshot could not be loaded."));
                gallery.Children.Add(shot);
            }
        }));
        return gallery;
    }

    private async Task QuickLookAsync(Product app)
    {
        var preview = Stack(Row(IconFor(app.Name, 48), AppLabel(app.Title, app.Group), RustyUi.Badge(app.Status)),
            Note(app.Detail), Hint(TaskHint(app)));
        if (app.InStore) preview.Children.Add(StoreGallery(app));
        else preview.Children.Add(Hint("Screenshots aren’t available for this app."));
        if (await AskAsync("Quick Look", preview, "Take a tour", "Close")) await AppTourAsync(app);
    }

    private async Task AppTourAsync(Product app)
    {
        var intro = Stack(Row(IconFor(app.Name, 56), AppLabel(app.Title, app.Group)), Heading("What it does"), Note(app.Detail));
        var examples = routeSamples.Where(s => s.Apps.Contains(app.Name)).Select(s => s.Label).ToArray();
        var use = Stack(Heading("How to use it"), Note(TaskHint(app)));
        if (examples.Length > 0) use.Children.Add(Hint("Try Open With · " + string.Join(", ", examples)));
        if (app.InStore) use.Children.Add(StoreGallery(app));
        var finish = Stack(Heading("Before you start"), Hint(app.Status), PrivacyCard(app));
        bool sample = HasSample(app);
        if (!await TourAsync(app.Title, [intro, use, finish], sample ? "Try sample" : "View app")) return;
        if (sample) await TrySampleAsync(app);
        else ShowApp(app);
    }

    private async Task WhatsNewTourAsync()
    {
        static UIElement Page(string glyph, string title, string text) =>
            Stack(RustyUi.Mark(glyph, "MintGlyph", 52), Heading(title), Note(text));
        if (await TourAsync($"What’s new in Hub {HubVersion.ToString(3)}", [
            Page("\uE80F", "Make Home yours", "Use Explore to reorder sections and favorites, discover alternatives or try tools with sample data. Press Space on a Discover result for Quick Look."),
            Page("\uE8B7", "Drop files from anywhere", "Enable Rusty Drop or the Floating Toolbox in Settings → Desktop. In Tools, build workflows or create a Smart Folder for incoming files."),
            Page("\uE8A9", "Resume a project", "Add local files and folders to a Space to make a Project Capsule. Save the window layout after launching."),
            Page("\uE895", "Control installations", "Schedule reviewed downloads, export an offline pack or undo a bundle from Update history. Choose version locks and channels in Settings → Updates.")
        ], "Explore Home")) GoTo(Pages.Home);
    }

    private async Task<bool> TourAsync(string title, UIElement[] pages, string finish)
    {
        int index = 0;
        var view = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 168 };
        var count = Hint("");
        var back = new Button { Content = "Back" };
        ContentDialog? dialog = null;
        void Render()
        {
            count.Text = $"Step {index + 1} of {pages.Length}";
            back.IsEnabled = index > 0;
            view.Content = pages[index];
            if (dialog != null) dialog.PrimaryButtonText = index + 1 == pages.Length ? finish : "Next";
        }
        back.Click += (_, _) => { index--; Render(); };
        return await AskAsync(title, Stack(view, Row(back, count)), "Next", "Close", configure: prompt =>
        {
            dialog = prompt;
            Render();
            prompt.PrimaryButtonClick += (_, args) =>
            {
                if (index + 1 == pages.Length) return;
                args.Cancel = true;
                index++;
                Render();
            };
        });
    }
}
