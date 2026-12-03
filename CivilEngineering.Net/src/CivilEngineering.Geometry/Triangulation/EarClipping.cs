using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Geometry.Triangulation;

/// <summary>
/// Ear-clipping triangulation of a simple polygon with holes. Holes are bridged into the outer ring
/// (Eberly's method), then ears are clipped. O(n²), fine for building footprints and slabs.
/// </summary>
public static class EarClipping
{
    /// <summary>Returns the merged vertex list and CCW triangles indexing into it.</summary>
    public static (IReadOnlyList<Vec2> Vertices, IReadOnlyList<TriangleIndex> Triangles) Triangulate(Polygon2 polygon)
    {
        var normalized = polygon.Normalized();
        var ring = new List<Vec2>(normalized.Outer);
        foreach (var hole in normalized.Holes.OrderByDescending(h => h.Max(p => p.X)))
            BridgeHole(ring, hole);

        var triangles = new List<TriangleIndex>(ring.Count);
        var idx = Enumerable.Range(0, ring.Count).ToList();
        int guard = 0;
        while (idx.Count > 3 && guard++ < ring.Count * ring.Count)
        {
            bool clipped = false;
            for (int i = 0; i < idx.Count; i++)
            {
                int ip = idx[(i - 1 + idx.Count) % idx.Count], ic = idx[i], inx = idx[(i + 1) % idx.Count];
                Vec2 a = ring[ip], b = ring[ic], c = ring[inx];
                if (TriangleMath.Orient2D(a, b, c) <= 1e-14) continue;
                bool containsOther = false;
                foreach (int j in idx)
                {
                    if (j == ip || j == ic || j == inx) continue;
                    Vec2 p = ring[j];
                    if (p.ApproximatelyEquals(a) || p.ApproximatelyEquals(b) || p.ApproximatelyEquals(c)) continue;
                    if (PointInTriangle(p, a, b, c)) { containsOther = true; break; }
                }
                if (containsOther) continue;
                triangles.Add(new TriangleIndex(ip, ic, inx));
                idx.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) break; // degenerate input; return what was triangulated
        }
        if (idx.Count == 3) triangles.Add(new TriangleIndex(idx[0], idx[1], idx[2]));
        return (ring, triangles);
    }

    private static bool PointInTriangle(Vec2 p, Vec2 a, Vec2 b, Vec2 c) =>
        TriangleMath.Orient2D(a, b, p) >= 0 && TriangleMath.Orient2D(b, c, p) >= 0 && TriangleMath.Orient2D(c, a, p) >= 0;

    private static void BridgeHole(List<Vec2> ring, IReadOnlyList<Vec2> hole)
    {
        int hi = 0;
        for (int i = 1; i < hole.Count; i++) if (hole[i].X > hole[hi].X) hi = i;
        Vec2 m = hole[hi];

        // Cast a ray to +X; pick the closest ring edge hit and its vertex with larger X.
        int best = -1;
        double bestX = double.PositiveInfinity;
        for (int i = 0; i < ring.Count; i++)
        {
            Vec2 a = ring[i], b = ring[(i + 1) % ring.Count];
            if ((a.Y > m.Y) == (b.Y > m.Y)) continue;
            double x = a.X + (m.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
            if (x < m.X || x >= bestX) continue;
            bestX = x;
            best = a.X > b.X ? i : (i + 1) % ring.Count;
        }
        if (best < 0)
        {
            best = 0;
            double d = double.MaxValue;
            for (int i = 0; i < ring.Count; i++)
            {
                double di = Vec2.DistanceSquared(ring[i], m);
                if (di < d) { d = di; best = i; }
            }
        }

        var insert = new List<Vec2>(hole.Count + 2);
        for (int k = 0; k <= hole.Count; k++) insert.Add(hole[(hi + k) % hole.Count]);
        insert.Add(ring[best]);
        ring.InsertRange(best + 1, insert);
    }
}
