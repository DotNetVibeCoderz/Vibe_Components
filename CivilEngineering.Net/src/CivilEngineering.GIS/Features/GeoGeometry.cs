using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Crs;
using CivilEngineering.GIS.Geodesy;

namespace CivilEngineering.GIS.Features;

/// <summary>GeoJSON / OGC Simple Features geometry kinds.</summary>
public enum GeoGeometryType
{
    /// <summary>Single position.</summary>
    Point,
    /// <summary>Sequence of positions.</summary>
    LineString,
    /// <summary>Exterior ring with optional holes.</summary>
    Polygon,
    /// <summary>Set of points.</summary>
    MultiPoint,
    /// <summary>Set of line strings.</summary>
    MultiLineString,
    /// <summary>Set of polygons.</summary>
    MultiPolygon,
    /// <summary>Heterogeneous set of geometries.</summary>
    GeometryCollection,
}

/// <summary>
/// Base class of the immutable vector geometries (OGC Simple Features / GeoJSON RFC 7946 model).
/// Coordinates are <see cref="Vec2"/>: (longitude, latitude) in degrees for geographic data, or
/// (easting, northing) in metres for projected data. Planar measures (<see cref="Length"/>, <see cref="Area"/>)
/// are in coordinate units; geodesic measures assume (lon, lat) degrees on WGS 84 and return metres / m².
/// </summary>
public abstract class GeoGeometry
{
    /// <summary>The geometry kind.</summary>
    public abstract GeoGeometryType Type { get; }

    /// <summary>All vertex positions, in storage order.</summary>
    public abstract IEnumerable<Vec2> Coordinates();

    /// <summary>Axis-aligned bounding box of all vertices.</summary>
    public BoundingBox2 Bounds => BoundingBox2.FromPoints(Coordinates());

    /// <summary>Planar length (coordinate units): sum of line lengths, or polygon ring perimeters.</summary>
    public abstract double Length { get; }

    /// <summary>Planar area (coordinate units squared) of polygonal parts, holes subtracted; 0 for points and lines.</summary>
    public abstract double Area { get; }

    /// <summary>
    /// Centroid of the highest-dimension parts: area-weighted for polygons, length-weighted for lines,
    /// arithmetic mean for points.
    /// </summary>
    public abstract Vec2 Centroid { get; }

    /// <summary>Geodesic (Vincenty, WGS 84) length in metres, assuming (lon, lat) coordinates.</summary>
    public abstract double GeodesicLength();

    /// <summary>Geodesic area on WGS 84 in m², assuming (lon, lat) coordinates (see <see cref="Geodesic.PolygonArea"/>).</summary>
    public abstract double GeodesicArea();

    /// <summary>Returns a copy with every coordinate mapped through <paramref name="map"/>.</summary>
    public abstract GeoGeometry Transform(Func<Vec2, Vec2> map);

    /// <summary>Re-projects the geometry with a coordinate transformer.</summary>
    public GeoGeometry Transform(CoordinateTransformer transformer)
    {
        ArgumentNullException.ThrowIfNull(transformer);
        return Transform(transformer.Transform);
    }

    /// <summary>True when <paramref name="p"/> lies inside a polygonal part (holes excluded). Always false for points/lines.</summary>
    public virtual bool Contains(Vec2 p) => false;

    internal static Vec2[] Copy(IEnumerable<Vec2> points) => [.. points];

    internal static double PathLength(IReadOnlyList<Vec2> pts)
    {
        double l = 0;
        for (int i = 1; i < pts.Count; i++) l += Vec2.Distance(pts[i - 1], pts[i]);
        return l;
    }
}

/// <summary>A single position.</summary>
public sealed class GeoPoint(Vec2 position) : GeoGeometry
{
    /// <summary>The position.</summary>
    public Vec2 Position { get; } = position;

    /// <summary>Creates a point from X (longitude/easting) and Y (latitude/northing).</summary>
    public GeoPoint(double x, double y) : this(new Vec2(x, y)) { }

    /// <inheritdoc />
    public override GeoGeometryType Type => GeoGeometryType.Point;
    /// <inheritdoc />
    public override IEnumerable<Vec2> Coordinates() { yield return Position; }
    /// <inheritdoc />
    public override double Length => 0;
    /// <inheritdoc />
    public override double Area => 0;
    /// <inheritdoc />
    public override Vec2 Centroid => Position;
    /// <inheritdoc />
    public override double GeodesicLength() => 0;
    /// <inheritdoc />
    public override double GeodesicArea() => 0;
    /// <inheritdoc />
    public override GeoGeometry Transform(Func<Vec2, Vec2> map) => new GeoPoint(map(Position));
}

/// <summary>A polyline of two or more positions.</summary>
public sealed class GeoLineString : GeoGeometry
{
    /// <summary>Vertices.</summary>
    public IReadOnlyList<Vec2> Points { get; }

    /// <summary>Creates a line string.</summary>
    /// <exception cref="ArgumentException">Fewer than two points.</exception>
    public GeoLineString(IEnumerable<Vec2> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        Points = Copy(points);
        if (Points.Count < 2) throw new ArgumentException("A LineString needs at least two positions.", nameof(points));
    }

    /// <summary>True when first and last vertex coincide.</summary>
    public bool IsClosed => Points[0].ApproximatelyEquals(Points[^1], 1e-12);

    /// <inheritdoc />
    public override GeoGeometryType Type => GeoGeometryType.LineString;
    /// <inheritdoc />
    public override IEnumerable<Vec2> Coordinates() => Points;
    /// <inheritdoc />
    public override double Length => PathLength(Points);
    /// <inheritdoc />
    public override double Area => 0;
    /// <inheritdoc />
    public override Vec2 Centroid
    {
        get
        {
            double total = 0, cx = 0, cy = 0;
            for (int i = 1; i < Points.Count; i++)
            {
                double l = Vec2.Distance(Points[i - 1], Points[i]);
                var m = (Points[i - 1] + Points[i]) * 0.5;
                cx += m.X * l; cy += m.Y * l; total += l;
            }
            return total > 0 ? new Vec2(cx / total, cy / total) : Points[0];
        }
    }
    /// <inheritdoc />
    public override double GeodesicLength() => Geodesic.Length(Points);
    /// <inheritdoc />
    public override double GeodesicArea() => 0;
    /// <inheritdoc />
    public override GeoGeometry Transform(Func<Vec2, Vec2> map) => new GeoLineString(Points.Select(map));
}

/// <summary>A polygon: exterior ring plus optional holes. Rings are stored open (closing vertex removed).</summary>
public sealed class GeoPolygon : GeoGeometry
{
    /// <summary>Exterior ring (open).</summary>
    public IReadOnlyList<Vec2> Exterior { get; }
    /// <summary>Interior rings / holes (open).</summary>
    public IReadOnlyList<IReadOnlyList<Vec2>> Holes { get; }

    /// <summary>Creates a polygon. A repeated closing vertex is accepted and removed.</summary>
    /// <exception cref="ArgumentException">A ring has fewer than three distinct vertices.</exception>
    public GeoPolygon(IEnumerable<Vec2> exterior, IEnumerable<IEnumerable<Vec2>>? holes = null)
    {
        ArgumentNullException.ThrowIfNull(exterior);
        Exterior = OpenRing(exterior, nameof(exterior));
        Holes = holes?.Select(h => (IReadOnlyList<Vec2>)OpenRing(h, nameof(holes))).ToArray() ?? [];
    }

    private static Vec2[] OpenRing(IEnumerable<Vec2> ring, string param)
    {
        var r = Copy(ring);
        if (r.Length > 1 && r[0].ApproximatelyEquals(r[^1], 1e-12)) r = r[..^1];
        if (r.Length < 3) throw new ArgumentException("A polygon ring needs at least three distinct positions.", param);
        return r;
    }

    /// <summary>Axis-aligned rectangle polygon.</summary>
    public static GeoPolygon FromBounds(BoundingBox2 box) =>
        new([box.Min, new Vec2(box.Max.X, box.Min.Y), box.Max, new Vec2(box.Min.X, box.Max.Y)]);

    /// <summary>Converts to the Geometry module's <see cref="Polygon2"/>.</summary>
    public Polygon2 ToPolygon2() => new(Exterior, Holes);

    /// <inheritdoc />
    public override GeoGeometryType Type => GeoGeometryType.Polygon;
    /// <inheritdoc />
    public override IEnumerable<Vec2> Coordinates()
    {
        foreach (var p in Exterior) yield return p;
        foreach (var h in Holes) foreach (var p in h) yield return p;
    }
    /// <inheritdoc />
    public override double Length => Polygon2.RingLength(Exterior) + Holes.Sum(Polygon2.RingLength);
    /// <inheritdoc />
    public override double Area
    {
        get
        {
            double a = Math.Abs(Polygon2.SignedArea(Exterior));
            foreach (var h in Holes) a -= Math.Abs(Polygon2.SignedArea(h));
            return a;
        }
    }
    /// <inheritdoc />
    public override Vec2 Centroid => ToPolygon2().Centroid;
    /// <inheritdoc />
    public override double GeodesicLength() => Geodesic.Length(Exterior, closed: true) + Holes.Sum(h => Geodesic.Length(h, closed: true));
    /// <inheritdoc />
    public override double GeodesicArea()
    {
        double a = Geodesic.PolygonArea(Exterior);
        foreach (var h in Holes) a -= Geodesic.PolygonArea(h);
        return a;
    }
    /// <inheritdoc />
    public override bool Contains(Vec2 p)
    {
        if (!Polygon2.RingContains(Exterior, p)) return false;
        foreach (var h in Holes) if (Polygon2.RingContains(h, p)) return false;
        return true;
    }
    /// <inheritdoc />
    public override GeoGeometry Transform(Func<Vec2, Vec2> map) =>
        new GeoPolygon(Exterior.Select(map), Holes.Select(h => h.Select(map)));
}

/// <summary>A set of points.</summary>
public sealed class GeoMultiPoint(IEnumerable<Vec2> points) : GeoGeometry
{
    /// <summary>The points.</summary>
    public IReadOnlyList<Vec2> Points { get; } = Copy(points ?? throw new ArgumentNullException(nameof(points)));

    /// <inheritdoc />
    public override GeoGeometryType Type => GeoGeometryType.MultiPoint;
    /// <inheritdoc />
    public override IEnumerable<Vec2> Coordinates() => Points;
    /// <inheritdoc />
    public override double Length => 0;
    /// <inheritdoc />
    public override double Area => 0;
    /// <inheritdoc />
    public override Vec2 Centroid
    {
        get
        {
            if (Points.Count == 0) throw new InvalidOperationException("Empty MultiPoint has no centroid.");
            double x = 0, y = 0;
            foreach (var p in Points) { x += p.X; y += p.Y; }
            return new Vec2(x / Points.Count, y / Points.Count);
        }
    }
    /// <inheritdoc />
    public override double GeodesicLength() => 0;
    /// <inheritdoc />
    public override double GeodesicArea() => 0;
    /// <inheritdoc />
    public override GeoGeometry Transform(Func<Vec2, Vec2> map) => new GeoMultiPoint(Points.Select(map));
}

/// <summary>A set of line strings.</summary>
public sealed class GeoMultiLineString(IEnumerable<GeoLineString> lines) : GeoGeometry
{
    /// <summary>The member lines.</summary>
    public IReadOnlyList<GeoLineString> Lines { get; } = [.. lines ?? throw new ArgumentNullException(nameof(lines))];

    /// <inheritdoc />
    public override GeoGeometryType Type => GeoGeometryType.MultiLineString;
    /// <inheritdoc />
    public override IEnumerable<Vec2> Coordinates() => Lines.SelectMany(l => l.Points);
    /// <inheritdoc />
    public override double Length => Lines.Sum(l => l.Length);
    /// <inheritdoc />
    public override double Area => 0;
    /// <inheritdoc />
    public override Vec2 Centroid => WeightedCentroid(Lines.Select(l => (l.Centroid, l.Length)));
    /// <inheritdoc />
    public override double GeodesicLength() => Lines.Sum(l => l.GeodesicLength());
    /// <inheritdoc />
    public override double GeodesicArea() => 0;
    /// <inheritdoc />
    public override GeoGeometry Transform(Func<Vec2, Vec2> map) => new GeoMultiLineString(Lines.Select(l => (GeoLineString)l.Transform(map)));

    internal static Vec2 WeightedCentroid(IEnumerable<(Vec2 C, double W)> parts)
    {
        double x = 0, y = 0, w = 0;
        Vec2? first = null;
        foreach (var (c, wt) in parts)
        {
            first ??= c;
            x += c.X * wt; y += c.Y * wt; w += wt;
        }
        if (first is null) throw new InvalidOperationException("Empty geometry has no centroid.");
        return w > 0 ? new Vec2(x / w, y / w) : first.Value;
    }
}

/// <summary>A set of polygons.</summary>
public sealed class GeoMultiPolygon(IEnumerable<GeoPolygon> polygons) : GeoGeometry
{
    /// <summary>The member polygons.</summary>
    public IReadOnlyList<GeoPolygon> Polygons { get; } = [.. polygons ?? throw new ArgumentNullException(nameof(polygons))];

    /// <inheritdoc />
    public override GeoGeometryType Type => GeoGeometryType.MultiPolygon;
    /// <inheritdoc />
    public override IEnumerable<Vec2> Coordinates() => Polygons.SelectMany(p => p.Coordinates());
    /// <inheritdoc />
    public override double Length => Polygons.Sum(p => p.Length);
    /// <inheritdoc />
    public override double Area => Polygons.Sum(p => p.Area);
    /// <inheritdoc />
    public override Vec2 Centroid => GeoMultiLineString.WeightedCentroid(Polygons.Select(p => (p.Centroid, p.Area)));
    /// <inheritdoc />
    public override double GeodesicLength() => Polygons.Sum(p => p.GeodesicLength());
    /// <inheritdoc />
    public override double GeodesicArea() => Polygons.Sum(p => p.GeodesicArea());
    /// <inheritdoc />
    public override bool Contains(Vec2 p)
    {
        foreach (var poly in Polygons) if (poly.Contains(p)) return true;
        return false;
    }
    /// <inheritdoc />
    public override GeoGeometry Transform(Func<Vec2, Vec2> map) => new GeoMultiPolygon(Polygons.Select(p => (GeoPolygon)p.Transform(map)));
}

/// <summary>A heterogeneous collection of geometries.</summary>
public sealed class GeoGeometryCollection(IEnumerable<GeoGeometry> geometries) : GeoGeometry
{
    /// <summary>The member geometries.</summary>
    public IReadOnlyList<GeoGeometry> Geometries { get; } = [.. geometries ?? throw new ArgumentNullException(nameof(geometries))];

    /// <inheritdoc />
    public override GeoGeometryType Type => GeoGeometryType.GeometryCollection;
    /// <inheritdoc />
    public override IEnumerable<Vec2> Coordinates() => Geometries.SelectMany(g => g.Coordinates());
    /// <inheritdoc />
    public override double Length => Geometries.Sum(g => g.Length);
    /// <inheritdoc />
    public override double Area => Geometries.Sum(g => g.Area);
    /// <inheritdoc />
    public override Vec2 Centroid
    {
        get
        {
            var polys = Geometries.Where(g => g.Area > 0).ToList();
            if (polys.Count > 0) return GeoMultiLineString.WeightedCentroid(polys.Select(g => (g.Centroid, g.Area)));
            var lines = Geometries.Where(g => g.Length > 0).ToList();
            if (lines.Count > 0) return GeoMultiLineString.WeightedCentroid(lines.Select(g => (g.Centroid, g.Length)));
            return GeoMultiLineString.WeightedCentroid(Geometries.Select(g => (g.Centroid, 1.0)));
        }
    }
    /// <inheritdoc />
    public override double GeodesicLength() => Geometries.Sum(g => g.GeodesicLength());
    /// <inheritdoc />
    public override double GeodesicArea() => Geometries.Sum(g => g.GeodesicArea());
    /// <inheritdoc />
    public override bool Contains(Vec2 p) => Geometries.Any(g => g.Contains(p));
    /// <inheritdoc />
    public override GeoGeometry Transform(Func<Vec2, Vec2> map) => new GeoGeometryCollection(Geometries.Select(g => g.Transform(map)));
}
