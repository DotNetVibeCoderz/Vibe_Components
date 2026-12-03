using System.Globalization;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Triangulation;

namespace CivilEngineering.CAD.Drawing;

/// <summary>A footprint to draw: outline (with optional holes) and an optional label.</summary>
/// <param name="Outline">Footprint polygon in drawing units (metres by default).</param>
/// <param name="Label">Label drawn at the centroid; null for none.</param>
public sealed record PlanFootprint(Polygon2 Outline, string? Label = null);

/// <summary>Options for <see cref="PlanDrawing"/>. Lengths are in drawing units.</summary>
public sealed record PlanOptions
{
    /// <summary>Fill footprints with SOLID triangles (DXF R12-compatible hatch substitute).</summary>
    public bool Fill { get; init; } = true;

    /// <summary>ACI colour of the fill (9 = light grey).</summary>
    public int FillColor { get; init; } = AciColor.LightGray;

    /// <summary>ACI colour of outlines.</summary>
    public int OutlineColor { get; init; } = AciColor.White;

    /// <summary>Label text height.</summary>
    public double TextHeight { get; init; } = 0.5;

    /// <summary>Append the net area (m², assuming metre units) under each label.</summary>
    public bool ShowArea { get; init; } = true;

    /// <summary>Draw overall extent dimensions below and left of the plan.</summary>
    public bool ShowOverallDimensions { get; init; } = true;

    /// <summary>Draw a dimension along every edge of each outer ring.</summary>
    public bool ShowEdgeDimensions { get; init; }

    /// <summary>Gap between the plan extents and the overall dimension lines.</summary>
    public double DimensionOffset { get; init; } = 2.0;

    /// <summary>Dimension text height.</summary>
    public double DimensionTextHeight { get; init; } = 0.35;

    public string OutlineLayer { get; init; } = "A-FOOTPRINT";
    public string FillLayer { get; init; } = "A-FOOTPRINT-FILL";
    public string LabelLayer { get; init; } = "A-ANNO-TEXT";
    public string DimensionLayer { get; init; } = "A-ANNO-DIMS";
}

/// <summary>
/// Site or floor plan drawing from building footprints: closed outlines (holes as separate rings),
/// optional solid fill, centroid labels with areas and overall/edge dimensions.
/// </summary>
/// <example>
/// <code>
/// var doc = PlanDrawing.Create([new PlanFootprint(Polygon2.Rectangle(18, 14), "Office")]);
/// DxfWriter.Save(doc, "plan.dxf");
/// CadSvgExporter.Save(doc, "plan.svg");
/// </code>
/// </example>
public static class PlanDrawing
{
    /// <summary>Creates a new document containing the plan.</summary>
    public static CadDocument Create(IEnumerable<PlanFootprint> footprints, PlanOptions? options = null)
    {
        var doc = new CadDocument(DrawingUnits.Meters);
        Draw(doc, footprints, options);
        return doc;
    }

    /// <summary>Creates a plan from bare polygons (labelled "1", "2", …).</summary>
    public static CadDocument Create(IEnumerable<Polygon2> footprints, PlanOptions? options = null) =>
        Create(footprints.Select((p, i) => new PlanFootprint(p, (i + 1).ToString(CultureInfo.InvariantCulture))), options);

    /// <summary>Draws footprints into a document; returns the number of entities added.</summary>
    /// <exception cref="ArgumentException">No footprints were given.</exception>
    public static int Draw(CadDocument document, IEnumerable<PlanFootprint> footprints, PlanOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(footprints);
        var o = options ?? new PlanOptions();
        var list = footprints.ToList();
        if (list.Count == 0) throw new ArgumentException("At least one footprint is required.", nameof(footprints));
        int before = document.Entities.Count;
        if (o.Fill) document.AddLayer(new CadLayer(o.FillLayer, o.FillColor));
        document.AddLayer(new CadLayer(o.OutlineLayer, o.OutlineColor));
        document.AddLayer(new CadLayer(o.LabelLayer, AciColor.White));
        if (o.ShowOverallDimensions || o.ShowEdgeDimensions) document.AddLayer(new CadLayer(o.DimensionLayer, AciColor.Cyan));

        var extents = BoundingBox2.Empty;
        foreach (var fp in list)
        {
            var poly = fp.Outline.Normalized();
            extents = extents.Union(poly.Bounds);
            if (o.Fill)
            {
                var (verts, tris) = EarClipping.Triangulate(poly);
                foreach (var t in tris)
                    document.Add(new CadSolid(verts[t.A].ToVec3(), verts[t.B].ToVec3(), verts[t.C].ToVec3()) { Layer = o.FillLayer });
            }
            document.Add(CadPolyline.FromPoints(poly.Outer, closed: true) with { Layer = o.OutlineLayer });
            foreach (var hole in poly.Holes)
                document.Add(CadPolyline.FromPoints(hole, closed: true) with { Layer = o.OutlineLayer });

            if (fp.Label is not null || o.ShowArea)
            {
                var c = poly.Centroid;
                if (!poly.Contains(c)) c = InteriorPoint(poly);
                if (fp.Label is not null)
                    document.Add(new CadText(c.ToVec3(), fp.Label, o.TextHeight)
                    {
                        Layer = o.LabelLayer,
                        HorizontalAlignment = TextHorizontalAlignment.Center,
                        VerticalAlignment = o.ShowArea ? TextVerticalAlignment.Bottom : TextVerticalAlignment.Middle,
                    });
                if (o.ShowArea)
                    document.Add(new CadText((c - new Vec2(0, o.TextHeight * 0.3)).ToVec3(),
                        poly.Area.ToString("0.0", CultureInfo.InvariantCulture) + " m²", o.TextHeight * 0.7)
                    {
                        Layer = o.LabelLayer,
                        HorizontalAlignment = TextHorizontalAlignment.Center,
                        VerticalAlignment = TextVerticalAlignment.Top,
                    });
            }

            if (o.ShowEdgeDimensions)
            {
                var ring = poly.Outer; // CCW: right of each edge is outside
                for (int i = 0; i < ring.Count; i++)
                    CadDimensions.AddLinear(document, ring[i], ring[(i + 1) % ring.Count], -o.DimensionOffset * 0.5, o.DimensionLayer, o.DimensionTextHeight);
            }
        }

        if (o.ShowOverallDimensions && !extents.IsEmpty)
        {
            double off = o.DimensionOffset + (o.ShowEdgeDimensions ? o.DimensionOffset : 0);
            var bl = extents.Min;
            CadDimensions.AddLinear(document, bl, new Vec2(extents.Max.X, bl.Y), -off, o.DimensionLayer, o.DimensionTextHeight);
            CadDimensions.AddLinear(document, bl, new Vec2(bl.X, extents.Max.Y), off, o.DimensionLayer, o.DimensionTextHeight);
        }
        return document.Entities.Count - before;
    }

    /// <summary>A point inside a concave polygon: midpoint of the widest horizontal interior span at mid height.</summary>
    private static Vec2 InteriorPoint(Polygon2 poly)
    {
        var b = poly.Bounds;
        double y = b.Center.Y;
        var xs = new List<double>();
        void Cross(IReadOnlyList<Vec2> ring)
        {
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                Vec2 a = ring[j], c = ring[i];
                if ((a.Y > y) != (c.Y > y)) xs.Add(a.X + (y - a.Y) * (c.X - a.X) / (c.Y - a.Y));
            }
        }
        Cross(poly.Outer);
        foreach (var h in poly.Holes) Cross(h);
        xs.Sort();
        double best = -1, bx = b.Center.X;
        for (int i = 0; i + 1 < xs.Count; i += 2)
            if (xs[i + 1] - xs[i] > best) { best = xs[i + 1] - xs[i]; bx = (xs[i] + xs[i + 1]) / 2; }
        return new Vec2(bx, y);
    }
}
