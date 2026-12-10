namespace OilGas.FlowAssurance;

/// <summary>Asphaltene precipitation risk category.</summary>
public enum AsphalteneRisk
{
    /// <summary>Stable / no problems expected.</summary>
    Low,
    /// <summary>Uncertain / slight problems possible.</summary>
    Moderate,
    /// <summary>Unstable / severe problems likely.</summary>
    High,
}

/// <summary>SARA fractions (weight percent) of a dead crude.</summary>
/// <param name="SaturatesWtPct">Saturates, wt%.</param>
/// <param name="AromaticsWtPct">Aromatics, wt%.</param>
/// <param name="ResinsWtPct">Resins, wt%.</param>
/// <param name="AsphaltenesWtPct">Asphaltenes, wt%.</param>
public readonly record struct SaraAnalysis(double SaturatesWtPct, double AromaticsWtPct, double ResinsWtPct, double AsphaltenesWtPct)
{
    /// <summary>Colloidal Instability Index CII = (S + A)/(Ar + R) (Yen et al. 2001).</summary>
    public double ColloidalInstabilityIndex => (SaturatesWtPct + AsphaltenesWtPct) / (AromaticsWtPct + ResinsWtPct);

    /// <summary>Resin-to-asphaltene ratio (higher is more stable; &lt; ~1.5–3 indicates risk).</summary>
    public double ResinAsphalteneRatio => ResinsWtPct / AsphaltenesWtPct;
}

/// <summary>Combined asphaltene screening outcome.</summary>
/// <param name="ColloidalInstabilityIndex">CII value.</param>
/// <param name="CiiRisk">Risk from CII.</param>
/// <param name="UndersaturationPsi">Reservoir pressure minus bubble point, psi.</param>
/// <param name="DeBoerRisk">Risk from the de Boer plot.</param>
/// <param name="OverallRisk">Most severe of the two.</param>
public sealed record AsphalteneScreeningResult(double ColloidalInstabilityIndex, AsphalteneRisk CiiRisk, double UndersaturationPsi,
    AsphalteneRisk DeBoerRisk, AsphalteneRisk OverallRisk);

/// <summary>Asphaltene stability screening (CII and de Boer plot).</summary>
public static class Asphaltene
{
    // de Boer et al. (1995) plot, approximate digitization: in-situ density (g/cm³) vs (Pres − Pb) (psi) boundaries.
    private static readonly double[] DbRho = [0.60, 0.65, 0.70, 0.75, 0.80, 0.85, 0.90, 0.95];
    private static readonly double[] DbSlight = [300, 600, 1000, 1600, 2400, 3500, 5000, 7000];   // below → no problems
    private static readonly double[] DbSevere = [900, 1500, 2300, 3300, 4600, 6200, 8500, 11000]; // above → severe problems

    /// <summary>Colloidal Instability Index CII = (saturates + asphaltenes)/(aromatics + resins) (Yen, Yin &amp; Asomaning 2001).</summary>
    public static double ColloidalInstabilityIndex(double saturatesWtPct, double aromaticsWtPct, double resinsWtPct, double asphaltenesWtPct) =>
        (saturatesWtPct + asphaltenesWtPct) / (aromaticsWtPct + resinsWtPct);

    /// <summary>CII classification: &lt; 0.7 stable, 0.7–0.9 uncertain, &gt; 0.9 unstable.</summary>
    public static AsphalteneRisk ClassifyCii(double cii) => cii < 0.7 ? AsphalteneRisk.Low : cii <= 0.9 ? AsphalteneRisk.Moderate : AsphalteneRisk.High;

    /// <summary>
    /// de Boer et al. (1995) screening: risk from in-situ oil density and undersaturation (Pres − Pb). Boundaries are an approximate
    /// digitization of the published plot (screening use only); light, highly undersaturated oils are the most problematic.
    /// </summary>
    public static AsphalteneRisk DeBoer(double reservoirPressurePsia, double bubblePointPsia, double inSituDensityGcc)
    {
        double dp = reservoirPressurePsia - bubblePointPsia;
        if (dp <= 0) return AsphalteneRisk.Low;
        double rho = Math.Clamp(inSituDensityGcc, DbRho[0], DbRho[^1]);
        double slight = OilGas.Numerics.Interp.Linear(DbRho, DbSlight, rho);
        double severe = OilGas.Numerics.Interp.Linear(DbRho, DbSevere, rho);
        return dp >= severe ? AsphalteneRisk.High : dp >= slight ? AsphalteneRisk.Moderate : AsphalteneRisk.Low;
    }

    /// <summary>Combined CII + de Boer screening.</summary>
    public static AsphalteneScreeningResult Screen(SaraAnalysis sara, double reservoirPressurePsia, double bubblePointPsia, double inSituDensityGcc)
    {
        double cii = sara.ColloidalInstabilityIndex;
        var r1 = ClassifyCii(cii);
        var r2 = DeBoer(reservoirPressurePsia, bubblePointPsia, inSituDensityGcc);
        return new AsphalteneScreeningResult(cii, r1, reservoirPressurePsia - bubblePointPsia, r2, (AsphalteneRisk)Math.Max((int)r1, (int)r2));
    }
}
