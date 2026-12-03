using System.Text;
using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;

namespace CivilEngineering.BIM.Quantities;

/// <summary>Where a quantity came from.</summary>
public enum QuantitySource
{
    /// <summary>All values from IfcElementQuantity (authoring-tool base quantities).</summary>
    ElementQuantity,

    /// <summary>All values measured on the extracted geometry.</summary>
    Geometry,

    /// <summary>Some values from IfcElementQuantity, the rest from geometry.</summary>
    Mixed,

    /// <summary>Neither quantities nor geometry were available (count only).</summary>
    None,
}

/// <summary>What <see cref="ElementQuantities.Area"/> measures for an element.</summary>
public enum AreaKind
{
    /// <summary>No area reported.</summary>
    None,

    /// <summary>One face of a wall-like element (m²).</summary>
    SideArea,

    /// <summary>Top (plan) area of a slab, roof, covering or footing (m²).</summary>
    TopArea,

    /// <summary>Opening area of a door or window (m²).</summary>
    OpeningArea,

    /// <summary>Total surface area (m²) for other elements.</summary>
    SurfaceArea,
}

/// <summary>Quantities of one element in SI units.</summary>
/// <param name="ElementId">STEP id.</param>
/// <param name="GlobalId">GlobalId.</param>
/// <param name="Name">Element name.</param>
/// <param name="IfcType">Canonical IFC type.</param>
/// <param name="Storey">Storey name, or null.</param>
/// <param name="Material">First material name, or null.</param>
/// <param name="Volume">Volume in m³.</param>
/// <param name="Area">Area in m² (meaning given by <paramref name="AreaKind"/>).</param>
/// <param name="AreaKind">Meaning of <paramref name="Area"/>.</param>
/// <param name="Length">Length in m for linear members (beams, columns, members, piles, pipes, ducts, railings).</param>
/// <param name="Count">Always 1 (convenient for grouping).</param>
/// <param name="Source">Origin of the values.</param>
public sealed record ElementQuantities(
    int ElementId, string GlobalId, string? Name, string IfcType, string? Storey, string? Material,
    double? Volume, double? Area, AreaKind AreaKind, double? Length, int Count, QuantitySource Source)
{
    /// <summary>
    /// Gross volume in m³ (before openings): IfcElementQuantity GrossVolume, else the unvoided geometry
    /// (<see cref="ElementGeometry.GrossMesh"/>). Equal to <see cref="Volume"/> for elements without openings.
    /// </summary>
    public double? GrossVolume { get; init; }

    /// <summary>Gross area in m² (GrossSideArea / GrossArea, or measured on the unvoided geometry), same meaning as <see cref="Area"/>.</summary>
    public double? GrossArea { get; init; }
}

/// <summary>Aggregated quantities of a group.</summary>
/// <param name="Key">Group key (type, storey, material, …).</param>
/// <param name="Count">Number of elements.</param>
/// <param name="Volume">Total volume (m³).</param>
/// <param name="Area">Total area (m²).</param>
/// <param name="Length">Total length (m).</param>
public sealed record QuantityGroup(string Key, int Count, double Volume, double Area, double Length)
{
    /// <summary>Total gross volume (m³, before openings).</summary>
    public double GrossVolume { get; init; }

    /// <summary>Total gross area (m², before openings).</summary>
    public double GrossArea { get; init; }
}

/// <summary>
/// Quantity takeoff: per-element volume, area (wall side area, slab top area, opening area) and length
/// for linear members, preferring IfcElementQuantity values (Qto_*BaseQuantities: NetVolume/GrossVolume,
/// NetSideArea/GrossSideArea, NetArea/GrossArea, Length) and measuring the geometry otherwise.
/// Groups by type, storey or material and exports CSV.
/// </summary>
/// <example>
/// <code>
/// var qto = QuantityTakeoff.Compute(model);
/// foreach (var g in qto.ByType()) Console.WriteLine($"{g.Key}: {g.Count} pcs, {g.Volume:F2} m³");
/// File.WriteAllText("qto.csv", qto.ToCsv());
/// </code>
/// </example>
public sealed class QuantityTakeoff
{
    private QuantityTakeoff(IReadOnlyList<ElementQuantities> items) => Items = items;

    /// <summary>Per-element quantities, in element id order.</summary>
    public IReadOnlyList<ElementQuantities> Items { get; }

    /// <summary>Computes the takeoff for every element of a model.</summary>
    /// <param name="model">The model.</param>
    /// <param name="geometry">Extracted geometry; extracted on demand when null and needed.</param>
    /// <param name="preferIfcQuantities">Use IfcElementQuantity values when present.</param>
    /// <remarks>
    /// Volumes and areas are net: openings (IfcRelVoidsElement) are cut from their hosts by the geometry extractor.
    /// Hosts whose quantity sets give only gross values are measured on the net geometry; gross values stay in
    /// <see cref="ElementQuantities.GrossVolume"/> and <see cref="ElementQuantities.GrossArea"/>.
    /// </remarks>
    public static QuantityTakeoff Compute(IfcModel model, ModelGeometry? geometry = null, bool preferIfcQuantities = true)
    {
        ArgumentNullException.ThrowIfNull(model);
        var elements = model.Elements;
        bool needGeometry = geometry is null && (!preferIfcQuantities || elements.Any(e => e.QuantitySets.Count == 0));
        if (needGeometry) geometry = IfcGeometryExtractor.ExtractModel(model);
        else if (geometry is null)
        {
            // Hosts with openings but only gross base quantities: measure their net geometry.
            var hosts = elements.Where(e => e.OpeningIds.Count > 0 && e.GetQuantity("NetVolume") is null).ToList();
            if (hosts.Count > 0) geometry = new IfcGeometryExtractor(model).ExtractAll(hosts);
        }
        var byId = geometry?.Elements.ToDictionary(g => g.Element.Id) ?? [];
        var list = new List<ElementQuantities>(elements.Count);
        foreach (var e in elements)
            list.Add(Measure(e, byId.GetValueOrDefault(e.Id), preferIfcQuantities));
        return new QuantityTakeoff(list);
    }

    /// <summary>Quantities of one element (net of subtracted openings; gross kept in the Gross* properties).</summary>
    public static ElementQuantities Measure(BimElement e, ElementGeometry? g, bool preferIfcQuantities = true)
    {
        var kind = Classify(e);
        AreaKind areaKind = kind switch
        {
            Category.Wall => AreaKind.SideArea,
            Category.Slab => AreaKind.TopArea,
            Category.Opening => AreaKind.OpeningArea,
            Category.Linear => AreaKind.None,
            _ => AreaKind.SurfaceArea,
        };
        int fromQto = 0, fromGeo = 0;
        // Geometry is net while the quantity set only has gross values: the geometry wins for net quantities.
        bool geometryIsNet = g is not null && g.SubtractedOpenings > 0;

        double? volume = null, grossVolume = null;
        if (preferIfcQuantities)
        {
            volume = e.GetQuantity("NetVolume");
            if (volume is null && !geometryIsNet) volume = e.GetQuantity("GrossVolume", "Volume");
            grossVolume = e.GetQuantity("GrossVolume");
        }
        if (volume is not null) fromQto++;
        else if (g is not null) { volume = Math.Abs(g.Mesh.Volume); fromGeo++; }
        grossVolume ??= g is not null ? Math.Abs(g.GrossMesh.Volume) : e.OpeningIds.Count == 0 ? volume : null;

        double? area = null, grossArea = null;
        if (areaKind != AreaKind.None)
        {
            if (preferIfcQuantities)
            {
                (string net, string gross, string? other) = areaKind switch
                {
                    AreaKind.SideArea => ("NetSideArea", "GrossSideArea", (string?)null),
                    AreaKind.TopArea => ("NetArea", "GrossArea", null),
                    AreaKind.OpeningArea => ("Area", "Area", null),
                    _ => ("NetSurfaceArea", "GrossSurfaceArea", "OuterSurfaceArea"),
                };
                area = e.GetQuantity(net);
                if (area is null && (!geometryIsNet || areaKind == AreaKind.OpeningArea))
                    area = other is null ? e.GetQuantity(gross) : e.GetQuantity(gross, other);
                grossArea = e.GetQuantity(gross);
            }
            if (area is null && areaKind == AreaKind.OpeningArea && e.Entity[8].IsNumber && e.Entity[9].IsNumber)
            {
                double s = e.Model.LengthUnitScale;
                area = e.Entity[8].AsDouble() * s * e.Entity[9].AsDouble() * s; // OverallHeight × OverallWidth
                fromQto++;
            }
            else if (area is not null) fromQto++;
            else if (g is not null)
            {
                area = MeasureArea(areaKind, g.Mesh);
                fromGeo++;
            }
            grossArea ??= g is not null && areaKind != AreaKind.OpeningArea ? MeasureArea(areaKind, g.GrossMesh)
                : e.OpeningIds.Count == 0 ? area : null;
        }

        double? length = null;
        if (kind == Category.Linear)
        {
            length = preferIfcQuantities ? e.GetQuantity("Length", "NetLength", "GrossLength") : null;
            if (length is not null) fromQto++;
            else if (g is not null)
            {
                length = g.SweepLength ?? MaxExtent(g);
                fromGeo++;
            }
        }

        var source = fromQto > 0 && fromGeo > 0 ? QuantitySource.Mixed
            : fromQto > 0 ? QuantitySource.ElementQuantity
            : fromGeo > 0 ? QuantitySource.Geometry
            : QuantitySource.None;
        return new ElementQuantities(e.Id, e.GlobalId, e.Name, e.IfcType, e.StoreyName, e.Material, volume, area, areaKind, length, 1, source)
        {
            GrossVolume = grossVolume,
            GrossArea = grossArea,
        };
    }

    private static double MeasureArea(AreaKind kind, Mesh mesh) => kind switch
    {
        AreaKind.SideArea => SideArea(mesh),
        AreaKind.TopArea => TopArea(mesh),
        AreaKind.OpeningArea => SideArea(mesh),
        _ => mesh.SurfaceArea,
    };

    /// <summary>Area of upward-facing triangles (normal z &gt; 0.7), i.e. the plan top area (m²).</summary>
    public static double TopArea(Mesh mesh)
    {
        double a = 0;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (p, q, r) = mesh.Triangle(t);
            var n = Vec3.Cross(q - p, r - p);
            double len = n.Length;
            if (len > 0 && n.Z / len > 0.7) a += 0.5 * len;
        }
        return a;
    }

    /// <summary>
    /// One side of a wall-like solid (m²): vertical faces are binned by horizontal normal direction
    /// (folded so opposite faces share a bin, 5° bins); half the largest bin's area.
    /// </summary>
    public static double SideArea(Mesh mesh)
    {
        var bins = new double[36];
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (p, q, r) = mesh.Triangle(t);
            var n = Vec3.Cross(q - p, r - p);
            double len = n.Length;
            if (len <= 0 || Math.Abs(n.Z / len) > 0.3) continue;
            double ang = Math.Atan2(n.Y, n.X);
            if (ang < 0) ang += Math.PI;
            if (ang >= Math.PI) ang -= Math.PI;
            int bin = Math.Min(35, (int)(ang / Math.PI * 36 + 0.5) % 36);
            bins[bin] += 0.5 * len;
        }
        return bins.Max() / 2;
    }

    private static double MaxExtent(ElementGeometry g)
    {
        var s = g.Bounds.Size;
        return Math.Max(s.X, Math.Max(s.Y, s.Z));
    }

    private enum Category { Wall, Slab, Opening, Linear, Other }

    private static Category Classify(BimElement e)
    {
        if (e.IsA("IfcWall") || e.IsA("IfcCurtainWall") || e.IsA("IfcPlate")) return Category.Wall;
        if (e.IsA("IfcSlab") || e.IsA("IfcRoof") || e.IsA("IfcCovering") || e.IsA("IfcFooting") || e.IsA("IfcPavement") || e.IsA("IfcCourse")) return Category.Slab;
        if (e.IsA("IfcDoor") || e.IsA("IfcWindow")) return Category.Opening;
        if (e.IsA("IfcBeam") || e.IsA("IfcColumn") || e.IsA("IfcMember") || e.IsA("IfcPile") || e.IsA("IfcFlowSegment") || e.IsA("IfcRailing") || e.IsA("IfcReinforcingBar") || e.IsA("IfcTendon") || e.IsA("IfcKerb")) return Category.Linear;
        return Category.Other;
    }

    /// <summary>Groups items by a key.</summary>
    public IReadOnlyList<QuantityGroup> GroupBy(Func<ElementQuantities, string?> key) =>
        Items.GroupBy(i => key(i) ?? "(none)")
            .Select(g => new QuantityGroup(g.Key, g.Sum(i => i.Count), g.Sum(i => i.Volume ?? 0), g.Sum(i => i.Area ?? 0), g.Sum(i => i.Length ?? 0))
            {
                GrossVolume = g.Sum(i => i.GrossVolume ?? i.Volume ?? 0),
                GrossArea = g.Sum(i => i.GrossArea ?? i.Area ?? 0),
            })
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

    /// <summary>Totals per IFC type.</summary>
    public IReadOnlyList<QuantityGroup> ByType() => GroupBy(i => i.IfcType);

    /// <summary>Totals per storey.</summary>
    public IReadOnlyList<QuantityGroup> ByStorey() => GroupBy(i => i.Storey);

    /// <summary>Totals per material.</summary>
    public IReadOnlyList<QuantityGroup> ByMaterial() => GroupBy(i => i.Material);

    /// <summary>Totals per storey and type ("Level 1 / IfcWall").</summary>
    public IReadOnlyList<QuantityGroup> ByStoreyAndType() => GroupBy(i => $"{i.Storey ?? "(none)"} / {i.IfcType}");

    /// <summary>Grand total over all items.</summary>
    public QuantityGroup Total => new("Total", Items.Sum(i => i.Count), Items.Sum(i => i.Volume ?? 0), Items.Sum(i => i.Area ?? 0), Items.Sum(i => i.Length ?? 0))
    {
        GrossVolume = Items.Sum(i => i.GrossVolume ?? i.Volume ?? 0),
        GrossArea = Items.Sum(i => i.GrossArea ?? i.Area ?? 0),
    };

    /// <summary>Per-element CSV (SI units).</summary>
    public string ToCsv()
    {
        var sb = new StringBuilder("GlobalId,IfcType,Name,Storey,Material,Volume_m3,Area_m2,AreaKind,Length_m,Count,Source\r\n");
        foreach (var i in Items)
            Csv.Row(sb, i.GlobalId, i.IfcType, i.Name, i.Storey, i.Material,
                i.Volume is double v ? Csv.Num(v) : "", i.Area is double a ? Csv.Num(a) : "", i.AreaKind.ToString(),
                i.Length is double l ? Csv.Num(l) : "", i.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), i.Source.ToString());
        return sb.ToString();
    }

    /// <summary>CSV of grouped totals (e.g. from <see cref="ByType"/>).</summary>
    public static string ToCsv(IEnumerable<QuantityGroup> groups, string keyHeader = "Group")
    {
        var sb = new StringBuilder();
        Csv.Row(sb, keyHeader, "Count", "Volume_m3", "Area_m2", "Length_m");
        foreach (var g in groups)
            Csv.Row(sb, g.Key, g.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Csv.Num(g.Volume), Csv.Num(g.Area), Csv.Num(g.Length));
        return sb.ToString();
    }
}
