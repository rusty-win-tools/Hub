using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private async Task SmartClipboardAsync()
    {
        if (!profileLoaded || busy || hostDialog) { Notify("Finish the current action before pasting."); return; }
        var data = Clipboard.GetContent();
        if (data.Contains(StandardDataFormats.StorageItems))
        {
            var items = await data.GetStorageItemsAsync();
            await DropActionsAsync(items.Select(i => i.Path).ToArray());
            return;
        }
        if (data.Contains(StandardDataFormats.Bitmap))
        {
            using var source = await (await data.GetBitmapAsync()).OpenReadAsync();
            await ClipboardImageAsync(source);
            return;
        }
        var text = data.Contains(StandardDataFormats.WebLink) ? (await data.GetWebLinkAsync()).AbsoluteUri :
            data.Contains(StandardDataFormats.Text) ? await data.GetTextAsync() : "";
        if (string.IsNullOrWhiteSpace(text)) { Notify("Copy some text, a link, a color, an image or local files first."); return; }
        var value = text.Trim();
        var preview = Note(text.Length > 450 ? text[..450] + "…" : text);
        preview.IsTextSelectionEnabled = true;
        var panel = Stack(Hint($"{text.Length:N0} characters · Read only when you ask"), RustyUi.Inset(preview));
        var actions = new Dictionary<string, Func<Task>>();
        if (Uri.TryCreate(value, UriKind.Absolute, out var link) && link.Scheme is "https" or "http" && link.UserInfo.Length == 0)
        {
            panel.Children.Insert(0, Label($"Web link · {link.Host}"));
            actions["Open in browser"] = async () =>
            {
                if (!await Launcher.LaunchUriAsync(link)) Notify("Windows could not open the link.");
            };
        }
        if (value.StartsWith('#') && value.Length is 4 or 7 && value.Skip(1).All(char.IsAsciiHexDigit))
        {
            string digits = value.Length == 7 ? value[1..] : string.Concat(value.Skip(1).Select(c => $"{c}{c}"));
            var color = AccentColor(Convert.ToInt32(digits, 16));
            panel.Children.Insert(0, Row(new Border { Width = 42, Height = 42, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(color),
                CornerRadius = new(8) }, AppLabel("Color", $"RGB {color.R}, {color.G}, {color.B}")));
            actions["Adjust color"] = async () => await AskAsync("Pick a color", ColorPanel(color), "Done", "");
            actions["Copy RGB"] = () => { CopyText($"rgb({color.R}, {color.G}, {color.B})"); return Task.CompletedTask; };
        }
        if (System.Text.Encoding.UTF8.GetByteCount(text) <= 1600)
            actions["Make a QR code"] = () => { OpenTools("qr"); qrText.Text = text; return Task.CompletedTask; };
        actions["Copy as plain text"] = () => { CopyText(text); return Task.CompletedTask; };
        if (value.Length <= 200)
            actions["Search Hub"] = () => { GoTo(Pages.Home); homeSearch.Text = value; FocusHome(); return Task.CompletedTask; };
        await ActionSheetAsync("Smart Clipboard", panel, actions);
    }

    private async Task ClipboardImageAsync(IRandomAccessStream source)
    {
        var decoder = await BitmapDecoder.CreateAsync(source);
        if ((long)decoder.PixelWidth * decoder.PixelHeight > 48000000)
            throw new InvalidDataException("Choose an image up to 48 megapixels.");
        var image = new BitmapImage { DecodePixelWidth = 340 };
        source.Seek(0);
        await image.SetSourceAsync(source);
        var action = new ComboBox { Header = "Save a new copy", Items = { "Original size · PNG", "Resize to 1080px · PNG", "Compress to JPEG" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (!await AskAsync("Clipboard image", Stack(new Image { Source = image, MaxHeight = 200 },
            Hint($"{decoder.PixelWidth} × {decoder.PixelHeight} pixels · Nothing is saved until you choose a file."), action), "Save as…")) return;
        bool jpeg = action.SelectedIndex == 2;
        string? file = await SaveFileAsync("Clipboard image", jpeg ? ".jpg" : ".png");
        if (file == null) return;
        double ratio = action.SelectedIndex == 1 ? Math.Min(1, 1080d / Math.Max(decoder.PixelWidth, decoder.PixelHeight)) : 1;
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * ratio)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * ratio))
        };
        source.Seek(0);
        using var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, jpeg ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        using var buffer = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(jpeg ? BitmapEncoder.JpegEncoderId : BitmapEncoder.PngEncoderId, buffer);
        encoder.SetSoftwareBitmap(pixels);
        await encoder.FlushAsync();
        buffer.Seek(0);
        await using (var output = File.Create(file)) await buffer.AsStreamForRead().CopyToAsync(output);
        Notify($"Saved {file}", InfoBarSeverity.Success);
    }

    private async Task ActionSheetAsync(string title, StackPanel body, Dictionary<string, Func<Task>> actions)
    {
        ContentDialog? dialog = null;
        Func<Task>? chosen = null;
        body.Children.Add(RustyUi.Tiles(actions.Select(pair => Jump(pair.Key, () =>
        {
            chosen = pair.Value;
            dialog?.Hide();
        })), 160, 2));
        await AskAsync(title, body, "Close", "", configure: prompt => dialog = prompt);
        if (chosen != null) await chosen();
    }

    private async Task DropActionsAsync(string[] files)
    {
        if (busy || !profileLoaded || !LocalInputPaths(files)) throw new InvalidOperationException("Choose up to 64 local items when Hub is ready.");
        var data = await CallAsync(new { op = "workflowRoutes", paths = files });
        var routes = data.GetProperty("routes").EnumerateArray().Select(r => r.GetProperty("name").ToString()).ToHashSet();
        var actions = new Dictionary<string, Func<Task>>();
        void Tool(string key) => actions[ToolNames[key]] = () => { OpenTools(key, files); return Task.CompletedTask; };
        if (files.All(File.Exists))
        {
            if (files.All(ImageFile)) { Tool("resize"); Tool("jpeg"); Tool("email"); }
            Tool("zip");
            if (files.Length == 1) Tool("checksum");
        }
        var extension = Path.GetExtension(files[0]).ToLowerInvariant();
        foreach (var app in VisibleApps.Where(a => routes.Contains(a.Name)).OrderByDescending(a => PreferredRoute(a.Name, extension, files.Length))
            .ThenByDescending(a => a.Available).Take(4))
            actions[RouteTitle(app.Name, app.Title)] = () => ExclusiveAsync(() => RunDestinationsAsync(files, [app.Name]));
        actions["Open With…"] = () => AcceptItemsAsync(files);
        actions["Windows Share…"] = () => ShareFilesAsync(files);
        foreach (var flow in preferences.Flows) actions[$"Workflow · {flow.Name}"] = () => RunFlowAsync(flow, files);
        var summary = Hint(string.Join(", ", files.Take(4).Select(Path.GetFileName)) + (files.Length > 4 ? "…" : ""));
        await ActionSheetAsync("Rusty Drop", Stack(Row(RustyUi.Mark("\uE8B7", "MintGlyph"),
            Stack(Heading($"{files.Length} local {(files.Length == 1 ? "item" : "items")}"), summary))), actions);
    }
}
