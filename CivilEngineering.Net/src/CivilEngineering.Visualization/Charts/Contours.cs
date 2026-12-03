using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Visualization.Charts;

/// <summary>An isoline: connected points at one contour level.</summary>
/// <param name="Level">Contour value.</param>
/// <param name="Points">Points in world coordinates (or grid index coordinates when no extent was given).</param>
/// <param name="IsClosed">True when the line forms a ring (first point not repeated).</param>
public sealed record Isoline(double Level, IReadOnlyList<Vec2> Points, bool IsClosed);

/// <summary>
/// Contour (isoline) extraction from a regular grid by marching squares with saddle disambiguation
/// by the cell-centre average, and exact segment joining via shared edge identities.
/// </summary>
public static class Contours
{
    /// <summary>Extracts isolines at one level.</summary>
    /// <param name="values">Grid values, row-major; row 0 is at <c>extent.Min.Y</c> (bottom), column 0 at <c>extent.Min.X</c>. NaN marks missing data.</param>
    /// <param name="columns">Number of columns (≥ 2).</param>
    /// <param name="rows">Number of rows (≥ 2).</param>
    /// <param name="level">Contour level, in the grid's unit.</param>
    /// <param name="extent">World rectangle spanned by the grid nodes (first to last node); null returns grid index coordinates.</param>
    public static IReadOnlyList<Isoline> Isolines(ReadOnlySpan<double> values, int columns, int rows, double level, BoundingBox2? extent = null)
    {
        if (columns < 2 || rows < 2) throw new ArgumentException("A contour grid needs at least 2×2 nodes.");
        if (values.Length != (long)columns * rows) throw new ArgumentException($"Expected {columns}×{rows} values, got {values.Length}.", nameof(values));

        // Segment endpoints are identified by edge ids so neighbouring cells join exactly.
        var points = new Dictionary<long, Vec2>();
        var links = new Dictionary<long, (long A, long B)>();
        for (int j = 0; j < rows - 1; j++)
        {
            for (int i = 0; i < columns - 1; i++)
            {
                double v0 = values[j * columns + i], v1 = values[j * columns + i + 1];
                double v2 = values[(j + 1) * columns + i + 1], v3 = values[(j + 1) * columns + i];
                if (double.IsNaN(v0) || double.IsNaN(v1) || double.IsNaN(v2) || double.IsNaN(v3)) continue;
                int code = (v0 >= level ? 1 : 0) | (v1 >= level ? 2 : 0) | (v2 >= level ? 4 : 0) | (v3 >= level ? 8 : 0);
                if (code is 0 or 15) continue;
                long eb = H(i, j), er = V(i + 1, j), et = H(i, j + 1), el = V(i, j);
                switch (code)
                {
                    case 1: case 14: Seg(el, eb); break;
                    case 2: case 13: Seg(eb, er); break;
                    case 3: case 12: Seg(el, er); break;
                    case 4: case 11: Seg(er, et); break;
                    case 6: case 9: Seg(eb, et); break;
                    case 7: case 8: Seg(el, et); break;
                    case 5:
                        if ((v0 + v1 + v2 + v3) / 4 >= level) { Seg(eb, er); Seg(et, el); }
                        else { Seg(el, eb); Seg(er, et); }
                        break;
                    case 10:
                        if ((v0 + v1 + v2 + v3) / 4 >= level) { Seg(el, eb); Seg(er, et); }
                        else { Seg(eb, er); Seg(et, el); }
                        break;
                }

                void Seg(long a, long b)
                {
                    Point(a, i, j, v0, v1, v2, v3);
                    Point(b, i, j, v0, v1, v2, v3);
                    Link(a, b);
                    Link(b, a);
                }
            }
        }

        // Walk chains: start at open ends first, then remaining rings.
        var result = new List<Isoline>();
        var visited = new HashSet<long>();
        foreach (var (id, l) in links)
            if (l.B == -1 && !visited.Contains(id)) result.Add(Walk(id, false));
        foreach (var (id, _) in links)
            if (!visited.Contains(id)) result.Add(Walk(id, true));
        return result;

        Isoline Walk(long startId, bool closed)
        {
            var pts = new List<Vec2>();
            long prev = -1, cur = startId;
            while (cur != -1 && visited.Add(cur))
            {
                pts.Add(Map(points[cur]));
                var (a, b) = links[cur];
                long next = a != prev ? a : b;
                if (next == prev) next = -1;
                prev = cur;
                cur = next;
            }
            return new Isoline(level, pts, closed && pts.Count > 2);
        }

        void Link(long from, long to)
        {
            if (links.TryGetValue(from, out var l))
            {
                if (l.B == -1 && l.A != to) links[from] = (l.A, to);
            }
            else links[from] = (to, -1);
        }

        void Point(long id, int i, int j, double v0, double v1, double v2, double v3)
        {
            if (points.ContainsKey(id)) return;
            bool horizontal = (id & 1) == 0;
            long node = id >> 1;
            int ni = (int)(node % columns), nj = (int)(node / columns);
            Vec2 p;
            if (horizontal) // between nodes (ni, nj) and (ni + 1, nj): bottom or top edge of the cell
            {
                var (a, b) = nj == j ? (v0, v1) : (v3, v2);
                p = new Vec2(ni + T(a, b), nj);
            }
            else // between nodes (ni, nj) and (ni, nj + 1): left or right edge of the cell
            {
                var (a, b) = ni == i ? (v0, v3) : (v1, v2);
                p = new Vec2(ni, nj + T(a, b));
            }
            points[id] = p;
        }

        double T(double a, double b) => Math.Abs(b - a) < 1e-300 ? 0.5 : Math.Clamp((level - a) / (b - a), 0, 1);
        long H(int i, int j) => 2L * (j * (long)columns + i);
        long V(int i, int j) => 2L * (j * (long)columns + i) + 1;
        Vec2 Map(Vec2 g) => extent is { } e
            ? new Vec2(e.Min.X + g.X * e.Width / (columns - 1), e.Min.Y + g.Y * e.Height / (rows - 1))
            : g;
    }

    /// <summary>Extracts isolines at several levels.</summary>
    public static IReadOnlyList<Isoline> Isolines(ReadOnlySpan<double> values, int columns, int rows, IEnumerable<double> levels, BoundingBox2? extent = null)
    {
        var all = new List<Isoline>();
        foreach (double l in levels) all.AddRange(Isolines(values, columns, rows, l, extent));
        return all;
    }

    /// <summary>Evenly spaced "nice" contour levels strictly inside [min, max].</summary>
    public static IReadOnlyList<double> NiceLevels(double min, double max, int approximateCount = 10)
    {
        var s = NiceScale.Create(min, max, Math.Max(2, approximateCount + 1));
        var levels = new List<double>();
        foreach (double t in s.Ticks)
            if (t > min && t < max) levels.Add(t);
        return levels;
    }
}
