namespace CivilEngineering.Structural.Analysis;

/// <summary>
/// 12×12 matrices of the 3D Euler–Bernoulli frame element (row-major double[144]) in local axes.
/// Local DOF order: [u₁, v₁, w₁, θx₁, θy₁, θz₁, u₂, v₂, w₂, θx₂, θy₂, θz₂] with θz = dv/dx and θy = −dw/dx
/// (McGuire, Gallagher &amp; Ziemian, "Matrix Structural Analysis", 2nd ed., §4.4 and §9.3).
/// </summary>
internal static class ElementMatrices
{
    public const int N = 12;

    /// <summary>
    /// Elastic stiffness. Truss elements keep the axial terms only. With shear deformation (Timoshenko beam,
    /// Przemieniecki, "Theory of Matrix Structural Analysis", 1968, §5.6) the bending terms use
    /// Φy = 12·E·Iz / (G·Avy·L²) and Φz = 12·E·Iy / (G·Avz·L²): k = 12EI/L³(1+Φ), 6EI/L²(1+Φ), (4+Φ)EI/L(1+Φ),
    /// (2−Φ)EI/L(1+Φ). Φ = 0 (the default, or a zero shear area) gives the Euler–Bernoulli matrix.
    /// </summary>
    public static double[] Stiffness(double e, double g, double a, double iy, double iz, double j, double l, bool truss,
        double phiY = 0, double phiZ = 0)
    {
        var k = new double[144];
        double ea = e * a / l;
        Set(k, 0, 0, ea); Set(k, 6, 6, ea); Set(k, 0, 6, -ea);
        if (!truss)
        {
            double gj = g * j / l;
            Set(k, 3, 3, gj); Set(k, 9, 9, gj); Set(k, 3, 9, -gj);

            double l2 = l * l, l3 = l2 * l;
            double fy = 1 + phiY, fz = 1 + phiZ;
            double z12 = 12 * e * iz / (l3 * fy), z6 = 6 * e * iz / (l2 * fy), z4 = (4 + phiY) * e * iz / (l * fy), z2 = (2 - phiY) * e * iz / (l * fy);
            Set(k, 1, 1, z12); Set(k, 1, 5, z6); Set(k, 1, 7, -z12); Set(k, 1, 11, z6);
            Set(k, 5, 5, z4); Set(k, 5, 7, -z6); Set(k, 5, 11, z2);
            Set(k, 7, 7, z12); Set(k, 7, 11, -z6); Set(k, 11, 11, z4);

            double y12 = 12 * e * iy / (l3 * fz), y6 = 6 * e * iy / (l2 * fz), y4 = (4 + phiZ) * e * iy / (l * fz), y2 = (2 - phiZ) * e * iy / (l * fz);
            Set(k, 2, 2, y12); Set(k, 2, 4, -y6); Set(k, 2, 8, -y12); Set(k, 2, 10, -y6);
            Set(k, 4, 4, y4); Set(k, 4, 8, y6); Set(k, 4, 10, y2);
            Set(k, 8, 8, y12); Set(k, 8, 10, y6); Set(k, 10, 10, y4);
        }
        return k;
    }

    /// <summary>
    /// Geometric stiffness for axial force <paramref name="n"/> (N, tension positive): consistent cubic
    /// formulation for frames (McGuire et al. eq. 9.21 without the Wagner/torsion-bending coupling terms),
    /// N/L string stiffness for trusses.
    /// </summary>
    public static double[] Geometric(double n, double a, double iy, double iz, double l, bool truss)
    {
        var k = new double[144];
        if (truss)
        {
            double s = n / l;
            Set(k, 1, 1, s); Set(k, 7, 7, s); Set(k, 1, 7, -s);
            Set(k, 2, 2, s); Set(k, 8, 8, s); Set(k, 2, 8, -s);
            return k;
        }
        double c = n / (30 * l), l2 = l * l;
        Set(k, 1, 1, 36 * c); Set(k, 1, 5, 3 * l * c); Set(k, 1, 7, -36 * c); Set(k, 1, 11, 3 * l * c);
        Set(k, 5, 5, 4 * l2 * c); Set(k, 5, 7, -3 * l * c); Set(k, 5, 11, -l2 * c);
        Set(k, 7, 7, 36 * c); Set(k, 7, 11, -3 * l * c); Set(k, 11, 11, 4 * l2 * c);

        Set(k, 2, 2, 36 * c); Set(k, 2, 4, -3 * l * c); Set(k, 2, 8, -36 * c); Set(k, 2, 10, -3 * l * c);
        Set(k, 4, 4, 4 * l2 * c); Set(k, 4, 8, 3 * l * c); Set(k, 4, 10, -l2 * c);
        Set(k, 8, 8, 36 * c); Set(k, 8, 10, 3 * l * c); Set(k, 10, 10, 4 * l2 * c);

        double t = n * (iy + iz) / (a * l);
        Set(k, 3, 3, t); Set(k, 9, 9, t); Set(k, 3, 9, -t);
        return k;
    }

    private static void Set(double[] k, int r, int c, double v)
    {
        k[r * N + c] = v;
        k[c * N + r] = v;
    }

    /// <summary>
    /// Global stiffness Tᵀ·k·T with T = diag(R, R, R, R), where the rows of the 3×3 rotation
    /// <paramref name="r"/> are the local axes in global components.
    /// </summary>
    public static double[] ToGlobal(double[] kLocal, ReadOnlySpan<double> r)
    {
        var kg = new double[144];
        Span<double> tmp = stackalloc double[9];
        for (int bi = 0; bi < 4; bi++)
        {
            for (int bj = 0; bj < 4; bj++)
            {
                // tmp = K_block · R
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                    {
                        double s = 0;
                        for (int m = 0; m < 3; m++) s += kLocal[(bi * 3 + i) * N + bj * 3 + m] * r[m * 3 + j];
                        tmp[i * 3 + j] = s;
                    }
                // Rᵀ · tmp
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                    {
                        double s = 0;
                        for (int m = 0; m < 3; m++) s += r[m * 3 + i] * tmp[m * 3 + j];
                        kg[(bi * 3 + i) * N + bj * 3 + j] = s;
                    }
            }
        }
        return kg;
    }

    /// <summary>local = T · global for a 12-vector.</summary>
    public static void VectorToLocal(ReadOnlySpan<double> global, ReadOnlySpan<double> r, Span<double> local)
    {
        for (int b = 0; b < 4; b++)
            for (int i = 0; i < 3; i++)
                local[b * 3 + i] = r[i * 3] * global[b * 3] + r[i * 3 + 1] * global[b * 3 + 1] + r[i * 3 + 2] * global[b * 3 + 2];
    }

    /// <summary>global = Tᵀ · local for a 12-vector.</summary>
    public static void VectorToGlobal(ReadOnlySpan<double> local, ReadOnlySpan<double> r, Span<double> global)
    {
        for (int b = 0; b < 4; b++)
            for (int i = 0; i < 3; i++)
                global[b * 3 + i] = r[i] * local[b * 3] + r[3 + i] * local[b * 3 + 1] + r[6 + i] * local[b * 3 + 2];
    }

    public static void Multiply(double[] k, ReadOnlySpan<double> u, Span<double> f)
    {
        for (int i = 0; i < N; i++)
        {
            double s = 0;
            for (int j = 0; j < N; j++) s += k[i * N + j] * u[j];
            f[i] = s;
        }
    }
}

/// <summary>
/// Static condensation of released element DOFs: K* = Kaa − Kab·Kbb⁻¹·Kba and f₀* = f₀a − Kab·Kbb⁻¹·f₀b
/// (McGuire et al. §7.3). Released rows and columns of the condensed matrix are exactly zero.
/// </summary>
internal sealed class Condensation
{
    private readonly int[] _b;
    private readonly double[] _kbbInv;   // nb×nb
    private readonly double[] _kAll;     // full 12×12 element matrix (before condensation)
    private readonly double[] _t;        // 12×nb = K[:,b]·Kbb⁻¹

    private Condensation(int[] b, double[] kbbInv, double[] kAll, double[] t, double[] condensed)
    {
        _b = b; _kbbInv = kbbInv; _kAll = kAll; _t = t; Condensed = condensed;
    }

    /// <summary>Condensed local stiffness (released rows/columns zero).</summary>
    public double[] Condensed { get; }

    public bool HasReleases => _b.Length > 0;

    /// <summary>Builds the condensation; throws <see cref="StructuralInstabilityException"/> if the released set is itself unstable.</summary>
    public static Condensation Create(double[] k, bool[] released, string memberName)
    {
        int nb = 0;
        for (int i = 0; i < 12; i++) if (released[i]) nb++;
        if (nb == 0) return new Condensation([], [], k, [], k);
        var b = new int[nb];
        for (int i = 0, c = 0; i < 12; i++) if (released[i]) b[c++] = i;

        var kbb = new double[nb * nb];
        for (int i = 0; i < nb; i++)
            for (int j = 0; j < nb; j++) kbb[i * nb + j] = k[b[i] * 12 + b[j]];
        var inv = Invert(kbb, nb) ?? throw new StructuralInstabilityException(
            $"Member '{memberName}': its end releases form a mechanism (e.g. torsion or the same moment released at both ends of a member with no other restraint).",
            member: memberName);

        var t = new double[12 * nb];
        for (int i = 0; i < 12; i++)
            for (int j = 0; j < nb; j++)
            {
                double s = 0;
                for (int m = 0; m < nb; m++) s += k[i * 12 + b[m]] * inv[m * nb + j];
                t[i * nb + j] = s;
            }
        var kc = new double[144];
        for (int i = 0; i < 12; i++)
            for (int j = 0; j < 12; j++)
            {
                double s = k[i * 12 + j];
                for (int m = 0; m < nb; m++) s -= t[i * nb + m] * k[b[m] * 12 + j];
                kc[i * 12 + j] = s;
            }
        foreach (int r in b)
            for (int j = 0; j < 12; j++) { kc[r * 12 + j] = 0; kc[j * 12 + r] = 0; }
        return new Condensation(b, inv, k, t, kc);
    }

    /// <summary>Condenses a fixed-end force vector (local).</summary>
    public void CondenseFef(ReadOnlySpan<double> f0, Span<double> result)
    {
        f0.CopyTo(result);
        int nb = _b.Length;
        if (nb == 0) return;
        for (int i = 0; i < 12; i++)
        {
            double s = 0;
            for (int m = 0; m < nb; m++) s += _t[i * nb + m] * f0[_b[m]];
            result[i] -= s;
        }
        foreach (int r in _b) result[r] = 0;
    }

    /// <summary>
    /// Fills the released entries of a local displacement vector: u_b = −Kbb⁻¹(Kba·u_a + f₀b).
    /// </summary>
    public void RecoverReleased(Span<double> uLocal, ReadOnlySpan<double> f0)
    {
        int nb = _b.Length;
        if (nb == 0) return;
        foreach (int r in _b) uLocal[r] = 0;
        Span<double> rhs = stackalloc double[nb];
        for (int m = 0; m < nb; m++)
        {
            double s = f0[_b[m]];
            for (int j = 0; j < 12; j++) s += _kAll[_b[m] * 12 + j] * uLocal[j];
            rhs[m] = s;
        }
        for (int m = 0; m < nb; m++)
        {
            double s = 0;
            for (int q = 0; q < nb; q++) s += _kbbInv[m * nb + q] * rhs[q];
            uLocal[_b[m]] = -s;
        }
    }

    private static double[]? Invert(double[] a, int n)
    {
        var m = (double[])a.Clone();
        var inv = new double[n * n];
        for (int i = 0; i < n; i++) inv[i * n + i] = 1;
        double scale = 0;
        for (int i = 0; i < n; i++) scale = Math.Max(scale, Math.Abs(m[i * n + i]));
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(m[r * n + c]) > Math.Abs(m[p * n + c])) p = r;
            if (Math.Abs(m[p * n + c]) <= 1e-12 * Math.Max(scale, 1e-300)) return null;
            if (p != c)
                for (int j = 0; j < n; j++)
                {
                    (m[c * n + j], m[p * n + j]) = (m[p * n + j], m[c * n + j]);
                    (inv[c * n + j], inv[p * n + j]) = (inv[p * n + j], inv[c * n + j]);
                }
            double d = m[c * n + c];
            for (int j = 0; j < n; j++) { m[c * n + j] /= d; inv[c * n + j] /= d; }
            for (int r = 0; r < n; r++)
            {
                if (r == c) continue;
                double f = m[r * n + c];
                if (f == 0) continue;
                for (int j = 0; j < n; j++) { m[r * n + j] -= f * m[c * n + j]; inv[r * n + j] -= f * inv[c * n + j]; }
            }
        }
        return inv;
    }
}
