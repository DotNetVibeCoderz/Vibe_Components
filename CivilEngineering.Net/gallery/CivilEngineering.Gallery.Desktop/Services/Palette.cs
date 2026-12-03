using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Services;

/// <summary>
/// Colours and type for controls that draw themselves (charts, maps, drawings). The colours come from the same theme
/// dictionaries as the XAML, so a theme switch changes both.
/// </summary>
public static class Palette
{
    public static readonly FontFamily Sans = new("avares://CivilEngineering.Gallery.Desktop/Assets/Fonts#Overpass");
    public static readonly FontFamily Mono = new("avares://CivilEngineering.Gallery.Desktop/Assets/Fonts#Overpass Mono");
    public static readonly Typeface Regular = new(Sans);
    public static readonly Typeface SemiBold = new(Sans, FontStyle.Normal, FontWeight.SemiBold);
    public static readonly Typeface Bold = new(Sans, FontStyle.Normal, FontWeight.Bold);

    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public static IBrush Brush(string key)
    {
        if (Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value))
        {
            if (value is IBrush b) return b;
            if (value is Color c) return new ImmutableSolidColorBrush(c);
        }
        return Brushes.Magenta;
    }

    public static Color Color(string key) => Brush(key) is ISolidColorBrush s ? s.Color : Colors.Magenta;

    public static IBrush Ink => Brush("Ink");
    public static IBrush Ink2 => Brush("Ink2");
    public static IBrush Ink3 => Brush("Ink3");
    public static IBrush Line => Brush("Line");
    public static IBrush Line2 => Brush("Line2");
    public static IBrush Sheet => Brush("Sheet");
    public static IBrush Well => Brush("Well");

    /// <summary>Categorical series colour of a slot, from <see cref="SeriesPalette"/>.</summary>
    public static Color Series(int slot) => Parse(SeriesPalette.Color(slot, IsDark));

    private static readonly Dictionary<string, Color> Parsed = [];

    /// <summary>Hex or named colour; transparent for "none"; magenta when it cannot be read, so the mistake shows.</summary>
    public static Color Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text == "none") return Colors.Transparent;
        lock (Parsed)
        {
            if (Parsed.TryGetValue(text, out var c)) return c;
            string t = text.Trim();
            if (t.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
            {
                var parts = t[(t.IndexOf('(') + 1)..t.IndexOf(')')].Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
                byte P(int i) => (byte)Math.Clamp(double.Parse(parts[i].TrimEnd('%'), System.Globalization.CultureInfo.InvariantCulture), 0, 255);
                c = parts.Length >= 3 ? Avalonia.Media.Color.FromRgb(P(0), P(1), P(2)) : Colors.Magenta;
            }
            else if (!Avalonia.Media.Color.TryParse(t, out c)) c = Colors.Magenta;
            return Parsed[text] = c;
        }
    }

    public static ImmutableSolidColorBrush Solid(Color c, double opacity = 1) => new(c, opacity);

    public static FormattedText Text(string text, double size, IBrush brush, Typeface? typeface = null) =>
        new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface ?? Regular, size, brush);
}
