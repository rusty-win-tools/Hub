using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Documents;
using Windows.Foundation;

namespace RustyPreview;

internal static class RustyUi
{
    private const double Gap = 12;
    private static Style Resource(string name) => (Style)Application.Current.Resources[name];

    internal static Panel Toolbar(params UIElement[] items)
    {
        var panel = new ActionStrip { VerticalAlignment = VerticalAlignment.Center };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    internal static Grid Mark(string glyph, string style = "ActionGlyph", int size = 40)
    {
        var icon = new FontIcon { Glyph = glyph, Style = Resource(style), FontSize = size * .48 };
        var well = new Border { CornerRadius = new(size * .30), Opacity = .14 };
        well.SetBinding(Border.BackgroundProperty, new Binding { Source = icon, Path = new PropertyPath("Foreground") });
        return new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Children = { well, icon } };
    }

    internal static Grid Section(string title, FrameworkElement? action = null)
    {
        var heading = new TextBlock { Text = title, Style = Resource("SectionTitle"), FontSize = 18 };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var grid = new Grid { ColumnSpacing = Gap, Children = { heading } };
        if (action != null)
        {
            grid.ColumnDefinitions.Add(new());
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(action, 1);
            grid.Children.Add(action);
        }
        return grid;
    }

    internal static Grid SearchField(TextBox box)
    {
        box.Padding = new(36, 5, 10, 5);
        var icon = new FontIcon
        {
            Glyph = "\uE721", FontSize = 15, Margin = new(12, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return new Grid { Children = { box, icon }, VerticalAlignment = VerticalAlignment.Center };
    }

    internal static Grid Pair(FrameworkElement left, FrameworkElement right,
        double breakpoint = 760, double leftWeight = 1)
    {
        var grid = Cells((left, leftWeight), (right, 1));
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.SizeChanged += (_, args) =>
        {
            bool stack = args.NewSize.Width < breakpoint;
            if (stack == (Grid.GetRow(right) == 1)) return;
            Grid.SetColumnSpan(left, stack ? 2 : 1);
            Grid.SetColumnSpan(right, stack ? 2 : 1);
            Grid.SetColumn(right, stack ? 0 : 1);
            Grid.SetRow(right, stack ? 1 : 0);
            grid.RowSpacing = stack ? Gap : 0;
        };
        return grid;
    }

    internal static Grid Tiles(IEnumerable<FrameworkElement> items, double minWidth = 210, int maxColumns = 4)
    {
        var grid = new Grid { ColumnSpacing = Gap, RowSpacing = Gap };
        var tiles = items.ToArray();
        if (tiles.Length == 0) return grid;
        foreach (var tile in tiles) grid.Children.Add(tile);

        void Fit(double width)
        {
            int count = tiles.Length;
            int columns = Math.Clamp((int)((width + Gap) / (minWidth + Gap)), 1, Math.Min(count, maxColumns));
            if (count == 4 && columns == 3) columns = 2;
            if (columns == grid.ColumnDefinitions.Count) return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < count; i++)
            {
                if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(tiles[i], i % columns);
                Grid.SetRow(tiles[i], i / columns);
            }
        }
        Fit(minWidth);
        grid.SizeChanged += (_, args) => Fit(args.NewSize.Width);
        return grid;
    }

    internal static Grid Cells(params (FrameworkElement Element, double Weight)[] columns)
    {
        var grid = new Grid { ColumnSpacing = Gap };
        foreach (var (element, weight) in columns)
        {
            Grid.SetColumn(element, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            grid.Children.Add(element);
        }
        return grid;
    }

    internal static TextBlock Cell(string text, bool numeric = false, bool muted = false)
    {
        var cell = new TextBlock
        {
            Text = text, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = numeric ? TextAlignment.Right : TextAlignment.Left
        };
        if (muted) cell.Style = Resource("Caption");
        if (numeric) Typography.SetNumeralAlignment(cell, FontNumeralAlignment.Tabular);
        cell.IsTextTrimmedChanged += (sender, _) =>
            ToolTipService.SetToolTip(sender, sender.IsTextTrimmed ? sender.Text : null);
        return cell;
    }

    internal static Border Inset(UIElement content) => new() { Style = Resource("Inset"), Child = content };

    internal static Border Feature(UIElement content) => new() { Style = Resource("FeatureCard"), Child = content };

    internal static Border Metric(string label, string value, string? hint = null)
    {
        var number = Cell(value);
        number.Style = Resource("SectionTitle");
        number.FontSize = 22;
        Typography.SetNumeralAlignment(number, FontNumeralAlignment.Tabular);
        var content = new StackPanel { Spacing = 4, Children = { Cell(label, muted: true), number } };
        if (!string.IsNullOrWhiteSpace(hint)) content.Children.Add(Cell(hint, muted: true));
        return new Border { Style = Resource("Card"), Child = content };
    }

    internal static Border Badge(string text) => new()
    {
        Style = Resource("Inset"), Child = Cell(text, muted: true),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Padding = new Thickness(9, 3, 9, 3), CornerRadius = new CornerRadius(12)
    };

    internal static Border Empty(string glyph, string title, string description, FrameworkElement? action = null)
    {
        var icon = Mark(glyph, "SkyGlyph", 44);
        var message = new StackPanel
        {
            Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = title, Style = Resource("SectionTitle"), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = description, Style = Resource("Caption"), TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.None }
            }
        };
        var row = new Grid { ColumnSpacing = Gap, Children = { icon, message } };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(message, 1);
        if (action != null)
        {
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 2);
            row.Children.Add(action);
            row.SizeChanged += (_, args) =>
            {
                bool stack = args.NewSize.Width < 450;
                if (stack == (Grid.GetRow(action) == 1)) return;
                Grid.SetColumnSpan(message, stack ? 2 : 1);
                Grid.SetRow(action, stack ? 1 : 0);
                Grid.SetColumn(action, stack ? 1 : 2);
                Grid.SetColumnSpan(action, stack ? 2 : 1);
                row.RowSpacing = stack ? Gap : 0;
            };
        }
        return new Border { Style = Resource("Card"), Child = row, VerticalAlignment = VerticalAlignment.Top };
    }
}

internal sealed partial class ActionStrip : Panel
{
    private const double Gap = 8;

    protected override Size MeasureOverride(Size availableSize) => Layout(availableSize, false);

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize, true);
        return finalSize;
    }

    private Size Layout(Size bounds, bool arrange)
    {
        double x = 0, y = 0, rowHeight = 0, width = 0;
        int start = 0;
        void ArrangeRow(int end)
        {
            double left = 0;
            for (int i = start; i < end; i++)
            {
                var child = Children[i];
                if (child.Visibility == Visibility.Collapsed)
                {
                    child.Arrange(default);
                    continue;
                }
                var size = child.DesiredSize;
                child.Arrange(new Rect(left, y + (rowHeight - size.Height) / 2, size.Width, size.Height));
                left += size.Width + Gap;
            }
        }
        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            // A collapsed child still needs a measure pass so showing it invalidates the strip.
            if (!arrange) child.Measure(bounds);
            if (child.Visibility == Visibility.Collapsed) continue;
            var size = child.DesiredSize;
            // WinUI rounds the arranged width to physical pixels at fractional DPI.
            if (x > 0 && x + size.Width > bounds.Width + (arrange ? 1 : 0))
            {
                if (arrange) ArrangeRow(i);
                start = i;
                x = 0;
                y += rowHeight + Gap;
                rowHeight = 0;
            }
            rowHeight = Math.Max(rowHeight, size.Height);
            width = Math.Max(width, x + size.Width);
            x += size.Width + Gap;
        }
        if (arrange) ArrangeRow(Children.Count);
        return new Size(width, y + rowHeight);
    }
}
