using OilGas.Numerics;

namespace OilGas.FlowAssurance;

/// <summary>Gas-gravity hydrate formation correlation.</summary>
public enum HydrateCorrelation
{
    /// <summary>Towler &amp; Mokhatab (2005): T = 13.47·ln p + 34.27·ln γ − 1.675·ln p·ln γ − 20.35 (°F, psia).</summary>
    TowlerMokhatab,
    /// <summary>Motiee (1991) fit of the Katz gas-gravity chart (°F, psia, log10).</summary>
    Motiee,
}

/// <summary>A point on the hydrate formation curve.</summary>
public readonly record struct HydratePoint(double PressurePsia, double TemperatureF);

/// <summary>Hydrate formation conditions for sweet natural gas by gas-gravity (Katz chart) correlations.</summary>
public static class Hydrate
{
    /// <summary>Hydrate formation temperature (°F) at a pressure for a gas of given specific gravity.</summary>
    /// <param name="pressurePsia">Pressure, psia (≈ 50–4000 psia range of validity).</param>
    /// <param name="gasSpecificGravity">Gas specific gravity (0.55–1.0).</param>
    /// <param name="correlation">Correlation.</param>
    public static double FormationTemperatureF(double pressurePsia, double gasSpecificGravity, HydrateCorrelation correlation = HydrateCorrelation.TowlerMokhatab)
    {
        double g = gasSpecificGravity;
        if (correlation == HydrateCorrelation.Motiee)
        {
            double lp = Math.Log10(pressurePsia);
            return -238.24469 + 78.99667 * lp - 5.352544 * lp * lp + 349.473877 * g - 150.854675 * g * g - 27.604065 * lp * g;
        }
        double lnp = Math.Log(pressurePsia), lng = Math.Log(g);
        return 13.47 * lnp + 34.27 * lng - 1.675 * lnp * lng - 20.35;
    }

    /// <summary>Hydrate formation pressure (psia) at a temperature, by inverting the correlation (Brent).</summary>
    public static double FormationPressurePsia(double temperatureF, double gasSpecificGravity, HydrateCorrelation correlation = HydrateCorrelation.TowlerMokhatab)
    {
        double F(double lnp) => FormationTemperatureF(Math.Exp(lnp), gasSpecificGravity, correlation) - temperatureF;
        double lo = Math.Log(10), hi = Math.Log(20000);
        if (F(lo) > 0) return Math.Exp(lo);
        if (F(hi) < 0) return double.PositiveInfinity;
        return Math.Exp(Roots.Brent(F, lo, hi, 1e-10));
    }

    /// <summary>Hydrate curve between two pressures (log-spaced).</summary>
    public static HydratePoint[] Curve(double gasSpecificGravity, double minPressurePsia = 100, double maxPressurePsia = 4000, int points = 25,
        HydrateCorrelation correlation = HydrateCorrelation.TowlerMokhatab)
    {
        var res = new HydratePoint[points];
        double a = Math.Log(minPressurePsia), b = Math.Log(maxPressurePsia);
        for (int i = 0; i < points; i++)
        {
            double p = Math.Exp(a + (b - a) * i / (points - 1));
            res[i] = new HydratePoint(p, FormationTemperatureF(p, gasSpecificGravity, correlation));
        }
        return res;
    }

    /// <summary>Hydrate subcooling ΔT = T_hydrate − T_operating (°F); positive means inside the hydrate region.</summary>
    public static double SubcoolingF(double pressurePsia, double operatingTemperatureF, double gasSpecificGravity,
        HydrateCorrelation correlation = HydrateCorrelation.TowlerMokhatab) =>
        FormationTemperatureF(pressurePsia, gasSpecificGravity, correlation) - operatingTemperatureF;
}

/// <summary>Thermodynamic hydrate inhibitor.</summary>
public enum Inhibitor
{
    /// <summary>Methanol.</summary>
    Methanol,
    /// <summary>Ethanol.</summary>
    Ethanol,
    /// <summary>Monoethylene glycol.</summary>
    MEG,
    /// <summary>Diethylene glycol.</summary>
    DEG,
    /// <summary>Triethylene glycol.</summary>
    TEG,
}

/// <summary>Inhibitor depression equation.</summary>
public enum InhibitionMethod
{
    /// <summary>Hammerschmidt (1934): ΔT = K·W/(M(100 − W)). Good up to ~20–25 wt%.</summary>
    Hammerschmidt,
    /// <summary>Nielsen &amp; Bucklin (1983): ΔT = −129.6·ln(x_water). Better for concentrated methanol.</summary>
    NielsenBucklin,
}

/// <summary>Physical constants of an inhibitor.</summary>
/// <param name="MolarMass">Molar mass, g/mol.</param>
/// <param name="HammerschmidtK">Hammerschmidt constant K (°F basis).</param>
/// <param name="DensityLbPerGal">Liquid density, lb/gal.</param>
public readonly record struct InhibitorProperties(double MolarMass, double HammerschmidtK, double DensityLbPerGal)
{
    /// <summary>GPSA values: K = 2335 for alcohols, 2700 for glycols.</summary>
    public static InhibitorProperties Of(Inhibitor inhibitor) => inhibitor switch
    {
        Inhibitor.Methanol => new(32.04, 2335, 6.63),
        Inhibitor.Ethanol => new(46.07, 2335, 6.59),
        Inhibitor.MEG => new(62.07, 2700, 9.29),
        Inhibitor.DEG => new(106.12, 2700, 9.31),
        Inhibitor.TEG => new(150.17, 2700, 9.37),
        _ => throw new ArgumentOutOfRangeException(nameof(inhibitor)),
    };
}

/// <summary>Inhibitor injection requirement.</summary>
/// <param name="RequiredDepressionF">Hydrate temperature depression required, °F.</param>
/// <param name="RichWeightPercent">Inhibitor concentration in the free-water phase, wt%.</param>
/// <param name="LeanSolutionRateLbPerDay">Lean (injected) solution mass rate, lb/d.</param>
/// <param name="PureInhibitorRateLbPerDay">Pure inhibitor in the aqueous phase, lb/d.</param>
/// <param name="VaporLossLbPerDay">Inhibitor lost to the gas phase, lb/d.</param>
/// <param name="TotalInjectionLbPerDay">Total lean-solution injection (aqueous + vapor loss), lb/d.</param>
/// <param name="TotalInjectionGalPerDay">Total injection rate, US gal/d.</param>
public sealed record InhibitorDosingResult(double RequiredDepressionF, double RichWeightPercent, double LeanSolutionRateLbPerDay,
    double PureInhibitorRateLbPerDay, double VaporLossLbPerDay, double TotalInjectionLbPerDay, double TotalInjectionGalPerDay);

/// <summary>Thermodynamic hydrate inhibition (methanol / glycols).</summary>
public static class HydrateInhibition
{
    /// <summary>Hammerschmidt (1934) depression, °F, for W wt% inhibitor in the aqueous phase.</summary>
    public static double HammerschmidtDepressionF(double weightPercent, Inhibitor inhibitor)
    {
        var p = InhibitorProperties.Of(inhibitor);
        return p.HammerschmidtK * weightPercent / (p.MolarMass * (100 - weightPercent));
    }

    /// <summary>Inverse Hammerschmidt: W = 100·M·ΔT/(K + M·ΔT), wt%.</summary>
    public static double HammerschmidtRequiredWtPct(double depressionF, Inhibitor inhibitor)
    {
        var p = InhibitorProperties.Of(inhibitor);
        return 100 * p.MolarMass * depressionF / (p.HammerschmidtK + p.MolarMass * depressionF);
    }

    /// <summary>Nielsen-Bucklin (1983) depression, °F: ΔT = −129.6·ln(x_w), x_w = water mole fraction in the inhibitor-water liquid.</summary>
    public static double NielsenBucklinDepressionF(double weightPercent, Inhibitor inhibitor)
    {
        var p = InhibitorProperties.Of(inhibitor);
        double nw = (100 - weightPercent) / 18.015, ni = weightPercent / p.MolarMass;
        return -129.6 * Math.Log(nw / (nw + ni));
    }

    /// <summary>Inverse Nielsen-Bucklin: inhibitor wt% for a required depression.</summary>
    public static double NielsenBucklinRequiredWtPct(double depressionF, Inhibitor inhibitor)
    {
        var p = InhibitorProperties.Of(inhibitor);
        double xw = Math.Exp(-depressionF / 129.6), xi = 1 - xw;
        return 100 * xi * p.MolarMass / (xi * p.MolarMass + xw * 18.015);
    }

    /// <summary>
    /// Injection rate for a required hydrate depression. Lean solution L = W_rich·m_w/(W_lean − W_rich) (mass balance on the
    /// aqueous phase), plus optional vapor-phase losses (e.g. methanol; vapor/liquid ratio from GPSA Engineering Data Book, Section 20).
    /// </summary>
    /// <param name="waterRateBblD">Free water (produced + condensed) rate, bbl/d.</param>
    /// <param name="requiredDepressionF">Required depression (hydrate T − minimum operating T + margin), °F.</param>
    /// <param name="inhibitor">Inhibitor.</param>
    /// <param name="leanWeightPercent">Injected (lean) inhibitor concentration, wt% (100 for neat methanol, ~80–90 for MEG).</param>
    /// <param name="method">Depression equation.</param>
    /// <param name="gasRateMmscfD">Gas rate, MMscf/d (for vapor losses).</param>
    /// <param name="vaporLossLbPerMmscfPerWtPct">Vapor-to-liquid inhibitor ratio, lb/MMscf per wt% in water (≈1.0–1.3 for methanol at 40–60 °F; 0 for glycols).</param>
    public static InhibitorDosingResult Dosing(double waterRateBblD, double requiredDepressionF, Inhibitor inhibitor, double leanWeightPercent = 100,
        InhibitionMethod method = InhibitionMethod.Hammerschmidt, double gasRateMmscfD = 0, double vaporLossLbPerMmscfPerWtPct = 0)
    {
        double w = method == InhibitionMethod.NielsenBucklin
            ? NielsenBucklinRequiredWtPct(requiredDepressionF, inhibitor)
            : HammerschmidtRequiredWtPct(requiredDepressionF, inhibitor);
        if (w >= leanWeightPercent) throw new ArgumentException("Required rich concentration exceeds the lean inhibitor concentration.");
        double mw = waterRateBblD * 350.2; // lb/d of water
        double lean = w * mw / (leanWeightPercent - w);
        double pure = lean * leanWeightPercent / 100;
        double vapor = gasRateMmscfD * vaporLossLbPerMmscfPerWtPct * w;
        double total = lean + vapor / (leanWeightPercent / 100);
        var props = InhibitorProperties.Of(inhibitor);
        double rhoMix = 1 / (leanWeightPercent / 100 / props.DensityLbPerGal + (1 - leanWeightPercent / 100) / 8.34);
        return new InhibitorDosingResult(requiredDepressionF, w, lean, pure, vapor, total, total / rhoMix);
    }
}
