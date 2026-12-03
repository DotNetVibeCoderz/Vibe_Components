using System.Text;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.CAD.Drawing;

/// <summary>Options for <see cref="CadSvgExporter"/>.</summary>
public sealed record CadSvgOptions
{
    /// <summary>Image width in pixels.</summary>
    public double Width { get; init; } = 1000;

    /// <summary>Image height in pixels.</summary>
    public double Height { get; init; } = 700;

    /// <summary>Padding around the drawing in pixels.</summary>
    public double Margin { get; init; } = 24;

    /// <summary>Background colour (CSS). ACI 7 is drawn dark on light backgrounds and white on dark ones.</summary>
    public string Background { get; init; } = "#ffffff";

    /// <summary>Line width in pixels.</summary>
    public double LineWidth { get; init; } = 1;

    /// <summary>Optional title (accessible <c>&lt;title&gt;</c> and heading).</summary>
    public string? Title { get; init; }

    /// <summary>Draw a scale bar (labelled in drawing units converted to metres).</summary>
    public bool ShowScaleBar { get; init; }

    /// <summary>Maximum angle in degrees between points when tessellating bulged polylines.</summary>
    public double ArcStepDegrees { get; init; } = 5;

    /// <summary>Fixed world window (drawing units) instead of fitting the drawing extents.</summary>
    public BoundingBox2? ViewWindow { get; init; }
}

/// <summary>
/// Renders a <see cref="CadDocument"/> (plan view, XY) to SVG through
/// <see cref="SvgCanvas"/>: one SVG group per DXF layer (id = layer name), ACI colours, line types as
/// dash patterns, filled SOLIDs, and TEXT/MTEXT scaled to their drawing height.
/// </summary>
public static class CadSvgExporter
{
    /// <summary>Builds the canvas (for further drawing before <see cref="SvgCanvas.ToSvg"/>).</summary>
    public static SvgCanvas ToCanvas(CadDocument document, CadSvgOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var o = options ?? new CadSvgOptions();
        var entities = document.VisibleEntities().ToList();

        var canvas = new SvgCanvas(o.Width, o.Height)
        {
            Background = o.Background,
            Margin = o.Margin,
            Title = o.Title,
            ShowTitle = o.Title is not null,
            ShowScaleBar = o.ShowScaleBar,
        };
        var window = o.ViewWindow ?? Extents(entities);
        canvas.ViewWindow = window;
        double scale = canvas.Scale; // pixels per drawing unit, fixed by ViewWindow
        bool dark = o.Background.StartsWith('#') && Rgba.FromHex(o.Background).Luminance < 0.4;

        // One group per layer, in table order, only for layers that hold visible entities.
        var groups = new Dictionary<string, SvgGroup>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(entities.Select(e => e.Layer), StringComparer.OrdinalIgnoreCase);
        foreach (var layer in document.Layers)
        {
            if (!used.Contains(layer.Name)) continue;
            groups[layer.Name] = canvas.Layer(SafeId(layer.Name), new SvgStyle
            {
                Stroke = ColorCss(layer.Color, dark),
                StrokeWidth = o.LineWidth,
                Fill = "none",
                Dash = DashPattern(layer.LineType, document.LineTypeScale, scale),
            });
        }

        foreach (var e in entities)
        {
            var g = groups.TryGetValue(e.Layer, out var lg) ? lg : canvas;
            string? colorOverride = e.Color is AciColor.ByLayer or AciColor.ByBlock ? null : ColorCss(e.Color, dark);
            string ink = colorOverride ?? ColorCss(document.GetLayer(e.Layer)?.Color ?? 7, dark);
            var stroke = colorOverride is null ? null : new SvgStyle { Stroke = colorOverride };
            switch (e)
            {
                case CadLine l: g.Line(l.Start.XY, l.End.XY, stroke); break;
                case CadPolyline p:
                {
                    var pts = p.TessellatedPoints(o.ArcStepDegrees);
                    if (pts.Count >= 2) g.Polyline(pts.Select(v => v.XY), p.IsClosed, stroke);
                    break;
                }
                case CadCircle c: g.Circle(c.Center.XY, c.Radius, stroke); break;
                case CadArc a: g.Arc(a.Center.XY, a.Radius, a.StartAngle * Math.PI / 180, a.SweepAngle * Math.PI / 180, stroke); break;
                case CadPoint pt: g.Marker(pt.Position.XY, 1.5, new SvgStyle { Fill = ink, Stroke = "none" }); break;
                case CadFace3D f: g.Polyline(f.Corners.Select(v => v.XY), true, stroke); break;
                case CadSolid s:
                {
                    var ring = s.Corners.Select(v => v.XY).ToArray();
                    if (Math.Abs(Polygon2.SignedArea(ring)) > 1e-12)
                        g.Polygon(ring, new SvgStyle { Fill = ink, Stroke = ink, StrokeWidth = 0.5, LineJoin = "round" });
                    break;
                }
                case CadText t:
                    g.Text(t.Position.XY, t.Value, TextStyle(ink, t.Height, scale, Anchor(t.HorizontalAlignment)), t.Rotation, default, Baseline(t.VerticalAlignment));
                    break;
                case CadMText m: DrawMText(g, m, ink, scale); break;
            }
        }
        return canvas;
    }

    /// <summary>Renders the document to an SVG string.</summary>
    public static string ToSvg(CadDocument document, CadSvgOptions? options = null) => ToCanvas(document, options).ToSvg();

    /// <summary>Renders the document to an SVG file.</summary>
    public static void Save(CadDocument document, string path, CadSvgOptions? options = null) =>
        File.WriteAllText(path, ToSvg(document, options), new UTF8Encoding(false));

    private static void DrawMText(SvgGroup g, CadMText m, string ink, double scale)
    {
        string[] lines = m.Value.Split('\n');
        double r = m.Rotation * Math.PI / 180;
        var down = new Vec2(Math.Sin(r), -Math.Cos(r));
        int col = (m.AttachmentPoint - 1) % 3, row = (m.AttachmentPoint - 1) / 3;
        double spacing = m.Height * 5.0 / 3.0;
        double total = (lines.Length - 1) * spacing + m.Height;
        double firstTop = -row * 0.5 * total;
        var style = TextStyle(ink, m.Height, scale, col switch { 0 => "start", 1 => "middle", _ => "end" });
        for (int k = 0; k < lines.Length; k++)
        {
            if (lines[k].Length == 0) continue;
            var p = m.Position.XY + down * (firstTop + k * spacing + m.Height);
            g.Text(p, lines[k], style, m.Rotation, default, null);
        }
    }

    private static SvgStyle TextStyle(string ink, double height, double scale, string anchor) =>
        new() { Fill = ink, Stroke = "none", FontSize = Math.Max(1, height * scale / 0.7), TextAnchor = anchor };

    private static string Anchor(TextHorizontalAlignment a) => a switch
    {
        TextHorizontalAlignment.Center or TextHorizontalAlignment.Middle or TextHorizontalAlignment.Aligned or TextHorizontalAlignment.Fit => "middle",
        TextHorizontalAlignment.Right => "end",
        _ => "start",
    };

    private static string? Baseline(TextVerticalAlignment v) => v switch
    {
        TextVerticalAlignment.Middle => "middle",
        TextVerticalAlignment.Top => "hanging",
        _ => null,
    };

    private static BoundingBox2 Extents(IEnumerable<CadEntity> entities)
    {
        var box = BoundingBox2.Empty;
        foreach (var e in entities)
        {
            var b = e.Bounds();
            if (b.IsEmpty) continue;
            box = box.Include(b.Min.XY).Include(b.Max.XY);
        }
        if (box.IsEmpty) return new BoundingBox2(Vec2.Zero, new Vec2(1, 1));
        return box;
    }

    /// <summary>CSS colour for an ACI index; ACI 7 adapts to the background.</summary>
    public static string ColorCss(int aci, bool darkBackground = false)
    {
        aci = Math.Clamp(Math.Abs(aci), 1, 255);
        if (aci == 7) return darkBackground ? "#ffffff" : "#191919";
        var c = AciColor.ToRgba(aci);
        // Very light colours (e.g. ACI 2 yellow) are darkened slightly for legibility on white.
        return !darkBackground && c.Luminance > 0.85 && aci != 255 && aci < 250 ? c.Shade(0.8).ToHex() : c.ToHex();
    }

    private static string? DashPattern(string lineType, double ltScale, double pxPerUnit)
    {
        double[]? p = lineType.ToUpperInvariant() switch
        {
            "CENTER" => [1.25, 0.25, 0.25, 0.25],
            "DASHED" => [0.5, 0.25],
            "HIDDEN" => [0.25, 0.125],
            "DASHDOT" => [0.5, 0.25, 0.01, 0.25],
            "DOT" => [0.01, 0.25],
            "PHANTOM" => [1.25, 0.25, 0.25, 0.25, 0.25, 0.25],
            _ => null,
        };
        if (p is null) return null;
        // Keep dashes legible: at least 2 px per element.
        double f = Math.Max(ltScale * pxPerUnit, 2 / p.Where(x => x > 0.02).Min());
        return string.Join(' ', p.Select(x => SvgWriter.Num(Math.Max(1, x * f))));
    }

    private static string SafeId(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name) sb.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        if (sb.Length == 0 || char.IsAsciiDigit(sb[0])) sb.Insert(0, "layer-");
        return sb.ToString();
    }
}
