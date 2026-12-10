using OilGas.Numerics;

namespace OilGas.Process;

/// <summary>Result of an isothermal (PT) flash.</summary>
/// <param name="VaporFraction">Molar vapour fraction β (0 = liquid, 1 = vapour).</param>
/// <param name="X">Liquid mole fractions.</param>
/// <param name="Y">Vapour mole fractions.</param>
/// <param name="K">K-values used (y/x).</param>
/// <param name="MolarEnthalpy">Mixture molar enthalpy, kJ/kmol.</param>
/// <param name="TemperatureK">Flash temperature, K.</param>
public sealed record FlashResult(double VaporFraction, double[] X, double[] Y, double[] K, double MolarEnthalpy, double TemperatureK);

/// <summary>
/// Minimal, self-contained property package used by the flowsheet engine:
/// ideal-gas enthalpy from Cp polynomials + Watson latent heat for liquids,
/// Wilson K-values and the Rachford–Rice equation for vapour–liquid equilibrium,
/// Kay's mixing rule + Papay correlation for the vapour compressibility factor.
/// Intended for screening/teaching flowsheets, not for rigorous EOS design work.
/// </summary>
public static class SimpleThermo
{
    /// <summary>Universal gas constant, kJ/(kmol·K).</summary>
    public const double R = 8.314462618;

    /// <summary>Solve the Rachford–Rice equation Σ zᵢ(Kᵢ−1)/(1+β(Kᵢ−1)) = 0 for β ∈ [0, 1] (clamped for single-phase).</summary>
    public static double RachfordRice(ReadOnlySpan<double> z, ReadOnlySpan<double> k)
    {
        double f0 = 0, f1 = 0;
        for (int i = 0; i < z.Length; i++)
        {
            if (z[i] <= 0) continue;
            f0 += z[i] * (k[i] - 1);
            f1 += z[i] * (k[i] - 1) / k[i];
        }
        if (f0 <= 0) return 0;      // subcooled / bubble point
        if (f1 >= 0) return 1;      // superheated / dew point
        double lo = 0, hi = 1, v = 0.5;
        for (int it = 0; it < 100; it++)
        {
            double f = 0, df = 0;
            for (int i = 0; i < z.Length; i++)
            {
                if (z[i] <= 0) continue;
                double km1 = k[i] - 1, den = 1 + v * km1;
                f += z[i] * km1 / den;
                df -= z[i] * km1 * km1 / (den * den);
            }
            if (f > 0) lo = v; else hi = v;
            double vn = v - f / df;
            if (!(vn > lo && vn < hi)) vn = 0.5 * (lo + hi);
            if (System.Math.Abs(vn - v) < 1e-13) { v = vn; break; }
            v = vn;
        }
        return v;
    }

    /// <summary>Isothermal flash with Wilson K-values.</summary>
    public static FlashResult FlashPT(IReadOnlyList<Component> comps, ReadOnlySpan<double> z, double tK, double pKPa)
    {
        int n = comps.Count;
        var k = new double[n];
        for (int i = 0; i < n; i++) k[i] = comps[i].WilsonK(tK, pKPa);
        double v = RachfordRice(z, k);
        var x = new double[n]; var y = new double[n];
        for (int i = 0; i < n; i++)
        {
            double den = 1 + v * (k[i] - 1);
            x[i] = z[i] / den;
            y[i] = k[i] * x[i];
        }
        Normalize(x); Normalize(y);
        if (v <= 0) z.CopyTo(x); else if (v >= 1) z.CopyTo(y);
        double h = v * VaporEnthalpy(comps, y, tK) + (1 - v) * LiquidEnthalpy(comps, x, tK);
        return new FlashResult(v, x, y, k, h, tK);
    }

    /// <summary>Molar enthalpy of a mixture at T, P after a PT flash, kJ/kmol.</summary>
    public static double Enthalpy(IReadOnlyList<Component> comps, ReadOnlySpan<double> z, double tK, double pKPa) =>
        FlashPT(comps, z, tK, pKPa).MolarEnthalpy;

    /// <summary>Ideal-gas mixture enthalpy, kJ/kmol.</summary>
    public static double VaporEnthalpy(IReadOnlyList<Component> comps, ReadOnlySpan<double> y, double tK)
    {
        double h = 0;
        for (int i = 0; i < y.Length; i++) if (y[i] != 0) h += y[i] * comps[i].IdealGasEnthalpy(tK);
        return h;
    }

    /// <summary>Liquid mixture enthalpy (ideal gas minus Watson latent heat), kJ/kmol.</summary>
    public static double LiquidEnthalpy(IReadOnlyList<Component> comps, ReadOnlySpan<double> x, double tK)
    {
        double h = 0;
        for (int i = 0; i < x.Length; i++)
            if (x[i] != 0) h += x[i] * (comps[i].IdealGasEnthalpy(tK) - comps[i].HeatOfVaporization(tK));
        return h;
    }

    /// <summary>Find the temperature at which the mixture has molar enthalpy <paramref name="hTarget"/> (PH flash).</summary>
    public static FlashResult FlashPH(IReadOnlyList<Component> comps, ReadOnlySpan<double> z, double pKPa, double hTarget, double tGuessK = 300)
    {
        double[] zz = z.ToArray();
        double F(double t) => Enthalpy(comps, zz, t, pKPa) - hTarget;
        double a = System.Math.Max(tGuessK - 20, 20), b = tGuessK + 20, step = 40;
        double fa = F(a), fb = F(b);
        while (fa > 0 && a > 20) { b = a; fb = fa; a = System.Math.Max(20, a - step); step *= 2; fa = F(a); }
        while (fb < 0 && b < 4000) { a = b; fa = fb; b += step; step *= 2; fb = F(b); }
        double t = fa * fb <= 0 ? Roots.Brent(F, a, b, 1e-8) : (System.Math.Abs(fa) < System.Math.Abs(fb) ? a : b);
        return FlashPT(comps, z, t, pKPa);
    }

    /// <summary>Bubble-point temperature at pressure P (Σ zᵢKᵢ = 1), K.</summary>
    public static double BubblePointK(IReadOnlyList<Component> comps, ReadOnlySpan<double> z, double pKPa)
    {
        double[] zz = z.ToArray();
        double F(double t) { double s = 0; for (int i = 0; i < zz.Length; i++) s += zz[i] * comps[i].WilsonK(t, pKPa); return System.Math.Log(s); }
        return SolveT(F);
    }

    /// <summary>Dew-point temperature at pressure P (Σ zᵢ/Kᵢ = 1), K.</summary>
    public static double DewPointK(IReadOnlyList<Component> comps, ReadOnlySpan<double> z, double pKPa)
    {
        double[] zz = z.ToArray();
        double F(double t) { double s = 0; for (int i = 0; i < zz.Length; i++) s += zz[i] / comps[i].WilsonK(t, pKPa); return -System.Math.Log(s); }
        return SolveT(F);
    }

    private static double SolveT(Func<double, double> f)
    {
        double a = 20, b = 2000;
        if (f(a) > 0) return a;
        if (f(b) < 0) return b;
        return Roots.Brent(f, a, b, 1e-8);
    }

    /// <summary>Mixture ideal-gas Cp, kJ/(kmol·K).</summary>
    public static double MixtureCp(IReadOnlyList<Component> comps, ReadOnlySpan<double> z, double tK)
    {
        double cp = 0;
        for (int i = 0; i < z.Length; i++) cp += z[i] * comps[i].IdealGasCp(tK);
        return cp;
    }

    /// <summary>Ideal-gas ratio of specific heats k = Cp/(Cp − R) for the mixture.</summary>
    public static double HeatCapacityRatio(IReadOnlyList<Component> comps, ReadOnlySpan<double> z, double tK)
    {
        double cp = MixtureCp(comps, z, tK);
        return cp / (cp - R);
    }

    /// <summary>Mixture molar mass, kg/kmol.</summary>
    public static double MolarMass(IReadOnlyList<Component> comps, ReadOnlySpan<double> z)
    {
        double m = 0;
        for (int i = 0; i < z.Length; i++) m += z[i] * comps[i].MolarMass;
        return m;
    }

    /// <summary>Gas compressibility from Kay's pseudo-critical rule and the Papay (1968) correlation.</summary>
    public static double CompressibilityFactor(IReadOnlyList<Component> comps, ReadOnlySpan<double> y, double tK, double pKPa)
    {
        double tpc = 0, ppc = 0;
        for (int i = 0; i < y.Length; i++) { tpc += y[i] * comps[i].CriticalTemperatureK; ppc += y[i] * comps[i].CriticalPressureKPa; }
        return Papay(tK / tpc, pKPa / ppc);
    }

    /// <summary>Papay (1968) explicit Z-factor: Z = 1 − 3.52 Ppr/10^(0.9813 Tpr) + 0.274 Ppr²/10^(0.8157 Tpr).</summary>
    public static double Papay(double tpr, double ppr) =>
        System.Math.Max(0.05, 1 - 3.52 * ppr / System.Math.Pow(10, 0.9813 * tpr) + 0.274 * ppr * ppr / System.Math.Pow(10, 0.8157 * tpr));

    /// <summary>Ideal-mixing liquid density, kg/m³.</summary>
    public static double LiquidDensity(IReadOnlyList<Component> comps, ReadOnlySpan<double> x)
    {
        double mass = 0, vol = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double m = x[i] * comps[i].MolarMass;
            mass += m; vol += m / comps[i].LiquidDensityKgPerM3;
        }
        return vol > 0 ? mass / vol : 0;
    }

    /// <summary>Real-gas vapour density ρ = P·M/(Z·R·T), kg/m³.</summary>
    public static double VaporDensity(IReadOnlyList<Component> comps, ReadOnlySpan<double> y, double tK, double pKPa) =>
        pKPa * MolarMass(comps, y) / (CompressibilityFactor(comps, y, tK, pKPa) * R * tK);

    internal static void Normalize(Span<double> v)
    {
        double s = 0;
        for (int i = 0; i < v.Length; i++) s += v[i];
        if (s > 0) for (int i = 0; i < v.Length; i++) v[i] /= s;
    }
}
