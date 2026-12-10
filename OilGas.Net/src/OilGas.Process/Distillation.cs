using OilGas.Numerics;

namespace OilGas.Process;

/// <summary>Shortcut (FUG) column design result.</summary>
/// <param name="MinimumStages">Fenske minimum number of theoretical stages (total reflux).</param>
/// <param name="MinimumReflux">Underwood minimum reflux ratio.</param>
/// <param name="RefluxRatio">Operating reflux ratio L/D.</param>
/// <param name="TheoreticalStages">Gilliland (Eduljee) theoretical stages including reboiler.</param>
/// <param name="FeedStageFromTop">Kirkbride feed stage (counted from the top).</param>
/// <param name="UnderwoodTheta">Underwood root θ.</param>
/// <param name="RelativeVolatilities">αᵢ relative to the heavy key.</param>
/// <param name="CondenserDutyKW">Total condenser duty (negative = heat removed), kW.</param>
/// <param name="ReboilerDutyKW">Reboiler duty, kW.</param>
public sealed record ShortcutColumnResult(double MinimumStages, double MinimumReflux, double RefluxRatio, double TheoreticalStages,
    double FeedStageFromTop, double UnderwoodTheta, double[] RelativeVolatilities, double CondenserDutyKW, double ReboilerDutyKW);

/// <summary>Fenske–Underwood–Gilliland shortcut relations (Seader &amp; Henley, <i>Separation Process Principles</i>, Ch. 9).</summary>
public static class Shortcut
{
    /// <summary>Fenske: Nmin = ln[(d_LK/b_LK)(b_HK/d_HK)] / ln α_LK,HK.</summary>
    public static double FenskeMinimumStages(double lkDistillateOverBottoms, double hkBottomsOverDistillate, double alphaLkHk) =>
        System.Math.Log(lkDistillateOverBottoms * hkBottomsOverDistillate) / System.Math.Log(alphaLkHk);

    /// <summary>Underwood first equation: solve Σ αᵢzᵢ/(αᵢ−θ) = 1 − q for θ between α_HK and α_LK.</summary>
    public static double UnderwoodTheta(ReadOnlySpan<double> alpha, ReadOnlySpan<double> z, double q, double alphaHk, double alphaLk)
    {
        double[] a = alpha.ToArray(), zz = z.ToArray();
        double F(double th)
        {
            double s = 0;
            for (int i = 0; i < a.Length; i++) s += a[i] * zz[i] / (a[i] - th);
            return s - (1 - q);
        }
        double eps = 1e-9 * (alphaLk - alphaHk);
        return Roots.Brent(F, alphaHk + eps, alphaLk - eps, 1e-12);
    }

    /// <summary>Underwood second equation: Rmin = Σ αᵢx_Dᵢ/(αᵢ−θ) − 1.</summary>
    public static double UnderwoodMinimumReflux(ReadOnlySpan<double> alpha, ReadOnlySpan<double> xD, double theta)
    {
        double s = 0;
        for (int i = 0; i < alpha.Length; i++) s += alpha[i] * xD[i] / (alpha[i] - theta);
        return s - 1;
    }

    /// <summary>Gilliland correlation in Eduljee's (1975) form: Y = 0.75(1 − X^0.5668); returns N.</summary>
    public static double GillilandStages(double nMin, double rMin, double r)
    {
        double x = (r - rMin) / (r + 1);
        double y = 0.75 * (1 - System.Math.Pow(x, 0.5668));
        return (nMin + y) / (1 - y);
    }

    /// <summary>Kirkbride: N_R/N_S = [(B/D)(z_HK/z_LK)(x_LK,B/x_HK,D)²]^0.206. Returns the rectifying stage count N_R.</summary>
    public static double KirkbrideRectifyingStages(double totalStages, double bottomsOverDistillate, double zHk, double zLk, double xLkBottoms, double xHkDistillate)
    {
        double ratio = System.Math.Pow(bottomsOverDistillate * (zHk / zLk) * System.Math.Pow(xLkBottoms / xHkDistillate, 2), 0.206);
        return totalStages * ratio / (1 + ratio);
    }
}

/// <summary>
/// Multicomponent shortcut distillation column (Fenske–Underwood–Gilliland with Kirkbride feed location).
/// Relative volatilities from Wilson K-values at the geometric mean of the distillate and bottoms bubble points.
/// Total condenser; distillate leaves as saturated liquid.
/// </summary>
public sealed class ShortcutColumn : UnitOperation
{
    /// <summary>Create a shortcut column.</summary>
    /// <param name="lightKey">Light-key component index.</param>
    /// <param name="heavyKey">Heavy-key component index.</param>
    /// <param name="lightKeyRecovery">Fraction of LK recovered in the distillate.</param>
    /// <param name="heavyKeyRecovery">Fraction of HK recovered in the bottoms.</param>
    /// <param name="refluxFactor">R/Rmin (typically 1.1–1.5).</param>
    /// <param name="pressureKPa">Column pressure, kPa.</param>
    public ShortcutColumn(string name, MaterialStream feed, MaterialStream distillate, MaterialStream bottoms,
        int lightKey, int heavyKey, double lightKeyRecovery, double heavyKeyRecovery, double refluxFactor = 1.3, double pressureKPa = 0) : base(name)
    {
        AddInlet(feed); AddOutlet(distillate); AddOutlet(bottoms);
        LightKey = lightKey; HeavyKey = heavyKey;
        LightKeyRecovery = lightKeyRecovery; HeavyKeyRecovery = heavyKeyRecovery;
        RefluxFactor = refluxFactor; PressureKPa = pressureKPa;
    }

    /// <summary>Light key index.</summary>
    public int LightKey { get; set; }
    /// <summary>Heavy key index.</summary>
    public int HeavyKey { get; set; }
    /// <summary>LK recovery to distillate.</summary>
    public double LightKeyRecovery { get; set; }
    /// <summary>HK recovery to bottoms.</summary>
    public double HeavyKeyRecovery { get; set; }
    /// <summary>R/Rmin.</summary>
    public double RefluxFactor { get; set; }
    /// <summary>Column pressure, kPa (0 = feed pressure).</summary>
    public double PressureKPa { get; set; }
    /// <summary>Last design result.</summary>
    public ShortcutColumnResult? Result { get; private set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        var feed = Inlets[0];
        var comps = feed.Components;
        int n = comps.Count;
        double p = PressureKPa > 0 ? PressureKPa : feed.PressureKPa;
        var z = feed.MoleFractions();
        var f = feed.MolarFlows.ToArray();
        double tb = SimpleThermo.BubblePointK(comps, z, p);
        var alpha = Alphas(comps, tb, p);
        double nMin = 0;
        var d = new double[n]; var b = new double[n];
        for (int pass = 0; pass < 3; pass++)
        {
            double dLk = LightKeyRecovery * f[LightKey], bLk = f[LightKey] - dLk;
            double bHk = HeavyKeyRecovery * f[HeavyKey], dHk = f[HeavyKey] - bHk;
            nMin = Shortcut.FenskeMinimumStages(dLk / bLk, bHk / dHk, alpha[LightKey]);
            for (int i = 0; i < n; i++)
            {
                if (f[i] <= 0) { d[i] = b[i] = 0; continue; }
                double ratio = dHk / bHk * System.Math.Pow(alpha[i], nMin); // d_i / b_i
                d[i] = f[i] * ratio / (1 + ratio);
                b[i] = f[i] - d[i];
            }
            d[LightKey] = dLk; b[LightKey] = bLk; d[HeavyKey] = dHk; b[HeavyKey] = bHk;
            // refine α at the column end temperatures
            double tTop = SimpleThermo.BubblePointK(comps, Norm(d), p);
            double tBot = SimpleThermo.BubblePointK(comps, Norm(b), p);
            var aTop = Alphas(comps, tTop, p); var aBot = Alphas(comps, tBot, p);
            for (int i = 0; i < n; i++) alpha[i] = System.Math.Sqrt(aTop[i] * aBot[i]);
        }
        double dTot = 0, bTot = 0;
        foreach (var v in d) dTot += v;
        foreach (var v in b) bTot += v;
        var xD = Norm(d); var xB = Norm(b);
        double q = 1 - feed.VaporFraction;
        double theta = Shortcut.UnderwoodTheta(alpha, z, q, alpha[HeavyKey], alpha[LightKey]);
        double rMin = System.Math.Max(Shortcut.UnderwoodMinimumReflux(alpha, xD, theta), 1e-3);
        double r = RefluxFactor * rMin;
        double nTheo = Shortcut.GillilandStages(nMin, rMin, r);
        double nr = Shortcut.KirkbrideRectifyingStages(nTheo, bTot / dTot, z[HeavyKey], z[LightKey], xB[LightKey], xD[HeavyKey]);

        var dist = Outlets[0]; var bot = Outlets[1];
        dist.SetFlows(d); dist.PressureKPa = p; dist.TemperatureK = SimpleThermo.BubblePointK(comps, xD, p); dist.FlashPT();
        bot.SetFlows(b); bot.PressureKPa = p; bot.TemperatureK = SimpleThermo.BubblePointK(comps, xB, p); bot.FlashPT();
        // Condenser: condense (R+1)·D of saturated vapour (dew point of xD) to saturated liquid.
        double tDew = SimpleThermo.DewPointK(comps, xD, p);
        double hV = SimpleThermo.VaporEnthalpy(comps, xD, tDew);
        double qc = -(r + 1) * dTot * (hV - dist.MolarEnthalpy) / 3600.0;
        double qr = (dist.EnthalpyFlowKW + bot.EnthalpyFlowKW) - feed.EnthalpyFlowKW - qc;
        DutyKW = qc + qr;
        Result = new ShortcutColumnResult(nMin, rMin, r, nTheo, nr + 1, theta, alpha, qc, qr);
    }

    private double[] Alphas(IReadOnlyList<Component> comps, double t, double p)
    {
        var a = new double[comps.Count];
        double kh = comps[HeavyKey].WilsonK(t, p);
        for (int i = 0; i < a.Length; i++) a[i] = comps[i].WilsonK(t, p) / kh;
        return a;
    }

    private static double[] Norm(double[] v) { var c = (double[])v.Clone(); SimpleThermo.Normalize(c); return c; }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() => Result is null ? [] :
        [new("Nmin", Result.MinimumStages), new("Rmin", Result.MinimumReflux), new("R", Result.RefluxRatio), new("N", Result.TheoreticalStages),
         new("Feed stage", Result.FeedStageFromTop), new("Condenser [kW]", Result.CondenserDutyKW), new("Reboiler [kW]", Result.ReboilerDutyKW)];
}

/// <summary>McCabe–Thiele binary result.</summary>
/// <param name="Stages">Theoretical stages including the partial reboiler (fractional last stage).</param>
/// <param name="FeedStage">Optimal feed stage (from top).</param>
/// <param name="MinimumReflux">Minimum reflux ratio (pinch at the q-line).</param>
/// <param name="MinimumStages">Fenske minimum stages at total reflux.</param>
/// <param name="StepX">x-coordinates of the staircase vertices.</param>
/// <param name="StepY">y-coordinates of the staircase vertices.</param>
public sealed record McCabeThieleResult(double Stages, int FeedStage, double MinimumReflux, double MinimumStages, double[] StepX, double[] StepY);

/// <summary>Binary stage-by-stage (McCabe–Thiele) calculation with constant relative volatility and constant molar overflow.</summary>
public static class McCabeThiele
{
    /// <summary>Equilibrium y = αx/(1+(α−1)x).</summary>
    public static double EquilibriumY(double alpha, double x) => alpha * x / (1 + (alpha - 1) * x);
    /// <summary>Inverse equilibrium x = y/(α − (α−1)y).</summary>
    public static double EquilibriumX(double alpha, double y) => y / (alpha - (alpha - 1) * y);

    /// <summary>Step off stages from the top.</summary>
    /// <param name="alpha">Relative volatility.</param>
    /// <param name="xF">Feed light-component mole fraction.</param>
    /// <param name="xD">Distillate purity.</param>
    /// <param name="xB">Bottoms light-component mole fraction.</param>
    /// <param name="refluxRatio">Operating reflux L/D.</param>
    /// <param name="q">Feed quality (1 = saturated liquid, 0 = saturated vapour).</param>
    public static McCabeThieleResult Solve(double alpha, double xF, double xD, double xB, double refluxRatio, double q = 1)
    {
        // q-line / equilibrium intersection (pinch)
        double xp, yp;
        if (System.Math.Abs(q - 1) < 1e-9) { xp = xF; yp = EquilibriumY(alpha, xF); }
        else
        {
            double G(double x) => EquilibriumY(alpha, x) - (q / (q - 1) * x - xF / (q - 1));
            xp = Roots.Brent(G, 1e-12, 1 - 1e-12);
            yp = EquilibriumY(alpha, xp);
        }
        double rMin = (xD - yp) / (yp - xp);
        double nMin = System.Math.Log(xD / (1 - xD) * (1 - xB) / xB) / System.Math.Log(alpha);
        if (refluxRatio <= rMin) throw new ArgumentException($"Reflux ratio {refluxRatio:F3} is below the minimum {rMin:F3}.");

        double slope = refluxRatio / (refluxRatio + 1), icpt = xD / (refluxRatio + 1);
        // intersection of operating lines on the q-line
        double xi = System.Math.Abs(q - 1) < 1e-9 ? xF : (xF / (q - 1) + icpt) / (q / (q - 1) - slope);
        double yi = slope * xi + icpt;
        double sSlope = (yi - xB) / (xi - xB);
        var sx = new List<double> { xD }; var sy = new List<double> { xD };
        double xCur = xD, yCur = xD;
        int feedStage = 0; double stages = 0;
        for (int k = 1; k <= 500; k++)
        {
            double xNew = EquilibriumX(alpha, yCur);
            sx.Add(xNew); sy.Add(yCur);
            if (xNew <= xB)
            {
                stages = k - 1 + (xCur - xB) / (xCur - xNew);
                break;
            }
            bool rect = xNew > xi;
            if (!rect && feedStage == 0) feedStage = k;
            yCur = rect ? slope * xNew + icpt : xB + sSlope * (xNew - xB);
            xCur = xNew;
            sx.Add(xNew); sy.Add(yCur);
            stages = k;
        }
        if (feedStage == 0) feedStage = (int)System.Math.Ceiling(stages);
        return new McCabeThieleResult(stages, feedStage, rMin, nMin, [.. sx], [.. sy]);
    }
}
