using System.Globalization;
using System.Runtime.CompilerServices;

namespace CivilEngineering.Core.Mathematics;

/// <summary>Immutable double-precision 2D vector or point.</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static readonly Vec2 Zero = new(0, 0);
    public static readonly Vec2 UnitX = new(1, 0);
    public static readonly Vec2 UnitY = new(0, 1);

    public double Length => Math.Sqrt(X * X + Y * Y);
    public double LengthSquared => X * X + Y * Y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator -(Vec2 a) => new(-a.X, -a.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static Vec2 operator *(double s, Vec2 a) => new(a.X * s, a.Y * s);
    public static Vec2 operator /(Vec2 a, double s) => new(a.X / s, a.Y / s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;

    /// <summary>Z component of the 3D cross product (signed parallelogram area).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;

    public static double Distance(Vec2 a, Vec2 b) => (a - b).Length;
    public static double DistanceSquared(Vec2 a, Vec2 b) => (a - b).LengthSquared;
    public static Vec2 Lerp(Vec2 a, Vec2 b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    public Vec2 Normalized()
    {
        double len = Length;
        return len > 0 ? new Vec2(X / len, Y / len) : Zero;
    }

    /// <summary>Counter-clockwise perpendicular.</summary>
    public Vec2 Perpendicular() => new(-Y, X);

    public Vec2 Rotate(double radians)
    {
        var (s, c) = Math.SinCos(radians);
        return new Vec2(X * c - Y * s, X * s + Y * c);
    }

    /// <summary>Angle from +X axis in radians, range (-π, π].</summary>
    public double Angle => Math.Atan2(Y, X);

    public Vec3 ToVec3(double z = 0) => new(X, Y, z);

    public bool ApproximatelyEquals(Vec2 other, double tolerance = Tolerance.Distance) =>
        Math.Abs(X - other.X) <= tolerance && Math.Abs(Y - other.Y) <= tolerance;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({X:G6}, {Y:G6})");
}
