using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Structural.Dynamics;

/// <summary>Newmark-β parameters (Newmark 1959; Chopra §5.4).</summary>
/// <param name="Gamma">γ (0.5 for no numerical damping).</param>
/// <param name="Beta">β (¼ average acceleration: unconditionally stable; ⅙ linear acceleration: stable for Δt ≤ 0.551·T).</param>
public sealed record NewmarkParameters(double Gamma = 0.5, double Beta = 0.25)
{
    /// <summary>Constant average acceleration (γ = ½, β = ¼).</summary>
    public static NewmarkParameters AverageAcceleration { get; } = new(0.5, 0.25);

    /// <summary>Linear acceleration (γ = ½, β = ⅙).</summary>
    public static NewmarkParameters LinearAcceleration { get; } = new(0.5, 1.0 / 6);
}

/// <summary>Response history of a single-degree-of-freedom oscillator (relative motion, SI units).</summary>
public sealed record SdofResponse(double[] Time, double[] Displacement, double[] Velocity, double[] Acceleration, double[] AbsoluteAcceleration)
{
    /// <summary>Peak |u| (m).</summary>
    public double PeakDisplacement => Displacement.Max(Math.Abs);

    /// <summary>Peak |u̇| (m/s).</summary>
    public double PeakVelocity => Velocity.Max(Math.Abs);

    /// <summary>Peak absolute acceleration |ü + ü_g| (m/s²).</summary>
    public double PeakAbsoluteAcceleration => AbsoluteAcceleration.Max(Math.Abs);
}

/// <summary>Response history of an MDOF system: displacement and velocity series per DOF.</summary>
public sealed record MdofResponse(double[] Time, double[][] Displacement, double[][] Velocity)
{
    /// <summary>Peak |u| of a DOF.</summary>
    public double PeakDisplacement(int dof) => Displacement[dof].Max(Math.Abs);
}

/// <summary>Elastic response spectrum of a record.</summary>
/// <param name="Periods">Periods (s).</param>
/// <param name="Damping">Damping ratio.</param>
/// <param name="Sd">Spectral displacement (m).</param>
/// <param name="Psv">Pseudo-velocity ωSd (m/s).</param>
/// <param name="Psa">Pseudo-acceleration ω²Sd (m/s²).</param>
public sealed record ElasticResponseSpectrum(double[] Periods, double Damping, double[] Sd, double[] Psv, double[] Psa)
{
    /// <summary>Pseudo-acceleration in g.</summary>
    public double[] PsaG => Psa.Select(a => a / 9.80665).ToArray();
}

/// <summary>
/// Newmark-β direct integration of m·ü + c·u̇ + k·u = −m·r·ü_g (Chopra, Dynamics of Structures, Tables 5.4.2
/// and 16.3.3). Response quantities are relative to the ground.
/// </summary>
public static class Newmark
{
    /// <summary>Integrates an SDOF oscillator under a ground motion.</summary>
    /// <param name="mass">Mass m (kg).</param>
    /// <param name="stiffness">Stiffness k (N/m).</param>
    /// <param name="dampingRatio">Damping ratio ζ (c = 2ζ√(km)).</param>
    /// <param name="motion">Ground acceleration record.</param>
    /// <param name="parameters">Newmark γ, β (average acceleration by default).</param>
    /// <param name="subSteps">Sub-steps per record interval (record linearly interpolated), for short periods.</param>
    public static SdofResponse Sdof(double mass, double stiffness, double dampingRatio, GroundMotion motion, NewmarkParameters? parameters = null, int subSteps = 1)
    {
        if (!(mass > 0) || !(stiffness > 0)) throw new ArgumentOutOfRangeException(nameof(mass), "Mass and stiffness must be positive.");
        var p = parameters ?? NewmarkParameters.AverageAcceleration;
        subSteps = Math.Max(1, subSteps);
        double c = 2 * dampingRatio * Math.Sqrt(stiffness * mass);
        double dt = motion.TimeStep / subSteps;
        double g = p.Gamma, b = p.Beta;
        double kHat = stiffness + g / (b * dt) * c + mass / (b * dt * dt);
        double a1 = mass / (b * dt * dt) + g / (b * dt) * c;
        double a2 = mass / (b * dt) + (g / b - 1) * c;
        double a3 = (1 / (2 * b) - 1) * mass + dt * (g / (2 * b) - 1) * c;
        int n = motion.Count;
        var t = new double[n]; var u = new double[n]; var v = new double[n]; var a = new double[n]; var abs = new double[n];
        double ui = 0, vi = 0, ai = -motion.Acceleration[0];
        a[0] = ai; abs[0] = ai + motion.Acceleration[0];
        for (int i = 1; i < n; i++)
        {
            for (int s = 1; s <= subSteps; s++)
            {
                double ag = motion.Acceleration[i - 1] + (motion.Acceleration[i] - motion.Acceleration[i - 1]) * s / subSteps;
                double pHat = -mass * ag + a1 * ui + a2 * vi + a3 * ai;
                double un = pHat / kHat;
                double vn = g / (b * dt) * (un - ui) + (1 - g / b) * vi + dt * (1 - g / (2 * b)) * ai;
                double an = (un - ui) / (b * dt * dt) - vi / (b * dt) - (1 / (2 * b) - 1) * ai;
                ui = un; vi = vn; ai = an;
            }
            t[i] = i * motion.TimeStep; u[i] = ui; v[i] = vi; a[i] = ai; abs[i] = ai + motion.Acceleration[i];
        }
        return new SdofResponse(t, u, v, a, abs);
    }

    /// <summary>
    /// Integrates an MDOF system with dense stiffness <paramref name="k"/>, diagonal mass <paramref name="mass"/>,
    /// damping <paramref name="c"/> (null = undamped) and influence vector <paramref name="influence"/>.
    /// The effective stiffness is Cholesky-factorised once.
    /// </summary>
    public static MdofResponse Mdof(DenseMatrix k, IReadOnlyList<double> mass, DenseMatrix? c, IReadOnlyList<double> influence, GroundMotion motion,
        NewmarkParameters? parameters = null)
    {
        int n = k.Rows;
        if (k.Columns != n || mass.Count != n || influence.Count != n || (c is not null && (c.Rows != n || c.Columns != n)))
            throw new ArgumentException("Matrix and vector sizes must agree.");
        var p = parameters ?? NewmarkParameters.AverageAcceleration;
        double dt = motion.TimeStep, g = p.Gamma, b = p.Beta;
        var kHat = k.Clone();
        for (int i = 0; i < n; i++)
        {
            kHat[i, i] += mass[i] / (b * dt * dt);
            if (c is not null) for (int j = 0; j < n; j++) kHat[i, j] += g / (b * dt) * c[i, j];
        }
        var chol = new DenseCholesky(kHat);
        int steps = motion.Count;
        var time = new double[steps];
        var uh = new double[n][]; var vh = new double[n][];
        for (int i = 0; i < n; i++) { uh[i] = new double[steps]; vh[i] = new double[steps]; }
        var u = new double[n]; var v = new double[n]; var a = new double[n];
        for (int i = 0; i < n; i++) a[i] = -influence[i] * motion.Acceleration[0];
        var rhs = new double[n]; var tmp = new double[n]; var cv = new double[n];
        for (int s = 1; s < steps; s++)
        {
            double ag = motion.Acceleration[s];
            for (int i = 0; i < n; i++)
                rhs[i] = -mass[i] * influence[i] * ag + mass[i] * (u[i] / (b * dt * dt) + v[i] / (b * dt) + (1 / (2 * b) - 1) * a[i]);
            if (c is not null)
            {
                for (int i = 0; i < n; i++) tmp[i] = g / (b * dt) * u[i] + (g / b - 1) * v[i] + dt * (g / (2 * b) - 1) * a[i];
                MatVec(c, tmp, cv);
                for (int i = 0; i < n; i++) rhs[i] += cv[i];
            }
            var un = chol.Solve(rhs);
            for (int i = 0; i < n; i++)
            {
                double vn = g / (b * dt) * (un[i] - u[i]) + (1 - g / b) * v[i] + dt * (1 - g / (2 * b)) * a[i];
                double an = (un[i] - u[i]) / (b * dt * dt) - v[i] / (b * dt) - (1 / (2 * b) - 1) * a[i];
                u[i] = un[i]; v[i] = vn; a[i] = an;
                uh[i][s] = u[i]; vh[i][s] = v[i];
            }
            time[s] = s * dt;
        }
        return new MdofResponse(time, uh, vh);
    }

    /// <summary>
    /// Elastic pseudo-acceleration response spectrum of a record (Chopra §6.6) using Newmark average
    /// acceleration with automatic sub-stepping so that Δt ≤ T/20.
    /// </summary>
    public static ElasticResponseSpectrum ResponseSpectrum(GroundMotion motion, IReadOnlyList<double> periods, double damping = 0.05)
    {
        var sd = new double[periods.Count]; var psv = new double[periods.Count]; var psa = new double[periods.Count];
        for (int i = 0; i < periods.Count; i++)
        {
            double tn = periods[i];
            if (!(tn > 0)) throw new ArgumentOutOfRangeException(nameof(periods), "Periods must be positive.");
            double w = 2 * Math.PI / tn;
            int sub = Math.Max(1, (int)Math.Ceiling(20 * motion.TimeStep / tn));
            var r = Sdof(1, w * w, damping, motion, NewmarkParameters.AverageAcceleration, sub);
            sd[i] = r.PeakDisplacement; psv[i] = w * sd[i]; psa[i] = w * w * sd[i];
        }
        return new ElasticResponseSpectrum([.. periods], damping, sd, psv, psa);
    }

    internal static void MatVec(DenseMatrix m, ReadOnlySpan<double> x, Span<double> y)
    {
        for (int i = 0; i < m.Rows; i++)
        {
            var row = m.Row(i);
            double s = 0;
            for (int j = 0; j < row.Length; j++) s += row[j] * x[j];
            y[i] = s;
        }
    }
}

/// <summary>Dense Cholesky factor for repeated solves (time integration).</summary>
internal sealed class DenseCholesky
{
    private readonly double[] _l;
    private readonly int _n;

    public DenseCholesky(DenseMatrix a)
    {
        _n = a.Rows;
        _l = new double[_n * _n];
        for (int j = 0; j < _n; j++)
        {
            double s = a[j, j];
            for (int k = 0; k < j; k++) s -= _l[j * _n + k] * _l[j * _n + k];
            if (!(s > 0)) throw new SingularMatrixException(j, "Effective stiffness is not positive definite.");
            double d = Math.Sqrt(s);
            _l[j * _n + j] = d;
            for (int i = j + 1; i < _n; i++)
            {
                double t = a[i, j];
                for (int k = 0; k < j; k++) t -= _l[i * _n + k] * _l[j * _n + k];
                _l[i * _n + j] = t / d;
            }
        }
    }

    public double[] Solve(ReadOnlySpan<double> b)
    {
        var y = new double[_n];
        for (int i = 0; i < _n; i++)
        {
            double s = b[i];
            for (int k = 0; k < i; k++) s -= _l[i * _n + k] * y[k];
            y[i] = s / _l[i * _n + i];
        }
        for (int i = _n - 1; i >= 0; i--)
        {
            double s = y[i];
            for (int k = i + 1; k < _n; k++) s -= _l[k * _n + i] * y[k];
            y[i] = s / _l[i * _n + i];
        }
        return y;
    }
}
