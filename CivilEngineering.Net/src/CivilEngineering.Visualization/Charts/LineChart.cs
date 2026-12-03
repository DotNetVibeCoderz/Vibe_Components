using System.Text;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Visualization.Charts;

/// <summary>A line-chart series.</summary>
/// <param name="Name">Legend name.</param>
/// <param name="Points">Data points (x, y) in data units; NaN y values break the line.</param>
/// <param name="Color">Explicit colour, or null for the next categorical slot.</param>
/// <param name="Dashed">Dashed stroke (secondary encoding, e.g. "limit" or "design" curves).</param>
/// <param name="ShowMarkers">Draw a marker at every point.</param>
public sealed record LineSeries(string Name, IReadOnlyList<Vec2> Points, Rgba? Color = null, bool Dashed = false, bool ShowMarkers = false);

/// <summary>A horizontal reference line (e.g. an allowable limit) with a label.</summary>
public sealed record ReferenceLine(double Value, string Label);

/// <summary>
/// Multi-series line chart rendered to SVG: nice-number axes and ticks, hairline grid, legend
/// (two or more series) plus direct end labels for up to four series, optional reference lines,
/// and hover tooltips (<c>&lt;title&gt;</c>) on lines and markers.
/// </summary>
/// <example>
/// <code>
/// var chart = new LineChart { Title = "Bending moment", XAxisLabel = "x (m)", YAxisLabel = "M (kN·m)" };
/// chart.AddSeries("Dead load", xs, m1).AddSeries("Live load", xs, m2);
/// File.WriteAllText("moment.svg", chart.ToSvg());
/// </code>
/// </example>
public sealed class LineChart : ChartBase
{
    public List<LineSeries> Series { get; } = [];
    public List<ReferenceLine> ReferenceLines { get; } = [];

    public double? XMin { get; set; }
    public double? XMax { get; set; }
    public double? YMin { get; set; }
    public double? YMax { get; set; }

    /// <summary>Extend the Y range to include zero.</summary>
    public bool YIncludesZero { get; set; }

    /// <summary>Label line ends with series names when there are at most four series.</summary>
    public bool ShowEndLabels { get; set; } = true;

    /// <summary>Adds a series from parallel x and y sequences.</summary>
    /// <exception cref="ArgumentException">Lengths differ.</exception>
    public LineChart AddSeries(string name, IEnumerable<double> x, IEnumerable<double> y, Rgba? color = null, bool dashed = false, bool markers = false)
    {
        double[] xs = [.. x], ys = [.. y];
        if (xs.Length != ys.Length) throw new ArgumentException($"x has {xs.Length} values but y has {ys.Length}.");
        var pts = new Vec2[xs.Length];
        for (int i = 0; i < xs.Length; i++) pts[i] = new Vec2(xs[i], ys[i]);
        Series.Add(new LineSeries(name, pts, color, dashed, markers));
        return this;
    }

    /// <summary>Adds a series from points.</summary>
    public LineChart AddSeries(string name, IEnumerable<Vec2> points, Rgba? color = null, bool dashed = false, bool markers = false)
    {
        Series.Add(new LineSeries(name, [.. points], color, dashed, markers));
        return this;
    }

    /// <summary>Adds a horizontal reference line.</summary>
    public LineChart AddReferenceLine(double y, string label)
    {
        ReferenceLines.Add(new ReferenceLine(y, label));
        return this;
    }

    /// <inheritdoc />
    public override string ToSvg()
    {
        double xLo = double.PositiveInfinity, xHi = double.NegativeInfinity, yLo = double.PositiveInfinity, yHi = double.NegativeInfinity;
        foreach (var s in Series)
            foreach (var p in s.Points)
            {
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
                xLo = Math.Min(xLo, p.X); xHi = Math.Max(xHi, p.X);
                yLo = Math.Min(yLo, p.Y); yHi = Math.Max(yHi, p.Y);
            }
        foreach (var r in ReferenceLines) { yLo = Math.Min(yLo, r.Value); yHi = Math.Max(yHi, r.Value); }
        if (xLo > xHi) { xLo = 0; xHi = 1; }
        if (yLo > yHi) { yLo = 0; yHi = 1; }
        if (YIncludesZero) { yLo = Math.Min(yLo, 0); yHi = Math.Max(yHi, 0); }
        var xs = NiceScale.Create(XMin ?? xLo, XMax ?? xHi, 8);
        var ys = NiceScale.Create(YMin ?? yLo, YMax ?? yHi, 6);
        double x0 = XMin ?? xs.Min, x1 = XMax ?? xs.Max;
        double y0 = YMin ?? ys.Min, y1 = YMax ?? ys.Max;
        Func<double, string> fx = XTickFormat ?? xs.Format;
        Func<double, string> fy = YTickFormat ?? ys.Format;

        var w = new SvgWriter(Width, Height, Background, Title);
        double yTickW = 0;
        foreach (double t in ys.Ticks) yTickW = Math.Max(yTickW, TextWidth(fy(t), TickFont));
        double left = 12 + (YAxisLabel is null ? 0 : 20) + yTickW + 8;
        bool endLabels = ShowEndLabels && Series.Count is > 1 and <= 4;
        double endW = 0;
        if (endLabels) foreach (var s in Series) endW = Math.Max(endW, TextWidth(s.Name, LabelFont));
        double right = Width - 16 - (endLabels ? endW + 10 : 0);
        double top = WriteHeader(w, 12);
        if (Series.Count >= 2)
        {
            var items = Series.Select((s, i) => (s.Name, SeriesColor(i, s.Color), s.Dashed, true)).ToList();
            top += WriteLegend(w, left, top - 4, right - left, items);
        }
        top += 6;
        double bottom = Height - 28 - (XAxisLabel is null ? 0 : 18);
        if (bottom - top < 40) throw new InvalidOperationException("Chart is too small for its title, legend and labels.");

        double SX(double v) => left + (v - x0) / (x1 - x0) * (right - left);
        double SY(double v) => bottom - (v - y0) / (y1 - y0) * (bottom - top);

        // Grid and ticks.
        w.BeginGroup("grid", new SvgStyle { Stroke = GridColor, StrokeWidth = 1 });
        foreach (double t in ys.Ticks)
        {
            if (t < y0 - 1e-12 || t > y1 + 1e-12) continue;
            double y = Math.Round(SY(t)) + 0.5;
            w.Line(left, y, right, y);
        }
        w.EndGroup();
        w.BeginGroup("y-ticks", SvgStyle.Text(TickFont, TextSecondary, "end"));
        foreach (double t in ys.Ticks)
            if (t >= y0 - 1e-12 && t <= y1 + 1e-12) w.Text(left - 8, SY(t), fy(t), null, 0, "middle");
        w.EndGroup();
        w.BeginGroup("x-ticks", SvgStyle.Text(TickFont, TextSecondary, "middle"));
        foreach (double t in xs.Ticks)
        {
            if (t < x0 - 1e-12 || t > x1 + 1e-12) continue;
            double x = SX(t);
            w.Line(x, bottom, x, bottom + 4, new SvgStyle { Stroke = AxisColor, StrokeWidth = 1 });
            w.Text(x, bottom + 8, fx(t), null, 0, "hanging");
        }
        w.EndGroup();
        // Baseline at y = 0 when visible, else at the bottom.
        double baseY = y0 <= 0 && y1 >= 0 ? SY(0) : bottom;
        w.Line(left, Math.Round(baseY) + 0.5, right, Math.Round(baseY) + 0.5, new SvgStyle { Stroke = AxisColor, StrokeWidth = 1 });
        WriteYAxisLabel(w, top, bottom);
        WriteXAxisLabel(w, left, right);

        // Reference lines.
        foreach (var r in ReferenceLines)
        {
            double y = SY(r.Value);
            w.Line(left, y, right, y, new SvgStyle { Stroke = "#8a8a8a", StrokeWidth = 1, Dash = "6 4" });
            w.Text(right - 4, y - 4, r.Label, SvgStyle.Text(TickFont, TextSecondary, "end"));
        }

        // Series.
        w.ClipRect("plot-clip", left, top - 6, right - left + 6, bottom - top + 12);
        w.BeginGroup("series", clipPathId: "plot-clip");
        var ends = new List<(double Y, string Name, string Color)>();
        for (int i = 0; i < Series.Count; i++)
        {
            var s = Series[i];
            string color = SeriesColor(i, s.Color);
            var d = new StringBuilder();
            bool pen = false;
            Vec2? last = null;
            foreach (var p in s.Points)
            {
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) { pen = false; continue; }
                d.Append(pen ? 'L' : 'M').Append(SvgWriter.Num(SX(p.X))).Append(',').Append(SvgWriter.Num(SY(p.Y)));
                pen = true;
                last = p;
            }
            if (d.Length == 0) continue;
            w.Path(d.ToString(), new SvgStyle { Stroke = color, StrokeWidth = 2, Fill = "none", LineCap = "round", LineJoin = "round", Dash = s.Dashed ? "6 4" : null }, s.Name);
            if (s.ShowMarkers)
                foreach (var p in s.Points)
                    if (double.IsFinite(p.X) && double.IsFinite(p.Y))
                        w.Circle(SX(p.X), SY(p.Y), 4, new SvgStyle { Fill = color, Stroke = Background, StrokeWidth = 2 }, $"{s.Name}: ({Fmt(p.X)}, {Fmt(p.Y)})");
            if (last is { } e)
            {
                w.Circle(SX(e.X), SY(e.Y), 4, new SvgStyle { Fill = color, Stroke = Background, StrokeWidth = 2 }, $"{s.Name}: ({Fmt(e.X)}, {Fmt(e.Y)})");
                ends.Add((SY(e.Y), s.Name, color));
            }
        }
        w.EndGroup();

        if (endLabels && ends.Count > 0)
        {
            // Sort by y and push apart so labels never overlap (14 px minimum spacing).
            ends.Sort((a, b) => a.Y.CompareTo(b.Y));
            var ys2 = ends.Select(e => e.Y).ToArray();
            for (int k = 1; k < ys2.Length; k++) ys2[k] = Math.Max(ys2[k], ys2[k - 1] + 14);
            double overflow = ys2[^1] - bottom;
            if (overflow > 0) for (int k = 0; k < ys2.Length; k++) ys2[k] -= overflow;
            w.BeginGroup("end-labels", SvgStyle.Text(LabelFont, TextPrimary, "start"));
            for (int k = 0; k < ends.Count; k++) w.Text(right + 10, ys2[k], ends[k].Name, null, 0, "middle");
            w.EndGroup();
        }
        return w.Finish();
    }
}
