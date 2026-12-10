using System.Globalization;

namespace OilGas.Visualization;

/// <summary>An sRGB color with alpha.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public string Hex => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{R:X2}{G:X2}{B:X2}{A:X2}";
    public uint Packed => (uint)(A << 24 | R << 16 | G << 8 | B);

    public static Rgba FromHex(string hex)
    {
        var h = hex.TrimStart('#');
        byte P(int i) => byte.Parse(h.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return h.Length >= 8 ? new(P(0), P(2), P(4), P(6)) : new(P(0), P(2), P(4));
    }

    public static Rgba Lerp(Rgba a, Rgba b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t), (byte)(a.A + (b.A - a.A) * t));
    }

    public override string ToString() => Hex;
}

/// <summary>Perceptual colormaps used for property grids, seismic and heatmaps.</summary>
public sealed class ColorMap
{
    private readonly Rgba[] _stops;

    public ColorMap(string name, params Rgba[] stops)
    {
        Name = name;
        _stops = stops;
    }

    public string Name { get; }

    /// <summary>Map t ∈ [0,1] to a color.</summary>
    public Rgba Map(double t)
    {
        if (double.IsNaN(t)) return new Rgba(0, 0, 0, 0);
        t = Math.Clamp(t, 0, 1) * (_stops.Length - 1);
        int i = Math.Min((int)t, _stops.Length - 2);
        return Rgba.Lerp(_stops[i], _stops[i + 1], t - i);
    }

    public Rgba Map(double value, double min, double max) => Map(max > min ? (value - min) / (max - min) : 0.5);

    private static ColorMap From(string name, params string[] hex) => new(name, hex.Select(Rgba.FromHex).ToArray());

    public static ColorMap Viridis { get; } = From("viridis", "#440154", "#482878", "#3E4A89", "#31688E", "#26828E", "#1F9E89", "#35B779", "#6DCD59", "#B4DE2C", "#FDE725");
    public static ColorMap Inferno { get; } = From("inferno", "#000004", "#1B0C41", "#4A0C6B", "#781C6D", "#A52C60", "#CF4446", "#ED6925", "#FB9B06", "#F7D13D", "#FCFFA4");
    public static ColorMap Turbo { get; } = From("turbo", "#30123B", "#4662D7", "#36AAF9", "#1AE4B6", "#72FE5E", "#C7EF34", "#FABA39", "#F66B19", "#CA2A04", "#7A0403");
    /// <summary>Seismic red-white-blue diverging map (negative = red, positive = blue, SEG convention varies).</summary>
    public static ColorMap Seismic { get; } = From("seismic", "#7F0000", "#E31A1C", "#FFFFFF", "#2166AC", "#08306B");
    public static ColorMap Grayscale { get; } = From("gray", "#000000", "#FFFFFF");
    /// <summary>Water saturation map: low Sw (oil) brown/amber → high Sw (water) blue.</summary>
    public static ColorMap Saturation { get; } = From("saturation", "#7E5109", "#D4AC0D", "#A9CCE3", "#2E86C1", "#1B4F72");
    /// <summary>Terrain/bathymetry style elevation map.</summary>
    public static ColorMap Terrain { get; } = From("terrain", "#08306B", "#2171B5", "#6BAED6", "#C7E9C0", "#74C476", "#D9B365", "#8C6D31", "#FFFFFF");

    public static IReadOnlyList<ColorMap> All { get; } = [Viridis, Inferno, Turbo, Seismic, Grayscale, Saturation, Terrain];

    public static ColorMap ByName(string name) =>
        All.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? Viridis;
}

/// <summary>Visual theme shared by the SVG renderer and the Gallery apps.</summary>
public sealed record ChartTheme(
    string Background, string Foreground, string Muted, string Grid, string Accent, string FontFamily, IReadOnlyList<string> Palette)
{
    /// <summary>"Control room" dark theme used by the Gallery (deep petrol background, amber accent).</summary>
    public static ChartTheme ControlRoom { get; } = new(
        "#0B1418", "#E6EEF0", "#7F969C", "#1C2B31", "#F2A93B", "IBM Plex Sans, Segoe UI, sans-serif",
        ["#F2A93B", "#3DD6C5", "#E8655A", "#8FB3FF", "#B9E26A", "#D48CF0", "#F7E27B", "#5FA8D3"]);

    /// <summary>
    /// ISA-101 high-performance HMI theme: neutral greys, process blue-grey for normal data,
    /// amber only for attention. Used by the Gallery apps.
    /// </summary>
    public static ChartTheme Hmi { get; } = new(
        "#E8EBE9", "#1D2326", "#59646A", "#D3D7D5", "#E39B12", "IBM Plex Sans, Segoe UI, sans-serif",
        ["#3D5D6C", "#E39B12", "#2F7D4F", "#8A4F7D", "#C3122C", "#6C8EA0", "#9C8C6C", "#1D2326"]);

    /// <summary>Light print theme for reports.</summary>
    public static ChartTheme Report { get; } = new(
        "#FFFFFF", "#1A2326", "#5F7177", "#E3E9EB", "#C26A00", "IBM Plex Sans, Segoe UI, sans-serif",
        ["#C26A00", "#0F8B7D", "#C0392B", "#2E5EAA", "#6B8E23", "#8E44AD", "#B7950B", "#1F618D"]);
}
