using CivilEngineering.Core;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Geometry.Primitives;

/// <summary>Ray with a normalised direction.</summary>
public readonly record struct Ray3
{
    public Vec3 Origin { get; }
    public Vec3 Direction { get; }

    public Ray3(Vec3 origin, Vec3 direction)
    {
        Origin = origin;
        Direction = direction.Normalized();
    }

    public Vec3 At(double t) => Origin + Direction * t;
}

/// <summary>2D line segment.</summary>
public readonly record struct Segment2(Vec2 A, Vec2 B)
{
    public double Length => Vec2.Distance(A, B);
    public Vec2 Direction => (B - A).Normalized();
    public Vec2 Midpoint => (A + B) * 0.5;

    public Vec2 ClosestPoint(Vec2 p)
    {
        Vec2 ab = B - A;
        double len2 = ab.LengthSquared;
        if (len2 == 0) return A;
        double t = Math.Clamp(Vec2.Dot(p - A, ab) / len2, 0, 1);
        return A + ab * t;
    }

    public double DistanceTo(Vec2 p) => Vec2.Distance(p, ClosestPoint(p));

    /// <summary>Proper or touching intersection point of two segments, or null when they miss or are collinear.</summary>
    public static Vec2? Intersect(Segment2 s1, Segment2 s2)
    {
        Vec2 r = s1.B - s1.A, s = s2.B - s2.A;
        double denom = Vec2.Cross(r, s);
        if (Math.Abs(denom) < 1e-15) return null;
        Vec2 qp = s2.A - s1.A;
        double t = Vec2.Cross(qp, s) / denom;
        double u = Vec2.Cross(qp, r) / denom;
        const double eps = 1e-12;
        if (t < -eps || t > 1 + eps || u < -eps || u > 1 + eps) return null;
        return s1.A + r * t;
    }
}

/// <summary>3D line segment.</summary>
public readonly record struct Segment3(Vec3 A, Vec3 B)
{
    public double Length => Vec3.Distance(A, B);
    public Vec3 Direction => (B - A).Normalized();
    public Vec3 Midpoint => (A + B) * 0.5;
    public Vec3 PointAt(double t) => Vec3.Lerp(A, B, t);

    public Vec3 ClosestPoint(Vec3 p)
    {
        Vec3 ab = B - A;
        double len2 = ab.LengthSquared;
        if (len2 == 0) return A;
        return A + ab * Math.Clamp(Vec3.Dot(p - A, ab) / len2, 0, 1);
    }

    /// <summary>Shortest distance between two segments (used for pipe/duct clash checks).</summary>
    public static double Distance(Segment3 s1, Segment3 s2)
    {
        Vec3 d1 = s1.B - s1.A, d2 = s2.B - s2.A, r = s1.A - s2.A;
        double a = Vec3.Dot(d1, d1), e = Vec3.Dot(d2, d2), f = Vec3.Dot(d2, r);
        double s, t;
        if (a <= Tolerance.Distance && e <= Tolerance.Distance) return r.Length;
        if (a <= Tolerance.Distance) { s = 0; t = Math.Clamp(f / e, 0, 1); }
        else
        {
            double c = Vec3.Dot(d1, r);
            if (e <= Tolerance.Distance) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
            else
            {
                double b = Vec3.Dot(d1, d2), denom = a * e - b * b;
                s = denom != 0 ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        return Vec3.Distance(s1.A + d1 * s, s2.A + d2 * t);
    }
}

/// <summary>Infinite plane n·x = d with unit normal.</summary>
public readonly record struct Plane
{
    public Vec3 Normal { get; }
    public double D { get; }

    public Plane(Vec3 normal, double d)
    {
        double len = normal.Length;
        Normal = normal / len;
        D = d / len;
    }

    public static Plane FromPointNormal(Vec3 point, Vec3 normal)
    {
        var n = normal.Normalized();
        return new Plane(n, Vec3.Dot(n, point));
    }

    public static Plane FromPoints(Vec3 a, Vec3 b, Vec3 c) => FromPointNormal(a, Vec3.Cross(b - a, c - a));

    public static readonly Plane XY = new(Vec3.UnitZ, 0);

    public double SignedDistance(Vec3 p) => Vec3.Dot(Normal, p) - D;
    public Vec3 Project(Vec3 p) => p - Normal * SignedDistance(p);

    public double? IntersectRay(Ray3 ray)
    {
        double denom = Vec3.Dot(Normal, ray.Direction);
        if (Math.Abs(denom) < 1e-15) return null;
        double t = (D - Vec3.Dot(Normal, ray.Origin)) / denom;
        return t >= 0 ? t : null;
    }
}

/// <summary>Triangle helpers shared by meshing, clash detection and raycasting.</summary>
public static class TriangleMath
{
    /// <summary>Möller–Trumbore ray/triangle intersection. Returns the ray parameter or null.</summary>
    public static double? IntersectRay(Ray3 ray, Vec3 v0, Vec3 v1, Vec3 v2)
    {
        Vec3 e1 = v1 - v0, e2 = v2 - v0;
        Vec3 p = Vec3.Cross(ray.Direction, e2);
        double det = Vec3.Dot(e1, p);
        if (Math.Abs(det) < 1e-14) return null;
        double inv = 1 / det;
        Vec3 s = ray.Origin - v0;
        double u = Vec3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return null;
        Vec3 q = Vec3.Cross(s, e1);
        double v = Vec3.Dot(ray.Direction, q) * inv;
        if (v < 0 || u + v > 1) return null;
        double t = Vec3.Dot(e2, q) * inv;
        return t > 1e-12 ? t : null;
    }

    public static double Area(Vec3 a, Vec3 b, Vec3 c) => 0.5 * Vec3.Cross(b - a, c - a).Length;
    public static Vec3 Normal(Vec3 a, Vec3 b, Vec3 c) => Vec3.Cross(b - a, c - a).Normalized();

    /// <summary>Twice the signed area of a 2D triangle; positive when counter-clockwise.</summary>
    public static double Orient2D(Vec2 a, Vec2 b, Vec2 c) => Vec2.Cross(b - a, c - a);

    /// <summary>True when d lies strictly inside the circumcircle of the counter-clockwise triangle abc.</summary>
    public static bool InCircumcircle(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
    {
        double ax = a.X - d.X, ay = a.Y - d.Y;
        double bx = b.X - d.X, by = b.Y - d.Y;
        double cx = c.X - d.X, cy = c.Y - d.Y;
        double det = (ax * ax + ay * ay) * (bx * cy - cx * by)
                   - (bx * bx + by * by) * (ax * cy - cx * ay)
                   + (cx * cx + cy * cy) * (ax * by - bx * ay);
        return det > 1e-12;
    }

    public static Vec2 Circumcenter(Vec2 a, Vec2 b, Vec2 c)
    {
        double d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
        double a2 = a.LengthSquared, b2 = b.LengthSquared, c2 = c.LengthSquared;
        return new Vec2(
            (a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d,
            (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d);
    }

    /// <summary>Barycentric interpolation weights of p in triangle abc (2D).</summary>
    public static (double U, double V, double W) Barycentric(Vec2 a, Vec2 b, Vec2 c, Vec2 p)
    {
        double det = Orient2D(a, b, c);
        double u = Orient2D(p, b, c) / det;
        double v = Orient2D(a, p, c) / det;
        return (u, v, 1 - u - v);
    }
}
