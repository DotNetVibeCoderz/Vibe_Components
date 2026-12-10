using OilGas.Numerics;

namespace OilGas.Reservoir;

/// <summary>Probabilistic summary of a Monte Carlo result (oilfield convention: P90 low, P10 high).</summary>
public sealed record ProbabilisticResult(double P90, double P50, double P10, double Mean, double StdDev, double[] Samples)
{
    /// <summary>Build from samples.</summary>
    public static ProbabilisticResult FromSamples(double[] samples)
    {
        var (p90, p50, p10) = Stats.ProbabilisticRange(samples);
        return new ProbabilisticResult(p90, p50, p10, Stats.Mean(samples), Stats.StdDev(samples), samples);
    }
}

/// <summary>Uncertain volumetric inputs for Monte Carlo (each as a distribution).</summary>
/// <param name="AreaAcres">Drainage/closure area, acres.</param>
/// <param name="NetPayFt">Net pay thickness, ft.</param>
/// <param name="Porosity">Porosity fraction.</param>
/// <param name="WaterSaturation">Water saturation fraction.</param>
/// <param name="FormationVolumeFactor">Bo (rb/STB) for oil or Bg (rcf/scf) for gas.</param>
/// <param name="RecoveryFactor">Recovery factor fraction (optional).</param>
public sealed record VolumetricDistributions(Distribution AreaAcres, Distribution NetPayFt, Distribution Porosity, Distribution WaterSaturation,
    Distribution FormationVolumeFactor, Distribution? RecoveryFactor = null);

/// <summary>Monte Carlo volumetrics result: in-place and recoverable volumes.</summary>
public sealed record VolumetricMonteCarloResult(ProbabilisticResult InPlace, ProbabilisticResult? Recoverable, string Unit);

/// <summary>PRMS-style reserves categories derived from P90/P50/P10 recoverable volumes.</summary>
/// <param name="Proved1P">1P (Proved) = P90.</param>
/// <param name="ProvedPlusProbable2P">2P (Proved + Probable) = P50.</param>
/// <param name="ProvedProbablePossible3P">3P (Proved + Probable + Possible) = P10.</param>
public sealed record ReservesCategories(double Proved1P, double ProvedPlusProbable2P, double ProvedProbablePossible3P, string Unit)
{
    /// <summary>Probable increment (2P − 1P).</summary>
    public double Probable => ProvedPlusProbable2P - Proved1P;
    /// <summary>Possible increment (3P − 2P).</summary>
    public double Possible => ProvedProbablePossible3P - ProvedPlusProbable2P;

    /// <summary>Labelled rows (category, cumulative volume, incremental volume).</summary>
    public IReadOnlyList<(string Label, double Cumulative, double Incremental)> Rows =>
    [
        ("1P (Proved)", Proved1P, Proved1P),
        ("2P (Proved + Probable)", ProvedPlusProbable2P, Probable),
        ("3P (Proved + Probable + Possible)", ProvedProbablePossible3P, Possible),
    ];

    /// <summary>Equivalent contingent resources labels (1C/2C/3C) for undeveloped/sub-commercial projects.</summary>
    public IReadOnlyList<(string Label, double Volume)> ContingentLabels =>
        [("1C", Proved1P), ("2C", ProvedPlusProbable2P), ("3C", ProvedProbablePossible3P)];

    /// <summary>Create from a probabilistic recoverable volume.</summary>
    public static ReservesCategories FromProbabilistic(ProbabilisticResult recoverable, string unit) =>
        new(recoverable.P90, recoverable.P50, recoverable.P10, unit);
}

/// <summary>
/// Volumetric hydrocarbons in place: OOIP = 7758·A·h·φ·(1−Sw)/Bo (STB), OGIP = 43560·A·h·φ·(1−Sw)/Bg (scf),
/// deterministic and Monte Carlo (P90/P50/P10).
/// </summary>
public static class Volumetrics
{
    /// <summary>Barrels per acre-ft.</summary>
    public const double BblPerAcreFt = 7758.0;
    /// <summary>Cubic feet per acre-ft.</summary>
    public const double Ft3PerAcreFt = 43560.0;

    /// <summary>Original oil in place, STB.</summary>
    public static double Ooip(double areaAcres, double netPayFt, double porosity, double waterSaturation, double boRbPerStb) =>
        BblPerAcreFt * areaAcres * netPayFt * porosity * (1 - waterSaturation) / boRbPerStb;

    /// <summary>Original gas in place, scf (Bg in rcf/scf).</summary>
    public static double Ogip(double areaAcres, double netPayFt, double porosity, double waterSaturation, double bgRcfPerScf) =>
        Ft3PerAcreFt * areaAcres * netPayFt * porosity * (1 - waterSaturation) / bgRcfPerScf;

    /// <summary>Gas formation volume factor, rcf/scf: Bg = 0.02827·z·T/p (T °R, p psia).</summary>
    public static double GasFvf(double z, double temperatureF, double pressurePsia) => 0.02827 * z * (temperatureF + 459.67) / pressurePsia;

    /// <summary>Monte Carlo OOIP (STB) or OGIP (scf) with optional recovery factor.</summary>
    public static VolumetricMonteCarloResult MonteCarlo(VolumetricDistributions d, bool gas = false, int iterations = 20000, int seed = 12345)
    {
        var rng = new Random(seed);
        var inPlace = new double[iterations];
        var rec = d.RecoveryFactor is null ? null : new double[iterations];
        for (int i = 0; i < iterations; i++)
        {
            double a = d.AreaAcres.Sample(rng), h = d.NetPayFt.Sample(rng);
            double phi = Math.Clamp(d.Porosity.Sample(rng), 0, 1), sw = Math.Clamp(d.WaterSaturation.Sample(rng), 0, 1);
            double fvf = d.FormationVolumeFactor.Sample(rng);
            double v = gas ? Ogip(a, h, phi, sw, fvf) : Ooip(a, h, phi, sw, fvf);
            inPlace[i] = v;
            if (rec is not null) rec[i] = v * Math.Clamp(d.RecoveryFactor!.Sample(rng), 0, 1);
        }
        return new VolumetricMonteCarloResult(ProbabilisticResult.FromSamples(inPlace), rec is null ? null : ProbabilisticResult.FromSamples(rec),
            gas ? "scf" : "STB");
    }

    /// <summary>Reserves categories (1P/2P/3P) from recoverable P90/P50/P10.</summary>
    public static ReservesCategories Categorize(VolumetricMonteCarloResult result) =>
        ReservesCategories.FromProbabilistic(result.Recoverable ?? throw new InvalidOperationException("No recovery factor distribution supplied."), result.Unit);

    /// <summary>Typical recovery factor ranges by drive mechanism (fraction low/high).</summary>
    public static (double Low, double High) TypicalRecoveryFactor(string driveMechanism) => driveMechanism.ToLowerInvariant() switch
    {
        "solution gas" or "depletion" => (0.05, 0.30),
        "gas cap" => (0.20, 0.40),
        "water drive" => (0.35, 0.60),
        "gravity drainage" => (0.40, 0.80),
        "gas" or "gas depletion" => (0.70, 0.90),
        _ => (0.10, 0.50),
    };
}
