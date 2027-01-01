using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record ReleaseInfo(string Name, string Version, DateTimeOffset? Date, string Notes, long? Size, string Tag)
    {
        public string DisplayVersion => Tag.TrimStart('v');
        public string Summary => string.IsNullOrEmpty(Notes) ? "See the release page for details." : string.Join("\n",
            Notes.Split('\n').Take(15).Select(line => line.Split(" by @")[0].TrimStart('*', ' ')));
    }

    private readonly Dictionary<string, ReleaseInfo> releaseNotes = [];
    private readonly StackPanel newsPanel = new() { Spacing = 8 };
    private bool showFeed;

    private static HyperlinkButton ReleaseLink(string name, string? version = null) => new()
    {
        Content = "Release on GitHub",
        NavigateUri = new Uri($"https://github.com/rusty-win-tools/{name}/releases/" +
            (version == null ? "latest" : "tag/v" + version))
    };

    private void RecordRelease(ReleaseInfo release)
    {
        if (release.Name != "Hub" && !KnownApps.Contains(release.Name)) return;
        releaseNotes[release.Name] = release;
        if (release.Name != "Hub") listings[release.Name] = (release.DisplayVersion, null);
    }

    private Task LoadNewsAsync() => ExclusiveAsync(async () =>
    {
        if (hostIndex != Pages.Updates) GoTo(Pages.Updates);
        Notify("Reading recent public releases from GitHub…");
        var recent = await bridge.ReadAsync<ReleaseInfo[]>(new { op = "news" });
        foreach (var release in recent) RecordRelease(release);
        showFeed = true;
        ShowNews();
        ShowCatalog();
        if (!manualReport) ShowManagedCopies();
        Notify(recent.Length > 0 ? "Showing recent releases. No downloads started." :
            "No new releases in the latest GitHub activity. Check an app’s details for its release notes.");
    });

    private void ShowNews()
    {
        newsPanel.Children.Clear();
        if (pendingHub != null)
            newsPanel.Children.Add(Card(Stack(Heading($"Hub {pendingHub.Version} is ready"),
                Hint(pendingHub.Portable ? PortablePolicy : "Windows Installer will update this copy when you exit Hub."),
                RustyUi.Toolbar(Jump("Exit & update", RequestExit), ActionButton("Cancel update", CancelHubAsync)))));
        if (releaseNotes.Count == 0)
        {
            newsPanel.Children.Add(Fold("What’s new", Stack(Hint("Check recent releases from the Rusty organization when you’re online."),
                ActionButton("Load from GitHub", LoadNewsAsync))));
            return;
        }
        var feed = Stack();
        foreach (var story in releaseNotes.Values.OrderByDescending(r => r.Date).Take(24))
        {
            var app = story.Name == "Hub" ? null : FindApp(story.Name);
            if (app != null && Hidden(app)) continue;
            var actions = RustyUi.Toolbar(ReleaseLink(story.Name, story.DisplayVersion));
            if (app != null) actions.Children.Add(Jump("Details", () => ShowApp(app)));
            else actions.Children.Add(ActionButton("Check Hub", () => CheckHubAsync(false)));
            var title = $"{app?.Title ?? "Rusty Hub"} · {story.DisplayVersion}" +
                (story.Version == "1.0.0" ? " · New app" : "");
            var item = Stack(Label(title), Hint(story.Date?.ToLocalTime().ToString("d") ?? ""), Note(story.Summary), actions);
            feed.Children.Add(Card(app == null ? item : Row(IconFor(app.Name, 38), item, new Grid())));
        }
        var fold = Fold("What’s new · recent releases", feed, showFeed);
        fold.Expanding += (_, _) => showFeed = true;
        fold.Collapsed += (_, _) => showFeed = false;
        newsPanel.Children.Add(fold);
    }

    private Task PreviewAsync(Product app) => ExclusiveAsync(async () =>
    {
        var content = Stack(Row(IconFor(app.Name, 50), AppLabel(app.Title, app.Group), RustyUi.Badge(app.Status)), Note(app.Detail));
        if (TaskHint(app) != app.Detail) content.Children.Add(Hint(TaskHint(app)));
        if (app.InStore) content.Children.Add(StoreGallery(app));
        content.Children.Add(Heading("Latest release"));
        Notify($"Getting {app.Title} release notes from GitHub…");
        try
        {
            var info = await bridge.ReadAsync<ReleaseInfo>(new { op = "releaseInfo", name = app.Name, beta = profile.BetaUpdates });
            RecordRelease(info);
            content.Children.Add(Note($"{info.DisplayVersion} · {info.Date?.ToLocalTime():d}" +
                (info.Size is long size ? $" · {SizeOf(size)} for {arch}" : "")));
            content.Children.Add(Hint(info.Summary));
            ShowCatalog();
        }
        catch (PreviewException error) when (!error.Disconnected)
        {
            content.Children.Add(Hint($"Couldn’t load release details. {Friendly(error.Message)}"));
        }
        HostMessage.IsOpen = false;
        content.Children.Add(RustyUi.Toolbar(ReleaseLink(app.Name), ActionButtonForGuide(app)));
        if (!HasSample(app)) await AskAsync(app.Title, content, "Done", "");
        else if (await AskAsync(app.Title, content, "Try a sample", "Done")) await TrySampleAsync(app);
    });

    private bool HasSample(Product app) =>
        app.Name == "SpeedTest" || routeSamples.Any(sample => sample.Apps.Contains(app.Name));

    private static StackPanel SpeedSample()
    {
        var speed = new Slider { Header = "Speed (Mbps)", Minimum = 5, Maximum = 1000, StepFrequency = 5, SmallChange = 5, Value = 100 };
        var size = new Slider { Header = "Size (MB)", Minimum = 50, Maximum = 2000, StepFrequency = 50, SmallChange = 50, Value = 500 };
        var time = Heading("");
        time.FontSize = 22;
        var inputs = Hint("");
        void ShowTime()
        {
            var mb = Math.Round(size.Value);
            var mbps = Math.Round(speed.Value);
            var seconds = mb * 8 / mbps;
            time.Text = seconds < 60 ? $"{seconds:N1} seconds" : $"{seconds / 60:N1} minutes";
            inputs.Text = $"{mb:N0} MB at {mbps:N0} Mbps · ideal download time";
        }
        speed.ValueChanged += (_, _) => ShowTime();
        size.ValueChanged += (_, _) => ShowTime();
        ShowTime();
        return Stack(Heading("How long would a download take?"),
            RustyUi.Feature(Row(RustyUi.Mark("\uEC49", "SkyGlyph"), Stack(time, inputs))), RustyUi.Cells((speed, 1), (size, 1)),
            Hint("This estimate uses example numbers, not your connection. Open Speed Test to measure actual speeds and latency."));
    }

    private async Task<FrameworkElement> PhotoSampleAsync()
    {
        var width = new Slider { Minimum = 120, Maximum = 1200, Value = 720, StepFrequency = 60, SmallChange = 60 };
        var quality = new Slider { Minimum = 10, Maximum = 100, Value = 82 };
        var output = Stack();
        output.VerticalAlignment = VerticalAlignment.Center;
        int revision = 0;
        async Task RenderAsync(bool immediate = false)
        {
            int token = ++revision;
            int pixels = (int)width.Value, percent = (int)quality.Value;
            width.Header = $"Longest side · {pixels} px";
            quality.Header = $"JPEG quality · {percent}%";
            if (!immediate)
            {
                await Task.Delay(160);
                if (token != revision || !output.IsLoaded || hostClosing) return;
            }
            var result = await CallAsync(new { op = "quick", task = "jpeg", sample = true, width = pixels, quality = percent });
            if (token != revision) return;
            var thumbnail = PreviewImage(result.GetProperty("preview"));
            thumbnail.MaxHeight = 128;
            output.Children.Clear();
            output.Children.Add(thumbnail);
            output.Children.Add(Hint(result.GetProperty("text").ToString()));
        }
        await RenderAsync(immediate: true);
        width.ValueChanged += async (_, _) => await GuardAsync(() => RenderAsync());
        quality.ValueChanged += async (_, _) => await GuardAsync(() => RenderAsync());
        return Stack(Heading("Resize and compress a sample photo"),
            RustyUi.Cells((output, 1), (Stack(width, quality), 1)));
    }

    private async Task TrySampleAsync(Product app)
    {
        var demo = Stack(Hint("Interactive Hub example · no download or personal files needed."));
        if (app.Name == "SpeedTest") demo.Children.Add(SpeedSample());
        else if (app.Name is "Fit" or "ImageConverter") demo.Children.Add(await PhotoSampleAsync());
        else
        {
            var supported = routeSamples.Where(sample => sample.Apps.Contains(app.Name)).ToArray();
            var choice = new ComboBox { Header = "Compatible example", HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = supported.Select(sample => sample.Label).ToArray() };
            var output = Stack();
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex < 0) return;
                var example = supported[choice.SelectedIndex];
                output.Children.Clear();
                output.Children.Add(RustyUi.Feature(Row(IconFor(app.Name, 40), Stack(Heading(app.Title), Hint(app.Handoff)))));
                var others = example.Apps.Where(name => name != app.Name).Select(FindApp).Where(a => !Hidden(a))
                    .OrderByDescending(a => PreferredRoute(a.Name, example.Extension, example.Count)).ThenBy(a => a.Title).Take(5).ToArray();
                if (others.Length > 0) output.Children.Add(Hint("Other apps that accept this example"));
                foreach (var target in others)
                    output.Children.Add(Row(IconFor(target.Name, 28), AppLabel(RouteTitle(target.Name, target.Title), target.Handoff)));
            };
            demo.Children.Add(Stack(Heading("Try Open With"), choice, output));
            choice.SelectedIndex = 0;
        }
        await AskAsync($"{app.Title} · sample", demo, "Done", "");
    }
}
