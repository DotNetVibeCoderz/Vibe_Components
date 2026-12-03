namespace CivilEngineering.Transport.Design;

/// <summary>Superelevation runoff and tangent runout lengths (m).</summary>
/// <param name="Runoff">Superelevation runoff L_r in metres.</param>
/// <param name="TangentRunout">Tangent runout L_t in metres.</param>
/// <param name="MaxRelativeGradient">Maximum relative gradient Δ used, in percent.</param>
/// <param name="AdjustmentFactor">Adjustment factor b_w for the number of lanes rotated.</param>
public readonly record struct SuperelevationTransition(double Runoff, double TangentRunout, double MaxRelativeGradient, double AdjustmentFactor);

/// <summary>
/// Highway geometric design criteria in metric units per AASHTO "A Policy on Geometric Design of
/// Highways and Streets" (Green Book), 7th ed. 2018, ch. 3. Design speeds are in km/h, distances in
/// metres, superelevation and side friction as decimals.
/// </summary>
public static class GeometricDesign
{
    private static readonly double[] FrictionSpeeds = [15, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130];
    private static readonly double[] FrictionValues = [0.40, 0.35, 0.28, 0.23, 0.19, 0.17, 0.15, 0.14, 0.13, 0.12, 0.11, 0.09, 0.08];
    private static readonly double[] PsdSpeeds = [30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130];
    private static readonly double[] PsdValues = [120, 140, 160, 180, 210, 245, 280, 320, 355, 395, 440];
    private static readonly double[] GradientSpeeds = [20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130];
    private static readonly double[] GradientValues = [0.80, 0.75, 0.70, 0.65, 0.60, 0.55, 0.50, 0.47, 0.44, 0.41, 0.38, 0.35];

    /// <summary>
    /// Stopping sight distance (AASHTO 2018 eq. 3-3): SSD = 0.278·V·t + V²/(254·(a/9.81 ± G)),
    /// t = 2.5 s brake reaction, a = 3.4 m/s², G grade (decimal, + upgrade).
    /// </summary>
    public static double StoppingSightDistance(double designSpeedKmh, double grade = 0, double reactionTime = 2.5, double deceleration = 3.4)
    {
        if (designSpeedKmh < 0) throw new ArgumentOutOfRangeException(nameof(designSpeedKmh));
        double denom = deceleration / 9.81 + grade;
        if (denom <= 0) throw new ArgumentOutOfRangeException(nameof(grade), "Downgrade too steep for the deceleration rate.");
        return 0.278 * designSpeedKmh * reactionTime + designSpeedKmh * designSpeedKmh / (254 * denom);
    }

    /// <summary>Passing sight distance for two-lane highways, AASHTO 2018 Table 3-4 (interpolated, 30–130 km/h).</summary>
    public static double PassingSightDistance(double designSpeedKmh) => Interpolate(PsdSpeeds, PsdValues, designSpeedKmh);

    /// <summary>Maximum side friction factor f_max, AASHTO 2018 Table 3-7 / Figure 3-6 (interpolated).</summary>
    public static double SideFrictionFactor(double designSpeedKmh) => Interpolate(FrictionSpeeds, FrictionValues, designSpeedKmh);

    /// <summary>Minimum radius R_min = V²/(127(e_max + f_max)) (AASHTO 2018 eq. 3-9).</summary>
    public static double MinimumRadius(double designSpeedKmh, double maxSuperelevation, double? sideFriction = null)
    {
        double f = sideFriction ?? SideFrictionFactor(designSpeedKmh);
        if (maxSuperelevation + f <= 0) throw new ArgumentOutOfRangeException(nameof(maxSuperelevation));
        return designSpeedKmh * designSpeedKmh / (127 * (maxSuperelevation + f));
    }

    /// <summary>Side friction demand f = V²/(127R) − e of the point-mass formula e + f = V²/127R.</summary>
    public static double SideFrictionDemand(double speedKmh, double radius, double superelevation)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius));
        return speedKmh * speedKmh / (127 * radius) - superelevation;
    }

    /// <summary>
    /// Design superelevation for a radius by the parabolic distribution of Bina Marga TPGJAK 1997
    /// (e = e_max(2R_min/R − (R_min/R)²)), which reaches e_max at R_min and tends to zero on flat curves.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Radius below the minimum radius.</exception>
    public static double DesignSuperelevation(double designSpeedKmh, double radius, double maxSuperelevation)
    {
        double rmin = MinimumRadius(designSpeedKmh, maxSuperelevation);
        if (radius < rmin - 1e-9) throw new ArgumentOutOfRangeException(nameof(radius), $"Radius {radius:F1} m is below R_min = {rmin:F1} m.");
        double q = rmin / radius;
        return maxSuperelevation * (2 * q - q * q);
    }

    /// <summary>
    /// Superelevation runoff L_r = (w·n₁)·e_d·b_w/Δ (AASHTO 2018 eq. 3-23) and tangent runout
    /// L_t = (e_NC/e_d)·L_r (eq. 3-24); Δ from Table 3-15, b_w from Table 3-16.
    /// </summary>
    /// <param name="designSpeedKmh">Design speed in km/h.</param>
    /// <param name="laneWidth">Width of one lane in metres.</param>
    /// <param name="lanesRotated">Number of lanes rotated n₁ (1–3.5 in steps of 0.5).</param>
    /// <param name="designSuperelevation">Design superelevation e_d (decimal).</param>
    /// <param name="normalCrossSlope">Normal cross slope e_NC (decimal, positive, e.g. 0.02).</param>
    public static SuperelevationTransition SuperelevationRunoff(double designSpeedKmh, double laneWidth, double lanesRotated, double designSuperelevation, double normalCrossSlope = 0.02)
    {
        if (!(laneWidth > 0)) throw new ArgumentOutOfRangeException(nameof(laneWidth));
        if (lanesRotated < 1) throw new ArgumentOutOfRangeException(nameof(lanesRotated));
        double delta = Interpolate(GradientSpeeds, GradientValues, designSpeedKmh); // percent
        double bw = lanesRotated switch
        {
            <= 1.0 => 1.0,
            <= 1.5 => 0.83,
            <= 2.0 => 0.75,
            <= 2.5 => 0.70,
            <= 3.0 => 0.67,
            _ => 0.64,
        };
        double lr = laneWidth * lanesRotated * Math.Abs(designSuperelevation) * 100 * bw / delta;
        double lt = designSuperelevation == 0 ? 0 : normalCrossSlope / Math.Abs(designSuperelevation) * lr;
        return new SuperelevationTransition(lr, lt, delta, bw);
    }

    /// <summary>
    /// Minimum spiral length L_s,min = max(√(24·p_min·R), 0.0214·V³/(R·C)) with p_min = 0.20 m and
    /// C = 1.2 m/s³ (AASHTO 2018 eqs. 3-28 and 3-29).
    /// </summary>
    public static double MinimumSpiralLength(double designSpeedKmh, double radius, double minShift = 0.20, double jerk = 1.2)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius));
        return Math.Max(Math.Sqrt(24 * minShift * radius), 0.0214 * Math.Pow(designSpeedKmh, 3) / (radius * jerk));
    }

    /// <summary>
    /// Minimum crest vertical curve length for sight distance S (m) and grade difference A (%),
    /// AASHTO 2018 eqs. 3-43/3-44 with driver eye 1.08 m and object 0.60 m:
    /// S &lt; L: L = A·S²/658; S &gt; L: L = 2S − 658/A.
    /// </summary>
    public static double CrestCurveLength(double gradeDifferencePercent, double sightDistance)
    {
        double a = Math.Abs(gradeDifferencePercent);
        if (a == 0) return 0;
        double l1 = a * sightDistance * sightDistance / 658.0;
        if (sightDistance < l1) return l1;
        return Math.Max(0, 2 * sightDistance - 658.0 / a);
    }

    /// <summary>
    /// Minimum sag vertical curve length (headlight sight distance, 0.6 m headlights, 1° beam),
    /// AASHTO 2018 eqs. 3-49/3-50: S &lt; L: L = A·S²/(120 + 3.5S); S &gt; L: L = 2S − (120 + 3.5S)/A.
    /// </summary>
    public static double SagCurveLength(double gradeDifferencePercent, double sightDistance)
    {
        double a = Math.Abs(gradeDifferencePercent);
        if (a == 0) return 0;
        double l1 = a * sightDistance * sightDistance / (120 + 3.5 * sightDistance);
        if (sightDistance < l1) return l1;
        return Math.Max(0, 2 * sightDistance - (120 + 3.5 * sightDistance) / a);
    }

    /// <summary>Design K value (m per %) for a crest curve: K = SSD²/658.</summary>
    public static double CrestK(double designSpeedKmh) { double s = StoppingSightDistance(designSpeedKmh); return s * s / 658.0; }

    /// <summary>Design K value (m per %) for a sag curve: K = SSD²/(120 + 3.5·SSD).</summary>
    public static double SagK(double designSpeedKmh) { double s = StoppingSightDistance(designSpeedKmh); return s * s / (120 + 3.5 * s); }

    internal static double Interpolate(double[] xs, double[] ys, double x)
    {
        if (double.IsNaN(x)) throw new ArgumentOutOfRangeException(nameof(x));
        if (x <= xs[0]) return ys[0];
        if (x >= xs[^1]) return ys[^1];
        int i = Array.BinarySearch(xs, x);
        if (i >= 0) return ys[i];
        i = ~i;
        double t = (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
        return ys[i - 1] + t * (ys[i] - ys[i - 1]);
    }
}
