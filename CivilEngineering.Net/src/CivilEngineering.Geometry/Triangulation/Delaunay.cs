using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Geometry.Triangulation;

/// <summary>A triangle referencing three point indices, counter-clockwise.</summary>
public readonly record struct TriangleIndex(int A, int B, int C);

/// <summary>Result of a 2D Delaunay triangulation.</summary>
public sealed class DelaunayTriangulation
{
    public IReadOnlyList<Vec2> Points { get; }
    public IReadOnlyList<TriangleIndex> Triangles { get; }

    internal DelaunayTriangulation(IReadOnlyList<Vec2> points, IReadOnlyList<TriangleIndex> triangles)
    {
        Points = points;
        Triangles = triangles;
    }

    /// <summary>
    /// Bowyer–Watson incremental Delaunay triangulation with Z-order insertion. Duplicate points
    /// (within tolerance) are skipped. The cavity search scans all triangles, so cost is O(n²):
    /// fine up to ~20k points; for LiDAR-scale input use <c>CivilEngineering.Rust.Native</c>.
    /// </summary>
    public static DelaunayTriangulation Build(IReadOnlyList<Vec2> points)
    {
        if (points.Count < 3) throw new ArgumentException("Need at least three points.", nameof(points));
        var bounds = BoundingBox2.FromPoints(points);
        double size = Math.Max(bounds.Width, bounds.Height);
        if (size == 0) throw new ArgumentException("Points are all coincident.", nameof(points));
        Vec2 c = bounds.Center;

        int n = points.Count;
        var all = new Vec2[n + 3];
        for (int i = 0; i < n; i++) all[i] = points[i];
        all[n] = c + new Vec2(-1e3 * size, -1e3 * size);
        all[n + 1] = c + new Vec2(1e3 * size, -1e3 * size);
        all[n + 2] = c + new Vec2(0, 1e3 * size);

        var tris = new List<Tri> { new(n, n + 1, n + 2, all) };
        var order = Enumerable.Range(0, n).OrderBy(i => HilbertKey(points[i], bounds)).ToArray();
        var seen = new HashSet<(long, long)>();
        double q = size * 1e-9;

        var badIdx = new List<int>();
        var edgeCount = new Dictionary<(int, int), int>();
        foreach (int pi in order)
        {
            Vec2 p = all[pi];
            if (!seen.Add(((long)Math.Round(p.X / q), (long)Math.Round(p.Y / q)))) continue;

            badIdx.Clear();
            for (int t = 0; t < tris.Count; t++)
                if (tris[t].CircumcircleContains(p)) badIdx.Add(t);

            edgeCount.Clear();
            foreach (int t in badIdx)
            {
                var tri = tris[t];
                AddEdge(edgeCount, tri.A, tri.B);
                AddEdge(edgeCount, tri.B, tri.C);
                AddEdge(edgeCount, tri.C, tri.A);
            }

            for (int k = badIdx.Count - 1; k >= 0; k--)
            {
                int idx = badIdx[k];
                tris[idx] = tris[^1];
                tris.RemoveAt(tris.Count - 1);
            }

            foreach (var ((a, b), count) in edgeCount)
            {
                if (count != 1) continue;
                tris.Add(new Tri(a, b, pi, all));
            }
        }

        var result = new List<TriangleIndex>(tris.Count);
        foreach (var t in tris)
        {
            if (t.A >= n || t.B >= n || t.C >= n) continue;
            result.Add(new TriangleIndex(t.A, t.B, t.C));
        }
        FillHullPockets(all, result);
        return new DelaunayTriangulation(points, result);
    }

    /// <summary>
    /// Removing the super-triangle can leave the boundary non-convex when a super vertex fell inside
    /// the circumcircle of a flat hull triangle. Walk the boundary and close every reflex corner.
    /// </summary>
    private static void FillHullPockets(Vec2[] pts, List<TriangleIndex> tris)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            var directed = new HashSet<(int, int)>();
            foreach (var t in tris)
            {
                directed.Add((t.A, t.B)); directed.Add((t.B, t.C)); directed.Add((t.C, t.A));
            }
            var next = new Dictionary<int, int>();
            foreach (var (a, b) in directed)
                if (!directed.Contains((b, a))) next[a] = b; // boundary edge, CCW around the region

            foreach (var (a, b) in next)
            {
                if (!next.TryGetValue(b, out int c) || c == a) continue;
                if (TriangleMath.Orient2D(pts[a], pts[b], pts[c]) < -1e-14)
                {
                    tris.Add(new TriangleIndex(a, c, b));
                    changed = true;
                    break;
                }
            }
        }
    }

    private static void AddEdge(Dictionary<(int, int), int> edges, int a, int b)
    {
        // Keep the directed edge (a, b) as it appears in the bad triangle so new triangles stay CCW.
        var key = (a, b);
        var rev = (b, a);
        if (edges.TryGetValue(rev, out int c)) edges[rev] = c + 1;
        else edges[key] = edges.GetValueOrDefault(key) + 1;
    }

    private static double HilbertKey(Vec2 p, BoundingBox2 b)
    {
        // Simple Z-order key; good enough to keep consecutive insertions local.
        uint x = (uint)((p.X - b.Min.X) / Math.Max(b.Width, 1e-12) * 65535);
        uint y = (uint)((p.Y - b.Min.Y) / Math.Max(b.Height, 1e-12) * 65535);
        ulong key = 0;
        for (int i = 0; i < 16; i++)
        {
            key |= (ulong)((x >> i) & 1) << (2 * i);
            key |= (ulong)((y >> i) & 1) << (2 * i + 1);
        }
        return key;
    }

    /// <summary>Unique undirected edges, useful for TIN wireframes and Voronoi construction.</summary>
    public IEnumerable<(int A, int B)> Edges()
    {
        var set = new HashSet<(int, int)>();
        foreach (var t in Triangles)
        {
            Add(t.A, t.B); Add(t.B, t.C); Add(t.C, t.A);
        }
        return set;

        void Add(int a, int b) => set.Add(a < b ? (a, b) : (b, a));
    }

    /// <summary>Linear (TIN) interpolation of per-point values at p; null outside the hull.</summary>
    public double? Interpolate(Vec2 p, IReadOnlyList<double> values)
    {
        foreach (var t in Triangles)
        {
            Vec2 a = Points[t.A], b = Points[t.B], c = Points[t.C];
            var (u, v, w) = TriangleMath.Barycentric(a, b, c, p);
            if (u >= -1e-12 && v >= -1e-12 && w >= -1e-12)
                return u * values[t.A] + v * values[t.B] + w * values[t.C];
        }
        return null;
    }

    private readonly struct Tri
    {
        public readonly int A, B, C;
        private readonly Vec2 _center;
        private readonly double _r2;

        public Tri(int a, int b, int c, Vec2[] pts)
        {
            if (TriangleMath.Orient2D(pts[a], pts[b], pts[c]) < 0) (b, c) = (c, b);
            A = a; B = b; C = c;
            _center = TriangleMath.Circumcenter(pts[a], pts[b], pts[c]);
            _r2 = Vec2.DistanceSquared(_center, pts[a]);
        }

        public bool CircumcircleContains(Vec2 p) => Vec2.DistanceSquared(_center, p) < _r2 * (1 - 1e-12);
    }
}
