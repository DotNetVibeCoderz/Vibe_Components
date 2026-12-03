using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Geometry.Primitives;

/// <summary>Open or closed 3D polyline, the common currency for alignments, contours and centrelines.</summary>
public sealed class Polyline3(IReadOnlyList<Vec3> points, bool closed = false)
{
    public IReadOnlyList<Vec3> Points { get; } = points.Count >= 2 ? points : throw new ArgumentException("A polyline needs at least two points.", nameof(points));
    public bool IsClosed { get; } = closed;

    public int SegmentCount => IsClosed ? Points.Count : Points.Count - 1;

    public Segment3 Segment(int i) => new(Points[i], Points[(i + 1) % Points.Count]);

    public double Length
    {
        get
        {
            double l = 0;
            for (int i = 0; i < SegmentCount; i++) l += Segment(i).Length;
            return l;
        }
    }

    public BoundingBox3 Bounds => BoundingBox3.FromPoints(Points);

    /// <summary>Point at a distance (chainage) along the polyline, clamped to its ends.</summary>
    public Vec3 PointAtDistance(double distance)
    {
        if (distance <= 0) return Points[0];
        double acc = 0;
        for (int i = 0; i < SegmentCount; i++)
        {
            var s = Segment(i);
            double len = s.Length;
            if (acc + len >= distance) return s.PointAt(len == 0 ? 0 : (distance - acc) / len);
            acc += len;
        }
        return IsClosed ? Points[0] : Points[^1];
    }

    /// <summary>Resamples into points spaced at most <paramref name="spacing"/> apart, keeping original vertices.</summary>
    public IReadOnlyList<Vec3> Densify(double spacing)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(spacing);
        var result = new List<Vec3> { Points[0] };
        for (int i = 0; i < SegmentCount; i++)
        {
            var s = Segment(i);
            int n = Math.Max(1, (int)Math.Ceiling(s.Length / spacing));
            for (int k = 1; k <= n; k++) result.Add(s.PointAt((double)k / n));
        }
        return result;
    }

    /// <summary>Closest point and its chainage, the basis of station/offset queries.</summary>
    public (Vec3 Point, double Chainage, double Distance) ClosestPoint(Vec3 p)
    {
        double best = double.MaxValue, bestChainage = 0, acc = 0;
        Vec3 bestPoint = Points[0];
        for (int i = 0; i < SegmentCount; i++)
        {
            var s = Segment(i);
            var c = s.ClosestPoint(p);
            double d = Vec3.Distance(c, p);
            if (d < best)
            {
                best = d;
                bestPoint = c;
                bestChainage = acc + Vec3.Distance(s.A, c);
            }
            acc += s.Length;
        }
        return (bestPoint, bestChainage, best);
    }

    /// <summary>Douglas–Peucker simplification.</summary>
    public Polyline3 Simplify(double tolerance)
    {
        if (Points.Count <= 2) return this;
        var keep = new bool[Points.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, Points.Count - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            var seg = new Segment3(Points[a], Points[b]);
            double maxD = 0;
            int idx = -1;
            for (int i = a + 1; i < b; i++)
            {
                double d = Vec3.Distance(seg.ClosestPoint(Points[i]), Points[i]);
                if (d > maxD) { maxD = d; idx = i; }
            }
            if (idx >= 0 && maxD > tolerance)
            {
                keep[idx] = true;
                stack.Push((a, idx));
                stack.Push((idx, b));
            }
        }
        return new Polyline3(Points.Where((_, i) => keep[i]).ToArray(), IsClosed);
    }
}
