using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace HostDesk.App;

// A separate owned window also covers native RDP and a locked or unavailable WebView.
internal partial class AppDialog : Window
{
    internal AppDialog(Window? owner,JsonElement palette,string heading,string body,string accept,string? cancel)
    {
        InitializeComponent();
        ApplyPalette(this,palette);
        if (owner?.IsVisible == true)
        {
            Owner = owner;
            Width = Math.Min(Width,Math.Max(352,owner.ActualWidth));
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
        }
        Title = "HostDesk · "+heading;
        Heading.Text = heading;
        Description.Text = body;
        Accept.Content = accept;
        Cancel.Content = cancel;
        if (cancel == null)
        {
            Cancel.Visibility = Visibility.Collapsed;
            Accept.IsCancel = true;
            Accept.SetResourceReference(BackgroundProperty,"button.primary.bg");
            Accept.SetResourceReference(ForegroundProperty,"button.primary.text");
        }
        ContentRendered += (_,_) => (cancel == null ? Accept : Cancel).Focus();
    }

    internal static void ApplyPalette(FrameworkElement element,JsonElement palette)
    {
        foreach (var token in palette.EnumerateObject())
        {
            if (token.Value.ValueKind != JsonValueKind.String) continue;
            var color = (System.Windows.Media.Color)ColorConverter.ConvertFromString(token.Value.GetString()!);
            element.Resources[token.Name] = new SolidColorBrush(color);
        }
    }

    private void MoveDialog(object sender,MouseButtonEventArgs args)
    {
        if (args.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Confirm(object sender,RoutedEventArgs args) => DialogResult = true;
}
