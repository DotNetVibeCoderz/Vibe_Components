using OilGas.Numerics;

namespace OilGas.AssetManagement;

/// <summary>Risk level of the API 581 5×5 matrix.</summary>
public enum RiskLevel : byte { Low, Medium, MediumHigh, High }

/// <summary>Simplified API 580/581 risk matrix (POF category 1–5 × COF category A–E).</summary>
public static class RiskMatrix
{
    // rows: POF 1..5 ; cols: COF A..E
    private static readonly RiskLevel[,] Matrix =
    {
        { RiskLevel.Low, RiskLevel.Low, RiskLevel.Medium, RiskLevel.MediumHigh, RiskLevel.MediumHigh }, // 1
        { RiskLevel.Low, RiskLevel.Low, RiskLevel.Medium, RiskLevel.MediumHigh, RiskLevel.High },       // 2
        { RiskLevel.Low, RiskLevel.Medium, RiskLevel.MediumHigh, RiskLevel.MediumHigh, RiskLevel.High },// 3
        { RiskLevel.Low, RiskLevel.Medium, RiskLevel.MediumHigh, RiskLevel.High, RiskLevel.High },      // 4
        { RiskLevel.Medium, RiskLevel.MediumHigh, RiskLevel.High, RiskLevel.High, RiskLevel.High },     // 5
    };

    /// <summary>Risk level for a POF category (1–5) and COF category ('A'–'E').</summary>
    public static RiskLevel Evaluate(int pofCategory, char cofCategory)
    {
        if (pofCategory is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(pofCategory));
        int c = char.ToUpperInvariant(cofCategory) - 'A';
        if (c is < 0 or > 4) throw new ArgumentOutOfRangeException(nameof(cofCategory));
        return Matrix[pofCategory - 1, c];
    }

    /// <summary>
    /// API 581 POF category from failure probability per year (thresholds 3.06e-5 × 10ⁿ, i.e. generic failure
    /// frequency × damage factor 1, 10, 100, 1000).
    /// </summary>
    public static int PofCategory(double probabilityPerYear) => probabilityPerYear switch
    {
        <= 3.06e-5 => 1,
        <= 3.06e-4 => 2,
        <= 3.06e-3 => 3,
        <= 3.06e-2 => 4,
        _ => 5,
    };

    /// <summary>POF category from an API 581 damage factor (≤1, ≤10, ≤100, ≤1000, &gt;1000).</summary>
    public static int PofCategoryFromDamageFactor(double damageFactor) => damageFactor switch
    {
        <= 1 => 1, <= 10 => 2, <= 100 => 3, <= 1000 => 4, _ => 5,
    };

    /// <summary>COF category from consequence area (ft²): A ≤ 100, B ≤ 1 000, C ≤ 3 000, D ≤ 10 000, E &gt; 10 000.</summary>
    public static char CofCategoryFromArea(double areaFt2) => areaFt2 switch
    {
        <= 100 => 'A', <= 1000 => 'B', <= 3000 => 'C', <= 10000 => 'D', _ => 'E',
    };

    /// <summary>COF category from financial consequence (USD): A ≤ 10k, B ≤ 100k, C ≤ 1M, D ≤ 10M, E &gt; 10M.</summary>
    public static char CofCategoryFromCost(double usd) => usd switch
    {
        <= 10_000 => 'A', <= 100_000 => 'B', <= 1_000_000 => 'C', <= 10_000_000 => 'D', _ => 'E',
    };

    /// <summary>API 581 POF = gff_total × D_f × F_MS.</summary>
    public static double ProbabilityOfFailure(double damageFactor, double genericFailureFrequency = 3.06e-5, double managementFactor = 1) =>
        genericFailureFrequency * damageFactor * managementFactor;
}

/// <summary>RBI assessment result.</summary>
public sealed record RbiResult(int PofCategory, char CofCategory, RiskLevel Risk, double RiskValue, double RecommendedIntervalYears, string Rationale)
{
    public DateTime NextInspection(DateTime lastInspection) => lastInspection.AddDays(RecommendedIntervalYears * 365.25);
}

/// <summary>Simplified risk-based inspection planning (API 580/581).</summary>
public static class RbiAssessment
{
    /// <summary>Assess risk from probability of failure (per year) and financial consequence (USD).</summary>
    /// <param name="remainingLifeYears">Optional remaining life; the interval is capped at half of it (API 510/570).</param>
    public static RbiResult Assess(double pofPerYear, double consequenceUsd, double? remainingLifeYears = null, double maxIntervalYears = 10)
    {
        int pof = RiskMatrix.PofCategory(pofPerYear);
        char cof = RiskMatrix.CofCategoryFromCost(consequenceUsd);
        return Build(pof, cof, pofPerYear * consequenceUsd, remainingLifeYears, maxIntervalYears);
    }

    /// <summary>Assess risk from categories directly.</summary>
    public static RbiResult Assess(int pofCategory, char cofCategory, double? remainingLifeYears = null, double maxIntervalYears = 10) =>
        Build(pofCategory, char.ToUpperInvariant(cofCategory), double.NaN, remainingLifeYears, maxIntervalYears);

    private static RbiResult Build(int pof, char cof, double riskValue, double? rl, double maxInterval)
    {
        var risk = RiskMatrix.Evaluate(pof, cof);
        double interval = risk switch { RiskLevel.High => 1, RiskLevel.MediumHigh => 3, RiskLevel.Medium => 5, _ => maxInterval };
        interval = Math.Min(interval, maxInterval);
        string why = $"POF {pof} × COF {cof} → {risk}; base interval {interval:0.#} y";
        if (rl is { } r && r / 2 < interval)
        {
            interval = Math.Max(0, r / 2);
            why += $"; capped at half remaining life ({r:0.##} y)";
        }
        return new RbiResult(pof, cof, risk, riskValue, interval, why);
    }
}

/// <summary>A wall-thickness measurement (UT reading at a CML).</summary>
public sealed record ThicknessReading(DateTime Date, double Thickness);

/// <summary>Corrosion-rate and remaining-life result (API 510 / API 570 style).</summary>
public sealed record CorrosionResult(
    double ShortTermRate, double LongTermRate, double RegressionRate, double GoverningRate,
    double CurrentThickness, double RequiredThickness, double RemainingLifeYears,
    DateTime RetirementDate, double InspectionIntervalYears, DateTime NextInspectionDate);

/// <summary>Corrosion rates, remaining life and minimum required thickness.</summary>
public static class CorrosionAnalysis
{
    private const double DaysPerYear = 365.25;

    /// <summary>
    /// Evaluate thickness history: long-term rate (first → last), short-term rate (previous → last), least-squares
    /// rate, governing (max of ST/LT), remaining life = (t_actual − t_required)/rate and the next inspection at the
    /// lesser of half the remaining life and <paramref name="maxIntervalYears"/>. Units: thickness in any length
    /// unit, rates in that unit per year.
    /// </summary>
    public static CorrosionResult Evaluate(IReadOnlyList<ThicknessReading> readings, double requiredThickness, double maxIntervalYears = 10)
    {
        if (readings.Count < 2) throw new ArgumentException("At least two thickness readings are required.", nameof(readings));
        var r = readings.OrderBy(x => x.Date).ToArray();
        var first = r[0]; var prev = r[^2]; var last = r[^1];
        double Years(DateTime a, DateTime b) => (b - a).TotalDays / DaysPerYear;
        double lt = Years(first.Date, last.Date) > 0 ? (first.Thickness - last.Thickness) / Years(first.Date, last.Date) : 0;
        double st = Years(prev.Date, last.Date) > 0 ? (prev.Thickness - last.Thickness) / Years(prev.Date, last.Date) : 0;
        var x = new double[r.Length]; var y = new double[r.Length];
        for (int i = 0; i < r.Length; i++) { x[i] = Years(first.Date, r[i].Date); y[i] = r[i].Thickness; }
        double reg = r.Length >= 3 ? -Stats.LinearRegression(x, y).Slope : lt;
        double gov = Math.Max(Math.Max(st, lt), 0);
        double rl = gov > 0 ? Math.Max(0, (last.Thickness - requiredThickness) / gov) : double.PositiveInfinity;
        double interval = Math.Min(maxIntervalYears, double.IsInfinity(rl) ? maxIntervalYears : rl / 2);
        var retire = double.IsInfinity(rl) ? DateTime.MaxValue : last.Date.AddDays(Math.Min(rl * DaysPerYear, 3_000_000));
        return new CorrosionResult(st, lt, reg, gov, last.Thickness, requiredThickness, rl, retire, interval, last.Date.AddDays(interval * DaysPerYear));
    }

    /// <summary>ASME VIII Div.1 UG-27 circumferential stress: t = P·R / (S·E − 0.6·P) + CA.</summary>
    public static double RequiredThicknessShell(double pressure, double insideRadius, double allowableStress, double jointEfficiency = 1, double corrosionAllowance = 0) =>
        pressure * insideRadius / (allowableStress * jointEfficiency - 0.6 * pressure) + corrosionAllowance;

    /// <summary>ASME B31.3 pressure design thickness: t = P·D / (2(S·E·W + P·Y)).</summary>
    public static double RequiredThicknessPipe(double pressure, double outsideDiameter, double allowableStress, double jointEfficiency = 1, double y = 0.4, double weldStrengthFactor = 1) =>
        pressure * outsideDiameter / (2 * (allowableStress * jointEfficiency * weldStrengthFactor + pressure * y));
}
