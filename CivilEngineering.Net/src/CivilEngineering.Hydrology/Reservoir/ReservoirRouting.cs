namespace CivilEngineering.Hydrology.Reservoir;

/// <summary>
/// Elevation–storage–discharge relation of a reservoir or detention pond. Arrays must be the same length and sorted by
/// increasing elevation, with storage and outflow non-decreasing.
/// </summary>
/// <param name="Elevations">Water surface elevations, m.</param>
/// <param name="Storages">Storage volume at each elevation, m³.</param>
/// <param name="Outflows">Outflow at each elevation, m³/s.</param>
public sealed record ReservoirRating(double[] Elevations, double[] Storages, double[] Outflows)
{
    /// <summary>
    /// Builds a rating from a stage–area table (storage by the average-end-area rule) and an uncontrolled ogee / broad-crested
    /// spillway Q = C·L·H^1.5 (C ≈ 1.7 broad-crested, ≈ 2.1 ogee, SI) plus an optional low-level orifice
    /// Q = C_d·A·√(2g(h − h_c)) with h measured to the orifice centre.
    /// </summary>
    /// <param name="elevations">Stage table elevations, m (increasing).</param>
    /// <param name="surfaceAreas">Water surface area at each elevation, m².</param>
    /// <param name="spillwayCrest">Spillway crest elevation, m.</param>
    /// <param name="spillwayLength">Effective crest length L, m.</param>
    /// <param name="weirCoefficient">Weir coefficient C (SI, m^0.5/s).</param>
    /// <param name="orificeArea">Optional outlet area, m² (0 = none).</param>
    /// <param name="orificeCentre">Elevation of the orifice centre, m.</param>
    /// <param name="orificeCoefficient">Orifice discharge coefficient C_d.</param>
    public static ReservoirRating FromStageArea(IReadOnlyList<double> elevations, IReadOnlyList<double> surfaceAreas,
        double spillwayCrest, double spillwayLength, double weirCoefficient = 1.7,
        double orificeArea = 0, double orificeCentre = 0, double orificeCoefficient = 0.6)
    {
        ArgumentNullException.ThrowIfNull(elevations);
        ArgumentNullException.ThrowIfNull(surfaceAreas);
        int n = elevations.Count;
        if (n < 2 || surfaceAreas.Count != n) throw new ArgumentException("Need at least two stages with matching areas.", nameof(surfaceAreas));
        var e = elevations.ToArray();
        var s = new double[n];
        var q = new double[n];
        for (int i = 0; i < n; i++)
        {
            if (i > 0)
            {
                if (!(e[i] > e[i - 1])) throw new ArgumentException("Elevations must increase.", nameof(elevations));
                s[i] = s[i - 1] + 0.5 * (surfaceAreas[i] + surfaceAreas[i - 1]) * (e[i] - e[i - 1]);
            }
            double head = e[i] - spillwayCrest;
            if (head > 0) q[i] += weirCoefficient * spillwayLength * Math.Pow(head, 1.5);
            if (orificeArea > 0 && e[i] > orificeCentre) q[i] += orificeCoefficient * orificeArea * Math.Sqrt(2 * 9.80665 * (e[i] - orificeCentre));
        }
        return new ReservoirRating(e, s, q);
    }

    internal void Validate()
    {
        int n = Elevations.Length;
        if (n < 2 || Storages.Length != n || Outflows.Length != n) throw new ArgumentException("Rating arrays must have equal length ≥ 2.");
        for (int i = 1; i < n; i++)
        {
            if (!(Elevations[i] > Elevations[i - 1])) throw new ArgumentException("Rating elevations must increase.");
            if (Storages[i] < Storages[i - 1] || Outflows[i] < Outflows[i - 1]) throw new ArgumentException("Storage and outflow must be non-decreasing with elevation.");
        }
    }
}

/// <summary>Results of level-pool routing.</summary>
/// <param name="TimeStepSeconds">Δt, s.</param>
/// <param name="Inflow">Inflow ordinates, m³/s.</param>
/// <param name="Outflow">Outflow ordinates, m³/s.</param>
/// <param name="Storage">Storage, m³.</param>
/// <param name="Elevation">Water level, m.</param>
public sealed record RoutingResult(double TimeStepSeconds, double[] Inflow, double[] Outflow, double[] Storage, double[] Elevation)
{
    /// <summary>Peak inflow, m³/s.</summary>
    public double PeakInflow => Inflow.Max();
    /// <summary>Peak outflow, m³/s.</summary>
    public double PeakOutflow => Outflow.Max();
    /// <summary>Peak attenuation 1 − Q_out,max / Q_in,max.</summary>
    public double Attenuation => PeakInflow > 0 ? 1 - PeakOutflow / PeakInflow : 0;
    /// <summary>Lag between inflow and outflow peaks, s.</summary>
    public double PeakLagSeconds => (Array.IndexOf(Outflow, PeakOutflow) - Array.IndexOf(Inflow, PeakInflow)) * TimeStepSeconds;
    /// <summary>Highest water level, m.</summary>
    public double MaxElevation => Elevation.Max();
    /// <summary>Times of the ordinates, s.</summary>
    public double[] Times => Enumerable.Range(0, Inflow.Length).Select(i => i * TimeStepSeconds).ToArray();
}

/// <summary>Level-pool reservoir routing.</summary>
public static class ReservoirRouting
{
    /// <summary>
    /// Modified Puls (storage-indication) method (Chow, Maidment &amp; Mays 1988, §8.2):
    /// 2S₂/Δt + O₂ = I₁ + I₂ + (2S₁/Δt − O₁), with O and S interpolated from the storage-indication curve built from the rating.
    /// </summary>
    /// <param name="rating">Elevation–storage–outflow table.</param>
    /// <param name="inflow">Inflow hydrograph ordinates at Δt spacing, m³/s.</param>
    /// <param name="timeStepSeconds">Δt, s.</param>
    /// <param name="initialElevation">Starting water level, m (defaults to the lowest rating elevation).</param>
    /// <exception cref="InvalidOperationException">The storage indication exceeds the rating table (extend the table).</exception>
    public static RoutingResult ModifiedPuls(ReservoirRating rating, IReadOnlyList<double> inflow, double timeStepSeconds, double? initialElevation = null)
    {
        ArgumentNullException.ThrowIfNull(rating);
        ArgumentNullException.ThrowIfNull(inflow);
        rating.Validate();
        if (!(timeStepSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(timeStepSeconds), "Time step must be positive.");
        if (inflow.Count < 2) throw new ArgumentException("Inflow needs at least two ordinates.", nameof(inflow));
        int m = rating.Elevations.Length;
        var indication = new double[m];
        for (int i = 0; i < m; i++) indication[i] = 2 * rating.Storages[i] / timeStepSeconds + rating.Outflows[i];
        for (int i = 1; i < m; i++)
            if (!(indication[i] > indication[i - 1])) throw new ArgumentException("Storage-indication must increase with elevation.", nameof(rating));

        int n = inflow.Count;
        var o = new double[n];
        var s = new double[n];
        var el = new double[n];
        el[0] = initialElevation ?? rating.Elevations[0];
        if (el[0] < rating.Elevations[0] || el[0] > rating.Elevations[^1]) throw new ArgumentOutOfRangeException(nameof(initialElevation), "Initial level is outside the rating table.");
        s[0] = Interp(rating.Elevations, rating.Storages, el[0]);
        o[0] = Interp(rating.Elevations, rating.Outflows, el[0]);
        var inArr = inflow.ToArray();
        for (int k = 1; k < n; k++)
        {
            double si = inArr[k - 1] + inArr[k] + (2 * s[k - 1] / timeStepSeconds - o[k - 1]);
            if (si > indication[^1] * (1 + 1e-12)) throw new InvalidOperationException($"Storage indication at step {k} exceeds the rating table; extend it to higher elevations.");
            si = Math.Max(si, indication[0]);
            el[k] = Interp(indication, rating.Elevations, si);
            o[k] = Interp(indication, rating.Outflows, si);
            s[k] = (si - o[k]) * timeStepSeconds / 2;
        }
        return new RoutingResult(timeStepSeconds, inArr, o, s, el);
    }

    private static double Interp(double[] xs, double[] ys, double x)
    {
        if (x <= xs[0]) return ys[0];
        if (x >= xs[^1]) return ys[^1];
        int i = Array.BinarySearch(xs, x);
        if (i >= 0) return ys[i];
        i = ~i;
        return ys[i - 1] + (x - xs[i - 1]) / (xs[i] - xs[i - 1]) * (ys[i] - ys[i - 1]);
    }
}
