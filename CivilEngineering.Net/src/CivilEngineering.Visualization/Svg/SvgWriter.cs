using System.Globalization;
using System.Text;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.Visualization.Svg;

/// <summary>
/// Presentation attributes for SVG elements (SVG 1.1 / SVG 2 §13). Unset properties are inherited
/// from the enclosing group, so layer styles cascade to their elements. Lengths are in pixels.
/// </summary>
public sealed record SvgStyle
{
    /// <summary>Stroke colour as CSS text (e.g. "#333", "none").</summary>
    public string? Stroke { get; init; }

    /// <summary>Stroke width in screen pixels.</summary>
    public double? StrokeWidth { get; init; }

    /// <summary>Fill colour as CSS text (e.g. "#e0e0e0", "none").</summary>
    public string? Fill { get; init; }

    public double? FillOpacity { get; init; }
    public double? StrokeOpacity { get; init; }
    public double? Opacity { get; init; }

    /// <summary>Dash pattern in pixels, e.g. "6 3" (SVG <c>stroke-dasharray</c>).</summary>
    public string? Dash { get; init; }

    /// <summary>"butt", "round" or "square".</summary>
    public string? LineCap { get; init; }

    /// <summary>"miter", "round" or "bevel".</summary>
    public string? LineJoin { get; init; }

    /// <summary>Font size in pixels.</summary>
    public double? FontSize { get; init; }

    public string? FontFamily { get; init; }

    /// <summary>"normal", "bold", "600", …</summary>
    public string? FontWeight { get; init; }

    /// <summary>"start", "middle" or "end".</summary>
    public string? TextAnchor { get; init; }

    /// <summary>When true, strokes keep their pixel width regardless of transforms (<c>vector-effect: non-scaling-stroke</c>).</summary>
    public bool NonScalingStroke { get; init; }

    /// <summary>Stroke-only style.</summary>
    public static SvgStyle StrokeOnly(string color, double width = 1, string? dash = null) =>
        new() { Stroke = color, StrokeWidth = width, Fill = "none", Dash = dash };

    /// <summary>Fill with optional outline.</summary>
    public static SvgStyle Filled(string fill, string? stroke = null, double strokeWidth = 1, double? fillOpacity = null) =>
        new() { Fill = fill, Stroke = stroke ?? "none", StrokeWidth = strokeWidth, FillOpacity = fillOpacity };

    /// <summary>Text style.</summary>
    public static SvgStyle Text(double fontSize = 12, string color = "#191919", string? anchor = null, string? weight = null) =>
        new() { Fill = color, FontSize = fontSize, TextAnchor = anchor, FontWeight = weight, Stroke = "none" };

    /// <summary>Overlays non-null properties of <paramref name="other"/> on this style.</summary>
    public SvgStyle Merge(SvgStyle? other) => other is null ? this : new SvgStyle
    {
        Stroke = other.Stroke ?? Stroke,
        StrokeWidth = other.StrokeWidth ?? StrokeWidth,
        Fill = other.Fill ?? Fill,
        FillOpacity = other.FillOpacity ?? FillOpacity,
        StrokeOpacity = other.StrokeOpacity ?? StrokeOpacity,
        Opacity = other.Opacity ?? Opacity,
        Dash = other.Dash ?? Dash,
        LineCap = other.LineCap ?? LineCap,
        LineJoin = other.LineJoin ?? LineJoin,
        FontSize = other.FontSize ?? FontSize,
        FontFamily = other.FontFamily ?? FontFamily,
        FontWeight = other.FontWeight ?? FontWeight,
        TextAnchor = other.TextAnchor ?? TextAnchor,
        NonScalingStroke = other.NonScalingStroke || NonScalingStroke,
    };

    internal void WriteAttributes(StringBuilder sb)
    {
        Attr(sb, "stroke", Stroke);
        Attr(sb, "stroke-width", StrokeWidth);
        Attr(sb, "fill", Fill);
        Attr(sb, "fill-opacity", FillOpacity);
        Attr(sb, "stroke-opacity", StrokeOpacity);
        Attr(sb, "opacity", Opacity);
        Attr(sb, "stroke-dasharray", Dash);
        Attr(sb, "stroke-linecap", LineCap);
        Attr(sb, "stroke-linejoin", LineJoin);
        Attr(sb, "font-size", FontSize);
        Attr(sb, "font-family", FontFamily);
        Attr(sb, "font-weight", FontWeight);
        Attr(sb, "text-anchor", TextAnchor);
        if (NonScalingStroke) sb.Append(" vector-effect=\"non-scaling-stroke\"");
    }

    private static void Attr(StringBuilder sb, string name, string? v)
    {
        if (v is null) return;
        sb.Append(' ').Append(name).Append("=\"");
        SvgWriter.Escape(sb, v);
        sb.Append('"');
    }

    private static void Attr(StringBuilder sb, string name, double? v)
    {
        if (v is null) return;
        sb.Append(' ').Append(name).Append("=\"").Append(SvgWriter.Num(v.Value)).Append('"');
    }
}

/// <summary>
/// Low-level SVG 1.1 writer in screen (pixel) coordinates, y pointing down. Used by
/// <see cref="SvgCanvas"/> and the chart helpers; usable directly for custom figures.
/// </summary>
public sealed class SvgWriter
{
    private readonly StringBuilder _sb = new();
    private int _depth;
    private bool _closed;
    private string _tag = "";

    /// <summary>Starts a document of the given pixel size.</summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="background">Optional background fill (CSS colour).</param>
    /// <param name="title">Optional accessible title.</param>
    /// <param name="fontFamily">Default font family for text.</param>
    public SvgWriter(double width, double height, string? background = null, string? title = null,
        string fontFamily = "Inter, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif")
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        _sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" version=\"1.1\"");
        _sb.Append(" width=\"").Append(Num(width)).Append("\" height=\"").Append(Num(height)).Append('"');
        _sb.Append(" viewBox=\"0 0 ").Append(Num(width)).Append(' ').Append(Num(height)).Append('"');
        _sb.Append(" font-family=\"");
        Escape(_sb, fontFamily);
        _sb.Append("\" role=\"img\">\n");
        if (title is not null)
        {
            _sb.Append("<title>");
            Escape(_sb, title);
            _sb.Append("</title>\n");
        }
        _sb.Append("<desc>");
        Escape(_sb, $"{Core.FrameworkInfo.Generator} · {Core.FrameworkInfo.CreditEnglish}");
        _sb.Append("</desc>\n");
        if (background is not null) Rect(0, 0, width, height, new SvgStyle { Fill = background, Stroke = "none" });
    }

    public double Width { get; }
    public double Height { get; }

    /// <summary>Writes raw markup (caller is responsible for well-formedness), e.g. a <c>&lt;defs&gt;</c> block.</summary>
    public SvgWriter Raw(string markup)
    {
        EnsureOpen();
        _sb.Append(markup);
        return this;
    }

    /// <summary>Opens a group (<c>&lt;g&gt;</c>), optionally with an id, CSS class, style, transform and clip path id.</summary>
    public SvgWriter BeginGroup(string? id = null, SvgStyle? style = null, string? cssClass = null, string? transform = null, string? clipPathId = null)
    {
        EnsureOpen();
        _sb.Append("<g");
        if (id is not null) { _sb.Append(" id=\""); Escape(_sb, id); _sb.Append('"'); }
        if (cssClass is not null) { _sb.Append(" class=\""); Escape(_sb, cssClass); _sb.Append('"'); }
        if (transform is not null) { _sb.Append(" transform=\""); Escape(_sb, transform); _sb.Append('"'); }
        if (clipPathId is not null) _sb.Append(" clip-path=\"url(#").Append(clipPathId).Append(")\"");
        style?.WriteAttributes(_sb);
        _sb.Append(">\n");
        _depth++;
        return this;
    }

    /// <summary>Closes the innermost group.</summary>
    /// <exception cref="InvalidOperationException">No group is open.</exception>
    public SvgWriter EndGroup()
    {
        if (_depth == 0) throw new InvalidOperationException("EndGroup without a matching BeginGroup.");
        _depth--;
        _sb.Append("</g>\n");
        return this;
    }

    /// <summary>Defines a rectangular clip path (written inside a <c>&lt;defs&gt;</c>).</summary>
    public SvgWriter ClipRect(string id, double x, double y, double width, double height)
    {
        EnsureOpen();
        _sb.Append("<defs><clipPath id=\"").Append(id).Append("\"><rect x=\"").Append(Num(x)).Append("\" y=\"").Append(Num(y))
           .Append("\" width=\"").Append(Num(width)).Append("\" height=\"").Append(Num(height)).Append("\"/></clipPath></defs>\n");
        return this;
    }

    public SvgWriter Line(double x1, double y1, double x2, double y2, SvgStyle? style = null, string? tooltip = null)
    {
        Open("line");
        A("x1", x1); A("y1", y1); A("x2", x2); A("y2", y2);
        return Close(style, tooltip);
    }

    public SvgWriter Rect(double x, double y, double width, double height, SvgStyle? style = null, double cornerRadius = 0, string? tooltip = null)
    {
        Open("rect");
        A("x", x); A("y", y); A("width", Math.Max(0, width)); A("height", Math.Max(0, height));
        if (cornerRadius > 0) { A("rx", cornerRadius); A("ry", cornerRadius); }
        return Close(style, tooltip);
    }

    public SvgWriter Circle(double cx, double cy, double r, SvgStyle? style = null, string? tooltip = null)
    {
        Open("circle");
        A("cx", cx); A("cy", cy); A("r", r);
        return Close(style, tooltip);
    }

    /// <summary>Polyline (open) or polygon (closed) through pixel points.</summary>
    public SvgWriter Polyline(ReadOnlySpan<(double X, double Y)> points, bool closed, SvgStyle? style = null, string? tooltip = null)
    {
        Open(closed ? "polygon" : "polyline");
        _sb.Append(" points=\"");
        for (int i = 0; i < points.Length; i++)
        {
            if (i > 0) _sb.Append(' ');
            _sb.Append(Num(points[i].X)).Append(',').Append(Num(points[i].Y));
        }
        _sb.Append('"');
        return Close(style, tooltip);
    }

    /// <summary>Path from SVG path data (<c>d</c> attribute).</summary>
    public SvgWriter Path(string data, SvgStyle? style = null, string? tooltip = null, bool evenOdd = false)
    {
        Open("path");
        _sb.Append(" d=\"").Append(data).Append('"');
        if (evenOdd) _sb.Append(" fill-rule=\"evenodd\"");
        return Close(style, tooltip);
    }

    /// <summary>
    /// Text at a pixel position, optionally rotated (degrees, clockwise on screen) about that position.
    /// <c>baseline</c> is the SVG <c>dominant-baseline</c>, e.g. "middle", "hanging" or null for alphabetic.
    /// </summary>
    public SvgWriter Text(double x, double y, string text, SvgStyle? style = null, double rotationDegrees = 0, string? baseline = null)
    {
        Open("text");
        A("x", x); A("y", y);
        if (rotationDegrees != 0)
            _sb.Append(" transform=\"rotate(").Append(Num(rotationDegrees)).Append(' ').Append(Num(x)).Append(' ').Append(Num(y)).Append(")\"");
        if (baseline is not null) _sb.Append(" dominant-baseline=\"").Append(baseline).Append('"');
        style?.WriteAttributes(_sb);
        _sb.Append('>');
        Escape(_sb, text);
        _sb.Append("</text>\n");
        return this;
    }

    /// <summary>Embedded raster (e.g. a PNG data URI) stretched to the given pixel rectangle.</summary>
    public SvgWriter Image(double x, double y, double width, double height, string href, bool pixelated = false, double opacity = 1)
    {
        Open("image");
        A("x", x); A("y", y); A("width", width); A("height", height);
        _sb.Append(" preserveAspectRatio=\"none\"");
        if (pixelated) _sb.Append(" style=\"image-rendering:pixelated\"");
        if (opacity < 1) A("opacity", opacity);
        _sb.Append(" href=\"");
        Escape(_sb, href);
        _sb.Append("\" xlink:href=\"");
        Escape(_sb, href);
        _sb.Append("\"/>\n");
        return this;
    }

    /// <summary>Closes all groups and the root element and returns the document.</summary>
    public string Finish()
    {
        if (!_closed)
        {
            while (_depth > 0) EndGroup();
            _sb.Append("</svg>\n");
            _closed = true;
        }
        return _sb.ToString();
    }

    public override string ToString() => Finish();

    private void Open(string tag)
    {
        EnsureOpen();
        _tag = tag;
        _sb.Append('<').Append(tag);
    }

    private SvgWriter Close(SvgStyle? style, string? tooltip)
    {
        style?.WriteAttributes(_sb);
        string tag = _tag;
        if (tooltip is null)
        {
            _sb.Append("/>\n");
        }
        else
        {
            _sb.Append("><title>");
            Escape(_sb, tooltip);
            _sb.Append("</title></").Append(tag).Append(">\n");
        }
        return this;
    }

    private void A(string name, double v) => _sb.Append(' ').Append(name).Append("=\"").Append(Num(v)).Append('"');

    private void EnsureOpen()
    {
        if (_closed) throw new InvalidOperationException("The SVG document is already finished.");
    }

    /// <summary>Formats a coordinate with at most 2 decimals, invariant culture.</summary>
    public static string Num(double v)
    {
        if (!double.IsFinite(v)) return "0";
        double r = Math.Round(v, 2);
        if (r == 0) return "0";
        return r.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>XML-escapes text into the builder.</summary>
    internal static void Escape(StringBuilder sb, string s)
    {
        foreach (char c in s)
        {
            switch (c)
            {
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '&': sb.Append("&amp;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default:
                    if (c < 0x20 && c != '\n' && c != '\t' && c != '\r') continue; // not allowed in XML 1.0
                    sb.Append(c);
                    break;
            }
        }
    }

    /// <summary>CSS colour text for an <see cref="Rgba"/>.</summary>
    public static string Color(Rgba c) => c.ToHex();
}
