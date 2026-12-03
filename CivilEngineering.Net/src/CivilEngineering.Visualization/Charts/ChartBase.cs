using System.Globalization;
using System.Text;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Visualization.Charts;

/// <summary>"Nice" axis scale: rounded bounds and a 1-2-5 tick step (Heckbert, Graphics Gems I, 1990).</summary>
/// <param name="Min">Rounded lower bound.</param>
/// <param name="Max">Rounded upper bound.</param>
/// <param name="Step">Tick spacing.</param>
public readonly record struct NiceScale(double Min, double Max, double Step)
{
    /// <summary>Computes a nice scale covering [<paramref name="min"/>, <paramref name="max"/>] with about <paramref name="maxTicks"/> ticks.</summary>
    public static NiceScale Create(double min, double max, int maxTicks = 6)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max)) { min = 0; max = 1; }
        if (min > max) (min, max) = (max, min);
        if (max - min < 1e-12)
        {
            double pad = Math.Abs(min) > 1e-12 ? Math.Abs(min) * 0.1 : 1;
            min -= pad; max += pad;
        }
        maxTicks = Math.Max(2, maxTicks);
        double range = NiceNumber(max - min, false);
        double step = NiceNumber(range / (maxTicks - 1), true);
        double lo = Math.Floor(min / step + 1e-9) * step;
        double hi = Math.Ceiling(max / step - 1e-9) * step;
        return new NiceScale(lo, hi, step);
    }

    /// <summary>Tick values from <see cref="Min"/> to <see cref="Max"/> inclusive.</summary>
    public IReadOnlyList<double> Ticks
    {
        get
        {
            var t = new List<double>();
            int n = (int)Math.Round((Max - Min) / Step);
            for (int i = 0; i <= n; i++)
            {
                double v = Min + i * Step;
                t.Add(Math.Abs(v) < Step * 1e-9 ? 0 : v);
            }
            return t;
        }
    }

    /// <summary>Formats a tick value with the decimals implied by <see cref="Step"/>; compact K/M suffixes when the axis reaches 10,000.</summary>
    public string Format(double v)
    {
        double extent = Math.Max(Math.Abs(Min), Math.Abs(Max));
        if (extent >= 1e4)
        {
            (double div, string suffix) = extent >= 1e9 ? (1e9, "B") : extent >= 1e6 ? (1e6, "M") : (1e3, "K");
            int dec = Math.Max(0, -(int)Math.Floor(Math.Log10(Step / div) + 1e-9));
            return (v / div).ToString("N" + Math.Min(dec, 6), CultureInfo.InvariantCulture) + suffix;
        }
        int decimals = Math.Max(0, -(int)Math.Floor(Math.Log10(Step) + 1e-9));
        return v.ToString("N" + Math.Min(decimals, 8), CultureInfo.InvariantCulture);
    }

    private static double NiceNumber(double x, bool round)
    {
        double exp = Math.Floor(Math.Log10(x));
        double f = x / Math.Pow(10, exp);
        double nf = round
            ? f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10
            : f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10;
        return nf * Math.Pow(10, exp);
    }
}

/// <summary>
/// Shared layout and styling for SVG charts: title, subtitle, axis labels, recessive hairline
/// grid, text inks and the fixed categorical palette (<see cref="Palette.Categorical"/>).
/// </summary>
public abstract class ChartBase
{
    /// <summary>Chart width in pixels.</summary>
    public double Width { get; set; } = 720;

    /// <summary>Chart height in pixels.</summary>
    public double Height { get; set; } = 420;

    public string? Title { get; set; }
    public string? Subtitle { get; set; }

    /// <summary>X-axis title, including the unit, e.g. "Chainage (m)".</summary>
    public string? XAxisLabel { get; set; }

    /// <summary>Y-axis title, including the unit, e.g. "Moment (kN·m)".</summary>
    public string? YAxisLabel { get; set; }

    /// <summary>Background colour (CSS).</summary>
    public string Background { get; set; } = "#ffffff";

    /// <summary>Overrides the X tick label format.</summary>
    public Func<double, string>? XTickFormat { get; set; }

    /// <summary>Overrides the Y tick label format.</summary>
    public Func<double, string>? YTickFormat { get; set; }

    /// <summary>Renders the chart to an SVG document.</summary>
    public abstract string ToSvg();

    /// <summary>Writes <see cref="ToSvg"/> to a file.</summary>
    public void Save(string path) => File.WriteAllText(path, ToSvg(), Encoding.UTF8);

    internal const string TextPrimary = "#191919";
    internal const string TextSecondary = "#666666";
    internal const string GridColor = "#e6e6e6";
    internal const string AxisColor = "#bdbdbd";
    internal const double TickFont = 11;
    internal const double LabelFont = 12;

    /// <summary>Approximate text width in pixels for layout (average glyph ≈ 0.56 em for sans-serif).</summary>
    internal static double TextWidth(string s, double fontSize) => s.Length * fontSize * 0.56;

    /// <summary>Series colour by fixed slot order; slots past eight fall back to neutral grey ("Other").</summary>
    internal static string SeriesColor(int index, Rgba? explicitColor) =>
        explicitColor is { } c ? c.ToHex() : index < Palette.Categorical.Count ? Palette.Categorical[index].ToHex() : "#9e9e9e";

    /// <summary>Writes title and subtitle; returns the y coordinate below them.</summary>
    internal double WriteHeader(SvgWriter w, double left)
    {
        double y = 14;
        if (Title is not null)
        {
            y += 16;
            w.Text(left, y, Title, SvgStyle.Text(15, TextPrimary, "start", "600"));
            y += 6;
        }
        if (Subtitle is not null)
        {
            y += 14;
            w.Text(left, y, Subtitle, SvgStyle.Text(12, TextSecondary, "start"));
            y += 4;
        }
        return y + 8;
    }

    /// <summary>Draws a horizontal legend row of swatches; returns its height.</summary>
    internal static double WriteLegend(SvgWriter w, double x, double y, double maxWidth, IReadOnlyList<(string Name, string Color, bool Dashed, bool Line)> items)
    {
        if (items.Count == 0) return 0;
        double cx = x, cy = y + 8, rowH = 18;
        double h = rowH;
        w.BeginGroup("legend");
        foreach (var (name, color, dashed, line) in items)
        {
            double itemW = 22 + TextWidth(name, LabelFont) + 16;
            if (cx + itemW > x + maxWidth && cx > x)
            {
                cx = x;
                cy += rowH;
                h += rowH;
            }
            if (line)
                w.Line(cx, cy, cx + 16, cy, new SvgStyle { Stroke = color, StrokeWidth = 2, LineCap = "round", Dash = dashed ? "4 3" : null });
            else
                w.Rect(cx + 2, cy - 6, 12, 12, new SvgStyle { Fill = color, Stroke = "none" }, 2);
            w.Text(cx + 22, cy, name, SvgStyle.Text(LabelFont, TextPrimary, "start"), 0, "middle");
            cx += itemW;
        }
        w.EndGroup();
        return h + 6;
    }

    /// <summary>Draws the Y axis title rotated along the left edge.</summary>
    internal void WriteYAxisLabel(SvgWriter w, double plotTop, double plotBottom)
    {
        if (YAxisLabel is null) return;
        w.Text(14, (plotTop + plotBottom) / 2, YAxisLabel, SvgStyle.Text(LabelFont, TextSecondary, "middle"), -90, "middle");
    }

    /// <summary>Draws the X axis title centred under the plot.</summary>
    internal void WriteXAxisLabel(SvgWriter w, double plotLeft, double plotRight)
    {
        if (XAxisLabel is null) return;
        w.Text((plotLeft + plotRight) / 2, Height - 10, XAxisLabel, SvgStyle.Text(LabelFont, TextSecondary, "middle"));
    }

    internal static string Fmt(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
}
