using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Geometry.Primitives;

/// <summary>
/// Simple 2D polygon (closed ring, last vertex not repeated) with optional holes.
/// Used for building footprints, catchments, slabs and cross-sections.
/// </summary>
public sealed class Polygon2
{
    public IReadOnlyList<Vec2> Outer { get; }
    public IReadOnlyList<IReadOnlyList<Vec2>> Holes { get; }

    public Polygon2(IEnumerable<Vec2> outer, IEnumerable<IEnumerable<Vec2>>? holes = null)
    {
        Outer = StripClosingVertex([.. outer]);
        if (Outer.Count < 3) throw new ArgumentException("A polygon needs at least three distinct vertices.", nameof(outer));
        Holes = holes?.Select(h => (IReadOnlyList<Vec2>)StripClosingVertex([.. h])).ToArray() ?? [];
    }

    public static Polygon2 Rectangle(double width, double height, Vec2? origin = null)
    {
        var o = origin ?? Vec2.Zero;
        return new Polygon2([o, o + new Vec2(width, 0), o + new Vec2(width, height), o + new Vec2(0, height)]);
    }

    public static Polygon2 Circle(Vec2 center, double radius, int segments = 32) =>
        new(Enumerable.Range(0, segments).Select(i =>
        {
            double a = 2 * Math.PI * i / segments;
            return center + new Vec2(Math.Cos(a), Math.Sin(a)) * radius;
        }));

    /// <summary>Net area (outer minus holes), always positive.</summary>
    public double Area => Math.Abs(SignedArea(Outer)) - Holes.Sum(h => Math.Abs(SignedArea(h)));

    public double Perimeter => RingLength(Outer) + Holes.Sum(RingLength);

    public BoundingBox2 Bounds => BoundingBox2.FromPoints(Outer);

    /// <summary>Area centroid accounting for holes.</summary>
    public Vec2 Centroid
    {
        get
        {
            var (cx, cy, a) = RingMoments(Outer, forceCcw: true);
            foreach (var h in Holes)
            {
                var (hx, hy, ha) = RingMoments(h, forceCcw: true);
                cx -= hx; cy -= hy; a -= ha;
            }
            return new Vec2(cx / a, cy / a);
        }
    }

    /// <summary>
    /// Second moments of area about the centroidal axes (Ix about x, Iy about y, Ixy product).
    /// Section properties for arbitrary concrete or steel sections.
    /// </summary>
    public (double Ix, double Iy, double Ixy) SecondMomentsOfArea()
    {
        var c = Centroid;
        var (ix, iy, ixy) = RingInertia(Outer, c);
        foreach (var h in Holes)
        {
            var (hx, hy, hxy) = RingInertia(h, c);
            ix -= hx; iy -= hy; ixy -= hxy;
        }
        return (ix, iy, ixy);
    }

    public bool IsCounterClockwise => SignedArea(Outer) > 0;

    public bool IsConvex
    {
        get
        {
            int n = Outer.Count;
            int sign = 0;
            for (int i = 0; i < n; i++)
            {
                double cross = TriangleMath.Orient2D(Outer[i], Outer[(i + 1) % n], Outer[(i + 2) % n]);
                if (Math.Abs(cross) < 1e-15) continue;
                int s = Math.Sign(cross);
                if (sign == 0) sign = s;
                else if (s != sign) return false;
            }
            return true;
        }
    }

    /// <summary>Point-in-polygon by winding number; points inside holes are outside.</summary>
    public bool Contains(Vec2 p)
    {
        if (!RingContains(Outer, p)) return false;
        foreach (var h in Holes)
            if (RingContains(h, p)) return false;
        return true;
    }

    public Polygon2 Transform(Func<Vec2, Vec2> map) =>
        new(Outer.Select(map), Holes.Select(h => h.Select(map)));

    public Polygon2 Translate(Vec2 offset) => Transform(p => p + offset);

    /// <summary>Returns the polygon with a counter-clockwise outer ring and clockwise holes.</summary>
    public Polygon2 Normalized()
    {
        IEnumerable<Vec2> outer = SignedArea(Outer) < 0 ? Outer.Reverse() : Outer;
        var holes = Holes.Select(h => SignedArea(h) > 0 ? h.Reverse() : h);
        return new Polygon2(outer, holes);
    }

    public static double SignedArea(IReadOnlyList<Vec2> ring)
    {
        double a = 0;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++) a += Vec2.Cross(ring[j], ring[i]);
        return 0.5 * a;
    }

    public static double RingLength(IReadOnlyList<Vec2> ring)
    {
        double l = 0;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++) l += Vec2.Distance(ring[j], ring[i]);
        return l;
    }

    public static bool RingContains(IReadOnlyList<Vec2> ring, Vec2 p)
    {
        int winding = 0;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            Vec2 a = ring[j], b = ring[i];
            if (a.Y <= p.Y)
            {
                if (b.Y > p.Y && TriangleMath.Orient2D(a, b, p) > 0) winding++;
            }
            else if (b.Y <= p.Y && TriangleMath.Orient2D(a, b, p) < 0) winding--;
        }
        return winding != 0;
    }

    private static (double Cx, double Cy, double A) RingMoments(IReadOnlyList<Vec2> ring, bool forceCcw)
    {
        double a = 0, cx = 0, cy = 0;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double cross = Vec2.Cross(ring[j], ring[i]);
            a += cross;
            cx += (ring[j].X + ring[i].X) * cross;
            cy += (ring[j].Y + ring[i].Y) * cross;
        }
        a *= 0.5; cx /= 6; cy /= 6;
        if (forceCcw && a < 0) { a = -a; cx = -cx; cy = -cy; }
        return (cx, cy, a);
    }

    private static (double Ix, double Iy, double Ixy) RingInertia(IReadOnlyList<Vec2> ring, Vec2 c)
    {
        double ix = 0, iy = 0, ixy = 0;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            Vec2 p0 = ring[j] - c, p1 = ring[i] - c;
            double cross = Vec2.Cross(p0, p1);
            ix += (p0.Y * p0.Y + p0.Y * p1.Y + p1.Y * p1.Y) * cross;
            iy += (p0.X * p0.X + p0.X * p1.X + p1.X * p1.X) * cross;
            ixy += (p0.X * p1.Y + 2 * p0.X * p0.Y + 2 * p1.X * p1.Y + p1.X * p0.Y) * cross;
        }
        double sign = SignedArea(ring) < 0 ? -1 : 1;
        return (sign * ix / 12, sign * iy / 12, sign * ixy / 24);
    }

    private static Vec2[] StripClosingVertex(Vec2[] ring) =>
        ring.Length > 1 && ring[0].ApproximatelyEquals(ring[^1]) ? ring[..^1] : ring;
}
