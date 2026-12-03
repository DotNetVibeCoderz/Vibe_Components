namespace CivilEngineering.Transport.Railway;

/// <summary>Transition length criteria (m) and the governing value.</summary>
/// <param name="ByCantGradient">From the maximum cant gradient (length = cant × gradient ratio).</param>
/// <param name="ByCantRate">From the maximum rate of change of cant (mm/s).</param>
/// <param name="ByDeficiencyRate">From the maximum rate of change of cant deficiency (mm/s).</param>
public readonly record struct TransitionLengthCriteria(double ByCantGradient, double ByCantRate, double ByDeficiencyRate)
{
    /// <summary>Required (governing) transition length in metres.</summary>
    public double Required => Math.Max(ByCantGradient, Math.Max(ByCantRate, ByDeficiencyRate));
}

/// <summary>
/// Railway horizontal curve cant (superelevation) calculations (EN 13803-1 notation). Cant in mm,
/// speed in km/h, radius in m; <c>gauge</c> is the distance between rail centrelines in mm
/// (1500 for 1435 mm standard gauge, 1120 for Indonesia's 1067 mm Cape gauge).
/// </summary>
public static class RailwayCurve
{
    /// <summary>Rail-centre distance for standard gauge (mm).</summary>
    public const double StandardGauge = 1500;

    /// <summary>Rail-centre distance for 1067 mm Cape gauge (mm).</summary>
    public const double CapeGauge = 1120;

    /// <summary>Equilibrium cant E = G·v²/(g·R) in mm (≈ 11.8 V²/R for standard gauge).</summary>
    public static double EquilibriumCant(double speedKmh, double radius, double gauge = StandardGauge)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius));
        double v = speedKmh / 3.6;
        return gauge * v * v / (9.81 * radius);
    }

    /// <summary>Cant deficiency I = E − D for applied cant D (mm); negative values are cant excess.</summary>
    public static double CantDeficiency(double speedKmh, double radius, double appliedCant, double gauge = StandardGauge) =>
        EquilibriumCant(speedKmh, radius, gauge) - appliedCant;

    /// <summary>Maximum speed (km/h) for applied cant D and permissible deficiency I: V = 3.6·√((D + I)·g·R/G).</summary>
    public static double MaximumSpeed(double radius, double appliedCant, double permissibleDeficiency, double gauge = StandardGauge)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius));
        double c = appliedCant + permissibleDeficiency;
        if (c <= 0) return 0;
        return 3.6 * Math.Sqrt(c * 9.81 * radius / gauge);
    }

    /// <summary>Lateral unbalanced acceleration (m/s²) in the track plane: a = g·I/G.</summary>
    public static double UnbalancedAcceleration(double speedKmh, double radius, double appliedCant, double gauge = StandardGauge) =>
        9.81 * CantDeficiency(speedKmh, radius, appliedCant, gauge) / gauge;

    /// <summary>
    /// Transition (clothoid) length for a cant run-out: L ≥ D·n/1000 (cant gradient 1:n), L ≥ v·D/(dD/dt)_max,
    /// L ≥ v·I/(dI/dt)_max with v in m/s. Defaults follow EN 13803-1 normal limits
    /// (1:400 gradient ≈ 2.5 mm/m, 50 mm/s cant rate, 55 mm/s deficiency rate).
    /// </summary>
    public static TransitionLengthCriteria RequiredTransitionLength(double speedKmh, double appliedCant, double cantDeficiency, double cantGradientRatio = 400, double maxCantRate = 50, double maxDeficiencyRate = 55)
    {
        if (cantGradientRatio <= 0 || maxCantRate <= 0 || maxDeficiencyRate <= 0) throw new ArgumentOutOfRangeException(nameof(cantGradientRatio));
        double v = speedKmh / 3.6;
        return new TransitionLengthCriteria(
            Math.Abs(appliedCant) * cantGradientRatio / 1000.0,
            v * Math.Abs(appliedCant) / maxCantRate,
            v * Math.Max(0, cantDeficiency) / maxDeficiencyRate);
    }
}
