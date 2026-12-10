using OilGas.Numerics;

namespace OilGas.Pipeline;

/// <summary>Darcy friction-factor correlations.</summary>
public static class Friction
{
    /// <summary>Reynolds number ρvD/μ.</summary>
    public static double Reynolds(double densityKgPerM3, double velocityMps, double diameterM, double viscosityPaS) =>
        densityKgPerM3 * System.Math.Abs(velocityMps) * diameterM / viscosityPaS;

    /// <summary>Swamee–Jain (1976) explicit approximation of Colebrook: f = 0.25/[log₁₀(ε/3.7D + 5.74/Re^0.9)]².</summary>
    public static double SwameeJain(double reynolds, double relativeRoughness)
    {
        double l = System.Math.Log10(relativeRoughness / 3.7 + 5.74 / System.Math.Pow(reynolds, 0.9));
        return 0.25 / (l * l);
    }

    /// <summary>Colebrook–White implicit equation 1/√f = −2 log₁₀(ε/3.7D + 2.51/(Re√f)), solved by fixed-point iteration from Swamee–Jain.</summary>
    public static double Colebrook(double reynolds, double relativeRoughness)
    {
        double x = 1 / System.Math.Sqrt(SwameeJain(reynolds, relativeRoughness)); // x = 1/sqrt(f)
        for (int i = 0; i < 50; i++)
        {
            double xn = -2 * System.Math.Log10(relativeRoughness / 3.7 + 2.51 * x / reynolds);
            if (System.Math.Abs(xn - x) < 1e-12) { x = xn; break; }
            x = xn;
        }
        return 1 / (x * x);
    }

    /// <summary>Darcy factor: 64/Re for laminar flow (Re &lt; 2100), Colebrook (or Swamee–Jain) otherwise.</summary>
    public static double Darcy(double reynolds, double relativeRoughness, bool useColebrook = true)
    {
        if (reynolds <= 0) return 0;
        if (reynolds < 2100) return 64 / reynolds;
        return useColebrook ? Colebrook(reynolds, relativeRoughness) : SwameeJain(reynolds, relativeRoughness);
    }
}

/// <summary>Natural-gas property correlations (SI in/out).</summary>
public static class GasCorrelations
{
    /// <summary>Molar mass of air, kg/kmol.</summary>
    public const double AirMolarMass = 28.9647;
    /// <summary>Universal gas constant, J/(mol·K).</summary>
    public const double R = 8.314462618;

    /// <summary>Sutton (1985) pseudo-critical properties from gas specific gravity: (Tpc K, Ppc kPa).</summary>
    public static (double TpcK, double PpcKPa) SuttonPseudoCritical(double specificGravity)
    {
        double g = specificGravity;
        double tpcR = 169.2 + 349.5 * g - 74.0 * g * g;
        double ppcPsia = 756.8 - 131.0 * g - 3.6 * g * g;
        return (tpcR / 1.8, ppcPsia * 6.894757);
    }

    /// <summary>Papay (1968) explicit Z-factor.</summary>
    public static double ZPapay(double pressureKPa, double temperatureK, double specificGravity)
    {
        var (tpc, ppc) = SuttonPseudoCritical(specificGravity);
        double tr = temperatureK / tpc, pr = pressureKPa / ppc;
        return 1 - 3.52 * pr / System.Math.Pow(10, 0.9813 * tr) + 0.274 * pr * pr / System.Math.Pow(10, 0.8157 * tr);
    }

    /// <summary>Dranchuk–Abou-Kassem (1975) Z-factor (11-constant fit of Standing–Katz), solved for reduced density with Brent's method.</summary>
    public static double ZDak(double pressureKPa, double temperatureK, double specificGravity)
    {
        var (tpc, ppc) = SuttonPseudoCritical(specificGravity);
        return ZDakReduced(temperatureK / tpc, pressureKPa / ppc);
    }

    /// <summary>DAK Z-factor from reduced temperature and pressure.</summary>
    public static double ZDakReduced(double tpr, double ppr)
    {
        if (ppr <= 1e-9) return 1;
        const double a1 = 0.3265, a2 = -1.0700, a3 = -0.5339, a4 = 0.01569, a5 = -0.05165, a6 = 0.5475,
            a7 = -0.7361, a8 = 0.1844, a9 = 0.1056, a10 = 0.6134, a11 = 0.7210;
        double t2 = tpr * tpr, t3 = t2 * tpr, t4 = t3 * tpr, t5 = t4 * tpr;
        double c1 = a1 + a2 / tpr + a3 / t3 + a4 / t4 + a5 / t5;
        double c2 = a6 + a7 / tpr + a8 / t2;
        double c3 = a9 * (a7 / tpr + a8 / t2);
        double Z(double rr) { double r2 = rr * rr; return 1 + c1 * rr + c2 * r2 - c3 * r2 * r2 * rr + a10 * (1 + a11 * r2) * (r2 / t3) * System.Math.Exp(-a11 * r2); }
        double F(double rr) => Z(rr) - 0.27 * ppr / (rr * tpr);
        double lo = 1e-8, hi = 3.0;
        if (F(lo) * F(hi) > 0) return ZPapayReduced(tpr, ppr);
        double rho = Roots.Brent(F, lo, hi, 1e-13);
        return 0.27 * ppr / (rho * tpr);
    }

    private static double ZPapayReduced(double tr, double pr) =>
        1 - 3.52 * pr / System.Math.Pow(10, 0.9813 * tr) + 0.274 * pr * pr / System.Math.Pow(10, 0.8157 * tr);

    /// <summary>Gas density ρ = P·M/(Z·R·T), kg/m³.</summary>
    public static double Density(double pressureKPa, double temperatureK, double specificGravity, double z) =>
        pressureKPa * 1000 * specificGravity * AirMolarMass / 1000 / (z * R * temperatureK);

    /// <summary>Average pressure in a gas line: Pavg = ⅔(P1 + P2 − P1·P2/(P1 + P2)).</summary>
    public static double AveragePressure(double p1, double p2) => 2.0 / 3.0 * (p1 + p2 - p1 * p2 / (p1 + p2));
}

/// <summary>Field (USCS) ↔ SI conversion helpers used by the pipeline API (which is SI unless stated).</summary>
public static class PipelineUnits
{
    /// <summary>psi → kPa.</summary>
    public static double PsiToKPa(double psi) => psi * 6.894757;
    /// <summary>kPa → psi.</summary>
    public static double KPaToPsi(double kPa) => kPa / 6.894757;
    /// <summary>inch → mm.</summary>
    public static double InchToMm(double inch) => inch * 25.4;
    /// <summary>mile → km.</summary>
    public static double MileToKm(double mi) => mi * 1.609344;
    /// <summary>ft → m.</summary>
    public static double FeetToM(double ft) => ft * 0.3048;
    /// <summary>°F → K.</summary>
    public static double FahrenheitToK(double f) => (f - 32) / 1.8 + 273.15;
    /// <summary>°R → K.</summary>
    public static double RankineToK(double r) => r / 1.8;
    /// <summary>bbl/d → m³/h.</summary>
    public static double BpdToM3PerH(double bpd) => bpd * 0.158987295 / 24;
    /// <summary>m³/h → bbl/d.</summary>
    public static double M3PerHToBpd(double m3h) => m3h * 24 / 0.158987295;
    /// <summary>MMSCFD → standard m³/d.</summary>
    public static double MmscfdToSm3PerDay(double mmscfd) => mmscfd * 1e6 * 0.0283168466;
    /// <summary>Standard m³/d → MMSCFD.</summary>
    public static double Sm3PerDayToMmscfd(double sm3d) => sm3d / 0.0283168466 / 1e6;
    /// <summary>cP → Pa·s.</summary>
    public static double CpToPaS(double cP) => cP * 1e-3;
}
