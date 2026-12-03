using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.BIM.Clash;

/// <summary>
/// Exact triangle–triangle tests for clash detection: interval-overlap intersection (Möller, "A Fast
/// Triangle-Triangle Intersection Test", JGT 1997) with a strictness tolerance so that faces that merely
/// touch (coplanar contact, shared edges) do not count, and closest distance between disjoint triangles
/// (Ericson, Real-Time Collision Detection, §5.1.5 and §5.1.9).
/// </summary>
public static class TriangleIntersection
{
    /// <summary>
    /// True when the triangles properly interpenetrate: each triangle has vertices strictly on both sides
    /// (beyond <paramref name="epsilon"/>, metres) of the other's plane and their intervals on the
    /// intersection line overlap by more than <paramref name="epsilon"/>. Coplanar contact returns false.
    /// </summary>
    public static bool Intersects(Vec3 a0, Vec3 a1, Vec3 a2, Vec3 b0, Vec3 b1, Vec3 b2, double epsilon = 1e-6)
    {
        Vec3 n2 = Vec3.Cross(b1 - b0, b2 - b0);
        double len2 = n2.Length;
        if (len2 < 1e-18) return false;
        n2 /= len2;
        double da0 = Snap(Vec3.Dot(n2, a0 - b0), epsilon), da1 = Snap(Vec3.Dot(n2, a1 - b0), epsilon), da2 = Snap(Vec3.Dot(n2, a2 - b0), epsilon);
        if (!Straddles(da0, da1, da2)) return false;

        Vec3 n1 = Vec3.Cross(a1 - a0, a2 - a0);
        double len1 = n1.Length;
        if (len1 < 1e-18) return false;
        n1 /= len1;
        double db0 = Snap(Vec3.Dot(n1, b0 - a0), epsilon), db1 = Snap(Vec3.Dot(n1, b1 - a0), epsilon), db2 = Snap(Vec3.Dot(n1, b2 - a0), epsilon);
        if (!Straddles(db0, db1, db2)) return false;

        Vec3 d = Vec3.Cross(n1, n2);
        if (d.LengthSquared < 1e-24) return false; // parallel planes
        // Project onto the largest axis of the intersection line direction.
        int axis = Math.Abs(d.X) >= Math.Abs(d.Y) && Math.Abs(d.X) >= Math.Abs(d.Z) ? 0 : Math.Abs(d.Y) >= Math.Abs(d.Z) ? 1 : 2;
        var (s0, s1) = Interval(a0[axis], a1[axis], a2[axis], da0, da1, da2);
        var (t0, t1) = Interval(b0[axis], b1[axis], b2[axis], db0, db1, db2);
        double scale = Math.Abs(d[axis]) / d.Length; // projected length per unit length on the line
        double eps = epsilon * scale;
        return Math.Max(s0, t0) < Math.Min(s1, t1) - eps;
    }

    private static double Snap(double v, double eps) => Math.Abs(v) <= eps ? 0 : v;

    private static bool Straddles(double d0, double d1, double d2)
    {
        bool pos = d0 > 0 || d1 > 0 || d2 > 0;
        bool neg = d0 < 0 || d1 < 0 || d2 < 0;
        return pos && neg;
    }

    private static (double Min, double Max) Interval(double p0, double p1, double p2, double d0, double d1, double d2)
    {
        // The "lone" vertex is strictly on one side with the other two on the opposite side or on the plane.
        int lone = Lone(d0, d1, d2) ? 0 : Lone(d1, d0, d2) ? 1 : 2;
        double t0, t1;
        switch (lone)
        {
            case 0:
                t0 = p0 + (p1 - p0) * d0 / (d0 - d1);
                t1 = p0 + (p2 - p0) * d0 / (d0 - d2);
                break;
            case 1:
                t0 = p1 + (p0 - p1) * d1 / (d1 - d0);
                t1 = p1 + (p2 - p1) * d1 / (d1 - d2);
                break;
            default:
                t0 = p2 + (p0 - p2) * d2 / (d2 - d0);
                t1 = p2 + (p1 - p2) * d2 / (d2 - d1);
                break;
        }
        return t0 <= t1 ? (t0, t1) : (t1, t0);

        static bool Lone(double dk, double o1, double o2) =>
            (dk > 0 && o1 <= 0 && o2 <= 0) || (dk < 0 && o1 >= 0 && o2 >= 0);
    }

    /// <summary>Closest point on triangle abc to p (Ericson §5.1.5).</summary>
    public static Vec3 ClosestPointOnTriangle(Vec3 p, Vec3 a, Vec3 b, Vec3 c)
    {
        Vec3 ab = b - a, ac = c - a, ap = p - a;
        double d1 = Vec3.Dot(ab, ap), d2 = Vec3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        Vec3 bp = p - b;
        double d3 = Vec3.Dot(ab, bp), d4 = Vec3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        Vec3 cp = p - c;
        double d5 = Vec3.Dot(ab, cp), d6 = Vec3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        double denom = 1 / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }

    /// <summary>Closest points between segments p1q1 and p2q2 (Ericson §5.1.9).</summary>
    public static (Vec3 A, Vec3 B) ClosestPointsSegments(Vec3 p1, Vec3 q1, Vec3 p2, Vec3 q2)
    {
        Vec3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        double a = Vec3.Dot(d1, d1), e = Vec3.Dot(d2, d2), f = Vec3.Dot(d2, r);
        double s, t;
        if (a <= 1e-18 && e <= 1e-18) return (p1, p2);
        if (a <= 1e-18) { s = 0; t = Math.Clamp(f / e, 0, 1); }
        else
        {
            double c = Vec3.Dot(d1, r);
            if (e <= 1e-18) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
            else
            {
                double b = Vec3.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-18 ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        return (p1 + d1 * s, p2 + d2 * t);
    }

    /// <summary>Minimum distance between two non-intersecting triangles and the closest point pair.</summary>
    public static (double Distance, Vec3 A, Vec3 B) Distance(Vec3 a0, Vec3 a1, Vec3 a2, Vec3 b0, Vec3 b1, Vec3 b2)
    {
        double best = double.MaxValue;
        Vec3 pa = a0, pb = b0;
        void Consider(Vec3 x, Vec3 y)
        {
            double d = Vec3.DistanceSquared(x, y);
            if (d < best) { best = d; pa = x; pb = y; }
        }
        Consider(a0, ClosestPointOnTriangle(a0, b0, b1, b2));
        Consider(a1, ClosestPointOnTriangle(a1, b0, b1, b2));
        Consider(a2, ClosestPointOnTriangle(a2, b0, b1, b2));
        Consider(ClosestPointOnTriangle(b0, a0, a1, a2), b0);
        Consider(ClosestPointOnTriangle(b1, a0, a1, a2), b1);
        Consider(ClosestPointOnTriangle(b2, a0, a1, a2), b2);
        Span<Vec3> ea = [a0, a1, a1, a2, a2, a0];
        Span<Vec3> eb = [b0, b1, b1, b2, b2, b0];
        for (int i = 0; i < 6; i += 2)
            for (int j = 0; j < 6; j += 2)
            {
                var (x, y) = ClosestPointsSegments(ea[i], ea[i + 1], eb[j], eb[j + 1]);
                Consider(x, y);
            }
        return (Math.Sqrt(best), pa, pb);
    }
}
