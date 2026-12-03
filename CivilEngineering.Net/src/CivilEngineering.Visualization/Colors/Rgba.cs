using System.Globalization;

namespace CivilEngineering.Visualization.Colors;

/// <summary>
/// 8-bit sRGB colour with straight (non-premultiplied) alpha. The common colour type for
/// materials, colour maps, PNG rasters and SVG styles.
/// </summary>
/// <param name="R">Red, 0–255 (sRGB encoded).</param>
/// <param name="G">Green, 0–255 (sRGB encoded).</param>
/// <param name="B">Blue, 0–255 (sRGB encoded).</param>
/// <param name="A">Alpha, 0 (transparent) – 255 (opaque).</param>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public static readonly Rgba White = new(255, 255, 255);
    public static readonly Rgba Black = new(0, 0, 0);
    public static readonly Rgba Transparent = new(0, 0, 0, 0);
    public static readonly Rgba LightGray = new(211, 211, 211);
    public static readonly Rgba Gray = new(128, 128, 128);

    /// <summary>Creates a colour from components in the range [0, 1] (sRGB encoded); values are clamped.</summary>
    public static Rgba FromFloats(double r, double g, double b, double a = 1.0) =>
        new(ToByte(r), ToByte(g), ToByte(b), ToByte(a));

    /// <summary>Parses <c>#RGB</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c> (the leading '#' is optional).</summary>
    /// <exception cref="FormatException">The text is not a hex colour.</exception>
    public static Rgba FromHex(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        ReadOnlySpan<char> s = hex.AsSpan().Trim();
        if (s.Length > 0 && s[0] == '#') s = s[1..];
        static byte P(ReadOnlySpan<char> x) => byte.Parse(x, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        try
        {
            return s.Length switch
            {
                3 => new Rgba((byte)(P(s[..1]) * 17), (byte)(P(s[1..2]) * 17), (byte)(P(s[2..3]) * 17)),
                6 => new Rgba(P(s[..2]), P(s[2..4]), P(s[4..6])),
                8 => new Rgba(P(s[..2]), P(s[2..4]), P(s[4..6]), P(s[6..8])),
                _ => throw new FormatException($"'{hex}' is not a #RGB, #RRGGBB or #RRGGBBAA colour."),
            };
        }
        catch (FormatException) when (s.Length is 3 or 6 or 8)
        {
            throw new FormatException($"'{hex}' contains non-hexadecimal digits.");
        }
    }

    /// <summary>Creates a colour from a packed 0xRRGGBB integer (Three.js colour convention).</summary>
    public static Rgba FromRgbInt(int rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>Packed 0xRRGGBB integer (alpha dropped), as Three.js material JSON expects.</summary>
    public int ToRgbInt() => (R << 16) | (G << 8) | B;

    /// <summary>CSS hex string <c>#rrggbb</c>, or <c>#rrggbbaa</c> when not opaque and <paramref name="includeAlpha"/> is set.</summary>
    public string ToHex(bool includeAlpha = false) =>
        includeAlpha && A != 255
            ? string.Create(CultureInfo.InvariantCulture, $"#{R:x2}{G:x2}{B:x2}{A:x2}")
            : string.Create(CultureInfo.InvariantCulture, $"#{R:x2}{G:x2}{B:x2}");

    /// <summary>Alpha as a fraction in [0, 1].</summary>
    public double Opacity => A / 255.0;

    /// <summary>Returns this colour with a different alpha (0–1).</summary>
    public Rgba WithOpacity(double opacity) => this with { A = ToByte(opacity) };

    /// <summary>Linear interpolation in sRGB space, <paramref name="t"/> clamped to [0, 1].</summary>
    public static Rgba Lerp(Rgba a, Rgba b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new Rgba(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t),
            (byte)Math.Round(a.A + (b.A - a.A) * t));
    }

    /// <summary>Multiplies the RGB channels by <paramref name="factor"/> (e.g. hillshade 0–1), keeping alpha.</summary>
    public Rgba Shade(double factor) =>
        new(ToByte(R / 255.0 * factor), ToByte(G / 255.0 * factor), ToByte(B / 255.0 * factor), A);

    /// <summary>
    /// Linear-light RGBA components in [0, 1] (sRGB EOTF applied to RGB, alpha unchanged). glTF 2.0
    /// <c>baseColorFactor</c> is specified in linear space (glTF 2.0 §3.9.2).
    /// </summary>
    public (double R, double G, double B, double A) ToLinear() =>
        (SrgbToLinear(R / 255.0), SrgbToLinear(G / 255.0), SrgbToLinear(B / 255.0), A / 255.0);

    /// <summary>Creates an sRGB colour from linear-light components in [0, 1].</summary>
    public static Rgba FromLinear(double r, double g, double b, double a = 1.0) =>
        FromFloats(LinearToSrgb(r), LinearToSrgb(g), LinearToSrgb(b), a);

    /// <summary>Relative luminance (WCAG 2.x) in [0, 1].</summary>
    public double Luminance
    {
        get
        {
            var (r, g, b, _) = ToLinear();
            return 0.2126 * r + 0.7152 * g + 0.0722 * b;
        }
    }

    public static double SrgbToLinear(double c) =>
        c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    public static double LinearToSrgb(double c) =>
        c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;

    private static byte ToByte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    public override string ToString() => ToHex(includeAlpha: true);
}

/// <summary>Fixed, colour-vision-checked categorical palette for chart series and element types.</summary>
public static class Palette
{
    /// <summary>
    /// Eight categorical hues in their fixed order (blue, orange, aqua, yellow, magenta, green,
    /// violet, red). Adjacent pairs are separable under common colour-vision deficiencies.
    /// Assign in order; never cycle past eight.
    /// </summary>
    public static IReadOnlyList<Rgba> Categorical { get; } =
    [
        Rgba.FromHex("#257de0"), Rgba.FromHex("#f47230"), Rgba.FromHex("#00b894"), Rgba.FromHex("#f2a600"),
        Rgba.FromHex("#ee7fac"), Rgba.FromHex("#008a17"), Rgba.FromHex("#6a4ce2"), Rgba.FromHex("#ec4647"),
    ];

    /// <summary>Primary text ink used by charts.</summary>
    public static Rgba TextPrimary { get; } = Rgba.FromHex("#191919");

    /// <summary>Secondary text ink (axis labels, ticks).</summary>
    public static Rgba TextSecondary { get; } = Rgba.FromHex("#666666");

    /// <summary>Hairline gridline and axis colour.</summary>
    public static Rgba Grid { get; } = Rgba.FromHex("#e6e6e6");

    /// <summary>Axis baseline colour.</summary>
    public static Rgba Axis { get; } = Rgba.FromHex("#bdbdbd");
}
