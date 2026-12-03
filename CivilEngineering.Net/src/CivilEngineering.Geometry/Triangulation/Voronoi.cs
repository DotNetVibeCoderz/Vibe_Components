using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Geometry.Triangulation;

/// <summary>
/// Voronoi diagram clipped to a bounding box. Each cell is the region closer to its site than to any
/// other site; used for Thiessen polygons (rain-gauge weighting), service areas and catchment splits.
/// </summary>
public static class Voronoi
{
    /// <summary>
    /// Builds cells by half-plane clipping of the bounding box against each neighbouring site's bisector.
    /// Neighbours come from the Delaunay graph, so each cell clips against O(degree) half-planes.
    /// </summary>
    public static IReadOnlyList<Polygon2?> Cells(IReadOnlyList<Vec2> sites, BoundingBox2 clip)
    {
        var dt = DelaunayTriangulation.Build(sites);
        var neighbours = new List<int>[sites.Count];
        for (int i = 0; i < neighbours.Length; i++) neighbours[i] = [];
        foreach (var (a, b) in dt.Edges())
        {
            neighbours[a].Add(b);
            neighbours[b].Add(a);
        }

        var cells = new Polygon2?[sites.Count];
        for (int i = 0; i < sites.Count; i++)
        {
            List<Vec2> poly = [clip.Min, new(clip.Max.X, clip.Min.Y), clip.Max, new(clip.Min.X, clip.Max.Y)];
            foreach (int j in neighbours[i])
            {
                Vec2 mid = (sites[i] + sites[j]) * 0.5;
                Vec2 normal = sites[j] - sites[i]; // keep side where dot(p - mid, normal) <= 0
                poly = ClipHalfPlane(poly, mid, normal);
                if (poly.Count < 3) break;
            }
            cells[i] = poly.Count >= 3 && neighbours[i].Count > 0 ? new Polygon2(poly) : null;
        }
        return cells;
    }

    /// <summary>Sutherland–Hodgman clip of a convex polygon against one half-plane.</summary>
    internal static List<Vec2> ClipHalfPlane(List<Vec2> poly, Vec2 point, Vec2 normal)
    {
        var result = new List<Vec2>(poly.Count + 1);
        for (int i = 0; i < poly.Count; i++)
        {
            Vec2 cur = poly[i], next = poly[(i + 1) % poly.Count];
            double dc = Vec2.Dot(cur - point, normal), dn = Vec2.Dot(next - point, normal);
            if (dc <= 0) result.Add(cur);
            if ((dc < 0 && dn > 0) || (dc > 0 && dn < 0))
            {
                double t = dc / (dc - dn);
                result.Add(Vec2.Lerp(cur, next, t));
            }
        }
        return result;
    }
}

/// <summary>Andrew's monotone chain convex hull, O(n log n). Returns CCW hull without repeating the first point.</summary>
public static class ConvexHull
{
    public static IReadOnlyList<Vec2> Compute(IEnumerable<Vec2> input)
    {
        var pts = input.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
        if (pts.Length < 3) return pts;
        var hull = new Vec2[2 * pts.Length];
        int k = 0;
        for (int i = 0; i < pts.Length; i++)
        {
            while (k >= 2 && TriangleMath.Orient2D(hull[k - 2], hull[k - 1], pts[i]) <= 0) k--;
            hull[k++] = pts[i];
        }
        for (int i = pts.Length - 2, lower = k + 1; i >= 0; i--)
        {
            while (k >= lower && TriangleMath.Orient2D(hull[k - 2], hull[k - 1], pts[i]) <= 0) k--;
            hull[k++] = pts[i];
        }
        return hull[..(k - 1)];
    }
}
