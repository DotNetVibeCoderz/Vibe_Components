using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace OilGas.Gallery.Desktop;

/// <summary>Tiny fluent helpers for building the HMI-styled UI in code.</summary>
internal static class Ui
{
    public static readonly IBrush Console = Brush.Parse("#D3D7D5");
    public static readonly IBrush Panel = Brush.Parse("#E8EBE9");
    public static readonly IBrush Sunk = Brush.Parse("#C6CBC9");
    public static readonly IBrush Ink = Brush.Parse("#1D2326");
    public static readonly IBrush Graphite = Brush.Parse("#59646A");
    public static readonly IBrush Process = Brush.Parse("#3D5D6C");
    public static readonly IBrush Amber = Brush.Parse("#E39B12");
    public static readonly IBrush Alarm = Brush.Parse("#C3122C");
    public static readonly IBrush Ok = Brush.Parse("#2F7D4F");
    public static readonly IBrush Screen = Brush.Parse("#0E1A1F");

    public static readonly FontFamily Display = new("Barlow Condensed, Bahnschrift, Arial Narrow");
    public static readonly FontFamily Mono = new("IBM Plex Mono, Cascadia Mono, Consolas");

    public static TextBlock Text(string text, double size = 13, IBrush? color = null, FontWeight weight = FontWeight.Normal, FontFamily? font = null) =>
        new() { Text = text, FontSize = size, Foreground = color ?? Ink, FontWeight = weight, FontFamily = font ?? FontFamily.Default, TextWrapping = TextWrapping.Wrap };

    public static TextBlock Heading(string text, double size = 30) =>
        new() { Text = text.ToUpperInvariant(), FontSize = size, FontFamily = Display, FontWeight = FontWeight.SemiBold, Foreground = Ink, TextWrapping = TextWrapping.Wrap };

    /// <summary>Equipment-tag eyebrow: boxed tag + caption.</summary>
    public static Control Tag(string tag, string caption) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children =
        {
            new Border { BorderBrush = Graphite, BorderThickness = new Thickness(1), Background = Panel, CornerRadius = new CornerRadius(2), Padding = new Thickness(5, 0),
                Child = new TextBlock { Text = tag, FontFamily = Mono, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Ink } },
            new TextBlock { Text = caption.ToUpperInvariant(), FontFamily = Mono, FontSize = 11, Foreground = Graphite, VerticalAlignment = VerticalAlignment.Center }
        }
    };

    public static Border Plate(Control child, string? title = null)
    {
        var content = new StackPanel { Spacing = 10 };
        if (title is not null) content.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontFamily = Display, FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = Ink });
        content.Children.Add(child);
        return new Border
        {
            Background = Panel, BorderBrush = new SolidColorBrush(Color.Parse("#24000000")), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3), Padding = new Thickness(14), Child = content
        };
    }
}
