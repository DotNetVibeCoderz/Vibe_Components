using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Features;
using CivilEngineering.GIS.Raster;

namespace CivilEngineering.GIS.Terrain;

/// <summary>One contour polyline.</summary>
/// <param name="Level">Contour value (e.g. elevation in metres).</param>
/// <param name="Points">Vertices in grid CRS coordinates. For closed contours the first vertex is not repeated.</param>
/// <param name="IsClosed">True for rings, false for lines ending at the grid edge or at NoData.</param>
public sealed record ContourLine(double Level, IReadOnlyList<Vec2> Points, bool IsClosed)
{
    /// <summary>Planar length in CRS units.</summary>
    public double Length
    {
        get
        {
            double l = 0;
            for (int i = 1; i < Points.Count; i++) l += Vec2.Distance(Points[i - 1], Points[i]);
            if (IsClosed && Points.Count > 2) l += Vec2.Distance(Points[^1], Points[0]);
            return l;
        }
    }

    /// <summary>As a 3D polyline at Z = level (for 3D viewers and CAD export).</summary>
    public Polyline3 ToPolyline3() => new(Points.Select(p => new Vec3(p.X, p.Y, Level)).ToArray(), IsClosed);
}

/// <summary>Contour extraction from rasters by marching squares.</summary>
public static class Contours
{
    /// <summary>Levels from the first multiple of <paramref name="interval"/> ≥ min up to max (inclusive).</summary>
    public static double[] Levels(double min, double max, double interval)
    {
        if (!(interval > 0)) throw new ArgumentException("Contour interval must be positive.", nameof(interval));
        if (max < min) (min, max) = (max, min);
        var list = new List<double>();
        for (double v = Math.Ceiling(min / interval) * interval; v <= max + 1e-9 * interval; v += interval)
            list.Add(Math.Round(v / interval) * interval);
        return [.. list];
    }

    /// <summary>Contours at a regular interval spanning the grid's value range.</summary>
    public static IReadOnlyList<ContourLine> Generate(RasterGrid grid, double interval)
    {
        ArgumentNullException.ThrowIfNull(grid);
        var s = grid.Statistics();
        if (s.Count == 0) return [];
        return Generate(grid, Levels(s.Min, s.Max, interval));
    }

    /// <summary>
    /// Marching squares (Lorensen &amp; Cline 1987, 2D case) over the lattice of cell centres with linear interpolation
    /// along edges. Saddles are resolved with the mean of the four corners. Squares touching NoData are skipped.
    /// Segments are joined into maximal polylines per level.
    /// </summary>
    public static IReadOnlyList<ContourLine> Generate(RasterGrid grid, IReadOnlyList<double> levels)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(levels);
        var result = new List<ContourLine>();
        if (grid.Columns < 2 || grid.Rows < 2) return result;
        var perLevel = new List<ContourLine>[levels.Count];
        Parallel.For(0, levels.Count, li => perLevel[li] = Trace(grid, levels[li]));
        foreach (var l in perLevel) result.AddRange(l);
        return result;
    }

    /// <summary>Contours as a feature collection of LineStrings (closed rings repeat their first vertex) with a "level" property.</summary>
    public static FeatureCollection ToFeatures(IReadOnlyList<ContourLine> contours, int? epsg = null)
    {
        var fc = new FeatureCollection(epsg);
        foreach (var c in contours)
        {
            var pts = c.IsClosed ? c.Points.Append(c.Points[0]) : c.Points;
            fc.Add(new GeoLineString(pts), new Dictionary<string, object?> { ["level"] = c.Level });
        }
        return fc;
    }

    private static List<ContourLine> Trace(RasterGrid g, double level)
    {
        int cols = g.Columns, rows = g.Rows;
        // Edge ids: horizontal edge from centre (c,r) to (c+1,r) -> 2*(r*cols+c); vertical (c,r)-(c,r+1) -> 2*(r*cols+c)+1.
        var segA = new List<int>();
        var segB = new List<int>();
        var pointOf = new Dictionary<int, Vec2>();
        var data = g.Data;
        for (int r = 0; r < rows - 1; r++)
        {
            for (int c = 0; c < cols - 1; c++)
            {
                float tl = data[r * cols + c], tr = data[r * cols + c + 1];
                float bl = data[(r + 1) * cols + c], br = data[(r + 1) * cols + c + 1];
                if (g.IsNoData(tl) || g.IsNoData(tr) || g.IsNoData(bl) || g.IsNoData(br)) continue;
                int code = (tl >= level ? 8 : 0) | (tr >= level ? 4 : 0) | (br >= level ? 2 : 0) | (bl >= level ? 1 : 0);
                if (code == 0 || code == 15) continue;
                int top = 2 * (r * cols + c), bottom = 2 * ((r + 1) * cols + c);
                int left = 2 * (r * cols + c) + 1, right = 2 * (r * cols + c + 1) + 1;
                switch (code)
                {
                    case 1: case 14: Seg(left, bottom); break;
                    case 2: case 13: Seg(bottom, right); break;
                    case 3: case 12: Seg(left, right); break;
                    case 4: case 11: Seg(top, right); break;
                    case 6: case 9: Seg(top, bottom); break;
                    case 7: case 8: Seg(left, top); break;
                    case 5:
                    case 10:
                    {
                        double centre = (tl + tr + bl + br) / 4.0;
                        bool centreHigh = centre >= level;
                        // code 5: tr & bl high; code 10: tl & br high.
                        if ((code == 5) == centreHigh) { Seg(left, top); Seg(bottom, right); }
                        else { Seg(left, bottom); Seg(top, right); }
                        break;
                    }
                }
            }
        }
        return Link(level, segA, segB, pointOf);

        void Seg(int e1, int e2)
        {
            Ensure(e1); Ensure(e2);
            segA.Add(e1); segB.Add(e2);
        }

        void Ensure(int edge)
        {
            if (pointOf.ContainsKey(edge)) return;
            int cell = edge >> 1;
            int r = cell / cols, c = cell % cols;
            int r2 = r, c2 = c;
            if ((edge & 1) == 0) c2++; else r2++;
            double v1 = data[r * cols + c], v2 = data[r2 * cols + c2];
            double t = v2 == v1 ? 0.5 : Math.Clamp((level - v1) / (v2 - v1), 0, 1);
            Vec2 p1 = g.CellCenter(c, r), p2 = g.CellCenter(c2, r2);
            pointOf[edge] = Vec2.Lerp(p1, p2, t);
        }
    }

    private static List<ContourLine> Link(double level, List<int> a, List<int> b, Dictionary<int, Vec2> pointOf)
    {
        int n = a.Count;
        var lines = new List<ContourLine>();
        if (n == 0) return lines;
        // Each edge belongs to at most two segments.
        var first = new Dictionary<int, int>(n * 2);
        var second = new Dictionary<int, int>(n);
        for (int s = 0; s < n; s++)
        {
            AddEnd(a[s], s);
            AddEnd(b[s], s);
        }
        var used = new bool[n];
        var chain = new List<int>();
        // Open chains first (start from an edge used once), then closed rings.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int s = 0; s < n; s++)
            {
                if (used[s]) continue;
                int start;
                if (pass == 0)
                {
                    if (!second.ContainsKey(a[s])) start = a[s];
                    else if (!second.ContainsKey(b[s])) start = b[s];
                    else continue;
                }
                else start = a[s];
                chain.Clear();
                chain.Add(start);
                int seg = s, edge = start;
                while (true)
                {
                    used[seg] = true;
                    int next = a[seg] == edge ? b[seg] : a[seg];
                    chain.Add(next);
                    edge = next;
                    int other = Other(edge, seg);
                    if (other < 0 || used[other]) break;
                    seg = other;
                }
                bool closed = pass == 1 && chain.Count > 3 && chain[0] == chain[^1];
                if (closed) chain.RemoveAt(chain.Count - 1);
                var pts = new Vec2[chain.Count];
                for (int i = 0; i < pts.Length; i++) pts[i] = pointOf[chain[i]];
                if (pts.Length >= 2) lines.Add(new ContourLine(level, pts, closed));
            }
        }
        return lines;

        void AddEnd(int edge, int s)
        {
            if (!first.TryAdd(edge, s)) second[edge] = s;
        }

        int Other(int edge, int seg)
        {
            if (first.TryGetValue(edge, out int f) && f != seg) return f;
            if (second.TryGetValue(edge, out int s2) && s2 != seg) return s2;
            return -1;
        }
    }
}
