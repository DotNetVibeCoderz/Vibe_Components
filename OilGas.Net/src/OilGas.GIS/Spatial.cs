namespace OilGas.GIS;

/// <summary>
/// Spatial operations on WGS84 geometries: point-in-polygon (ray casting), geodesic polygon area (spherical excess, Chamberlain &amp; Duquette 2007),
/// line length (Vincenty), point-to-geometry distance and buffer checks.
/// </summary>
public static class Spatial
{
    /// <summary>Authalic Earth radius used for area computations, m.</summary>
    public const double AuthalicRadiusM = 6371007.2;

    /// <summary>Ray-casting point-in-ring test (lon/lat plane).</summary>
    public static bool PointInRing(GeoPoint p, ReadOnlySpan<GeoPoint> ring)
    {
        bool inside = false;
        int n = ring.Length;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = ring[i]; var b = ring[j];
            if ((a.Lat > p.Lat) != (b.Lat > p.Lat) && p.Lon < (b.Lon - a.Lon) * (p.Lat - a.Lat) / (b.Lat - a.Lat) + a.Lon)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>Point-in-polygon including holes.</summary>
    public static bool Contains(PolygonGeometry poly, GeoPoint p)
    {
        if (!poly.Bounds.Contains(p) || !PointInRing(p, poly.Rings[0])) return false;
        for (int r = 1; r < poly.Rings.Length; r++) if (PointInRing(p, poly.Rings[r])) return false;
        return true;
    }

    /// <summary>Area of a ring on the sphere, m² (absolute value).</summary>
    public static double RingAreaM2(ReadOnlySpan<GeoPoint> ring)
    {
        int n = ring.Length;
        if (n < 3) return 0;
        double s = 0;
        for (int i = 0; i < n; i++)
        {
            var p1 = ring[i]; var p2 = ring[(i + 1) % n];
            double dl = Geodesy.NormalizeLon(p2.Lon - p1.Lon) * Geodesy.D2R;
            s += dl * (2 + Math.Sin(p1.Lat * Geodesy.D2R) + Math.Sin(p2.Lat * Geodesy.D2R));
        }
        return Math.Abs(s * AuthalicRadiusM * AuthalicRadiusM / 2);
    }

    /// <summary>Polygon area (exterior minus holes), m².</summary>
    public static double AreaM2(PolygonGeometry poly)
    {
        double a = RingAreaM2(poly.Rings[0]);
        for (int r = 1; r < poly.Rings.Length; r++) a -= RingAreaM2(poly.Rings[r]);
        return a;
    }

    /// <summary>Polygon area, km².</summary>
    public static double AreaKm2(PolygonGeometry poly) => AreaM2(poly) / 1e6;

    /// <summary>Polygon area, acres.</summary>
    public static double AreaAcres(PolygonGeometry poly) => AreaM2(poly) / 4046.8564224;

    /// <summary>Polyline length along the ellipsoid (Vincenty), m.</summary>
    public static double LengthM(ReadOnlySpan<GeoPoint> line)
    {
        double s = 0;
        for (int i = 1; i < line.Length; i++) s += Geodesy.VincentyDistance(line[i - 1], line[i]);
        return s;
    }

    /// <summary>Perimeter of a polygon's exterior ring, m.</summary>
    public static double PerimeterM(PolygonGeometry poly)
    {
        var r = poly.Rings[0];
        double s = LengthM(r);
        if (r.Length > 1 && r[0] != r[^1]) s += Geodesy.VincentyDistance(r[^1], r[0]);
        return s;
    }

    /// <summary>
    /// Distance from a point to a segment (m) using a local equirectangular projection centred on the point (accurate for segments up to tens of km),
    /// also returning the fractional position t ∈ [0, 1] of the closest point.
    /// </summary>
    public static (double DistanceM, double T) DistanceToSegment(GeoPoint p, GeoPoint a, GeoPoint b)
    {
        double k = Math.Cos(p.Lat * Geodesy.D2R) * Geodesy.D2R * Geodesy.EarthRadiusM, m = Geodesy.D2R * Geodesy.EarthRadiusM;
        double ax = Geodesy.NormalizeLon(a.Lon - p.Lon) * k, ay = (a.Lat - p.Lat) * m;
        double bx = Geodesy.NormalizeLon(b.Lon - p.Lon) * k, by = (b.Lat - p.Lat) * m;
        double dx = bx - ax, dy = by - ay, l2 = dx * dx + dy * dy;
        double t = l2 > 0 ? Math.Clamp(-(ax * dx + ay * dy) / l2, 0, 1) : 0;
        double cx = ax + t * dx, cy = ay + t * dy;
        return (Math.Sqrt(cx * cx + cy * cy), t);
    }

    /// <summary>Minimum distance from a point to a geometry, m (0 inside polygons).</summary>
    public static double DistanceM(GeoPoint p, Geometry g)
    {
        switch (g)
        {
            case PointGeometry pt: return Geodesy.Haversine(p, pt.Coordinate);
            case LineStringGeometry l:
            {
                if (l.Coordinates.Length == 1) return Geodesy.Haversine(p, l.Coordinates[0]);
                double best = double.MaxValue;
                for (int i = 1; i < l.Coordinates.Length; i++) best = Math.Min(best, DistanceToSegment(p, l.Coordinates[i - 1], l.Coordinates[i]).DistanceM);
                return best;
            }
            case PolygonGeometry pg:
            {
                if (Contains(pg, p)) return 0;
                double best = double.MaxValue;
                foreach (var ring in pg.Rings)
                    for (int i = 0; i < ring.Length; i++)
                        best = Math.Min(best, DistanceToSegment(p, ring[i], ring[(i + 1) % ring.Length]).DistanceM);
                return best;
            }
            default: return double.NaN;
        }
    }

    /// <summary>Buffer test: is the point within <paramref name="distanceM"/> of the geometry?</summary>
    public static bool IsWithinDistance(GeoPoint p, Geometry g, double distanceM) => DistanceM(p, g) <= distanceM;

    /// <summary>Features of a collection within a buffer distance of a geometry's vertices/segments (e.g. wells within 500 m of a pipeline).</summary>
    public static List<GeoFeature> WithinBuffer(IEnumerable<GeoFeature> candidates, Geometry around, double distanceM)
    {
        var r = new List<GeoFeature>();
        foreach (var f in candidates)
        {
            var c = Representative(f.Geometry);
            if (IsWithinDistance(c, around, distanceM)) r.Add(f);
        }
        return r;
    }

    /// <summary>Representative point (point itself, line midpoint vertex, polygon ring centroid).</summary>
    public static GeoPoint Representative(Geometry g) => g switch
    {
        PointGeometry p => p.Coordinate,
        LineStringGeometry l => l.Coordinates[l.Coordinates.Length / 2],
        PolygonGeometry pg => Centroid(pg.Rings[0]),
        _ => default,
    };

    /// <summary>Planar centroid of a ring (lon/lat), adequate for small polygons.</summary>
    public static GeoPoint Centroid(ReadOnlySpan<GeoPoint> ring)
    {
        double a = 0, cx = 0, cy = 0;
        int n = ring.Length;
        for (int i = 0; i < n; i++)
        {
            var p = ring[i]; var q = ring[(i + 1) % n];
            double cr = p.Lon * q.Lat - q.Lon * p.Lat;
            a += cr; cx += (p.Lon + q.Lon) * cr; cy += (p.Lat + q.Lat) * cr;
        }
        if (Math.Abs(a) < 1e-18)
        {
            double sx = 0, sy = 0;
            foreach (var p in ring) { sx += p.Lon; sy += p.Lat; }
            return new GeoPoint(sy / n, sx / n);
        }
        a *= 0.5;
        return new GeoPoint(cy / (6 * a), cx / (6 * a));
    }
}

/// <summary>Nearest-feature search result.</summary>
public readonly record struct NearestResult(GeoFeature Feature, double DistanceM);

/// <summary>
/// Uniform grid spatial index (bucketed by bounding box) for fast nearest-feature and radius queries.
/// </summary>
public sealed class GridSpatialIndex
{
    private readonly double _cell;
    private readonly Dictionary<long, List<GeoFeature>> _buckets = [];
    private BoundingBox _extent = BoundingBox.Empty;
    private int _count;

    /// <summary>Create an index with a cell size in degrees (≈ 0.01° ≈ 1.1 km).</summary>
    public GridSpatialIndex(double cellSizeDeg = 0.01) => _cell = cellSizeDeg;

    /// <summary>Create and fill an index.</summary>
    public GridSpatialIndex(IEnumerable<GeoFeature> features, double cellSizeDeg = 0.01) : this(cellSizeDeg)
    {
        foreach (var f in features) Insert(f);
    }

    /// <summary>Number of indexed features.</summary>
    public int Count => _count;

    private long Key(int ix, int iy) => ((long)ix << 32) ^ (uint)iy;
    private int Ix(double lon) => (int)Math.Floor(lon / _cell);
    private int Iy(double lat) => (int)Math.Floor(lat / _cell);

    /// <summary>Insert a feature into every cell its bounding box covers.</summary>
    public void Insert(GeoFeature f)
    {
        var b = f.Geometry.Bounds;
        for (int x = Ix(b.MinLon); x <= Ix(b.MaxLon); x++)
        for (int y = Iy(b.MinLat); y <= Iy(b.MaxLat); y++)
        {
            long k = Key(x, y);
            if (!_buckets.TryGetValue(k, out var list)) _buckets[k] = list = [];
            list.Add(f);
        }
        _extent = _extent.Union(b);
        _count++;
    }

    /// <summary>Nearest k features to a point (searching expanding rings of cells), optionally limited by a predicate.</summary>
    public List<NearestResult> Nearest(GeoPoint p, int k = 1, Func<GeoFeature, bool>? filter = null, double maxDistanceM = double.MaxValue)
    {
        var results = new List<NearestResult>();
        if (_count == 0) return results;
        var seen = new HashSet<GeoFeature>(ReferenceEqualityComparer.Instance);
        int cx = Ix(p.Lon), cy = Iy(p.Lat);
        double cellM = _cell * Geodesy.D2R * Geodesy.EarthRadiusM * Math.Max(0.2, Math.Cos(p.Lat * Geodesy.D2R));
        int maxRing = (int)(Math.Max(Math.Max(Math.Abs(Ix(_extent.MinLon) - cx), Math.Abs(Ix(_extent.MaxLon) - cx)),
                                                 Math.Max(Math.Abs(Iy(_extent.MinLat) - cy), Math.Abs(Iy(_extent.MaxLat) - cy)))) + 1;
        for (int r = 0; r <= maxRing; r++)
        {
            for (int x = cx - r; x <= cx + r; x++)
            for (int y = cy - r; y <= cy + r; y++)
            {
                if (Math.Max(Math.Abs(x - cx), Math.Abs(y - cy)) != r) continue;
                if (!_buckets.TryGetValue(Key(x, y), out var list)) continue;
                foreach (var f in list)
                {
                    if (!seen.Add(f) || (filter is not null && !filter(f))) continue;
                    double d = Spatial.DistanceM(p, f.Geometry);
                    if (d <= maxDistanceM) results.Add(new NearestResult(f, d));
                }
            }
            if (results.Count >= k)
            {
                results.Sort((a, b) => a.DistanceM.CompareTo(b.DistanceM));
                // any unseen feature is at least (r)·cell away
                if (results[k - 1].DistanceM <= r * cellM) break;
            }
            if (r * cellM > maxDistanceM) break;
        }
        results.Sort((a, b) => a.DistanceM.CompareTo(b.DistanceM));
        if (results.Count > k) results.RemoveRange(k, results.Count - k);
        return results;
    }

    /// <summary>All features within a radius (m) of a point, sorted by distance.</summary>
    public List<NearestResult> WithinRadius(GeoPoint p, double radiusM) => Nearest(p, int.MaxValue, null, radiusM);
}

/// <summary>Projection of a point onto a pipeline route.</summary>
/// <param name="ChainageKm">KP (kilometre post) of the closest point.</param>
/// <param name="OffsetM">Perpendicular offset distance, m.</param>
/// <param name="SegmentIndex">Index of the route segment (vertex i → i+1).</param>
/// <param name="ClosestPoint">Closest point on the route.</param>
public readonly record struct ChainageProjection(double ChainageKm, double OffsetM, int SegmentIndex, GeoPoint ClosestPoint);

/// <summary>
/// Pipeline route with chainage (KP) referencing: cumulative ellipsoidal distance along vertices, point at a given KP, and projection
/// of arbitrary points (e.g. anomalies, crossings, ROV observations) onto the route.
/// </summary>
public sealed class PipelineRoute
{
    private readonly GeoPoint[] _v;
    private readonly double[] _cumKm;

    /// <summary>Create a route from ordered vertices, with KP at the first vertex.</summary>
    public PipelineRoute(GeoPoint[] vertices, double startKp = 0)
    {
        if (vertices.Length < 2) throw new ArgumentException("A route needs at least two vertices.");
        _v = vertices;
        _cumKm = new double[vertices.Length];
        _cumKm[0] = startKp;
        for (int i = 1; i < vertices.Length; i++) _cumKm[i] = _cumKm[i - 1] + Geodesy.VincentyDistance(vertices[i - 1], vertices[i]) / 1000;
    }

    /// <summary>Create from a line feature.</summary>
    public static PipelineRoute FromFeature(GeoFeature f, double startKp = 0) =>
        new(f.Geometry is LineStringGeometry l ? l.Coordinates : throw new ArgumentException("Feature is not a LineString."), startKp);

    /// <summary>Vertices.</summary>
    public IReadOnlyList<GeoPoint> Vertices => _v;
    /// <summary>KP at each vertex, km.</summary>
    public IReadOnlyList<double> VertexKp => _cumKm;
    /// <summary>Start KP.</summary>
    public double StartKp => _cumKm[0];
    /// <summary>End KP.</summary>
    public double EndKp => _cumKm[^1];
    /// <summary>Total length, km.</summary>
    public double LengthKm => _cumKm[^1] - _cumKm[0];

    /// <summary>Point on the route at a KP (clamped to the route ends), interpolated along the geodesic of its segment.</summary>
    public GeoPoint PointAtChainage(double kp)
    {
        if (kp <= _cumKm[0]) return _v[0];
        if (kp >= _cumKm[^1]) return _v[^1];
        int i = Array.BinarySearch(_cumKm, kp);
        if (i >= 0) return _v[i];
        i = ~i; // first index greater than kp
        double segKm = _cumKm[i] - _cumKm[i - 1];
        double f = segKm > 0 ? (kp - _cumKm[i - 1]) / segKm : 0;
        var inv = Geodesy.VincentyInverse(_v[i - 1], _v[i]);
        return Geodesy.VincentyDirect(_v[i - 1], inv.InitialBearingDeg, f * inv.DistanceM).Destination;
    }

    /// <summary>Points every <paramref name="intervalKm"/> along the route (KP markers).</summary>
    public List<(double Kp, GeoPoint Point)> Markers(double intervalKm = 1.0)
    {
        var r = new List<(double, GeoPoint)>();
        double start = Math.Ceiling(_cumKm[0] / intervalKm) * intervalKm;
        for (double kp = start; kp <= _cumKm[^1] + 1e-9; kp += intervalKm) r.Add((kp, PointAtChainage(kp)));
        return r;
    }

    /// <summary>Project a point onto the route: KP of the closest point and perpendicular offset.</summary>
    public ChainageProjection Project(GeoPoint p)
    {
        double best = double.MaxValue, bestKp = 0, bestT = 0; int seg = 0;
        for (int i = 1; i < _v.Length; i++)
        {
            var (d, t) = Spatial.DistanceToSegment(p, _v[i - 1], _v[i]);
            if (d < best) { best = d; seg = i - 1; bestT = t; bestKp = _cumKm[i - 1] + t * (_cumKm[i] - _cumKm[i - 1]); }
        }
        return new ChainageProjection(bestKp, best, seg, PointAtChainage(bestKp));
    }
}
