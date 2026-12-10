namespace OilGas.Drilling;

/// <summary>API casing specification (ratings per API TR 5C3 / Bulletin 5C2, nominal).</summary>
public sealed record CasingSpec(string Name, double OdIn, double WeightLbPerFt, string Grade, double IdIn, double BurstPsi, double CollapsePsi, double BodyYieldKlbf);

/// <summary>Small built-in catalogue of common API casing sizes/grades.</summary>
public static class CasingCatalog
{
    /// <summary>All catalogue entries.</summary>
    public static IReadOnlyList<CasingSpec> All { get; } =
    [
        new("20in 94# K-55", 20, 94, "K-55", 19.124, 2110, 520, 1480),
        new("13-3/8in 54.5# K-55", 13.375, 54.5, "K-55", 12.615, 2730, 1130, 853),
        new("13-3/8in 68# K-55", 13.375, 68, "K-55", 12.415, 3450, 1950, 1069),
        new("13-3/8in 72# N-80", 13.375, 72, "N-80", 12.347, 5380, 2670, 1661),
        new("9-5/8in 40# N-80", 9.625, 40, "N-80", 8.835, 5750, 3090, 916),
        new("9-5/8in 47# N-80", 9.625, 47, "N-80", 8.681, 6870, 4750, 1086),
        new("9-5/8in 47# P-110", 9.625, 47, "P-110", 8.681, 9440, 5310, 1493),
        new("9-5/8in 53.5# P-110", 9.625, 53.5, "P-110", 8.535, 10900, 7950, 1710),
        new("7in 26# N-80", 7, 26, "N-80", 6.276, 7240, 5410, 604),
        new("7in 29# P-110", 7, 29, "P-110", 6.184, 11220, 8530, 929),
        new("7in 32# P-110", 7, 32, "P-110", 6.094, 12460, 10780, 1025),
        new("5-1/2in 17# N-80", 5.5, 17, "N-80", 4.892, 7740, 6290, 397),
        new("5-1/2in 20# P-110", 5.5, 20, "P-110", 4.778, 12640, 11100, 641),
    ];

    /// <summary>Entries with the given OD (in).</summary>
    public static IEnumerable<CasingSpec> ByOd(double odIn) => All.Where(c => Math.Abs(c.OdIn - odIn) < 1e-3);
}

/// <summary>Design factors for casing design (typical operator values).</summary>
public sealed record DesignFactors(double Burst = 1.1, double Collapse = 1.125, double Tension = 1.6);

/// <summary>Load case definition for a casing string.</summary>
/// <param name="SetDepthTvdFt">Casing shoe TVD, ft.</param>
/// <param name="MudWeightPpg">Mud weight in which the casing is run (collapse external load), ppg.</param>
/// <param name="FracGradientAtShoePpg">Fracture gradient at the shoe (burst injection pressure), EMW ppg.</param>
/// <param name="NextHolePorePressurePpg">Maximum pore pressure in the next hole section, EMW ppg.</param>
/// <param name="NextHoleTdTvdFt">TVD of the next section's TD, ft.</param>
/// <param name="GasGradientPsiPerFt">Gas gradient for the gas-to-surface burst scenario.</param>
/// <param name="BackupGradientPsiPerFt">External backup (normal pore) gradient for burst.</param>
/// <param name="EvacuationFraction">Internal evacuation fraction for collapse (1 = full evacuation).</param>
/// <param name="OverpullKlbf">Overpull margin added to tension load.</param>
public sealed record CasingLoadCase(double SetDepthTvdFt, double MudWeightPpg, double FracGradientAtShoePpg, double NextHolePorePressurePpg,
    double NextHoleTdTvdFt, double GasGradientPsiPerFt = 0.1, double BackupGradientPsiPerFt = 0.465, double EvacuationFraction = 1.0,
    double OverpullKlbf = 100);

/// <summary>Casing design load lines and safety factors.</summary>
public sealed record CasingDesignResult(CasingSpec Casing, double[] TvdFt, double[] BurstLoadPsi, double[] CollapseLoadPsi, double[] TensionLoadKlbf,
    double MinBurstSafetyFactor, double MinCollapseSafetyFactor, double MinTensionSafetyFactor, DesignFactors Factors)
{
    /// <summary>True when all minimum safety factors meet the design factors.</summary>
    public bool Pass => MinBurstSafetyFactor >= Factors.Burst && MinCollapseSafetyFactor >= Factors.Collapse && MinTensionSafetyFactor >= Factors.Tension;
}

/// <summary>Pore/fracture gradient profile with derived mud weight window.</summary>
public sealed record PressureWindowPoint(double TvdFt, double PorePpg, double FracPpg, double MinMudWeightPpg, double MaxMudWeightPpg);

/// <summary>Selected casing seat.</summary>
public readonly record struct CasingSeat(double ShoeTvdFt, double MudWeightPpg, double FracAtShoePpg, double KickTolerancePpg);

/// <summary>
/// Well design: uniaxial casing design (burst – gas to surface with injection at shoe, collapse – full/partial evacuation,
/// tension – buoyed weight + overpull) after Rabia / Bourgoyne ch. 7; pore/frac window; bottom-up casing seat selection; kick tolerance.
/// </summary>
public static class CasingDesign
{
    /// <summary>Evaluate a single-grade casing string against a load case.</summary>
    public static CasingDesignResult Evaluate(CasingSpec casing, CasingLoadCase lc, DesignFactors? factors = null, int points = 51)
    {
        factors ??= new DesignFactors();
        double shoe = lc.SetDepthTvdFt;
        var z = new double[points]; var burst = new double[points]; var col = new double[points]; var ten = new double[points];
        double pInj = 0.052 * lc.FracGradientAtShoePpg * shoe;
        double pSurf = Math.Min(pInj - lc.GasGradientPsiPerFt * shoe,
            0.052 * lc.NextHolePorePressurePpg * lc.NextHoleTdTvdFt - lc.GasGradientPsiPerFt * lc.NextHoleTdTvdFt);
        pSurf = Math.Max(pSurf, 0);
        double bf = Buoyancy.Factor(lc.MudWeightPpg);
        double minB = double.MaxValue, minC = double.MaxValue, minT = double.MaxValue;
        for (int i = 0; i < points; i++)
        {
            double d = shoe * i / (points - 1);
            z[i] = d;
            double pin = Math.Min(pSurf + lc.GasGradientPsiPerFt * d, pInj);
            burst[i] = Math.Max(0, pin - lc.BackupGradientPsiPerFt * d);
            double ext = 0.052 * lc.MudWeightPpg * d;
            double internalP = (1 - lc.EvacuationFraction) * ext;
            col[i] = Math.Max(0, ext - internalP);
            ten[i] = casing.WeightLbPerFt * bf * (shoe - d) / 1000 + lc.OverpullKlbf;
            if (burst[i] > 0) minB = Math.Min(minB, casing.BurstPsi / burst[i]);
            if (col[i] > 0) minC = Math.Min(minC, casing.CollapsePsi / col[i]);
            minT = Math.Min(minT, casing.BodyYieldKlbf / ten[i]);
        }
        return new CasingDesignResult(casing, z, burst, col, ten, minB, minC, minT, factors);
    }

    /// <summary>Lightest catalogue casing of the given OD that passes all design factors (null if none).</summary>
    public static CasingDesignResult? SelectLightest(double odIn, CasingLoadCase lc, DesignFactors? factors = null, IEnumerable<CasingSpec>? catalog = null)
    {
        CasingDesignResult? best = null;
        foreach (var c in (catalog ?? CasingCatalog.All).Where(c => Math.Abs(c.OdIn - odIn) < 1e-3).OrderBy(c => c.WeightLbPerFt).ThenBy(c => c.BurstPsi))
        {
            var r = Evaluate(c, lc, factors);
            if (r.Pass) { best = r; break; }
        }
        return best;
    }

    /// <summary>Mud weight window from pore/frac gradients with trip margin and kick (safety) margin.</summary>
    public static PressureWindowPoint[] MudWindow(ReadOnlySpan<double> tvdFt, ReadOnlySpan<double> porePpg, ReadOnlySpan<double> fracPpg,
        double tripMarginPpg = 0.3, double kickMarginPpg = 0.5)
    {
        var r = new PressureWindowPoint[tvdFt.Length];
        for (int i = 0; i < r.Length; i++)
            r[i] = new PressureWindowPoint(tvdFt[i], porePpg[i], fracPpg[i], porePpg[i] + tripMarginPpg, fracPpg[i] - kickMarginPpg);
        return r;
    }

    /// <summary>Kick tolerance (simplified, kick intensity form): KT = (FG_shoe − MW)·TVD_shoe/TVD_TD, ppg.</summary>
    public static double KickTolerance(double fracAtShoePpg, double mudWeightPpg, double shoeTvdFt, double tdTvdFt) =>
        (fracAtShoePpg - mudWeightPpg) * shoeTvdFt / tdTvdFt;

    /// <summary>
    /// Bottom-up casing seat selection: starting at TD with MW = pore + trip margin, move up until (frac − kick margin) no longer
    /// supports the required MW, requiring also a minimum kick tolerance. Returns shoes from deepest to shallowest.
    /// </summary>
    public static CasingSeat[] SelectSeats(ReadOnlySpan<double> tvdFt, ReadOnlySpan<double> porePpg, ReadOnlySpan<double> fracPpg,
        double tripMarginPpg = 0.3, double kickMarginPpg = 0.5, double minKickTolerancePpg = 0.5, double surfaceCasingMinTvdFt = 1000)
    {
        var seats = new List<CasingSeat>();
        int bottom = tvdFt.Length - 1;
        while (bottom > 0)
        {
            double mw = 0, minFrac = double.MaxValue;
            int shoe = bottom;
            double mwAtShoe = porePpg[bottom] + tripMarginPpg;
            for (int i = bottom; i >= 0; i--)
            {
                mw = Math.Max(mw, porePpg[i] + tripMarginPpg);
                minFrac = Math.Min(minFrac, fracPpg[i]);
                if (minFrac - kickMarginPpg < mw) break; // open hole can no longer hold the required mud weight
                if (i < bottom && KickTolerance(fracPpg[i], mw, tvdFt[i], tvdFt[bottom]) >= minKickTolerancePpg) { shoe = i; mwAtShoe = mw; }
            }
            if (shoe == bottom) break; // no feasible seat above (window closed)
            if (shoe == 0 || tvdFt[shoe] < surfaceCasingMinTvdFt)
            {
                int k = 0;
                while (k < bottom && tvdFt[k] < surfaceCasingMinTvdFt) k++;
                if (k >= bottom) break; // previous seat already satisfies the surface casing requirement
                seats.Add(new CasingSeat(tvdFt[k], mwAtShoe, fracPpg[k], KickTolerance(fracPpg[k], mwAtShoe, tvdFt[k], tvdFt[bottom])));
                break;
            }
            seats.Add(new CasingSeat(tvdFt[shoe], mwAtShoe, fracPpg[shoe], KickTolerance(fracPpg[shoe], mwAtShoe, tvdFt[shoe], tvdFt[bottom])));
            bottom = shoe;
        }
        return seats.ToArray();
    }
}

/// <summary>Kill sheet inputs (Wait &amp; Weight / Driller's method).</summary>
public sealed record KillSheetInput(
    double TvdFt, double MdFt, double OriginalMudWeightPpg, double SidppPsi, double SicpPsi,
    double SlowCirculatingRatePressurePsi, double PumpOutputBblPerStroke, double DrillStringVolumeBbl, double AnnulusVolumeBbl,
    double PitGainBbl = 0, double AnnularCapacityAtBottomBblPerFt = 0.0459, double ShoeTvdFt = 0, double LeakOffEmwPpg = 0,
    double SafetyMarginPpg = 0);

/// <summary>A step in the drill pipe pressure schedule.</summary>
public readonly record struct PumpScheduleStep(double Strokes, double DrillPipePressurePsi);

/// <summary>Kill sheet results.</summary>
public sealed record KillSheet(double KillMudWeightPpg, double InitialCirculatingPressurePsi, double FinalCirculatingPressurePsi,
    double StrokesToBit, double StrokesBitToSurface, PumpScheduleStep[] Schedule, double InfluxHeightFt, double InfluxGradientPsiPerFt,
    string InfluxType, double MaaspPsi, double MaaspKillMudPsi);

/// <summary>Well control kill sheet (IADC / IWCF style, Wait &amp; Weight method).</summary>
public static class WellControl
{
    /// <summary>Compute kill mud weight, ICP, FCP, pump schedule, influx type and MAASP.</summary>
    public static KillSheet Compute(KillSheetInput k, int scheduleSteps = 10)
    {
        double kmw = k.OriginalMudWeightPpg + k.SidppPsi / (0.052 * k.TvdFt) + k.SafetyMarginPpg;
        double icp = k.SlowCirculatingRatePressurePsi + k.SidppPsi;
        double fcp = k.SlowCirculatingRatePressurePsi * kmw / k.OriginalMudWeightPpg;
        double stb = k.DrillStringVolumeBbl / k.PumpOutputBblPerStroke;
        double bts = k.AnnulusVolumeBbl / k.PumpOutputBblPerStroke;
        var sched = new PumpScheduleStep[scheduleSteps + 1];
        for (int i = 0; i <= scheduleSteps; i++)
        {
            double f = (double)i / scheduleSteps;
            sched[i] = new PumpScheduleStep(f * stb, icp + f * (fcp - icp));
        }
        double h = k.AnnularCapacityAtBottomBblPerFt > 0 ? k.PitGainBbl / k.AnnularCapacityAtBottomBblPerFt : 0;
        double grad = h > 0 ? 0.052 * k.OriginalMudWeightPpg - (k.SicpPsi - k.SidppPsi) / h : double.NaN;
        string type = double.IsNaN(grad) ? "Unknown" : grad < 0.25 ? "Gas" : grad < 0.35 ? "Oil / gas mixture" : "Salt water";
        double maasp = k.ShoeTvdFt > 0 && k.LeakOffEmwPpg > 0 ? (k.LeakOffEmwPpg - k.OriginalMudWeightPpg) * 0.052 * k.ShoeTvdFt : double.NaN;
        double maaspK = k.ShoeTvdFt > 0 && k.LeakOffEmwPpg > 0 ? (k.LeakOffEmwPpg - kmw) * 0.052 * k.ShoeTvdFt : double.NaN;
        return new KillSheet(kmw, icp, fcp, stb, bts, sched, h, grad, type, maasp, maaspK);
    }

    /// <summary>Formation pressure from SIDPP: Pf = SIDPP + 0.052·MW·TVD, psi.</summary>
    public static double FormationPressure(double sidppPsi, double mudWeightPpg, double tvdFt) => sidppPsi + 0.052 * mudWeightPpg * tvdFt;
}
