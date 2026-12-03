using System.Globalization;
using System.Text;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Visualization.Charts;

/// <summary>
/// Heat map and/or contour plot of a scalar field on a regular grid, rendered to SVG with axes,
/// a colour bar and labelled levels. The heat map is embedded as a PNG data URI; contour lines are
/// vector paths. Typical uses: settlement, pressure, depth, temperature or stress fields.
/// </summary>
/// <example>
/// <code>
/// var plot = new ContourPlot(values, cols, rows, new BoundingBox2(new(0, 0), new(100, 60)))
/// { Title = "Ground settlement", ValueLabel = "mm", Map = ColorMap.Turbo };
/// plot.Save("settlement.svg");
/// </code>
/// </example>
public sealed class ContourPlot : ChartBase
{
    private readonly double[] _values;

    /// <summary>Creates a plot.</summary>
    /// <param name="values">Row-major grid values; row 0 at <paramref name="extent"/>.Min.Y (bottom). NaN = no data.</param>
    /// <param name="columns">Number of grid columns (≥ 2).</param>
    /// <param name="rows">Number of grid rows (≥ 2).</param>
    /// <param name="extent">World rectangle spanned by the first and last grid nodes (e.g. metres).</param>
    public ContourPlot(IReadOnlyList<double> values, int columns, int rows, BoundingBox2 extent)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (columns < 2 || rows < 2) throw new ArgumentException("A contour grid needs at least 2×2 nodes.");
        if (values.Count != columns * rows) throw new ArgumentException($"Expected {columns}×{rows} values, got {values.Count}.", nameof(values));
        if (extent.IsEmpty || extent.Width <= 0 || extent.Height <= 0) throw new ArgumentException("Extent must have positive width and height.", nameof(extent));
        _values = [.. values];
        Columns = columns;
        Rows = rows;
        Extent = extent;
        Height = 480;
    }

    /// <summary>Creates a plot by sampling a function f(x, y) on a grid.</summary>
    public static ContourPlot FromFunction(Func<double, double, double> f, BoundingBox2 extent, int columns = 80, int rows = 60)
    {
        var v = new double[columns * rows];
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < columns; i++)
                v[j * columns + i] = f(extent.Min.X + i * extent.Width / (columns - 1), extent.Min.Y + j * extent.Height / (rows - 1));
        return new ContourPlot(v, columns, rows, extent);
    }

    public int Columns { get; }
    public int Rows { get; }
    public BoundingBox2 Extent { get; }

    public ColorMap Map { get; set; } = ColorMap.Viridis;

    /// <summary>Lower colour limit; data minimum when null.</summary>
    public double? Min { get; set; }

    /// <summary>Upper colour limit; data maximum when null.</summary>
    public double? Max { get; set; }

    /// <summary>Explicit contour levels; nice levels from <see cref="LevelCount"/> when null.</summary>
    public IReadOnlyList<double>? Levels { get; set; }

    /// <summary>Approximate number of automatic contour levels.</summary>
    public int LevelCount { get; set; } = 10;

    public bool ShowHeatmap { get; set; } = true;
    public bool ShowContours { get; set; } = true;
    public bool ShowColorBar { get; set; } = true;

    /// <summary>Label contour lines with their level.</summary>
    public bool LabelContours { get; set; } = true;

    /// <summary>Colour-bar title (unit of the field), e.g. "mm" or "kPa".</summary>
    public string? ValueLabel { get; set; }

    /// <summary>Keep one world unit the same length on both axes (plans, maps).</summary>
    public bool EqualAspect { get; set; } = true;

    /// <summary>Optional outlines (e.g. building footprints) drawn over the field.</summary>
    public List<Polygon2> Overlays { get; } = [];

    /// <inheritdoc />
    public override string ToSvg()
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (double v in _values)
            if (double.IsFinite(v)) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
        if (lo > hi) { lo = 0; hi = 1; }
        double vmin = Min ?? lo, vmax = Max ?? hi;
        if (vmax <= vmin) vmax = vmin + 1;
        var levels = Levels ?? Contours.NiceLevels(vmin, vmax, LevelCount);

        var xs = NiceScale.Create(Extent.Min.X, Extent.Max.X, 8);
        var ys = NiceScale.Create(Extent.Min.Y, Extent.Max.Y, 6);
        Func<double, string> fx = XTickFormat ?? xs.Format;
        Func<double, string> fy = YTickFormat ?? ys.Format;

        var w = new SvgWriter(Width, Height, Background, Title);
        double yTickW = 0;
        foreach (double t in ys.Ticks) yTickW = Math.Max(yTickW, TextWidth(fy(t), TickFont));
        double left = 12 + (YAxisLabel is null ? 0 : 20) + yTickW + 8;
        double barSpace = ShowColorBar ? 16 + 14 + 8 + Math.Max(TextWidth(FormatLevel(vmax, levels), TickFont), TextWidth(FormatLevel(vmin, levels), TickFont)) + 12 : 0;
        double right = Width - 16 - barSpace;
        double top = WriteHeader(w, 12) + (ValueLabel is not null && ShowColorBar ? 14 : 4);
        double bottom = Height - 28 - (XAxisLabel is null ? 0 : 18);
        if (bottom - top < 40 || right - left < 40) throw new InvalidOperationException("Plot is too small for its title and labels.");

        double sx = (right - left) / Extent.Width, sy = (bottom - top) / Extent.Height;
        if (EqualAspect)
        {
            double s = Math.Min(sx, sy);
            double pw = Extent.Width * s, ph = Extent.Height * s;
            double cx = (left + right) / 2, cy = (top + bottom) / 2;
            left = cx - pw / 2; right = cx + pw / 2; top = cy - ph / 2; bottom = cy + ph / 2;
            sx = sy = s;
        }
        double SX(double x) => left + (x - Extent.Min.X) * sx;
        double SY(double y) => bottom - (y - Extent.Min.Y) * sy;

        w.ClipRect("field-clip", left, top, right - left, bottom - top);
        w.BeginGroup("field", clipPathId: "field-clip");
        if (ShowHeatmap)
        {
            // Image rows top-down; each pixel centred on a grid node, so extend half a cell beyond the nodes.
            var flipped = new double[_values.Length];
            for (int j = 0; j < Rows; j++)
                Array.Copy(_values, j * Columns, flipped, (Rows - 1 - j) * Columns, Columns);
            var img = RasterImage.FromGrid(flipped, Columns, Rows, Map, vmin, vmax);
            double dx = Extent.Width / (Columns - 1) * sx, dy = Extent.Height / (Rows - 1) * sy;
            w.Image(left - dx / 2, top - dy / 2, (right - left) + dx, (bottom - top) + dy, img.ToPngDataUri());
        }
        else
        {
            w.Rect(left, top, right - left, bottom - top, new SvgStyle { Fill = "#fafafa", Stroke = "none" });
        }

        if (ShowContours && levels.Count > 0)
        {
            string lineColor = ShowHeatmap ? "#ffffff" : TextPrimary;
            w.BeginGroup("contours", new SvgStyle { Stroke = lineColor, StrokeWidth = 1, Fill = "none", StrokeOpacity = ShowHeatmap ? 0.75 : 0.9, LineJoin = "round" });
            var labelStyle = SvgStyle.Text(9.5, ShowHeatmap ? "#ffffff" : TextPrimary, "middle");
            for (int li = 0; li < levels.Count; li++)
            {
                double level = levels[li];
                var lines = Contours.Isolines(_values, Columns, Rows, level, Extent);
                bool major = li % 2 == 0;
                foreach (var line in lines)
                {
                    if (line.Points.Count < 2) continue;
                    var d = new StringBuilder();
                    for (int k = 0; k < line.Points.Count; k++)
                    {
                        var p = line.Points[k];
                        d.Append(k == 0 ? 'M' : 'L').Append(SvgWriter.Num(SX(p.X))).Append(',').Append(SvgWriter.Num(SY(p.Y)));
                    }
                    if (line.IsClosed) d.Append('Z');
                    w.Path(d.ToString(), major ? new SvgStyle { StrokeWidth = 1.25 } : new SvgStyle { StrokeWidth = 0.75 }, FormatLevel(level, levels));
                    if (LabelContours && major && line.Points.Count >= 8)
                    {
                        // Label where the line is farthest from the plot border so text is not clipped.
                        int best = line.Points.Count / 2;
                        double bestD = -1;
                        for (int k = 0; k < line.Points.Count - 1; k++)
                        {
                            var q = line.Points[k];
                            double dd = Math.Min(Math.Min(q.X - Extent.Min.X, Extent.Max.X - q.X) * sx, Math.Min(q.Y - Extent.Min.Y, Extent.Max.Y - q.Y) * sy);
                            if (dd > bestD) { bestD = dd; best = k; }
                        }
                        if (bestD < 12) continue;
                        var mid = line.Points[best];
                        var nxt = line.Points[best + 1];
                        double ang = Math.Atan2(-(SY(nxt.Y) - SY(mid.Y)), SX(nxt.X) - SX(mid.X)) * 180 / Math.PI;
                        ang = -ang;
                        if (ang > 90) ang -= 180; else if (ang < -90) ang += 180;
                        w.Text(SX(mid.X), SY(mid.Y) - 2, FormatLevel(level, levels), labelStyle, ang);
                    }
                }
            }
            w.EndGroup();
        }

        if (Overlays.Count > 0)
        {
            w.BeginGroup("overlays", new SvgStyle { Stroke = TextPrimary, StrokeWidth = 1.5, Fill = "none" });
            foreach (var poly in Overlays)
            {
                var d = new StringBuilder();
                AppendRing(d, poly.Outer);
                foreach (var h in poly.Holes) AppendRing(d, h);
                w.Path(d.ToString(), evenOdd: true);
            }
            w.EndGroup();
        }
        w.EndGroup();
        w.Rect(left, top, right - left, bottom - top, new SvgStyle { Fill = "none", Stroke = AxisColor, StrokeWidth = 1 });

        w.BeginGroup("y-ticks", SvgStyle.Text(TickFont, TextSecondary, "end"));
        foreach (double t in ys.Ticks)
        {
            if (t < Extent.Min.Y - 1e-9 || t > Extent.Max.Y + 1e-9) continue;
            w.Line(left - 4, SY(t), left, SY(t), new SvgStyle { Stroke = AxisColor });
            w.Text(left - 8, SY(t), fy(t), null, 0, "middle");
        }
        w.EndGroup();
        w.BeginGroup("x-ticks", SvgStyle.Text(TickFont, TextSecondary, "middle"));
        foreach (double t in xs.Ticks)
        {
            if (t < Extent.Min.X - 1e-9 || t > Extent.Max.X + 1e-9) continue;
            w.Line(SX(t), bottom, SX(t), bottom + 4, new SvgStyle { Stroke = AxisColor });
            w.Text(SX(t), bottom + 8, fx(t), null, 0, "hanging");
        }
        w.EndGroup();
        WriteYAxisLabel(w, top, bottom);
        WriteXAxisLabel(w, left, right);

        if (ShowColorBar) WriteColorBar(w, right + 16, top, bottom, vmin, vmax, levels);
        return w.Finish();

        void AppendRing(StringBuilder d, IReadOnlyList<Vec2> ring)
        {
            for (int k = 0; k < ring.Count; k++)
                d.Append(k == 0 ? 'M' : 'L').Append(SvgWriter.Num(SX(ring[k].X))).Append(',').Append(SvgWriter.Num(SY(ring[k].Y)));
            d.Append('Z');
        }
    }

    private void WriteColorBar(SvgWriter w, double x, double top, double bottom, double vmin, double vmax, IReadOnlyList<double> levels)
    {
        const double barW = 14;
        var defs = new StringBuilder("<defs><linearGradient id=\"colorbar\" x1=\"0\" y1=\"1\" x2=\"0\" y2=\"0\">");
        foreach (var stop in Map.Stops)
            defs.Append("<stop offset=\"").Append(stop.Position.ToString("0.####", CultureInfo.InvariantCulture))
                .Append("\" stop-color=\"").Append(stop.Color.ToHex()).Append("\"/>");
        defs.Append("</linearGradient></defs>\n");
        w.Raw(defs.ToString());
        w.BeginGroup("colorbar");
        if (ValueLabel is not null) w.Text(x, top - 8, ValueLabel, SvgStyle.Text(TickFont, TextSecondary, "start"));
        w.Rect(x, top, barW, bottom - top, new SvgStyle { Fill = "url(#colorbar)", Stroke = AxisColor, StrokeWidth = 0.5 });
        IReadOnlyList<double> ticks = levels.Count is > 0 and <= 12 ? [vmin, .. levels, vmax] : NiceScale.Create(vmin, vmax, 6).Ticks;
        double lastY = double.NaN;
        foreach (double t in ticks.OrderByDescending(v => v))
        {
            if (t < vmin - 1e-12 || t > vmax + 1e-12) continue;
            double y = bottom - (t - vmin) / (vmax - vmin) * (bottom - top);
            if (!double.IsNaN(lastY) && Math.Abs(y - lastY) < 12) continue;
            lastY = y;
            w.Line(x + barW, y, x + barW + 4, y, new SvgStyle { Stroke = AxisColor });
            w.Text(x + barW + 7, y, FormatLevel(t, levels), SvgStyle.Text(TickFont, TextSecondary, "start"), 0, "middle");
        }
        w.EndGroup();
    }

    private static string FormatLevel(double v, IReadOnlyList<double> levels)
    {
        double step = levels.Count >= 2 ? Math.Abs(levels[1] - levels[0]) : Math.Abs(v) / 10;
        int dec = step > 0 ? Math.Clamp(-(int)Math.Floor(Math.Log10(step) + 1e-9), 0, 6) : 2;
        return v.ToString("N" + dec, CultureInfo.InvariantCulture);
    }
}
