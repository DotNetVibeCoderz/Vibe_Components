using Microsoft.Maui.Controls.Shapes;
using OilGas.Gallery.Shared;

namespace OilGas.FieldApp;

/// <summary>
/// ISA-101 high-performance HMI tokens (identical to the Gallery's <c>wwwroot/app.css</c>) plus small C# markup helpers,
/// tuned for touch: 48 dp minimum targets, large numerals, colour reserved for abnormal states.
/// </summary>
public static class Hmi
{
    public static readonly Color Console = Color.FromArgb("#D3D7D5"), Panel = Color.FromArgb("#E8EBE9"), Sunk = Color.FromArgb("#C6CBC9"),
        Ink = Color.FromArgb("#1D2326"), Graphite = Color.FromArgb("#59646A"), Process = Color.FromArgb("#3D5D6C"),
        Amber = Color.FromArgb("#E39B12"), Alarm = Color.FromArgb("#C3122C"), Ok = Color.FromArgb("#2F7D4F"), Screen = Color.FromArgb("#0E1A1F"),
        Rule = Color.FromArgb("#24000000");

    /// <summary>Stratigraphic band colours of the Gallery depth column (surface → basement).</summary>
    public static readonly Color LithoSurface = Color.FromArgb("#8A9AA1"), LithoMidstream = Color.FromArgb("#9C8C6C"),
        LithoShale = Color.FromArgb("#6F7B6A"), LithoSand = Color.FromArgb("#C9A54B"), LithoBasement = Color.FromArgb("#5C4E58");

    public const string Display = "Barlow", Body = "Plex", BodyBold = "PlexBold", Mono = "PlexMono", MonoBold = "PlexMonoBold";
    public const double Touch = 48;

    public static Color For(ReadoutState s) => s switch
    {
        ReadoutState.Alarm => Alarm,
        ReadoutState.Warn => Amber,
        _ => Ink,
    };

    public static Color ForHealth(string health) => health switch
    {
        "Alarm" => Alarm,
        "Warning" => Amber,
        "Offline" => Graphite,
        _ => Ok,
    };

    public static Label Text(string text, double size = 15, Color? color = null, string font = Body) =>
        new() { Text = text, FontSize = size, TextColor = color ?? Ink, FontFamily = font, LineBreakMode = LineBreakMode.WordWrap };

    public static Label Heading(string text, double size = 30) =>
        new() { Text = text.ToUpperInvariant(), FontSize = size, FontFamily = Display, TextColor = Ink, LineHeight = 0.95 };

    public static Label Caps(string text, double size = 12, Color? color = null) =>
        new() { Text = text.ToUpperInvariant(), FontSize = size, FontFamily = Mono, TextColor = color ?? Graphite, CharacterSpacing = 0.8 };

    /// <summary>Equipment-tag eyebrow: boxed tag + caption, e.g. [FA-01] FIELD STATUS.</summary>
    public static View Tag(string tag, string caption) => new HorizontalStackLayout
    {
        Spacing = 8,
        Children =
        {
            new Border
            {
                Stroke = Graphite, StrokeThickness = 1, BackgroundColor = Panel, Padding = new Thickness(6, 1),
                StrokeShape = new RoundRectangle { CornerRadius = 2 },
                Content = new Label { Text = tag, FontFamily = MonoBold, FontSize = 12, TextColor = Ink }
            },
            new Label { Text = caption.ToUpperInvariant(), FontFamily = Mono, FontSize = 12, TextColor = Graphite, VerticalOptions = LayoutOptions.Center, CharacterSpacing = 0.8 }
        }
    };

    /// <summary>Raised faceplate.</summary>
    public static Border Plate(View child, string? title = null, Color? accent = null)
    {
        var content = new VerticalStackLayout { Spacing = 10 };
        if (title is not null) content.Add(new Label { Text = title.ToUpperInvariant(), FontFamily = Display, FontSize = 20, TextColor = Ink });
        content.Add(child);
        return new Border
        {
            BackgroundColor = Panel, Stroke = accent ?? Rule, StrokeThickness = accent is null ? 1 : 2, Padding = new Thickness(14),
            StrokeShape = new RoundRectangle { CornerRadius = 3 }, Content = content
        };
    }

    /// <summary>Page header: a stratigraphic band (the Gallery's depth-column signature) + tag eyebrow + title.</summary>
    public static View Header(string tag, string caption, string title, Color litho, string? depth = null)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(10), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 14 };
        var band = new BoxView { Color = litho, CornerRadius = 2 };
        grid.Add(band, 0);
        var text = new VerticalStackLayout { Spacing = 6, Children = { Tag(tag, caption + (depth is null ? "" : $" · {depth}")), Heading(title) } };
        grid.Add(text, 1);
        return grid;
    }

    public static Button Button(string text, Action onClick, bool primary = false, Color? stroke = null)
    {
        var b = new Button
        {
            Text = text.ToUpperInvariant(), FontFamily = MonoBold, FontSize = 13, MinimumHeightRequest = Touch, MinimumWidthRequest = Touch,
            BackgroundColor = primary ? Ink : Panel, TextColor = primary ? Panel : Ink, BorderColor = stroke ?? Graphite, BorderWidth = 1,
            CornerRadius = 3, Padding = new Thickness(16, 10)
        };
        b.Clicked += (_, _) => onClick();
        return b;
    }

    /// <summary>Numeric entry styled as an inset HMI field.</summary>
    public static Entry NumberEntry(double value, string format = "0.###") => new()
    {
        Text = value.ToString(format, System.Globalization.CultureInfo.InvariantCulture), Keyboard = Keyboard.Numeric,
        FontFamily = Mono, FontSize = 18, TextColor = Ink, BackgroundColor = Sunk, MinimumHeightRequest = Touch, HorizontalTextAlignment = TextAlignment.End
    };

    public static bool TryRead(Entry e, out double v) =>
        double.TryParse((e.Text ?? "").Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    /// <summary>KPI tile: label, big value, unit; a left state bar appears only when abnormal (ISA-101).</summary>
    public static Border Tile(string label, string value, string unit, ReadoutState state = ReadoutState.Normal)
    {
        var c = For(state);
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(4), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 10 };
        grid.Add(new BoxView { Color = state is ReadoutState.Warn or ReadoutState.Alarm ? c : Colors.Transparent, CornerRadius = 1 }, 0);
        grid.Add(new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                Caps(label, 11),
                new HorizontalStackLayout { Spacing = 5, Children =
                {
                    new Label { Text = value, FontFamily = MonoBold, FontSize = 24, TextColor = c },
                    new Label { Text = unit, FontFamily = Mono, FontSize = 12, TextColor = Graphite, VerticalOptions = LayoutOptions.End, Margin = new Thickness(0, 0, 0, 4) }
                } }
            }
        }, 1);
        return new Border
        {
            BackgroundColor = Panel, Stroke = Rule, StrokeThickness = 1, Padding = new Thickness(10, 10, 12, 10),
            StrokeShape = new RoundRectangle { CornerRadius = 3 }, Content = grid
        };
    }

    public static string N(double v, int d = 0) => Fmt.N(v, d);
}
