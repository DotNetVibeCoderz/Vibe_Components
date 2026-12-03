using CivilEngineering.GIS.Features;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.Operation.Buffer;
using NetTopologySuite.Operation.Union;
using NetTopologySuite.Operation.Valid;
using NetTopologySuite.Simplify;
using Nts = NetTopologySuite.Geometries;

namespace CivilEngineering.Integrations.NetTopologySuite;

/// <summary>End cap style for buffers of lines and points.</summary>
public enum BufferCap
{
    /// <summary>Semicircular ends (default).</summary>
    Round,
    /// <summary>Ends cut square at the line end.</summary>
    Flat,
    /// <summary>Ends extended by the buffer distance and cut square.</summary>
    Square,
}

/// <summary>
/// Planar overlay and validity operations on CivilEngineering.GIS geometries, computed by NetTopologySuite
/// (JTS port; OverlayNG with snapping fallback). Distances and tolerances are in coordinate units, so use projected
/// coordinates (metres) for metric buffers: on lon/lat data a distance of 1 means one degree.
/// </summary>
public static class NtsOperations
{
    private static readonly Nts.GeometryFactory Factory = NtsConverter.CreateFactory();

    private static Nts.Geometry N(GeoGeometry g) => g.ToNts(Factory);

    /// <summary>Union of two geometries (shared boundaries dissolved).</summary>
    public static GeoGeometry Union(this GeoGeometry a, GeoGeometry b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return N(a).Union(N(b)).ToGeo();
    }

    /// <summary>
    /// Union of many geometries with NTS cascaded unary union (fast for thousands of polygons). Returns an empty
    /// collection when the input is empty.
    /// </summary>
    public static GeoGeometry UnionAll(this IEnumerable<GeoGeometry> geometries)
    {
        ArgumentNullException.ThrowIfNull(geometries);
        var list = geometries.Select(N).ToList();
        if (list.Count == 0) return new GeoGeometryCollection([]);
        return (UnaryUnionOp.Union(list, Factory) ?? Factory.CreateGeometryCollection()).ToGeo();
    }

    /// <summary>Intersection (the part common to both).</summary>
    public static GeoGeometry Intersection(this GeoGeometry a, GeoGeometry b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return N(a).Intersection(N(b)).ToGeo();
    }

    /// <summary>Difference: the part of <paramref name="a"/> not in <paramref name="b"/>.</summary>
    public static GeoGeometry Difference(this GeoGeometry a, GeoGeometry b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return N(a).Difference(N(b)).ToGeo();
    }

    /// <summary>Symmetric difference: the parts in exactly one of the two.</summary>
    public static GeoGeometry SymmetricDifference(this GeoGeometry a, GeoGeometry b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return N(a).SymmetricDifference(N(b)).ToGeo();
    }

    /// <summary>
    /// Buffer by <paramref name="distance"/> (negative shrinks polygons). Unlike the GIS module's per-part buffer,
    /// overlapping parts of the result are unioned into valid polygons.
    /// </summary>
    /// <param name="geometry">Input geometry.</param>
    /// <param name="distance">Buffer distance in coordinate units.</param>
    /// <param name="quadrantSegments">Segments used to approximate a quarter circle.</param>
    /// <param name="cap">End cap style for lines and points.</param>
    public static GeoGeometry Buffer(this GeoGeometry geometry, double distance, int quadrantSegments = 8, BufferCap cap = BufferCap.Round)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentOutOfRangeException.ThrowIfLessThan(quadrantSegments, 1);
        var parameters = new BufferParameters(quadrantSegments, cap switch
        {
            BufferCap.Flat => EndCapStyle.Flat,
            BufferCap.Square => EndCapStyle.Square,
            _ => EndCapStyle.Round,
        });
        return N(geometry).Buffer(distance, parameters).ToGeo();
    }

    /// <summary>True when the geometry is valid under the OGC Simple Features rules (no self-intersections, holes inside shells, ...).</summary>
    public static bool IsValid(this GeoGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return N(geometry).IsValid;
    }

    /// <summary>The first validity error with its location, or null when the geometry is valid.</summary>
    public static string? ValidationError(this GeoGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        var error = new IsValidOp(N(geometry)).ValidationError;
        return error is null ? null : $"{error.Message} at ({error.Coordinate?.X}, {error.Coordinate?.Y})";
    }

    /// <summary>
    /// Repairs an invalid geometry with NTS <c>GeometryFixer</c> (self-intersecting rings are split, collapsed parts
    /// removed) while keeping as much of the original as possible. Valid input is returned unchanged in shape.
    /// </summary>
    public static GeoGeometry MakeValid(this GeoGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return GeometryFixer.Fix(N(geometry)).ToGeo();
    }

    /// <summary>
    /// Simplifies with tolerance <paramref name="tolerance"/> (coordinate units). With <paramref name="preserveTopology"/>
    /// (default) rings never self-intersect or swallow holes; otherwise plain Douglas–Peucker is used.
    /// </summary>
    public static GeoGeometry Simplify(this GeoGeometry geometry, double tolerance, bool preserveTopology = true)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        var g = N(geometry);
        return (preserveTopology ? TopologyPreservingSimplifier.Simplify(g, tolerance) : DouglasPeuckerSimplifier.Simplify(g, tolerance)).ToGeo();
    }

    /// <summary>Convex hull.</summary>
    public static GeoGeometry ConvexHull(this GeoGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return N(geometry).ConvexHull().ToGeo();
    }

    /// <summary>True when the geometries share any point.</summary>
    public static bool Intersects(this GeoGeometry a, GeoGeometry b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return N(a).Intersects(N(b));
    }

    /// <summary>Minimum planar distance between the geometries (coordinate units).</summary>
    public static double DistanceTo(this GeoGeometry a, GeoGeometry b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return N(a).Distance(N(b));
    }

    /// <summary>
    /// Dissolves features by the string value of <paramref name="column"/>: geometries of each group are unioned and the
    /// result carries the key column plus a <c>count</c> column. Null keys form their own group.
    /// </summary>
    public static FeatureCollection Dissolve(this FeatureCollection features, string column)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentException.ThrowIfNullOrEmpty(column);
        var result = new FeatureCollection(features.Epsg);
        foreach (var (key, members) in features.GroupBy(column).Groups)
        {
            var geometry = members.Where(f => f.Geometry is not null).Select(f => f.Geometry!).UnionAll();
            result.Add(geometry, new Dictionary<string, object?> { [column] = key, ["count"] = (double)members.Count });
        }
        return result;
    }
}
