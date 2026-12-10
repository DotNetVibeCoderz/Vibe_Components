namespace OilGas.Thermo;

/// <summary>Rachford-Rice (1952) material-balance solver for two-phase (or solid-liquid) splits.</summary>
public static class RachfordRice
{
    /// <summary>
    /// Solves Σ zi(Ki−1)/(1+V(Ki−1)) = 0 for the vapor (second-phase) fraction V using a bracketed, safeguarded Newton method.
    /// </summary>
    /// <param name="z">Feed mole fractions.</param>
    /// <param name="k">Equilibrium ratios Ki = yi/xi.</param>
    /// <param name="allowNegative">If true, V may lie outside [0,1] (negative flash, between the asymptotes);
    /// otherwise V is clamped to 0 (all liquid) or 1 (all vapor) when the feed is single-phase.</param>
    public static double Solve(ReadOnlySpan<double> z, ReadOnlySpan<double> k, bool allowNegative = false)
    {
        double kMin = double.MaxValue, kMax = double.MinValue;
        double g0 = -1, g1 = 1;
        for (int i = 0; i < z.Length; i++)
        {
            if (z[i] <= 0) continue;
            kMin = Math.Min(kMin, k[i]); kMax = Math.Max(kMax, k[i]);
            g0 += z[i] * k[i];
            g1 -= k[i] > 0 ? z[i] / k[i] : double.PositiveInfinity;
        }
        if (kMax <= 1) return 0;
        if (kMin >= 1) return 1;
        double vMin = 1.0 / (1 - kMax), vMax = 1.0 / (1 - kMin);
        double lo, hi;
        if (allowNegative)
        {
            double span = vMax - vMin;
            lo = vMin + 1e-12 * Math.Max(1, Math.Abs(span));
            hi = vMax - 1e-12 * Math.Max(1, Math.Abs(span));
        }
        else
        {
            if (g0 <= 0) return 0;
            if (g1 >= 0) return 1;
            lo = Math.Max(0, vMin); hi = Math.Min(1, vMax);
        }

        double v = 0.5 * (lo + hi);
        for (int it = 0; it < 200; it++)
        {
            double g = 0, dg = 0;
            for (int i = 0; i < z.Length; i++)
            {
                double km1 = k[i] - 1;
                double d = 1 + v * km1;
                double t = z[i] * km1 / d;
                g += t;
                dg -= t * km1 / d;
            }
            if (g > 0) lo = v; else hi = v; // g is monotonically decreasing in V
            double vn = dg != 0 ? v - g / dg : 0.5 * (lo + hi);
            if (!(vn > lo && vn < hi)) vn = 0.5 * (lo + hi);
            if (Math.Abs(vn - v) < 1e-14 * Math.Max(1, Math.Abs(v))) return vn;
            v = vn;
        }
        return v;
    }

    /// <summary>Computes phase compositions xi = zi/(1+V(Ki−1)), yi = Ki·xi (normalized) for a given V.</summary>
    public static void Compositions(ReadOnlySpan<double> z, ReadOnlySpan<double> k, double vaporFraction, Span<double> x, Span<double> y)
    {
        double sx = 0, sy = 0;
        for (int i = 0; i < z.Length; i++)
        {
            x[i] = z[i] / (1 + vaporFraction * (k[i] - 1));
            y[i] = k[i] * x[i];
            sx += x[i]; sy += y[i];
        }
        for (int i = 0; i < z.Length; i++) { x[i] /= sx; y[i] /= sy; }
    }
}

/// <summary>Overall phase state of a flash result.</summary>
public enum PhaseState
{
    /// <summary>Single-phase liquid (or liquid-like dense fluid).</summary>
    Liquid,
    /// <summary>Single-phase vapor (or vapor-like fluid).</summary>
    Vapor,
    /// <summary>Two-phase vapor-liquid equilibrium.</summary>
    TwoPhase,
}

/// <summary>Result of an isothermal-isobaric (PT) flash.</summary>
/// <param name="State">Phase state.</param>
/// <param name="VaporFraction">Vapor mole fraction (0 for liquid, 1 for vapor).</param>
/// <param name="LiquidComposition">Liquid mole fractions xi (equal to feed when single phase).</param>
/// <param name="VaporComposition">Vapor mole fractions yi (equal to feed when single phase).</param>
/// <param name="KValues">Equilibrium ratios yi/xi (Wilson/stability estimates for single phase).</param>
/// <param name="Liquid">Liquid phase EOS properties (null when no liquid).</param>
/// <param name="Vapor">Vapor phase EOS properties (null when no vapor).</param>
/// <param name="Iterations">Successive-substitution iterations used.</param>
/// <param name="Converged">Whether the flash converged.</param>
public sealed record FlashResult(
    PhaseState State,
    double VaporFraction,
    double[] LiquidComposition,
    double[] VaporComposition,
    double[] KValues,
    EosPhase? Liquid,
    EosPhase? Vapor,
    int Iterations,
    bool Converged);

/// <summary>Result of a Michelsen tangent-plane stability test.</summary>
/// <param name="IsStable">True if the feed is stable as a single phase.</param>
/// <param name="MinTangentPlaneDistance">Minimum modified TPD (tm = 1 − ΣWi) over trial phases; negative means unstable.</param>
/// <param name="SuggestedK">K-values suggested by the most unstable trial phase (Wilson if stable).</param>
public sealed record StabilityResult(bool IsStable, double MinTangentPlaneDistance, double[] SuggestedK);

/// <summary>Result of a bubble- or dew-point pressure calculation.</summary>
/// <param name="PressurePsia">Saturation pressure, psia.</param>
/// <param name="IncipientComposition">Composition of the incipient phase (vapor at bubble point, liquid at dew point).</param>
/// <param name="KValues">Equilibrium ratios at saturation.</param>
/// <param name="Iterations">Iterations used.</param>
/// <param name="Converged">Whether a non-trivial solution was found.</param>
public sealed record SaturationResult(double PressurePsia, double[] IncipientComposition, double[] KValues, int Iterations, bool Converged);

/// <summary>Equilibrium calculations with a cubic EOS: Wilson K-values, stability, PT flash, bubble and dew points.</summary>
public static class Flash
{
    /// <summary>Wilson (1968) K-value: Ki = (Pci/p)·exp[5.373(1+ωi)(1 − Tci/T)].</summary>
    public static double WilsonK(Component component, double pressurePsia, double temperatureF) =>
        component.CriticalPressurePsia / pressurePsia
        * Math.Exp(5.373 * (1 + component.AcentricFactor) * (1 - component.CriticalTemperatureR / (temperatureF + 459.67)));

    /// <summary>Wilson K-values for all components.</summary>
    public static double[] WilsonK(IReadOnlyList<Component> components, double pressurePsia, double temperatureF)
    {
        var k = new double[components.Count];
        for (int i = 0; i < k.Length; i++) k[i] = WilsonK(components[i], pressurePsia, temperatureF);
        return k;
    }

    /// <summary>
    /// Michelsen (1982) tangent-plane-distance stability test with vapor-like and liquid-like trial phases initialized from Wilson K.
    /// </summary>
    public static StabilityResult Stability(CubicEos eos, ReadOnlySpan<double> z, double pressurePsia, double temperatureF)
    {
        int n = eos.Count;
        double tR = temperatureF + 459.67;
        var zn = Normalize(z);
        var d = new double[n];
        eos.LnPhi(pressurePsia, tR, zn, RootSelection.MinimumGibbs, d, out _, out _);
        for (int i = 0; i < n; i++) d[i] += Math.Log(Math.Max(zn[i], 1e-300));
        var kw = WilsonK(eos.Components, pressurePsia, temperatureF);

        double bestTm = double.MaxValue;
        double[] bestK = kw;
        var w = new double[n]; var wn = new double[n]; var lnPhiW = new double[n];
        for (int trial = 0; trial < 2; trial++)
        {
            for (int i = 0; i < n; i++) w[i] = trial == 0 ? zn[i] * kw[i] : zn[i] / kw[i];
            double sumW = 0;
            bool trivial = false;
            for (int it = 0; it < 300; it++)
            {
                sumW = 0;
                for (int i = 0; i < n; i++) sumW += w[i];
                for (int i = 0; i < n; i++) wn[i] = w[i] / sumW;
                eos.LnPhi(pressurePsia, tR, wn, RootSelection.MinimumGibbs, lnPhiW, out _, out _);
                double err = 0, triv = 0;
                for (int i = 0; i < n; i++)
                {
                    if (zn[i] <= 0) { w[i] = 0; continue; }
                    double lnw = d[i] - lnPhiW[i];
                    double old = Math.Log(Math.Max(w[i], 1e-300));
                    err += (lnw - old) * (lnw - old);
                    w[i] = Math.Exp(lnw);
                    double dl = Math.Log(Math.Max(wn[i], 1e-300)) - Math.Log(zn[i]);
                    triv += dl * dl;
                }
                if (triv < 1e-8 && it > 2) { trivial = true; break; }
                if (err < 1e-14) break;
            }
            sumW = 0;
            for (int i = 0; i < n; i++) sumW += w[i];
            double tm = trivial ? 0 : 1 - sumW;
            if (tm < bestTm)
            {
                bestTm = tm;
                if (!trivial && tm < -1e-9)
                {
                    var k = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        double wi = w[i] / sumW;
                        k[i] = zn[i] > 0 ? (trial == 0 ? wi / zn[i] : zn[i] / Math.Max(wi, 1e-300)) : 1;
                    }
                    bestK = k;
                }
            }
        }
        return new StabilityResult(bestTm >= -1e-9, bestTm, bestK);
    }

    /// <summary>
    /// Two-phase PT flash: optional Michelsen stability test, then successive substitution on ln K with
    /// Rachford-Rice (negative flash allowed) and dominant-eigenvalue (Crowe-Nishio / Mehra) acceleration every 5 steps.
    /// </summary>
    /// <param name="eos">Equation of state.</param>
    /// <param name="z">Feed mole fractions (normalized internally).</param>
    /// <param name="pressurePsia">Pressure, psia.</param>
    /// <param name="temperatureF">Temperature, °F.</param>
    /// <param name="useStabilityTest">Run the stability test first (recommended).</param>
    /// <param name="maxIterations">Maximum successive-substitution iterations.</param>
    /// <param name="tolerance">Convergence tolerance on Σ(Δ ln K)².</param>
    public static FlashResult PT(CubicEos eos, ReadOnlySpan<double> z, double pressurePsia, double temperatureF,
        bool useStabilityTest = true, int maxIterations = 1000, double tolerance = 1e-12)
    {
        int n = eos.Count;
        var zn = Normalize(z);
        double tR = temperatureF + 459.67;
        double[] k;
        if (useStabilityTest)
        {
            var st = Stability(eos, zn, pressurePsia, temperatureF);
            if (st.IsStable) return SinglePhase(eos, zn, pressurePsia, temperatureF, st.SuggestedK);
            k = st.SuggestedK;
        }
        else k = WilsonK(eos.Components, pressurePsia, temperatureF);

        var x = new double[n]; var y = new double[n];
        var lnPhiL = new double[n]; var lnPhiV = new double[n];
        var lnK = new double[n]; var r = new double[n]; var rPrev = new double[n];
        for (int i = 0; i < n; i++) lnK[i] = Math.Log(k[i]);
        double v = 0.5;
        int iter;
        bool converged = false;
        for (iter = 1; iter <= maxIterations; iter++)
        {
            v = RachfordRice.Solve(zn, k, allowNegative: true);
            RachfordRice.Compositions(zn, k, v, x, y);
            eos.LnPhi(pressurePsia, tR, x, RootSelection.MinimumGibbs, lnPhiL, out _, out _);
            eos.LnPhi(pressurePsia, tR, y, RootSelection.MinimumGibbs, lnPhiV, out _, out _);
            double err = 0, triv = 0, rr = 0, rrPrev = 0;
            for (int i = 0; i < n; i++)
            {
                double lnKn = lnPhiL[i] - lnPhiV[i];
                r[i] = lnKn - lnK[i];
                err += r[i] * r[i];
                rr += r[i] * rPrev[i];
                rrPrev += rPrev[i] * rPrev[i];
                lnK[i] = lnKn;
                triv += lnKn * lnKn;
            }
            if (triv < 1e-8) break; // trivial solution -> single phase
            if (err < tolerance) { converged = true; break; }
            if (iter % 5 == 0 && rrPrev > 0)
            {
                double lambda = rr / rrPrev;
                if (lambda > 0 && lambda < 0.98)
                {
                    double f = lambda / (1 - lambda);
                    for (int i = 0; i < n; i++) lnK[i] += f * r[i];
                }
            }
            for (int i = 0; i < n; i++) { k[i] = Math.Exp(lnK[i]); rPrev[i] = r[i]; }
        }
        for (int i = 0; i < n; i++) k[i] = Math.Exp(lnK[i]);

        double triv2 = 0;
        for (int i = 0; i < n; i++) triv2 += lnK[i] * lnK[i];
        if (triv2 < 1e-8 || v <= 0 || v >= 1)
        {
            var single = SinglePhase(eos, zn, pressurePsia, temperatureF, k);
            if (triv2 >= 1e-8)
                single = single with { State = v >= 1 ? PhaseState.Vapor : PhaseState.Liquid, VaporFraction = v >= 1 ? 1 : 0 };
            return single with { Iterations = iter, Converged = converged || triv2 < 1e-8 };
        }
        RachfordRice.Compositions(zn, k, v, x, y);
        var liq = eos.Evaluate(pressurePsia, temperatureF, x, RootSelection.MinimumGibbs) with { Phase = PhaseLabel.Liquid };
        var vap = eos.Evaluate(pressurePsia, temperatureF, y, RootSelection.MinimumGibbs) with { Phase = PhaseLabel.Vapor };
        return new FlashResult(PhaseState.TwoPhase, v, x, y, k, liq, vap, iter, converged);
    }

    private static FlashResult SinglePhase(CubicEos eos, double[] z, double p, double tF, double[] k)
    {
        var ph = eos.Evaluate(p, tF, z, RootSelection.MinimumGibbs);
        bool vapor = ph.Phase == PhaseLabel.Vapor;
        return new FlashResult(vapor ? PhaseState.Vapor : PhaseState.Liquid, vapor ? 1 : 0, (double[])z.Clone(), (double[])z.Clone(), k,
            vapor ? null : ph, vapor ? ph : null, 0, true);
    }

    /// <summary>
    /// Bubble-point pressure at a given temperature: successive substitution on K with pressure update p ← p·Σzi·Ki.
    /// Initial estimate from Wilson K-values.
    /// </summary>
    public static SaturationResult BubblePoint(CubicEos eos, ReadOnlySpan<double> z, double temperatureF, double? initialPressurePsia = null) =>
        Saturation(eos, z, temperatureF, initialPressurePsia, bubble: true);

    /// <summary>
    /// Dew-point pressure (upper/retrograde branch depends on the starting estimate) at a given temperature:
    /// successive substitution with p ← p/Σ(zi/Ki). Initial estimate from Wilson K-values.
    /// </summary>
    public static SaturationResult DewPoint(CubicEos eos, ReadOnlySpan<double> z, double temperatureF, double? initialPressurePsia = null) =>
        Saturation(eos, z, temperatureF, initialPressurePsia, bubble: false);

    private static SaturationResult Saturation(CubicEos eos, ReadOnlySpan<double> zIn, double temperatureF, double? p0, bool bubble)
    {
        int n = eos.Count;
        var z = Normalize(zIn);
        double tR = temperatureF + 459.67;
        double p;
        if (p0 is { } given) p = given;
        else
        {
            // Wilson estimate: bubble p = Σ zi Pci e^(...); dew 1/p = Σ zi / (Pci e^(...))
            double s = 0;
            for (int i = 0; i < n; i++)
            {
                var c = eos.Components[i];
                double ps = c.CriticalPressurePsia * Math.Exp(5.373 * (1 + c.AcentricFactor) * (1 - c.CriticalTemperatureR / tR));
                s += bubble ? z[i] * ps : z[i] / ps;
            }
            p = bubble ? s : 1.0 / s;
            p = Math.Clamp(p, 1.0, 20000.0);
        }
        var k = WilsonK(eos.Components, p, temperatureF);
        var inc = new double[n];
        var lnL = new double[n]; var lnV = new double[n];
        int it;
        bool ok = false;
        for (it = 1; it <= 1000; it++)
        {
            double s = 0;
            for (int i = 0; i < n; i++) { inc[i] = bubble ? z[i] * k[i] : z[i] / k[i]; s += inc[i]; }
            for (int i = 0; i < n; i++) inc[i] /= s;
            if (bubble)
            {
                eos.LnPhi(p, tR, z, RootSelection.Liquid, lnL, out _, out _);
                eos.LnPhi(p, tR, inc, RootSelection.Vapor, lnV, out _, out _);
            }
            else
            {
                eos.LnPhi(p, tR, inc, RootSelection.Liquid, lnL, out _, out _);
                eos.LnPhi(p, tR, z, RootSelection.Vapor, lnV, out _, out _);
            }
            double sNew = 0, triv = 0, dk = 0;
            for (int i = 0; i < n; i++)
            {
                double kn = Math.Exp(lnL[i] - lnV[i]);
                dk += Math.Abs(Math.Log(kn / k[i]));
                k[i] = kn;
                sNew += bubble ? z[i] * kn : z[i] / kn;
                triv += (lnL[i] - lnV[i]) * (lnL[i] - lnV[i]);
            }
            if (n > 1 && triv < 1e-8) break;
            double factor = bubble ? sNew : 1.0 / sNew;
            factor = Math.Clamp(factor, 0.5, 2.0);
            p *= factor;
            if (Math.Abs(factor - 1) < 1e-11 && dk < 1e-9 * n) { ok = true; break; }
        }
        if (n == 1)
        {
            // Pure component: the solution is only meaningful if distinct liquid and vapor roots coexist.
            var roots = eos.CompressibilityRoots(p, temperatureF, z);
            ok = ok && roots.Length >= 2 && roots[^1] - roots[0] > 1e-6;
        }
        return new SaturationResult(p, inc, k, it, ok);
    }

    internal static double[] Normalize(ReadOnlySpan<double> z)
    {
        double s = 0;
        foreach (var v in z) s += v;
        var r = new double[z.Length];
        for (int i = 0; i < z.Length; i++) r[i] = z[i] / s;
        return r;
    }
}
