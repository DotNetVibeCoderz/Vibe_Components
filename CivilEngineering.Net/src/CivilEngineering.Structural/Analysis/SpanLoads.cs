namespace CivilEngineering.Structural.Analysis;

/// <summary>Kind of a load acting along a member span, in local axes.</summary>
internal enum SpanLoadKind
{
    /// <summary>Linearly varying force per length along <see cref="LocalSpanLoad.Axis"/> on [A, B].</summary>
    DistributedForce,
    /// <summary>Linearly varying torque per length about local x on [A, B].</summary>
    DistributedTorque,
    /// <summary>Concentrated force along <see cref="LocalSpanLoad.Axis"/> at A.</summary>
    PointForce,
    /// <summary>Concentrated moment about <see cref="LocalSpanLoad.Axis"/> at A.</summary>
    PointMoment,
}

/// <summary>One component of a span load in member local axes (axis 0 = x, 1 = y, 2 = z). Positions in m from node I.</summary>
internal readonly record struct LocalSpanLoad(SpanLoadKind Kind, int Axis, double A, double B, double Q1, double Q2)
{
    public LocalSpanLoad Scale(double f) => this with { Q1 = Q1 * f, Q2 = Q2 * f };

    public bool IsPoint => Kind is SpanLoadKind.PointForce or SpanLoadKind.PointMoment;

    /// <summary>Intensity of a distributed load at s.</summary>
    public double Intensity(double s) => B > A ? Q1 + (Q2 - Q1) * (s - A) / (B - A) : Q1;
}

/// <summary>Fixed-end forces and span statics for <see cref="LocalSpanLoad"/>s.</summary>
internal static class SpanLoadMath
{
    private static readonly double[] GaussX = [-Math.Sqrt(0.6), 0, Math.Sqrt(0.6)];
    private static readonly double[] GaussW = [5.0 / 9, 8.0 / 9, 5.0 / 9];

    /// <summary>
    /// Adds the work-equivalent nodal load vector p = ∫Nᵀq dx of one span load to <paramref name="p"/> (local, 12).
    /// Hermite cubics for frames, linear shape functions for trusses; 3-point Gauss–Legendre integration is
    /// exact for linear loads. Fixed-end forces are f₀ = −p.
    /// </summary>
    public static void AddEquivalentNodalLoad(in LocalSpanLoad s, double l, bool truss, Span<double> p)
    {
        switch (s.Kind)
        {
            case SpanLoadKind.DistributedForce:
            case SpanLoadKind.DistributedTorque:
            {
                double a = Math.Clamp(s.A, 0, l), b = Math.Clamp(s.B, 0, l);
                if (b <= a) return;
                double half = (b - a) / 2, mid = (a + b) / 2;
                for (int g = 0; g < 3; g++)
                {
                    double x = mid + half * GaussX[g];
                    double q = s.Intensity(x) * GaussW[g] * half;
                    if (s.Kind == SpanLoadKind.DistributedTorque) AddTorque(x, q, l, truss, p);
                    else AddForce(s.Axis, x, q, l, truss, p);
                }
                return;
            }
            case SpanLoadKind.PointForce:
                AddForce(s.Axis, Math.Clamp(s.A, 0, l), s.Q1, l, truss, p);
                return;
            case SpanLoadKind.PointMoment:
                AddMoment(s.Axis, Math.Clamp(s.A, 0, l), s.Q1, l, truss, p);
                return;
        }
    }

    private static void AddTorque(double x, double t, double l, bool truss, Span<double> p)
    {
        if (truss) throw new ArgumentException("Truss members cannot carry torsion loads.");
        double xi = x / l;
        p[3] += (1 - xi) * t;
        p[9] += xi * t;
    }

    private static void AddForce(int axis, double x, double q, double l, bool truss, Span<double> p)
    {
        double xi = x / l;
        if (axis == 0 || truss)
        {
            p[axis] += (1 - xi) * q;
            p[6 + axis] += xi * q;
            return;
        }
        double xi2 = xi * xi, xi3 = xi2 * xi;
        double n1 = 1 - 3 * xi2 + 2 * xi3, n2 = l * (xi - 2 * xi2 + xi3), n3 = 3 * xi2 - 2 * xi3, n4 = l * (-xi2 + xi3);
        if (axis == 1)
        {
            p[1] += n1 * q; p[5] += n2 * q; p[7] += n3 * q; p[11] += n4 * q;
        }
        else
        {
            p[2] += n1 * q; p[4] -= n2 * q; p[8] += n3 * q; p[10] -= n4 * q;
        }
    }

    private static void AddMoment(int axis, double x, double m, double l, bool truss, Span<double> p)
    {
        double xi = x / l;
        if (axis == 0)
        {
            AddTorque(x, m, l, truss, p);
            return;
        }
        if (truss)
        {
            // A couple on a pin-ended bar is carried by end shear forces M/L.
            if (axis == 2) { p[1] -= m / l; p[7] += m / l; }
            else { p[2] += m / l; p[8] -= m / l; }
            return;
        }
        double d1 = (-6 * xi + 6 * xi * xi) / l, d2 = 1 - 4 * xi + 3 * xi * xi, d3 = (6 * xi - 6 * xi * xi) / l, d4 = -2 * xi + 3 * xi * xi;
        if (axis == 2)
        {
            // Work M·v'(a), θz = v'.
            p[1] += m * d1; p[5] += m * d2; p[7] += m * d3; p[11] += m * d4;
        }
        else
        {
            // Work M·θy(a) = −M·w'(a), with w = N1 w1 − N2 θy1 + N3 w2 − N4 θy2.
            p[2] -= m * d1; p[4] += m * d2; p[8] -= m * d3; p[10] += m * d4;
        }
    }

    /// <summary>
    /// Adds the force and moment resultant (about the cut at <paramref name="x"/>) of the part of the load lying
    /// on [0, x] to the accumulators (local axes). Point loads exactly at x are included when <paramref name="includeAtX"/>.
    /// </summary>
    public static void AddLeftResultant(in LocalSpanLoad s, double x, bool includeAtX, Span<double> f, Span<double> m)
    {
        const double eps = 1e-9;
        switch (s.Kind)
        {
            case SpanLoadKind.PointForce:
            case SpanLoadKind.PointMoment:
            {
                if (s.A > x + eps || (!includeAtX && s.A > x - eps)) return;
                if (s.Kind == SpanLoadKind.PointMoment) { m[s.Axis] += s.Q1; return; }
                AddForceMoment(s.Axis, s.Q1, s.A - x, f, m);
                return;
            }
            default:
            {
                double a = s.A, c = Math.Min(s.B, x);
                if (c <= a) return;
                // ∫q and ∫(s − x)q over [a, c] with 2-point Gauss (exact for the quadratic integrand).
                double half = (c - a) / 2, mid = (a + c) / 2, g = half / Math.Sqrt(3);
                double s1 = mid - g, s2 = mid + g;
                double q1 = s.Intensity(s1), q2 = s.Intensity(s2);
                double total = half * (q1 + q2);
                if (s.Kind == SpanLoadKind.DistributedTorque) { m[0] += total; return; }
                double first = half * (q1 * (s1 - x) + q2 * (s2 - x));
                f[s.Axis] += total;
                if (s.Axis == 1) m[2] += first;       // (s−x)·eₓ × F·e_y = (s−x)F e_z
                else if (s.Axis == 2) m[1] -= first;  // (s−x)·eₓ × F·e_z = −(s−x)F e_y
                return;
            }
        }
    }

    private static void AddForceMoment(int axis, double force, double arm, Span<double> f, Span<double> m)
    {
        f[axis] += force;
        if (axis == 1) m[2] += arm * force;
        else if (axis == 2) m[1] -= arm * force;
    }

    /// <summary>Total force and moment about node I of a span load (local axes).</summary>
    public static void Resultant(in LocalSpanLoad s, double l, Span<double> f, Span<double> m) => AddLeftResultantAboutI(s, l, f, m);

    private static void AddLeftResultantAboutI(in LocalSpanLoad s, double l, Span<double> f, Span<double> m)
    {
        // Resultant of the whole load about node I equals the left resultant at x = L shifted back to x = 0:
        // moments about I = moments about L + (L·eₓ) × F.
        Span<double> ff = stackalloc double[3];
        Span<double> mm = stackalloc double[3];
        AddLeftResultant(s, l, includeAtX: true, ff, mm);
        // M_I = M_L + (L eₓ) × F = M_L + L·(0, −Fz, Fy)
        f[0] += ff[0]; f[1] += ff[1]; f[2] += ff[2];
        m[0] += mm[0]; m[1] += mm[1] - l * ff[2]; m[2] += mm[2] + l * ff[1];
    }
}
