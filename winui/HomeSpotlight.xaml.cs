using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RustyPreview;

public sealed partial class HomeSpotlight : UserControl
{
    private bool compact;
    internal TextBox Search => Query;

    public HomeSpotlight()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Fit();
        Query.SizeChanged += (_, _) => UpdateHint();
        Query.TextChanged += (_, _) => { UpdateHint(); UpdateExamples(); };
    }

    private void UpdateHint() =>
        KeyHint.Visibility = MainWindow.ShowIf(Query.Text.Length == 0 && Query.ActualWidth > 390);

    private void UpdateExamples() =>
        Examples.Visibility = MainWindow.ShowIf(ActualWidth >= 510 && (!compact || string.IsNullOrWhiteSpace(Query.Text)));

    private void TrySearch(object sender, RoutedEventArgs args)
    {
        Query.Text = (string)((Button)sender).Content;
        Query.Focus(FocusState.Keyboard);
        Query.SelectAll();
    }

    internal void SetCompact(bool value)
    {
        if (compact == value) return;
        compact = value;
        Fit();
    }

    private void Fit()
    {
        Question.Visibility = Backdrop.Visibility = MainWindow.ShowIf(!compact);
        UpdateExamples();
        Artwork.Visibility = MainWindow.ShowIf(!compact && ActualWidth >= 795);
        Prompt.Margin = compact ? new(0) : new(24, 18, 24, 18);
    }

    internal void ShowApps(IEnumerable<Button> apps)
    {
        (int X, int Y)[] positions = [(13, 33), (164, 5), (191, 96), (34, 105)];
        Satellites.Children.Clear();
        foreach (var (button, position) in apps.Zip(positions))
        {
            button.Padding = new(4);
            button.CornerRadius = new(13);
            Canvas.SetLeft(button, position.X);
            Canvas.SetTop(button, position.Y);
            Satellites.Children.Add(button);
        }
    }
}
