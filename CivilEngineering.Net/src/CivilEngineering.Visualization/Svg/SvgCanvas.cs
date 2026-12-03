using System.Globalization;
using System.Text;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Visualization.Svg;

/// <summary>
/// Retained drawing group in world coordinates (metres, y up). Elements are kept until
/// <see cref="SvgCanvas.ToSvg"/> computes the world → screen transform, which lets the canvas
/// auto-fit everything drawn. Stroke widths, font sizes, marker radii and offsets are in pixels.
/// </summary>
public class SvgGroup
{
    internal readonly List<object> Items = [];

    internal SvgGroup(string name, SvgStyle? style)
    {
        Name = name;
        Style = style;
    }

    /// <summary>Group name, written as the SVG <c>id</c> (layers) for downstream styling.</summary>
    public string Name { get; }

    /// <summary>Style inherited by all elements of the group.</summary>
    public SvgStyle? Style { get; set; }

    /// <summary>Hidden groups are not rendered.</summary>
    public bool Visible { get; set; } = true;

    /// <summary>Creates (or returns the existing) nested layer with the given name.</summary>
    public SvgGroup Layer(string name, SvgStyle? style = null)
    {
        foreach (var item in Items)
            if (item is SvgGroup g && g.Name == name)
            {
                if (style is not null) g.Style = style;
                return g;
            }
        var layer = new SvgGroup(name, style);
        Items.Add(layer);
        return layer;
    }

    /// <summary>Nested layers in drawing order.</summary>
    public IEnumerable<SvgGroup> Layers => Items.OfType<SvgGroup>();

    /// <summary>Line segment between two world points.</summary>
    public SvgGroup Line(Vec2 a, Vec2 b, SvgStyle? style = null) => AddItem(new LineEl(a, b, style));

    /// <summary>Open or closed polyline through world points.</summary>
    /// <exception cref="ArgumentException">Fewer than two points.</exception>
    public SvgGroup Polyline(IEnumerable<Vec2> points, bool closed = false, SvgStyle? style = null)
    {
        Vec2[] p = [.. points];
        if (p.Length < 2) throw new ArgumentException("A polyline needs at least two points.", nameof(points));
        return AddItem(new PolyEl(p, closed, style));
    }

    /// <summary>Polyline from a 3D polyline projected to plan (XY).</summary>
    public SvgGroup Polyline(Polyline3 polyline, SvgStyle? style = null) =>
        Polyline(polyline.Points.Select(p => p.XY), polyline.IsClosed, style);

    /// <summary>Filled polygon with holes (even-odd fill).</summary>
    public SvgGroup Polygon(Polygon2 polygon, SvgStyle? style = null) => AddItem(new PolygonEl(polygon, style));

    /// <summary>Filled simple polygon through world points.</summary>
    public SvgGroup Polygon(IEnumerable<Vec2> ring, SvgStyle? style = null) => AddItem(new PolygonEl(new Polygon2(ring), style));

    /// <summary>Axis-aligned rectangle in world units.</summary>
    public SvgGroup Rectangle(BoundingBox2 box, SvgStyle? style = null) =>
        Polygon([box.Min, new Vec2(box.Max.X, box.Min.Y), box.Max, new Vec2(box.Min.X, box.Max.Y)], style);

    /// <summary>Circle with a radius in world units (metres).</summary>
    public SvgGroup Circle(Vec2 center, double radius, SvgStyle? style = null) => AddItem(new CircleEl(center, radius, false, style));

    /// <summary>Point marker: circle with a fixed radius in pixels.</summary>
    public SvgGroup Marker(Vec2 center, double radiusPx = 3, SvgStyle? style = null) => AddItem(new CircleEl(center, radiusPx, true, style));

    /// <summary>Circular arc in world units; angles in radians, counter-clockwise from +X, sweep may be negative.</summary>
    public SvgGroup Arc(Vec2 center, double radius, double startAngle, double sweepAngle, SvgStyle? style = null)
    {
        int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweepAngle) / (Math.PI / 36)) + 1);
        var pts = new Vec2[n];
        for (int i = 0; i < n; i++)
        {
            double a = startAngle + sweepAngle * i / (n - 1);
            pts[i] = center + new Vec2(Math.Cos(a), Math.Sin(a)) * radius;
        }
        return AddItem(new PolyEl(pts, false, style));
    }

    /// <summary>Text anchored at a world point.</summary>
    /// <param name="at">Anchor point (world).</param>
    /// <param name="text">Text.</param>
    /// <param name="style">Font size, colour and anchor ("start", "middle", "end").</param>
    /// <param name="rotationDegrees">Rotation counter-clockwise in world terms (degrees).</param>
    /// <param name="offsetPx">Screen offset in pixels (x right, y down).</param>
    /// <param name="baseline">"middle", "hanging" or null for the alphabetic baseline.</param>
    public SvgGroup Text(Vec2 at, string text, SvgStyle? style = null, double rotationDegrees = 0, Vec2 offsetPx = default, string? baseline = "middle") =>
        AddItem(new TextEl(at, text ?? string.Empty, style, rotationDegrees, offsetPx, baseline));

    /// <summary>Arrow from <paramref name="from"/> to <paramref name="to"/> with a filled head of the given pixel length.</summary>
    public SvgGroup Arrow(Vec2 from, Vec2 to, double headPx = 10, SvgStyle? style = null) => AddItem(new ArrowEl(from, to, headPx, style));

    /// <summary>
    /// Aligned linear dimension between two world points: extension lines, dimension line with
    /// architectural ticks, and a label centred above the line.
    /// </summary>
    /// <param name="a">First measured point.</param>
    /// <param name="b">Second measured point.</param>
    /// <param name="offsetPx">Distance of the dimension line from the measured points in pixels; positive is to the left of a→b.</param>
    /// <param name="label">Label; the formatted distance (<see cref="SvgCanvas.DimensionFormat"/>) when null.</param>
    /// <param name="style">Line and text style.</param>
    public SvgGroup Dimension(Vec2 a, Vec2 b, double offsetPx = 20, string? label = null, SvgStyle? style = null) =>
        AddItem(new DimensionEl(a, b, offsetPx, label, style));

    /// <summary>Embedded raster (PNG data URI) covering a world-space rectangle.</summary>
    public SvgGroup Image(BoundingBox2 extent, string href, bool pixelated = false, double opacity = 1) =>
        AddItem(new ImageEl(extent, href, pixelated, opacity));

    private SvgGroup AddItem(object item)
    {
        Items.Add(item);
        return this;
    }

    internal sealed record LineEl(Vec2 A, Vec2 B, SvgStyle? Style);
    internal sealed record PolyEl(Vec2[] Points, bool Closed, SvgStyle? Style);
    internal sealed record PolygonEl(Polygon2 Polygon, SvgStyle? Style);
    internal sealed record CircleEl(Vec2 Center, double Radius, bool RadiusInPixels, SvgStyle? Style);
    internal sealed record TextEl(Vec2 At, string Text, SvgStyle? Style, double Rotation, Vec2 Offset, string? Baseline);
    internal sealed record ArrowEl(Vec2 From, Vec2 To, double Head, SvgStyle? Style);
    internal sealed record DimensionEl(Vec2 A, Vec2 B, double Offset, string? Label, SvgStyle? Style);
    internal sealed record ImageEl(BoundingBox2 Extent, string Href, bool Pixelated, double Opacity);
}

/// <summary>
/// SVG drawing canvas in world coordinates with automatic fit. Draw in metres (y up), organise
/// with <see cref="SvgGroup.Layer"/>, then call <see cref="ToSvg"/>: the drawing is scaled
/// uniformly to fit <see cref="Width"/> × <see cref="Height"/> minus <see cref="Margin"/>, or to
/// <see cref="ViewWindow"/> when set.
/// </summary>
/// <example>
/// <code>
/// var c = new SvgCanvas(800, 600) { Title = "Plan" };
/// c.Layer("walls", SvgStyle.Filled("#d0d0d0", "#333")).Polygon(Polygon2.Rectangle(10, 6));
/// c.Dimension(new(0, 0), new(10, 0), -24);
/// File.WriteAllText("plan.svg", c.ToSvg());
/// </code>
/// </example>
public sealed class SvgCanvas : SvgGroup
{
    /// <summary>Creates a canvas of the given pixel size.</summary>
    public SvgCanvas(double width = 800, double height = 600) : base("canvas", null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        Style = new SvgStyle { Stroke = "#191919", StrokeWidth = 1, Fill = "none", LineCap = "round", LineJoin = "round", FontSize = 12 };
    }

    public double Width { get; }
    public double Height { get; }

    /// <summary>Padding around the fitted drawing in pixels.</summary>
    public double Margin { get; set; } = 24;

    /// <summary>Background colour (CSS); null for transparent.</summary>
    public string? Background { get; set; } = "#ffffff";

    /// <summary>Accessible title written as <c>&lt;title&gt;</c> and drawn as a heading when <see cref="ShowTitle"/> is set.</summary>
    public string? Title { get; set; }

    /// <summary>Draws <see cref="Title"/> at the top-left.</summary>
    public bool ShowTitle { get; set; }

    /// <summary>Fixed world window to display; null to auto-fit all elements.</summary>
    public BoundingBox2? ViewWindow { get; set; }

    /// <summary>Formats dimension values (world units). Default: two decimals.</summary>
    public Func<double, string> DimensionFormat { get; set; } = d => d.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Optional scale bar drawn at the bottom-left, labelled in metres.</summary>
    public bool ShowScaleBar { get; set; }

    private double _scale = 1, _tx, _ty;

    /// <summary>Pixels per world unit of the last render (or of the current fit).</summary>
    public double Scale { get { ComputeTransform(); return _scale; } }

    /// <summary>World → screen pixel position for the current fit.</summary>
    public Vec2 WorldToScreen(Vec2 p)
    {
        ComputeTransform();
        return Map(p);
    }

    /// <summary>World extent of everything drawn (text anchors and circles included).</summary>
    public BoundingBox2 ContentBounds()
    {
        var box = BoundingBox2.Empty;
        Accumulate(this, ref box);
        return box;
    }

    /// <summary>Renders the SVG document.</summary>
    public string ToSvg()
    {
        ComputeTransform();
        var w = new SvgWriter(Width, Height, Background, Title);
        if (ShowTitle && Title is not null)
            w.Text(Margin, Margin * 0.5 + 10, Title, SvgStyle.Text(16, "#191919", "start", "600"));
        Render(w, this, isRoot: true);
        if (ShowScaleBar) DrawScaleBar(w);
        return w.Finish();
    }

    /// <summary>Writes <see cref="ToSvg"/> to a file.</summary>
    public void Save(string path) => File.WriteAllText(path, ToSvg(), Encoding.UTF8);

    private void ComputeTransform()
    {
        var box = ViewWindow ?? ContentBounds();
        if (box.IsEmpty) box = new BoundingBox2(Vec2.Zero, new Vec2(1, 1));
        double top = ShowTitle && Title is not null ? 28 : 0;
        double bottom = ShowScaleBar ? 28 : 0;
        double availW = Math.Max(1, Width - 2 * Margin);
        double availH = Math.Max(1, Height - 2 * Margin - top - bottom);
        double w = Math.Max(box.Width, 1e-9), h = Math.Max(box.Height, 1e-9);
        if (box.Width <= 1e-9 && box.Height <= 1e-9) { w = 1; h = 1; }
        else if (box.Width <= 1e-9) w = h;
        else if (box.Height <= 1e-9) h = w;
        _scale = Math.Min(availW / w, availH / h);
        var c = box.Center;
        _tx = Width / 2 - c.X * _scale;
        _ty = Margin + top + availH / 2 + c.Y * _scale;
    }

    private Vec2 Map(Vec2 p) => new(_tx + p.X * _scale, _ty - p.Y * _scale);

    private static void Accumulate(SvgGroup g, ref BoundingBox2 box)
    {
        if (!g.Visible) return;
        foreach (var item in g.Items)
        {
            switch (item)
            {
                case SvgGroup sub: Accumulate(sub, ref box); break;
                case LineEl l: box = box.Include(l.A).Include(l.B); break;
                case PolyEl p: foreach (var v in p.Points) box = box.Include(v); break;
                case PolygonEl pg: box = box.Union(pg.Polygon.Bounds); break;
                case CircleEl c when !c.RadiusInPixels: box = box.Include(c.Center - new Vec2(c.Radius, c.Radius)).Include(c.Center + new Vec2(c.Radius, c.Radius)); break;
                case CircleEl c: box = box.Include(c.Center); break;
                case TextEl t: box = box.Include(t.At); break;
                case ArrowEl a: box = box.Include(a.From).Include(a.To); break;
                case DimensionEl d: box = box.Include(d.A).Include(d.B); break;
                case ImageEl im: box = box.Union(im.Extent); break;
            }
        }
    }

    private void Render(SvgWriter w, SvgGroup g, bool isRoot)
    {
        if (!g.Visible) return;
        w.BeginGroup(isRoot ? null : g.Name, g.Style, isRoot ? "canvas" : "layer");
        foreach (var item in g.Items)
        {
            switch (item)
            {
                case SvgGroup sub: Render(w, sub, false); break;
                case LineEl l:
                {
                    var a = Map(l.A);
                    var b = Map(l.B);
                    w.Line(a.X, a.Y, b.X, b.Y, l.Style);
                    break;
                }
                case PolyEl p:
                {
                    var pts = new (double, double)[p.Points.Length];
                    for (int i = 0; i < pts.Length; i++) { var s = Map(p.Points[i]); pts[i] = (s.X, s.Y); }
                    w.Polyline(pts, p.Closed, p.Style);
                    break;
                }
                case PolygonEl pg:
                {
                    var sb = new StringBuilder();
                    AppendRing(sb, pg.Polygon.Outer);
                    foreach (var h in pg.Polygon.Holes) AppendRing(sb, h);
                    w.Path(sb.ToString(), pg.Style, evenOdd: pg.Polygon.Holes.Count > 0);
                    break;
                }
                case CircleEl c:
                {
                    var s = Map(c.Center);
                    w.Circle(s.X, s.Y, c.RadiusInPixels ? c.Radius : c.Radius * _scale, c.Style);
                    break;
                }
                case TextEl t:
                {
                    var s = Map(t.At);
                    w.Text(s.X + t.Offset.X, s.Y + t.Offset.Y, t.Text, (t.Style ?? new SvgStyle()).Merge(new SvgStyle { Stroke = "none", Fill = t.Style?.Fill ?? "#191919" }), -t.Rotation, t.Baseline);
                    break;
                }
                case ArrowEl a: RenderArrow(w, a); break;
                case DimensionEl d: RenderDimension(w, d); break;
                case ImageEl im:
                {
                    var tl = Map(new Vec2(im.Extent.Min.X, im.Extent.Max.Y));
                    w.Image(tl.X, tl.Y, im.Extent.Width * _scale, im.Extent.Height * _scale, im.Href, im.Pixelated, im.Opacity);
                    break;
                }
            }
        }
        w.EndGroup();
    }

    private void AppendRing(StringBuilder sb, IReadOnlyList<Vec2> ring)
    {
        for (int i = 0; i < ring.Count; i++)
        {
            var s = Map(ring[i]);
            sb.Append(i == 0 ? 'M' : 'L').Append(SvgWriter.Num(s.X)).Append(',').Append(SvgWriter.Num(s.Y));
        }
        sb.Append('Z');
    }

    private void RenderArrow(SvgWriter w, ArrowEl a)
    {
        var s = Map(a.From);
        var e = Map(a.To);
        var d = e - s;
        double len = d.Length;
        if (len < 1e-9) return;
        var u = d / len;
        double head = Math.Min(a.Head, len * 0.6);
        var basePt = e - u * head;
        var n = u.Perpendicular() * (head * 0.35);
        w.BeginGroup(style: a.Style, cssClass: "arrow");
        w.Line(s.X, s.Y, basePt.X, basePt.Y);
        var color = a.Style?.Stroke ?? "#191919";
        w.Polyline([(e.X, e.Y), (basePt.X + n.X, basePt.Y + n.Y), (basePt.X - n.X, basePt.Y - n.Y)], true,
            new SvgStyle { Fill = color, Stroke = "none" });
        w.EndGroup();
    }

    private void RenderDimension(SvgWriter w, DimensionEl d)
    {
        var sa = Map(d.A);
        var sb = Map(d.B);
        var dir = sb - sa;
        double len = dir.Length;
        if (len < 1e-9) return;
        var u = dir / len;
        // World-left normal in screen space (screen y points down).
        var n = new Vec2(u.Y, -u.X);
        var oa = sa + n * d.Offset;
        var ob = sb + n * d.Offset;
        double sign = Math.Sign(d.Offset == 0 ? 1 : d.Offset);
        var style = new SvgStyle { Stroke = "#555555", StrokeWidth = 0.75, Fill = "none" }.Merge(d.Style);
        w.BeginGroup(style: style, cssClass: "dimension");
        // Extension lines: 3 px gap at the object, 4 px past the dimension line.
        var ga = sa + n * (3 * sign);
        var gb = sb + n * (3 * sign);
        var ea = oa + n * (4 * sign);
        var eb = ob + n * (4 * sign);
        if (Math.Abs(d.Offset) > 3)
        {
            w.Line(ga.X, ga.Y, ea.X, ea.Y);
            w.Line(gb.X, gb.Y, eb.X, eb.Y);
        }
        // Dimension line extended 4 px beyond the ticks.
        var la = oa - u * 4;
        var lb = ob + u * 4;
        w.Line(la.X, la.Y, lb.X, lb.Y);
        // Architectural ticks at 45°.
        var t = (u + n).Normalized() * 4;
        w.Line(oa.X - t.X, oa.Y - t.Y, oa.X + t.X, oa.Y + t.Y, new SvgStyle { StrokeWidth = 1.5 });
        w.Line(ob.X - t.X, ob.Y - t.Y, ob.X + t.X, ob.Y + t.Y, new SvgStyle { StrokeWidth = 1.5 });
        // Label, kept upright.
        double angle = Math.Atan2(u.Y, u.X) * 180 / Math.PI;
        if (angle > 90) angle -= 180;
        else if (angle <= -90) angle += 180;
        var mid = (oa + ob) * 0.5;
        // Put the label on the side away from the measured object.
        var far = n * sign;
        var up = new Vec2(Math.Sin(angle * Math.PI / 180), -Math.Cos(angle * Math.PI / 180));
        var tp = mid + far * 4;
        string label = d.Label ?? DimensionFormat(Vec2.Distance(d.A, d.B));
        w.Text(tp.X, tp.Y, label, new SvgStyle { Fill = style.Stroke, Stroke = "none", FontSize = d.Style?.FontSize ?? 11, TextAnchor = "middle" },
            angle, Vec2.Dot(up, far) >= 0 ? null : "hanging");
        w.EndGroup();
    }

    private void DrawScaleBar(SvgWriter w)
    {
        // Pick a round length close to 1/5 of the drawing width.
        double target = (Width - 2 * Margin) / 5 / _scale;
        double pow = Math.Pow(10, Math.Floor(Math.Log10(target)));
        double len = pow;
        foreach (double f in new[] { 1.0, 2.0, 5.0, 10.0 }) if (f * pow <= target) len = f * pow;
        double px = len * _scale;
        double x = Margin, y = Height - Margin * 0.5 - 8;
        var ink = new SvgStyle { Stroke = "#191919", StrokeWidth = 1, Fill = "none" };
        w.BeginGroup("scale-bar", ink);
        w.Rect(x, y, px / 2, 4, new SvgStyle { Fill = "#191919" });
        w.Rect(x + px / 2, y, px / 2, 4, new SvgStyle { Fill = "#ffffff" });
        w.Text(x, y - 4, "0", SvgStyle.Text(10, "#191919", "middle"));
        w.Text(x + px, y - 4, len.ToString("0.###", CultureInfo.InvariantCulture) + " m", SvgStyle.Text(10, "#191919", "middle"));
        w.EndGroup();
    }
}
