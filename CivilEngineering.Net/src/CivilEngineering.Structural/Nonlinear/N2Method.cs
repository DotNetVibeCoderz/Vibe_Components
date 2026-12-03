using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Seismic;

namespace CivilEngineering.Structural.Nonlinear;

/// <summary>Result of the N2 method (EN 1998-1:2004 Annex B).</summary>
/// <param name="Gamma">Transformation factor Γ = m*/Σmᵢ·Φᵢ² (B.3).</param>
/// <param name="EquivalentMass">m* = Σmᵢ·Φᵢ (kg) (B.2).</param>
/// <param name="YieldForce">F*y of the idealised elasto-perfectly plastic SDOF (N).</param>
/// <param name="YieldDisplacement">d*y = 2(d*m − E*m/F*y) (m) (B.6).</param>
/// <param name="MechanismDisplacement">d*m (m), SDOF displacement at the plastic mechanism (end of the capacity curve or its peak).</param>
/// <param name="Period">T* = 2π·√(m*·d*y/F*y) (s) (B.7).</param>
/// <param name="ElasticDisplacement">d*et = Se(T*)·(T*/2π)² (m) (B.8).</param>
/// <param name="SdofTarget">d*t (m) (B.9–B.11).</param>
/// <param name="TargetDisplacement">dt = Γ·d*t, control-node target (m) (B.13).</param>
/// <param name="ReductionFactor">qu = Se(T*)·m*/F*y (B.12), 1 when the response is elastic.</param>
/// <param name="BaseShearAtTarget">Base shear of the MDOF curve at dt (N).</param>
/// <param name="ExceedsCapacity">True when dt lies beyond the end of the capacity curve.</param>
public sealed record N2Result(double Gamma, double EquivalentMass, double YieldForce, double YieldDisplacement, double MechanismDisplacement,
    double Period, double ElasticDisplacement, double SdofTarget, double TargetDisplacement, double ReductionFactor, double BaseShearAtTarget,
    bool ExceedsCapacity);

/// <summary>
/// Target displacement by the N2 method of EN 1998-1:2004 Annex B (Fajfar 2000): the MDOF capacity curve is turned into
/// an equivalent SDOF (F* = Fb/Γ, d* = dn/Γ), idealised as elasto-perfectly plastic by equal energy, and its target
/// displacement taken from the elastic spectrum with the equal-displacement rule (T* ≥ TC) or the qu-correction (T* &lt; TC).
/// </summary>
public static class N2Method
{
    /// <summary>Evaluates the N2 method on a capacity curve.</summary>
    /// <param name="displacements">Control displacements dn (m), starting at 0, increasing in magnitude.</param>
    /// <param name="baseShears">Base shears Fb (N).</param>
    /// <param name="masses">Storey (or node) masses mᵢ (kg).</param>
    /// <param name="shape">Displacement shape Φᵢ, normalised so the control node has Φn = 1.</param>
    /// <param name="elasticSpectrum">Elastic acceleration spectrum Se(T) in g (5 % damping).</param>
    /// <param name="tc">Corner period TC (s) between the constant-acceleration and constant-velocity branches.</param>
    public static N2Result Evaluate(IReadOnlyList<double> displacements, IReadOnlyList<double> baseShears, IReadOnlyList<double> masses,
        IReadOnlyList<double> shape, Func<double, double> elasticSpectrum, double tc)
    {
        ArgumentNullException.ThrowIfNull(elasticSpectrum);
        if (displacements.Count != baseShears.Count || displacements.Count < 2) throw new ArgumentException("The capacity curve needs at least two points.");
        if (masses.Count != shape.Count) throw new ArgumentException("Masses and shape must have the same length.");
        double mStar = 0, mPhi2 = 0;
        for (int i = 0; i < masses.Count; i++) { mStar += masses[i] * shape[i]; mPhi2 += masses[i] * shape[i] * shape[i]; }
        if (!(mStar > 0) || !(mPhi2 > 0)) throw new ArgumentException("m* must be positive.");
        double gamma = mStar / mPhi2;

        // Mechanism point: the peak of the curve (or its end if it keeps rising).
        int peak = 0;
        for (int i = 1; i < baseShears.Count; i++) if (Math.Abs(baseShears[i]) >= Math.Abs(baseShears[peak]) * (1 - 1e-12)) peak = i;
        double fy = Math.Abs(baseShears[peak]) / gamma, dm = Math.Abs(displacements[peak]) / gamma;
        double energy = 0;
        for (int i = 1; i <= peak; i++)
            energy += 0.5 * (Math.Abs(baseShears[i]) + Math.Abs(baseShears[i - 1])) / gamma * (Math.Abs(displacements[i]) - Math.Abs(displacements[i - 1])) / gamma;
        double dy = 2 * (dm - energy / fy);
        if (!(dy > 0)) throw new InvalidOperationException("The idealised yield displacement is not positive; extend the capacity curve.");
        double t = 2 * Math.PI * Math.Sqrt(mStar * dy / fy);
        double se = elasticSpectrum(t) * Material.Gravity;
        double det = se * Math.Pow(t / (2 * Math.PI), 2);
        double qu = Math.Max(1, se * mStar / fy);
        double dt;
        if (t >= tc || fy / mStar >= se) dt = det;                                   // B.9, B.10(a)
        else dt = Math.Min(det / qu * (1 + (qu - 1) * tc / t), 3 * det);            // B.10(b), limited to 3·d*et
        double target = gamma * dt;
        double last = Math.Abs(displacements[^1]);
        double v = Interpolate(displacements, baseShears, target);
        return new N2Result(gamma, mStar, fy, dy, dm, t, det, dt, target * Math.Sign(displacements[^1] == 0 ? 1 : displacements[^1]),
            fy / mStar >= se ? 1 : qu, v, target > last * (1 + 1e-9));
    }

    /// <summary>
    /// Evaluates the N2 method on a pushover result. Masses come from the model (as in modal analysis) and the shape
    /// from the load pattern: Φᵢ ∝ Pᵢ/mᵢ (EN 1998-1 B.1, Fᵢ = mᵢ·Φᵢ), normalised at the control node.
    /// </summary>
    public static N2Result Evaluate(PushoverResult pushover, Func<double, double> elasticSpectrum, double tc, ModalOptions? massOptions = null)
    {
        ArgumentNullException.ThrowIfNull(pushover);
        int axis = (int)pushover.Options.ControlDof;
        var m = PushoverAnalysis.NodeMasses(pushover.Model, axis, massOptions);
        var p = PushoverAnalysis.PatternForces(pushover.Model, pushover.Options.LoadPattern, axis);
        int c = pushover.Model.NodeIndex(pushover.Options.ControlNode);
        if (!(m[c] > 0) || p[c] == 0) throw new InvalidOperationException("The control node needs mass and a pattern force for the N2 shape.");
        double phiC = p[c] / m[c];
        var masses = new List<double>(); var shape = new List<double>();
        for (int i = 0; i < m.Length; i++)
            if (m[i] > 0 && p[i] != 0) { masses.Add(m[i]); shape.Add(p[i] / m[i] / phiC); }
        return Evaluate(pushover.Displacements, pushover.BaseShears, masses, shape, elasticSpectrum, tc);
    }

    /// <summary>N2 with the SNI 1726:2019 spectrum (Sa at design level, TC = Ts = S_D1/S_DS).</summary>
    public static N2Result Evaluate(PushoverResult pushover, Sni1726Spectrum spectrum, ModalOptions? massOptions = null)
    {
        ArgumentNullException.ThrowIfNull(spectrum);
        return Evaluate(pushover, spectrum.Sa, spectrum.Sd1 / spectrum.Sds, massOptions);
    }

    private static double Interpolate(IReadOnlyList<double> d, IReadOnlyList<double> v, double x)
    {
        for (int i = 1; i < d.Count; i++)
        {
            double a = Math.Abs(d[i - 1]), b = Math.Abs(d[i]);
            if (b >= x) return b > a ? v[i - 1] + (v[i] - v[i - 1]) * (x - a) / (b - a) : v[i];
        }
        return v[^1];
    }
}
