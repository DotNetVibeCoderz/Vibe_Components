using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CivilEngineering.Gallery.Desktop.Services;

namespace CivilEngineering.Gallery.Desktop.Rendering;

using Geometry = Avalonia.Media.Geometry;

/// <summary>
/// A small SVG renderer for what the framework's <c>SvgCanvas</c> writes: groups with inherited presentation attributes,
/// path, line, polyline, polygon, rect, circle, text and embedded PNG images, with transforms and dash patterns.
/// Anything else is skipped rather than guessed.
/// </summary>
public sealed class SvgDrawing
{
    private abstract record Item(Matrix Transform);
    private sealed record Shape(Matrix Transform, Geometry Geometry, Color? Fill, Color? Stroke, double StrokeWidth, double[]? Dash, PenLineCap Cap, PenLineJoin Join)
        : Item(Transform);
    private sealed record Label(Matrix Transform, string Text, double X, double Y, double Size, FontWeight Weight, string Anchor, string Baseline, Color Fill)
        : Item(Transform);
    private sealed record Picture(Matrix Transform, Bitmap Bitmap, Rect Rect, double Opacity) : Item(Transform);

    private readonly List<Item> _items = [];

    /// <summary>Drawing area in SVG user units.</summary>
    public Rect ViewBox { get; private set; }

    private SvgDrawing() { }

    public static SvgDrawing Parse(string svg)
    {
        using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        var root = XDocument.Load(reader).Root ?? throw new FormatException("The drawing is empty.");
        var drawing = new SvgDrawing();
        double w = Number(root.Attribute("width")?.Value, 0), h = Number(root.Attribute("height")?.Value, 0);
        double[] vb = Numbers(root.Attribute("viewBox")?.Value);
        drawing.ViewBox = vb.Length == 4 ? new Rect(vb[0], vb[1], vb[2], vb[3]) : new Rect(0, 0, w > 0 ? w : 800, h > 0 ? h : 600);
        drawing.Walk(root, new Dictionary<string, string> { ["fill"] = "black", ["font-size"] = "16" }, Matrix.Identity);
        return drawing;
    }

    private static readonly string[] Inherited =
        ["fill", "stroke", "stroke-width", "stroke-dasharray", "stroke-linecap", "stroke-linejoin", "stroke-opacity", "fill-opacity", "fill-rule", "font-size", "font-weight", "text-anchor", "dominant-baseline", "opacity"];

    private void Walk(XElement element, Dictionary<string, string> inherited, Matrix parent)
    {
        foreach (var e in element.Elements())
        {
            string name = e.Name.LocalName;
            if (name is "title" or "desc" or "defs" or "metadata" or "style") continue;
            var style = new Dictionary<string, string>(inherited);
            // Opacity multiplies down the tree rather than being replaced.
            double opacity = Number(inherited.GetValueOrDefault("opacity"), 1);
            foreach (var a in e.Attributes())
            {
                string key = a.Name.LocalName;
                if (Array.IndexOf(Inherited, key) >= 0) style[key] = a.Value.Trim();
            }
            if (e.Attribute("style")?.Value is { } css)
                foreach (var part in css.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (part.Split(':', 2) is [var k, var v]) style[k.Trim()] = v.Trim();
            style["opacity"] = (opacity * Number(e.Attribute("opacity")?.Value, 1)).ToString(CultureInfo.InvariantCulture);
            if (style.GetValueOrDefault("display") == "none" || style.GetValueOrDefault("visibility") == "hidden") continue;
            var transform = e.Attribute("transform") is { } t ? ParseTransform(t.Value) * parent : parent;

            switch (name)
            {
                case "g":
                case "svg":
                    Walk(e, style, transform);
                    break;
                case "text":
                    AddText(e, style, transform);
                    break;
                case "image":
                    AddImage(e, style, transform);
                    break;
                default:
                    if (BuildGeometry(e, style) is { } geometry) AddShape(geometry, style, transform);
                    break;
            }
        }
    }

    private static Geometry? BuildGeometry(XElement e, Dictionary<string, string> style)
    {
        double A(string n, double fallback = 0) => Number(e.Attribute(n)?.Value, fallback);
        bool evenOdd = style.GetValueOrDefault("fill-rule") == "evenodd";
        switch (e.Name.LocalName)
        {
            case "path":
                string d = e.Attribute("d")?.Value ?? "";
                if (d.Length == 0) return null;
                return Geometry.Parse((evenOdd ? "F0 " : "F1 ") + d);
            case "rect":
                double rx = A("rx");
                return new RectangleGeometry(new Rect(A("x"), A("y"), Math.Max(0, A("width")), Math.Max(0, A("height"))), rx, Number(e.Attribute("ry")?.Value, rx));
            case "circle":
                double r = A("r");
                return new EllipseGeometry(new Rect(A("cx") - r, A("cy") - r, 2 * r, 2 * r));
            case "ellipse":
                return new EllipseGeometry(new Rect(A("cx") - A("rx"), A("cy") - A("ry"), 2 * A("rx"), 2 * A("ry")));
            case "line":
                return Poly([A("x1"), A("y1"), A("x2"), A("y2")], false, false);
            case "polyline":
            case "polygon":
                return Poly(Numbers(e.Attribute("points")?.Value), e.Name.LocalName == "polygon", evenOdd);
            default:
                return null;
        }
    }

    private static StreamGeometry? Poly(double[] p, bool closed, bool evenOdd)
    {
        if (p.Length < 4) return null;
        var g = new StreamGeometry();
        using var c = g.Open();
        c.SetFillRule(evenOdd ? FillRule.EvenOdd : FillRule.NonZero);
        c.BeginFigure(new Point(p[0], p[1]), closed);
        for (int i = 2; i + 1 < p.Length; i += 2) c.LineTo(new Point(p[i], p[i + 1]));
        c.EndFigure(closed);
        return g;
    }

    private void AddShape(Geometry geometry, Dictionary<string, string> style, Matrix transform)
    {
        double opacity = Number(style.GetValueOrDefault("opacity"), 1);
        Color? fill = Paint(style.GetValueOrDefault("fill"), opacity * Number(style.GetValueOrDefault("fill-opacity"), 1));
        Color? stroke = Paint(style.GetValueOrDefault("stroke"), opacity * Number(style.GetValueOrDefault("stroke-opacity"), 1));
        double width = Number(style.GetValueOrDefault("stroke-width"), 1);
        double[] dash = Numbers(style.GetValueOrDefault("stroke-dasharray"));
        var cap = style.GetValueOrDefault("stroke-linecap") switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat };
        var join = style.GetValueOrDefault("stroke-linejoin") switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter };
        if (fill is null && stroke is null) return;
        _items.Add(new Shape(transform, geometry, fill, stroke, width, dash.Length > 0 && dash.Any(x => x > 0) ? dash : null, cap, join));
    }

    private void AddText(XElement e, Dictionary<string, string> style, Matrix transform)
    {
        string text = string.Concat(e.DescendantNodes().OfType<XText>().Select(t => t.Value)).Trim();
        if (text.Length == 0) return;
        double opacity = Number(style.GetValueOrDefault("opacity"), 1) * Number(style.GetValueOrDefault("fill-opacity"), 1);
        if (Paint(style.GetValueOrDefault("fill"), opacity) is not { } fill) return;
        var weight = style.GetValueOrDefault("font-weight") switch
        {
            "bold" or "700" => FontWeight.Bold,
            "600" => FontWeight.SemiBold,
            "800" or "900" => FontWeight.ExtraBold,
            "500" => FontWeight.Medium,
            _ => FontWeight.Normal,
        };
        _items.Add(new Label(transform, text, Number(e.Attribute("x")?.Value, 0), Number(e.Attribute("y")?.Value, 0),
            Number(style.GetValueOrDefault("font-size")?.Replace("px", "", StringComparison.Ordinal), 16), weight,
            style.GetValueOrDefault("text-anchor") ?? "start", style.GetValueOrDefault("dominant-baseline") ?? "auto", fill));
    }

    private void AddImage(XElement e, Dictionary<string, string> style, Matrix transform)
    {
        string href = e.Attribute("href")?.Value ?? e.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"))?.Value ?? "";
        int comma = href.IndexOf(',');
        if (!href.StartsWith("data:image/", StringComparison.Ordinal) || comma < 0 || !href[..comma].EndsWith(";base64", StringComparison.Ordinal)) return;
        using var stream = new MemoryStream(Convert.FromBase64String(href[(comma + 1)..]));
        var bitmap = new Bitmap(stream);
        double A(string n) => Number(e.Attribute(n)?.Value, 0);
        _items.Add(new Picture(transform, bitmap, new Rect(A("x"), A("y"), A("width"), A("height")), Number(style.GetValueOrDefault("opacity"), 1)));
    }

    /// <summary>
    /// Draws the drawing into <paramref name="target"/>, keeping its proportions. <paramref name="lineArtDark"/> applies the
    /// web gallery's dark treatment of line drawings (invert, turn the hue back, drop the white sheet).
    /// </summary>
    public void Render(DrawingContext g, Rect target, bool lineArtDark, Color sheet)
    {
        var vb = ViewBox;
        if (vb.Width <= 0 || vb.Height <= 0) return;
        double k = Math.Min(target.Width / vb.Width, target.Height / vb.Height);
        double ox = target.X + (target.Width - vb.Width * k) / 2 - vb.X * k, oy = target.Y + (target.Height - vb.Height * k) / 2 - vb.Y * k;
        var view = Matrix.CreateScale(k, k) * Matrix.CreateTranslation(ox, oy);
        Color Map(Color c) => lineArtDark ? DarkLineArt(c, sheet) : c;
        var brushes = new Dictionary<Color, IBrush>();
        IBrush BrushOf(Color c) => brushes.TryGetValue(c, out var b) ? b : brushes[c] = new SolidColorBrush(Map(c));

        foreach (var item in _items)
        {
            using var _ = g.PushTransform(item.Transform * view);
            switch (item)
            {
                case Shape s:
                    // A full-size white sheet behind a line drawing is left out in the dark theme, as on the web.
                    if (lineArtDark && s.Stroke is null && s.Geometry is RectangleGeometry { Rect: var r } && r.Width >= vb.Width - 1 && r.Height >= vb.Height - 1) continue;
                    var pen = s.Stroke is { } sc && s.StrokeWidth > 0
                        ? new Pen(BrushOf(sc), s.StrokeWidth, s.Dash is null ? null : new DashStyle(s.Dash.Select(x => x / s.StrokeWidth), 0), s.Cap, s.Join)
                        : null;
                    g.DrawGeometry(s.Fill is { } fc ? BrushOf(fc) : null, pen, s.Geometry);
                    break;
                case Label t:
                    var face = new Typeface(Palette.Sans, FontStyle.Normal, t.Weight);
                    var ft = Palette.Text(t.Text, t.Size, BrushOf(t.Fill), face);
                    double left = t.Anchor switch { "middle" => t.X - ft.Width / 2, "end" => t.X - ft.Width, _ => t.X };
                    double top = t.Baseline switch
                    {
                        "middle" or "central" => t.Y - (ft.Baseline - t.Size * 0.36),
                        "hanging" or "text-before-edge" => t.Y - (ft.Baseline - t.Size * 0.75),
                        _ => t.Y - ft.Baseline,
                    };
                    g.DrawText(ft, new Point(left, top));
                    break;
                case Picture p:
                    using (g.PushOpacity(p.Opacity))
                    using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                        g.DrawImage(p.Bitmap, new Rect(p.Bitmap.Size), p.Rect);
                    break;
            }
        }
    }

    private static Color? Paint(string? value, double opacity)
    {
        if (value is null or "none" or "transparent") return null;
        var c = Palette.Parse(value == "currentColor" ? "black" : value);
        if (c.A == 0) return null;
        return Color.FromArgb((byte)Math.Round(c.A * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B);
    }

    /// <summary>CSS <c>invert(.92) hue-rotate(180deg) saturate(1.25)</c> followed by <c>mix-blend-mode: lighten</c> over the sheet.</summary>
    public static Color DarkLineArt(Color c, Color sheet)
    {
        double r = c.R / 255.0, gr = c.G / 255.0, b = c.B / 255.0;
        const double amount = 0.92;
        r = amount * (1 - r) + (1 - amount) * r;
        gr = amount * (1 - gr) + (1 - amount) * gr;
        b = amount * (1 - b) + (1 - amount) * b;
        (r, gr, b) = HueRotate(r, gr, b, 180);
        (r, gr, b) = Saturate(r, gr, b, 1.25);
        byte C(double v, byte s) => (byte)Math.Max(s, Math.Round(Math.Clamp(v, 0, 1) * 255));
        return Color.FromArgb(c.A, C(r, sheet.R), C(gr, sheet.G), C(b, sheet.B));
    }

    private static (double, double, double) HueRotate(double r, double g, double b, double degrees)
    {
        double a = degrees * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
        double[] m =
        [
            0.213 + cos * 0.787 - sin * 0.213, 0.715 - cos * 0.715 - sin * 0.715, 0.072 - cos * 0.072 + sin * 0.928,
            0.213 - cos * 0.213 + sin * 0.143, 0.715 + cos * 0.285 + sin * 0.140, 0.072 - cos * 0.072 - sin * 0.283,
            0.213 - cos * 0.213 - sin * 0.787, 0.715 - cos * 0.715 + sin * 0.715, 0.072 + cos * 0.928 + sin * 0.072,
        ];
        return (m[0] * r + m[1] * g + m[2] * b, m[3] * r + m[4] * g + m[5] * b, m[6] * r + m[7] * g + m[8] * b);
    }

    private static (double, double, double) Saturate(double r, double g, double b, double s)
    {
        double[] m =
        [
            0.213 + 0.787 * s, 0.715 - 0.715 * s, 0.072 - 0.072 * s,
            0.213 - 0.213 * s, 0.715 + 0.285 * s, 0.072 - 0.072 * s,
            0.213 - 0.213 * s, 0.715 - 0.715 * s, 0.072 + 0.928 * s,
        ];
        return (m[0] * r + m[1] * g + m[2] * b, m[3] * r + m[4] * g + m[5] * b, m[6] * r + m[7] * g + m[8] * b);
    }

    private static Matrix ParseTransform(string text)
    {
        var result = Matrix.Identity;
        int i = 0;
        while (i < text.Length)
        {
            int open = text.IndexOf('(', i);
            if (open < 0) break;
            int close = text.IndexOf(')', open);
            if (close < 0) break;
            string name = text[i..open].Trim().TrimStart(',').Trim();
            double[] a = Numbers(text[(open + 1)..close]);
            Matrix m = name switch
            {
                "translate" when a.Length >= 1 => Matrix.CreateTranslation(a[0], a.Length > 1 ? a[1] : 0),
                "scale" when a.Length >= 1 => Matrix.CreateScale(a[0], a.Length > 1 ? a[1] : a[0]),
                "rotate" when a.Length >= 3 => Matrix.CreateTranslation(-a[1], -a[2]) * Matrix.CreateRotation(a[0] * Math.PI / 180) * Matrix.CreateTranslation(a[1], a[2]),
                "rotate" when a.Length >= 1 => Matrix.CreateRotation(a[0] * Math.PI / 180),
                "matrix" when a.Length == 6 => new Matrix(a[0], a[1], a[2], a[3], a[4], a[5]),
                _ => Matrix.Identity,
            };
            // SVG applies the rightmost transform first.
            result = m * result;
            i = close + 1;
        }
        return result;
    }

    private static double Number(string? text, double fallback) =>
        text is not null && double.TryParse(text.Trim().TrimEnd('%').Replace("px", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

    private static double[] Numbers(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text == "none") return [];
        var list = new List<double>();
        foreach (var part in text.Split([' ', ',', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
            if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) list.Add(v);
        return [.. list];
    }
}
