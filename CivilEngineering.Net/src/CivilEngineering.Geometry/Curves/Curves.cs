using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Geometry.Curves;

/// <summary>A parametric curve on t ∈ [0, 1].</summary>
public interface ICurve3
{
    Vec3 PointAt(double t);

    /// <summary>Unit tangent at t (numerical by default).</summary>
    Vec3 TangentAt(double t)
    {
        const double h = 1e-6;
        double t0 = Math.Max(0, t - h), t1 = Math.Min(1, t + h);
        return (PointAt(t1) - PointAt(t0)).Normalized();
    }
}

public static class CurveExtensions
{
    /// <summary>Uniform-parameter sampling into a polyline.</summary>
    public static Polyline3 ToPolyline(this ICurve3 curve, int segments = 64)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 1);
        var pts = new Vec3[segments + 1];
        for (int i = 0; i <= segments; i++) pts[i] = curve.PointAt((double)i / segments);
        return new Polyline3(pts);
    }

    /// <summary>Arc length by adaptive polyline refinement.</summary>
    public static double Length(this ICurve3 curve, int segments = 256) => curve.ToPolyline(segments).Length;
}

public sealed record LineCurve(Vec3 Start, Vec3 End) : ICurve3
{
    public Vec3 PointAt(double t) => Vec3.Lerp(Start, End, t);
}

/// <summary>Circular arc in a plane, defined by centre, radius, start angle and sweep (radians, CCW positive).</summary>
public sealed record ArcCurve(Vec3 Center, double Radius, double StartAngle, double SweepAngle, Vec3? Normal = null) : ICurve3
{
    public Vec3 PointAt(double t)
    {
        double a = StartAngle + SweepAngle * t;
        var (u, v) = Basis();
        return Center + (u * Math.Cos(a) + v * Math.Sin(a)) * Radius;
    }

    public double ArcLength => Math.Abs(SweepAngle) * Radius;

    private (Vec3 U, Vec3 V) Basis()
    {
        var n = (Normal ?? Vec3.UnitZ).Normalized();
        var u = Math.Abs(n.Z) > 0.9 ? Vec3.UnitX : Vec3.Cross(Vec3.UnitZ, n).Normalized();
        if (Math.Abs(n.Z) > 0.9 && n.Z < 0) u = Vec3.UnitX; // keep X reference for flipped plans
        var v = Vec3.Cross(n, u);
        return (u, v);
    }

    /// <summary>Arc through three points (start, any point on arc, end) in the XY plane.</summary>
    public static ArcCurve FromThreePoints(Vec2 a, Vec2 b, Vec2 c)
    {
        var center = TriangleMath.Circumcenter(a, b, c);
        double r = Vec2.Distance(center, a);
        double a0 = (a - center).Angle, a1 = (b - center).Angle, a2 = (c - center).Angle;
        double sweep = NormalizePositive(a2 - a0);
        // If the mid point is not on the CCW sweep, go clockwise.
        if (NormalizePositive(a1 - a0) > sweep) sweep -= 2 * Math.PI;
        return new ArcCurve(center.ToVec3(), r, a0, sweep);

        static double NormalizePositive(double x)
        {
            x %= 2 * Math.PI;
            return x < 0 ? x + 2 * Math.PI : x;
        }
    }
}

/// <summary>Bézier curve of any degree, evaluated with de Casteljau.</summary>
public sealed class BezierCurve(IReadOnlyList<Vec3> controlPoints) : ICurve3
{
    public IReadOnlyList<Vec3> ControlPoints { get; } =
        controlPoints.Count >= 2 ? controlPoints : throw new ArgumentException("Need at least two control points.", nameof(controlPoints));

    public int Degree => ControlPoints.Count - 1;

    public Vec3 PointAt(double t)
    {
        Span<Vec3> tmp = ControlPoints.Count <= 16 ? stackalloc Vec3[ControlPoints.Count] : new Vec3[ControlPoints.Count];
        for (int i = 0; i < tmp.Length; i++) tmp[i] = ControlPoints[i];
        for (int r = 1; r < tmp.Length; r++)
            for (int i = 0; i < tmp.Length - r; i++)
                tmp[i] = Vec3.Lerp(tmp[i], tmp[i + 1], t);
        return tmp[0];
    }
}

/// <summary>
/// Non-uniform rational B-spline (NURBS). With unit weights it is a plain B-spline.
/// Knot vector defaults to clamped uniform.
/// </summary>
public sealed class NurbsCurve : ICurve3
{
    public int Degree { get; }
    public IReadOnlyList<Vec3> ControlPoints { get; }
    public IReadOnlyList<double> Weights { get; }
    public IReadOnlyList<double> Knots { get; }

    public NurbsCurve(int degree, IReadOnlyList<Vec3> controlPoints, IReadOnlyList<double>? weights = null, IReadOnlyList<double>? knots = null)
    {
        if (degree < 1) throw new ArgumentOutOfRangeException(nameof(degree));
        if (controlPoints.Count <= degree) throw new ArgumentException("Need more control points than the degree.", nameof(controlPoints));
        Degree = degree;
        ControlPoints = controlPoints;
        Weights = weights ?? Enumerable.Repeat(1.0, controlPoints.Count).ToArray();
        if (Weights.Count != controlPoints.Count) throw new ArgumentException("One weight per control point is required.", nameof(weights));
        Knots = knots ?? ClampedUniformKnots(degree, controlPoints.Count);
        if (Knots.Count != controlPoints.Count + degree + 1) throw new ArgumentException("Knot count must be n + p + 1.", nameof(knots));
    }

    public static double[] ClampedUniformKnots(int degree, int count)
    {
        int m = count + degree + 1;
        var k = new double[m];
        int interior = count - degree;
        for (int i = 0; i < m; i++)
        {
            if (i <= degree) k[i] = 0;
            else if (i >= count) k[i] = 1;
            else k[i] = (double)(i - degree) / interior;
        }
        return k;
    }

    public Vec3 PointAt(double t)
    {
        double u = Knots[Degree] + (Knots[ControlPoints.Count] - Knots[Degree]) * Math.Clamp(t, 0, 1);
        int span = FindSpan(u);
        Span<double> basis = stackalloc double[Degree + 1];
        BasisFunctions(span, u, basis);
        Vec3 num = Vec3.Zero;
        double den = 0;
        for (int i = 0; i <= Degree; i++)
        {
            int idx = span - Degree + i;
            double w = basis[i] * Weights[idx];
            num += ControlPoints[idx] * w;
            den += w;
        }
        return num / den;
    }

    private int FindSpan(double u)
    {
        int n = ControlPoints.Count - 1;
        if (u >= Knots[n + 1]) return n;
        int low = Degree, high = n + 1, mid = (low + high) / 2;
        while (u < Knots[mid] || u >= Knots[mid + 1])
        {
            if (u < Knots[mid]) high = mid; else low = mid;
            mid = (low + high) / 2;
        }
        return mid;
    }

    private void BasisFunctions(int span, double u, Span<double> n)
    {
        Span<double> left = stackalloc double[Degree + 1];
        Span<double> right = stackalloc double[Degree + 1];
        n[0] = 1;
        for (int j = 1; j <= Degree; j++)
        {
            left[j] = u - Knots[span + 1 - j];
            right[j] = Knots[span + j] - u;
            double saved = 0;
            for (int r = 0; r < j; r++)
            {
                double temp = n[r] / (right[r + 1] + left[j - r]);
                n[r] = saved + right[r + 1] * temp;
                saved = left[j - r] * temp;
            }
            n[j] = saved;
        }
    }
}
