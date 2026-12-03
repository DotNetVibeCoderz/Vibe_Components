using System.Text.Json;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Rendering;

using Geometry = Avalonia.Media.Geometry;

/// <summary>GeoJSON features as a map: projected metres or longitude/latitude, grid, scale bar, labels and hover details.</summary>
public sealed class MapView : PlotControl
{
    private enum Kind { Area, Route, Point }

    private sealed record Feature(Kind Kind, List<Point[]> Rings, string? Color, string? Name, double? Width, int? Order, List<(string Key, string Value)> Facts);

    private readonly GeoJsonBlock _block;
    private readonly List<Feature> _features = [];
    private readonly Bitmap? _background;
    private readonly double _x0, _y0, _x1, _y1, _stretch;
    private Func<Point, Point> _project = p => p;

    public MapView(GeoJsonBlock block)
    {
        _block = block;
        using var doc = JsonDocument.Parse(block.GeoJson);
        foreach (var f in doc.RootElement.GetProperty("features").EnumerateArray())
        {
            if (!f.TryGetProperty("geometry", out var geometry) || geometry.ValueKind != JsonValueKind.Object) continue;
            string type = geometry.GetProperty("type").GetString() ?? "";
            var rings = new List<Point[]>();
            Rings(geometry, rings);
            if (rings.Count == 0) continue;
            var kind = type switch { "Polygon" or "MultiPolygon" => Kind.Area, "LineString" or "MultiLineString" => Kind.Route, _ => Kind.Point };
            string? color = null, name = null;
            double? width = null;
            int? order = null;
            var facts = new List<(string, string)>();
            if (f.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object)
                foreach (var p in props.EnumerateObject())
                {
                    if (p.Name == block.ColorProperty) { color = p.Value.GetString(); continue; }
                    if (p.Name == block.LabelProperty) { name = p.Value.ToString(); continue; }
                    if (p.Name == "width" && p.Value.ValueKind == JsonValueKind.Number) { width = p.Value.GetDouble(); continue; }
                    if (p.Name == "order" && p.Value.ValueKind == JsonValueKind.Number) order = (int)p.Value.GetDouble();
                    string? text = p.Value.ValueKind switch
                    {
                        JsonValueKind.Number => PlotMath.Format(p.Value.GetDouble()),
                        JsonValueKind.String => p.Value.GetString(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => null,
                    };
                    if (!string.IsNullOrEmpty(text)) facts.Add((p.Name, text));
                }
            _features.Add(new Feature(kind, rings, color, name, width, order, facts));
        }
        _features.Sort((a, b) => a.Kind.CompareTo(b.Kind));

        if (block.BackgroundPng is { } png)
        {
            using var stream = new MemoryStream(png);
            _background = new Bitmap(stream);
        }
        if (block.BackgroundBounds is [var bx0, var by0, var bx1, var by1]) (_x0, _y0, _x1, _y1) = (bx0, by0, bx1, by1);
        else
        {
            var all = _features.SelectMany(f => f.Rings).SelectMany(r => r).ToList();
            (_x0, _x1) = PlotMath.Extent(all.Select(p => p.X));
            (_y0, _y1) = PlotMath.Extent(all.Select(p => p.Y));
            double pad = Math.Max(_x1 - _x0, _y1 - _y0) * 0.06;
            if (pad == 0) pad = 1;
            (_x0, _x1, _y0, _y1) = (_x0 - pad, _x1 + pad, _y0 - pad, _y1 + pad);
        }
        _stretch = block.Geographic ? 1 / Math.Cos((_y0 + _y1) / 2 * Math.PI / 180) : 1;
    }

    private static void Rings(JsonElement g, List<Point[]> into)
    {
        static Point P(JsonElement c) => new(c[0].GetDouble(), c[1].GetDouble());
        static Point[] Line(JsonElement a) => [.. a.EnumerateArray().Select(P)];
        var c = g.TryGetProperty("coordinates", out var cc) ? cc : default;
        switch (g.GetProperty("type").GetString())
        {
            case "Point": into.Add([P(c)]); break;
            case "MultiPoint": foreach (var p in c.EnumerateArray()) into.Add([P(p)]); break;
            case "LineString": into.Add(Line(c)); break;
            case "MultiLineString" or "Polygon": foreach (var l in c.EnumerateArray()) into.Add(Line(l)); break;
            case "MultiPolygon": foreach (var poly in c.EnumerateArray()) foreach (var l in poly.EnumerateArray()) into.Add(Line(l)); break;
            case "GeometryCollection": foreach (var x in g.GetProperty("geometries").EnumerateArray()) Rings(x, into); break;
        }
    }

    private double Gutter => _background is null ? 26 : 0;

    private (double Height, double K, double Ox) Fit(double width)
    {
        double w = width - Gutter;
        double h = Math.Min(640, w * (_y1 - _y0) * _stretch / Math.Max(1e-12, _x1 - _x0));
        double k = Math.Min(w / Math.Max(1e-12, _x1 - _x0), h / Math.Max(1e-12, (_y1 - _y0) * _stretch));
        double mapW = (_x1 - _x0) * k;
        return (h, k, Gutter + (w - mapW) / 2);
    }

    protected override double HeightFor(double width) => Fit(width).Height + Gutter;

    public override void Render(DrawingContext g)
    {
        double width = Bounds.Width;
        if (width < 60) return;
        var (height, k, ox) = Fit(width);
        double mapW = (_x1 - _x0) * k;
        double Px(double x) => ox + (x - _x0) * k;
        double Py(double y) => (_y1 - y) * k * _stretch;
        _project = p => new Point(Px(p.X), Py(p.Y));
        IBrush ink = Palette.Ink, ink2 = Palette.Ink2, sheet = Palette.Sheet;

        if (_background is not null)
        {
            using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                g.DrawImage(_background, new Rect(_background.Size), new Rect(ox, 0, mapW, height));
        }
        else
        {
            var grid = new Pen(Palette.Line, 1);
            double step = PlotMath.NiceStep(_x1 - _x0, 7);
            for (double v = Math.Ceiling(_x0 / step) * step; v <= _x1; v += step)
            {
                double x = Math.Round(Px(v)) + 0.5;
                g.DrawLine(grid, new Point(x, 0), new Point(x, height));
                Label(g, Coordinate(v, step, "E", "W"), x, height + 16, 12, ink2, Anchor.Middle);
            }
            for (double v = Math.Ceiling(_y0 / step) * step; v <= _y1; v += step)
            {
                double y = Math.Round(Py(v)) + 0.5;
                g.DrawLine(grid, new Point(ox, y), new Point(ox + mapW, y));
                var t = Palette.Text(Coordinate(v, step, "N", "S"), 12, ink2);
                var pivot = new Point(ox - 8, y);
                using (g.PushTransform(Matrix.CreateTranslation(-pivot.X, -pivot.Y) * Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(pivot.X, pivot.Y)))
                    g.DrawText(t, new Point(pivot.X - t.Width / 2, pivot.Y - t.Baseline + 4));
            }
        }

        var names = new List<(Point At, string Name, bool Strong)>();
        foreach (var f in _features)
        {
            var color = f.Color is null ? Palette.Series(0) : Palette.Parse(f.Color);
            if (f.Kind == Kind.Point)
            {
                var p = _project(f.Rings[0][0]);
                bool hot = ReferenceEquals(f, _hover);
                g.DrawEllipse(Palette.Solid(color), new Pen(sheet, 2), p, hot ? 7.5 : 6, hot ? 7.5 : 6);
                if (f.Name is not null) names.Add((p, f.Name, string.Equals(f.Color, "#D9327C", StringComparison.OrdinalIgnoreCase)));
                continue;
            }
            var geo = new StreamGeometry();
            using (var c = geo.Open())
            {
                c.SetFillRule(FillRule.EvenOdd);
                foreach (var ring in f.Rings.Where(r => r.Length > 1))
                {
                    c.BeginFigure(_project(ring[0]), f.Kind == Kind.Area);
                    foreach (var pt in ring.Skip(1)) c.LineTo(_project(pt));
                    c.EndFigure(f.Kind == Kind.Area);
                }
            }
            double strokeWidth = f.Width ?? (f.Kind == Kind.Area ? 2.5 : f.Order is { } o ? 0.8 + 0.8 * o : 1.4);
            bool lit = ReferenceEquals(f, _hover);
            if (f.Kind == Kind.Area) g.DrawGeometry(Palette.Solid(color, lit ? 0.22 : 0.1), new Pen(Palette.Solid(color), strokeWidth, lineJoin: PenLineJoin.Round), geo);
            else g.DrawGeometry(null, new Pen(Palette.Solid(color), lit ? strokeWidth + 1.5 : strokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
        }
        foreach (var (at, name, strong) in names)
        {
            bool right = at.X > width - 90;
            Label(g, name, right ? at.X - 10 : at.X + 10, at.Y + 4, 13, ink, right ? Anchor.End : Anchor.Start, strong ? Palette.Bold : Palette.Regular, sheet);
        }

        if (!_block.Geographic)
        {
            double length = PlotMath.NiceStep((_x1 - _x0) / 5, 1), sx = ox + 14, sy = height - 14;
            var bar = new StreamGeometry();
            using (var c = bar.Open())
            {
                c.BeginFigure(new Point(sx, sy - 6), false);
                c.LineTo(new Point(sx, sy));
                c.LineTo(new Point(sx + length * k, sy));
                c.LineTo(new Point(sx + length * k, sy - 6));
                c.EndFigure(false);
            }
            g.DrawGeometry(null, new Pen(ink, 2), bar);
            Label(g, length >= 1000 ? $"{PlotMath.Format(length / 1000)} km" : $"{PlotMath.Format(length)} m", sx + length * k / 2, sy - 8, 13, ink, Anchor.Middle, Palette.Bold, sheet);
        }
        DrawTip(g);
    }

    private string Coordinate(double v, double step, string plus, string minus) =>
        _block.Geographic ? $"{PlotMath.Format(Math.Abs(v), step)}°{(v == 0 ? "" : v > 0 ? plus : minus)}" : PlotMath.Format(v, step);

    private Feature? _hover;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        Feature? hit = null;
        // Points first, then lines, then areas: the smaller target wins.
        foreach (var f in Enumerable.Reverse(_features))
        {
            if (f.Facts.Count == 0 && f.Name is null) continue;
            bool near = f.Kind switch
            {
                Kind.Point => Distance(_project(f.Rings[0][0]), at) < 9,
                Kind.Route => f.Rings.Any(r => Segments(r).Any(s => SegmentDistance(at, _project(s.A), _project(s.B)) < 5)),
                _ => f.Rings.Count > 0 && Inside(at, [.. f.Rings[0].Select(_project)]),
            };
            if (near) { hit = f; break; }
        }
        if (!ReferenceEquals(hit, _hover)) { _hover = hit; InvalidateVisual(); }
        if (hit is null || hit.Facts.Count == 0) { HideTip(); return; }
        ShowTip(at, hit.Name ?? "", [.. hit.Facts.Select(x => new TipRow(null, x.Key, x.Value))]);
    }

    protected override void PointerLeft() => _hover = null;

    private static IEnumerable<(Point A, Point B)> Segments(Point[] r) => r.Zip(r.Skip(1));
    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double SegmentDistance(Point p, Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l = dx * dx + dy * dy;
        double t = l == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l, 0, 1);
        return Distance(p, new Point(a.X + t * dx, a.Y + t * dy));
    }

    private static bool Inside(Point p, Point[] ring)
    {
        bool inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            if ((ring[i].Y > p.Y) != (ring[j].Y > p.Y) && p.X < (ring[j].X - ring[i].X) * (p.Y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X)
                inside = !inside;
        return inside;
    }
}
