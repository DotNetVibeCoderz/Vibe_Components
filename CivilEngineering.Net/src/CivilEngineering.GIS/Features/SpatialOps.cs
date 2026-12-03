using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.GIS.Features;

/// <summary>Result of <see cref="SpatialOps.PointsInPolygons"/>.</summary>
/// <param name="Points">Copies of the point features with the matching polygon's attributes appended (prefixed); unmatched points get nulls.</param>
/// <param name="Polygons">Copies of the polygon features with a "point_count" column.</param>
/// <param name="PolygonIndexOfPoint">Index of the first polygon containing each point, or −1.</param>
/// <param name="PointCountPerPolygon">Number of points falling in each polygon.</param>
public sealed record SpatialJoinResult(FeatureCollection Points, FeatureCollection Polygons, int[] PolygonIndexOfPoint, int[] PointCountPerPolygon);

/// <summary>
/// Planar vector operations: buffers, spatial joins and point-in-polygon queries. Distances are in coordinate
/// units, so project geographic data (e.g. to UTM) before buffering.
/// </summary>
public static class SpatialOps
{
    /// <summary>
    /// Simple buffer of points and lines. Points become regular polygons approximating circles; line strings
    /// become a single outline polygon with round caps, round outer joins and mitred inner joins
    /// (inner corners sharper than the segment lengths allow may self-overlap: the outline is not unioned).
    /// Multi-geometries return a <see cref="GeoMultiPolygon"/> of the member buffers (not dissolved).
    /// </summary>
    /// <param name="geometry">Point, MultiPoint, LineString or MultiLineString.</param>
    /// <param name="distance">Buffer distance, coordinate units, &gt; 0.</param>
    /// <param name="segmentsPerQuarter">Arc resolution (segments per 90°), ≥ 1.</param>
    /// <exception cref="ArgumentException">Polygonal input or non-positive distance.</exception>
    public static GeoGeometry Buffer(GeoGeometry geometry, double distance, int segmentsPerQuarter = 8)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        if (!(distance > 0)) throw new ArgumentException("Buffer distance must be positive.", nameof(distance));
        if (segmentsPerQuarter < 1) throw new ArgumentException("segmentsPerQuarter must be at least 1.", nameof(segmentsPerQuarter));
        return geometry switch
        {
            GeoPoint p => BufferPoint(p.Position, distance, segmentsPerQuarter),
            GeoMultiPoint mp => new GeoMultiPolygon(mp.Points.Select(p => BufferPoint(p, distance, segmentsPerQuarter))),
            GeoLineString l => BufferLine(l.Points, distance, segmentsPerQuarter),
            GeoMultiLineString ml => new GeoMultiPolygon(ml.Lines.Select(l => BufferLine(l.Points, distance, segmentsPerQuarter))),
            _ => throw new ArgumentException($"Buffer supports points and lines only, not {geometry.Type}.", nameof(geometry)),
        };
    }

    private static GeoPolygon BufferPoint(Vec2 c, double d, int q)
    {
        int n = 4 * q;
        var ring = new Vec2[n];
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n;
            ring[i] = new Vec2(c.X + d * Math.Cos(a), c.Y + d * Math.Sin(a));
        }
        return new GeoPolygon(ring);
    }

    private static GeoPolygon BufferLine(IReadOnlyList<Vec2> input, double d, int q)
    {
        // Drop consecutive duplicates.
        var pts = new List<Vec2>(input.Count) { input[0] };
        for (int i = 1; i < input.Count; i++) if (!input[i].ApproximatelyEquals(pts[^1], 1e-12)) pts.Add(input[i]);
        if (pts.Count == 1) return BufferPoint(pts[0], d, q);

        var outline = new List<Vec2>();
        AppendSide(pts, d, q, outline);
        AppendCap(pts[^1], pts[^1] - pts[^2], d, q, outline);
        pts.Reverse();
        AppendSide(pts, d, q, outline);
        AppendCap(pts[^1], pts[^1] - pts[^2], d, q, outline);
        // The outline is traced clockwise; GeoPolygon accepts either orientation.
        outline.Reverse();
        return new GeoPolygon(outline);
    }

    /// <summary>Left-hand offset of the path, from the start to the end vertex.</summary>
    private static void AppendSide(List<Vec2> p, double d, int q, List<Vec2> outline)
    {
        int n = p.Count;
        Vec2 Normal(int seg) => (p[seg + 1] - p[seg]).Normalized().Perpendicular();
        outline.Add(p[0] + Normal(0) * d);
        for (int j = 1; j < n - 1; j++)
        {
            Vec2 d0 = (p[j] - p[j - 1]).Normalized(), d1 = (p[j + 1] - p[j]).Normalized();
            Vec2 n0 = d0.Perpendicular() * d, n1 = d1.Perpendicular() * d;
            double turn = Vec2.Cross(d0, d1);
            if (Math.Abs(turn) < 1e-12 && Vec2.Dot(d0, d1) > 0)
            {
                outline.Add(p[j] + n0);
            }
            else if (turn < 0 || (Math.Abs(turn) < 1e-12))
            {
                // Right turn (or reversal): the left side is the outer side, add a round join (clockwise sweep).
                AppendArc(p[j], n0, n1, d, q, clockwise: true, outline);
            }
            else
            {
                // Left turn: inner side, use the intersection of the two offset lines when it lies on both.
                Vec2 a0 = p[j - 1] + n0, a1 = p[j] + n0, b0 = p[j] + n1, b1 = p[j + 1] + n1;
                var hit = Segment2.Intersect(new Segment2(a0, a1), new Segment2(b0, b1));
                if (hit is Vec2 h) outline.Add(h);
                else { outline.Add(a1); outline.Add(b0); }
            }
        }
        outline.Add(p[n - 1] + Normal(n - 2) * d);
    }

    private static void AppendCap(Vec2 end, Vec2 dir, double d, int q, List<Vec2> outline)
    {
        Vec2 n = dir.Normalized().Perpendicular() * d;
        AppendArc(end, n, -n, d, q, clockwise: true, outline);
    }

    /// <summary>Adds intermediate arc points from c+from to c+to (endpoints excluded except 'to' which is added).</summary>
    private static void AppendArc(Vec2 c, Vec2 from, Vec2 to, double d, int q, bool clockwise, List<Vec2> outline)
    {
        double a0 = Math.Atan2(from.Y, from.X), a1 = Math.Atan2(to.Y, to.X);
        double sweep = a1 - a0;
        if (clockwise) { while (sweep >= 0) sweep -= 2 * Math.PI; if (sweep < -2 * Math.PI + 1e-12) sweep += 2 * Math.PI; }
        else { while (sweep <= 0) sweep += 2 * Math.PI; }
        if (Math.Abs(Math.Abs(sweep) - 2 * Math.PI) < 1e-9) sweep = clockwise ? -Math.PI : Math.PI;
        int steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) * q));
        if (outline.Count == 0 || !outline[^1].ApproximatelyEquals(c + from, 1e-12)) outline.Add(c + from);
        for (int k = 1; k <= steps; k++)
        {
            double a = a0 + sweep * k / steps;
            outline.Add(new Vec2(c.X + d * Math.Cos(a), c.Y + d * Math.Sin(a)));
        }
    }

    /// <summary>
    /// Spatial join of point features to the polygon features that contain them (GeoPandas <c>sjoin(..., predicate="within")</c>).
    /// Polygons are indexed with a uniform bucket grid over their bounding boxes, so the cost is roughly
    /// O(points + polygons) for well-distributed data. When polygons overlap, the first containing polygon wins.
    /// </summary>
    /// <param name="points">Features with Point (or MultiPoint: first point) geometries.</param>
    /// <param name="polygons">Features with Polygon / MultiPolygon geometries.</param>
    /// <param name="prefix">Prefix for polygon attribute columns copied onto points.</param>
    public static SpatialJoinResult PointsInPolygons(FeatureCollection points, FeatureCollection polygons, string prefix = "poly_")
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(polygons);
        var index = new PolygonIndex(polygons);
        var polyIdx = new int[points.Count];
        var counts = new int[polygons.Count];
        var polyCols = polygons.Columns;
        var outPoints = new FeatureCollection(points.Epsg);
        for (int i = 0; i < points.Count; i++)
        {
            var f = points[i];
            Vec2? p = f.Geometry switch
            {
                GeoPoint gp => gp.Position,
                GeoMultiPoint { Points.Count: > 0 } mp => mp.Points[0],
                _ => null,
            };
            int hit = p is Vec2 pv ? index.Find(pv) : -1;
            polyIdx[i] = hit;
            if (hit >= 0) counts[hit]++;
            var c = f.Clone();
            foreach (var col in polyCols) c.Properties[prefix + col] = hit >= 0 ? polygons[hit].Properties.GetValueOrDefault(col) : null;
            c.Properties[prefix + "index"] = hit >= 0 ? hit : null;
            outPoints.Add(c);
        }
        var outPolys = new FeatureCollection(polygons.Epsg);
        for (int j = 0; j < polygons.Count; j++)
        {
            var c = polygons[j].Clone();
            c.Properties["point_count"] = (double)counts[j];
            outPolys.Add(c);
        }
        return new SpatialJoinResult(outPoints, outPolys, polyIdx, counts);
    }

    /// <summary>Index of the first polygon feature containing <paramref name="point"/>, or −1.</summary>
    public static int FindContainingPolygon(FeatureCollection polygons, Vec2 point) => new PolygonIndex(polygons).Find(point);

    /// <summary>Uniform-grid bucket index over polygon bounding boxes.</summary>
    private sealed class PolygonIndex
    {
        private readonly FeatureCollection _polys;
        private readonly BoundingBox2[] _boxes;
        private readonly List<int>[] _buckets;
        private readonly BoundingBox2 _extent;
        private readonly int _nx, _ny;
        private readonly double _cw, _ch;

        public PolygonIndex(FeatureCollection polys)
        {
            _polys = polys;
            _boxes = new BoundingBox2[polys.Count];
            _extent = BoundingBox2.Empty;
            for (int i = 0; i < polys.Count; i++)
            {
                _boxes[i] = polys[i].Geometry?.Bounds ?? BoundingBox2.Empty;
                _extent = _extent.Union(_boxes[i]);
            }
            int side = Math.Clamp((int)Math.Sqrt(Math.Max(1, polys.Count)), 1, 256);
            _nx = _ny = side;
            _cw = _extent.IsEmpty ? 1 : Math.Max(_extent.Width / _nx, 1e-12);
            _ch = _extent.IsEmpty ? 1 : Math.Max(_extent.Height / _ny, 1e-12);
            _buckets = new List<int>[_nx * _ny];
            for (int i = 0; i < _boxes.Length; i++)
            {
                if (_boxes[i].IsEmpty) continue;
                var (x0, y0) = Cell(_boxes[i].Min);
                var (x1, y1) = Cell(_boxes[i].Max);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        (_buckets[y * _nx + x] ??= []).Add(i);
            }
        }

        private (int, int) Cell(Vec2 p) =>
            (Math.Clamp((int)((p.X - _extent.Min.X) / _cw), 0, _nx - 1), Math.Clamp((int)((p.Y - _extent.Min.Y) / _ch), 0, _ny - 1));

        public int Find(Vec2 p)
        {
            if (_extent.IsEmpty || !_extent.Contains(p)) return -1;
            var (x, y) = Cell(p);
            var bucket = _buckets[y * _nx + x];
            if (bucket is null) return -1;
            int best = -1;
            foreach (int i in bucket)
            {
                if (best >= 0 && i > best) continue;
                if (_boxes[i].Contains(p) && _polys[i].Geometry!.Contains(p)) best = i;
            }
            return best;
        }
    }
}
