using System.Text;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Visualization.Charts;

/// <summary>A bar-chart series: one value per category.</summary>
/// <param name="Name">Legend name.</param>
/// <param name="Values">Values in data units, aligned with <see cref="BarChart.Categories"/>; NaN draws no bar.</param>
/// <param name="Color">Explicit colour, or null for the next categorical slot.</param>
public sealed record BarSeries(string Name, IReadOnlyList<double> Values, Rgba? Color = null);

/// <summary>
/// Vertical grouped bar chart rendered to SVG. Bars are capped at 24 px wide with a 4 px rounded
/// data end and a square baseline end, separated by 2 px gaps; negative values grow downwards from zero.
/// </summary>
/// <example>
/// <code>
/// var chart = new BarChart { Title = "Concrete volume by storey", YAxisLabel = "Volume (m³)" };
/// chart.Categories.AddRange(["L1", "L2", "L3"]);
/// chart.AddSeries("Slabs", [42.1, 42.1, 40.3]).AddSeries("Columns", [6.2, 6.2, 5.8]);
/// </code>
/// </example>
public sealed class BarChart : ChartBase
{
    public List<string> Categories { get; } = [];
    public List<BarSeries> Series { get; } = [];

    /// <summary>Print the value above each bar (use for few bars only).</summary>
    public bool ShowValues { get; set; }

    /// <summary>Maximum bar thickness in pixels.</summary>
    public double MaxBarWidth { get; set; } = 24;

    /// <summary>Adds a series and returns the chart.</summary>
    public BarChart AddSeries(string name, IEnumerable<double> values, Rgba? color = null)
    {
        Series.Add(new BarSeries(name, [.. values], color));
        return this;
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">A series has a different number of values than there are categories.</exception>
    public override string ToSvg()
    {
        foreach (var s in Series)
            if (s.Values.Count != Categories.Count)
                throw new InvalidOperationException($"Series '{s.Name}' has {s.Values.Count} values but there are {Categories.Count} categories.");

        double lo = 0, hi = 0;
        foreach (var s in Series)
            foreach (double v in s.Values)
                if (double.IsFinite(v)) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
        if (hi - lo < 1e-12) hi = lo + 1;
        var scale = NiceScale.Create(lo, hi, 6);
        Func<double, string> fy = YTickFormat ?? scale.Format;

        var w = new SvgWriter(Width, Height, Background, Title);
        double yTickW = 0;
        foreach (double t in scale.Ticks) yTickW = Math.Max(yTickW, TextWidth(fy(t), TickFont));
        double left = 12 + (YAxisLabel is null ? 0 : 20) + yTickW + 8;
        double right = Width - 16;
        double top = WriteHeader(w, 12);
        if (Series.Count >= 2)
            top += WriteLegend(w, left, top - 4, right - left, Series.Select((s, i) => (s.Name, SeriesColor(i, s.Color), false, false)).ToList());
        top += ShowValues ? 18 : 6;

        int nCat = Math.Max(1, Categories.Count);
        double band = (right - left) / nCat;
        double maxLabel = Categories.Count == 0 ? 0 : Categories.Max(c => TextWidth(c, TickFont));
        bool rotate = maxLabel > band - 6;
        double labelH = rotate ? Math.Min(maxLabel * 0.7 + 12, Height * 0.3) : 18;
        double bottom = Height - 10 - labelH - (XAxisLabel is null ? 0 : 18);
        if (bottom - top < 40) throw new InvalidOperationException("Chart is too small for its title, legend and labels.");

        double SY(double v) => bottom - (v - scale.Min) / (scale.Max - scale.Min) * (bottom - top);

        w.BeginGroup("grid", new SvgStyle { Stroke = GridColor, StrokeWidth = 1 });
        foreach (double t in scale.Ticks) w.Line(left, Math.Round(SY(t)) + 0.5, right, Math.Round(SY(t)) + 0.5);
        w.EndGroup();
        w.BeginGroup("y-ticks", SvgStyle.Text(TickFont, TextSecondary, "end"));
        foreach (double t in scale.Ticks) w.Text(left - 8, SY(t), fy(t), null, 0, "middle");
        w.EndGroup();

        int nSer = Math.Max(1, Series.Count);
        const double gap = 2;
        double barW = Math.Min(MaxBarWidth, (band * 0.75 - gap * (nSer - 1)) / nSer);
        barW = Math.Max(1, barW);
        double groupW = barW * nSer + gap * (nSer - 1);
        double zero = SY(0);

        w.BeginGroup("bars");
        for (int c = 0; c < Categories.Count; c++)
        {
            double gx = left + band * c + (band - groupW) / 2;
            for (int s = 0; s < Series.Count; s++)
            {
                double v = Series[s].Values[c];
                if (!double.IsFinite(v)) continue;
                string color = SeriesColor(s, Series[s].Color);
                double x = gx + s * (barW + gap);
                double yv = SY(v);
                w.Path(BarPath(x, barW, zero, yv), new SvgStyle { Fill = color, Stroke = "none" },
                    $"{Categories[c]} · {Series[s].Name}: {Fmt(v)}");
                if (ShowValues)
                {
                    bool up = v >= 0;
                    w.Text(x + barW / 2, up ? yv - 4 : yv + 4, YTickFormat?.Invoke(v) ?? v.ToString("#,0.##", System.Globalization.CultureInfo.InvariantCulture), SvgStyle.Text(TickFont, TextPrimary, "middle"), 0, up ? null : "hanging");
                }
            }
        }
        w.EndGroup();
        w.Line(left, Math.Round(zero) + 0.5, right, Math.Round(zero) + 0.5, new SvgStyle { Stroke = AxisColor, StrokeWidth = 1 });

        w.BeginGroup("x-labels", SvgStyle.Text(TickFont, TextSecondary, rotate ? "end" : "middle"));
        for (int c = 0; c < Categories.Count; c++)
        {
            double cx = left + band * (c + 0.5);
            if (rotate) w.Text(cx, bottom + 10, Categories[c], null, -35, "middle");
            else w.Text(cx, bottom + 8, Categories[c], null, 0, "hanging");
        }
        w.EndGroup();
        WriteYAxisLabel(w, top, bottom);
        WriteXAxisLabel(w, left, right);
        return w.Finish();
    }

    /// <summary>Bar outline with a 4 px rounded data end and a square baseline end.</summary>
    private static string BarPath(double x, double width, double baseY, double valueY)
    {
        double h = Math.Abs(baseY - valueY);
        double r = Math.Min(4, Math.Min(width / 2, h));
        bool up = valueY < baseY;
        var sb = new StringBuilder();
        string N(double v) => SvgWriter.Num(v);
        if (up)
        {
            sb.Append('M').Append(N(x)).Append(',').Append(N(baseY))
              .Append('V').Append(N(valueY + r))
              .Append('Q').Append(N(x)).Append(',').Append(N(valueY)).Append(' ').Append(N(x + r)).Append(',').Append(N(valueY))
              .Append('H').Append(N(x + width - r))
              .Append('Q').Append(N(x + width)).Append(',').Append(N(valueY)).Append(' ').Append(N(x + width)).Append(',').Append(N(valueY + r))
              .Append('V').Append(N(baseY)).Append('Z');
        }
        else
        {
            sb.Append('M').Append(N(x)).Append(',').Append(N(baseY))
              .Append('V').Append(N(valueY - r))
              .Append('Q').Append(N(x)).Append(',').Append(N(valueY)).Append(' ').Append(N(x + r)).Append(',').Append(N(valueY))
              .Append('H').Append(N(x + width - r))
              .Append('Q').Append(N(x + width)).Append(',').Append(N(valueY)).Append(' ').Append(N(x + width)).Append(',').Append(N(valueY - r))
              .Append('V').Append(N(baseY)).Append('Z');
        }
        return sb.ToString();
    }
}
