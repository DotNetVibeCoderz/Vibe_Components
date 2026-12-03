namespace CivilEngineering.Hydrology.Rainfall;

/// <summary>Empirical IDF formula types (Sosrodarsono &amp; Takeda 1977; SNI 2415:2016).</summary>
public enum IdfFormulaType
{
    /// <summary>Talbot: I = a / (t + b).</summary>
    Talbot,
    /// <summary>Sherman: I = a / tⁿ.</summary>
    Sherman,
    /// <summary>Ishiguro: I = a / (√t + b).</summary>
    Ishiguro,
}

/// <summary>A fitted IDF formula with intensity I in mm/h and duration t in minutes.</summary>
/// <param name="Type">Formula type.</param>
/// <param name="A">Coefficient a.</param>
/// <param name="B">Coefficient b (Talbot, Ishiguro); 0 for Sherman.</param>
/// <param name="N">Exponent n (Sherman); 0 otherwise.</param>
/// <param name="RootMeanSquareError">RMS deviation from the fitted data, mm/h.</param>
public sealed record IdfFormula(IdfFormulaType Type, double A, double B, double N, double RootMeanSquareError)
{
    /// <summary>Intensity (mm/h) for a duration in minutes.</summary>
    public double Intensity(double durationMinutes)
    {
        if (!(durationMinutes > 0)) throw new ArgumentOutOfRangeException(nameof(durationMinutes), "Duration must be positive.");
        return Type switch
        {
            IdfFormulaType.Talbot => A / (durationMinutes + B),
            IdfFormulaType.Sherman => A / Math.Pow(durationMinutes, N),
            _ => A / (Math.Sqrt(durationMinutes) + B),
        };
    }

    /// <inheritdoc />
    public override string ToString() => Type switch
    {
        IdfFormulaType.Talbot => $"I = {A:0.###} / (t + {B:0.###})",
        IdfFormulaType.Sherman => $"I = {A:0.###} / t^{N:0.####}",
        _ => $"I = {A:0.###} / (√t + {B:0.###})",
    };
}

/// <summary>An intensity–duration–frequency table.</summary>
/// <param name="DurationsMinutes">Durations, minutes (rows).</param>
/// <param name="ReturnPeriods">Return periods, years (columns).</param>
/// <param name="Intensities">Intensity mm/h, [duration index, return period index].</param>
public sealed record IdfTable(double[] DurationsMinutes, double[] ReturnPeriods, double[,] Intensities)
{
    /// <summary>Intensity series (mm/h) for one return period, aligned with <see cref="DurationsMinutes"/>.</summary>
    public double[] Curve(int returnPeriodIndex)
    {
        var r = new double[DurationsMinutes.Length];
        for (int i = 0; i < r.Length; i++) r[i] = Intensities[i, returnPeriodIndex];
        return r;
    }
}

/// <summary>One block of a design hyetograph.</summary>
/// <param name="StartMinutes">Block start time, minutes.</param>
/// <param name="DepthMm">Rainfall depth in the block, mm.</param>
/// <param name="IntensityMmPerHour">Average intensity in the block, mm/h.</param>
public sealed record HyetographBlock(double StartMinutes, double DepthMm, double IntensityMmPerHour);

/// <summary>Intensity–duration–frequency relations.</summary>
public static class Idf
{
    /// <summary>
    /// Mononobe intensity I = (R₂₄/24)·(24/t)^(2/3) in mm/h (Sosrodarsono &amp; Takeda 1977; SNI 2415:2016), for daily design
    /// rainfall R₂₄ (mm) and duration t (hours). Used in Indonesia where only daily gauges are available.
    /// </summary>
    public static double Mononobe(double r24Mm, double durationHours)
    {
        if (r24Mm < 0) throw new ArgumentOutOfRangeException(nameof(r24Mm), "Rainfall must be non-negative.");
        if (!(durationHours > 0)) throw new ArgumentOutOfRangeException(nameof(durationHours), "Duration must be positive.");
        return r24Mm / 24.0 * Math.Pow(24.0 / durationHours, 2.0 / 3.0);
    }

    /// <summary>Standard durations used for IDF tables: 5, 10, 15, 20, 30, 45, 60, 120, 180, 360, 720, 1440 minutes.</summary>
    public static IReadOnlyList<double> StandardDurationsMinutes { get; } = [5, 10, 15, 20, 30, 45, 60, 120, 180, 360, 720, 1440];

    /// <summary>IDF table from design daily rainfall per return period using Mononobe.</summary>
    /// <param name="designValues">Design daily rainfall per return period (e.g. from <see cref="FrequencyAnalysis"/>).</param>
    /// <param name="durationsMinutes">Durations, minutes (default <see cref="StandardDurationsMinutes"/>).</param>
    public static IdfTable MononobeTable(IReadOnlyList<DesignValue> designValues, IReadOnlyList<double>? durationsMinutes = null)
    {
        ArgumentNullException.ThrowIfNull(designValues);
        var d = (durationsMinutes ?? StandardDurationsMinutes).ToArray();
        var t = designValues.Select(v => v.ReturnPeriod).ToArray();
        var i = new double[d.Length, t.Length];
        for (int a = 0; a < d.Length; a++)
            for (int b = 0; b < t.Length; b++)
                i[a, b] = Mononobe(designValues[b].Value, d[a] / 60.0);
        return new IdfTable(d, t, i);
    }

    /// <summary>
    /// Least-squares fit of an IDF formula to (duration, intensity) pairs: Talbot and Ishiguro by the closed-form normal equations of
    /// Sosrodarsono &amp; Takeda (1977) (linear in a, b after multiplying out), Sherman by log–log regression.
    /// </summary>
    /// <param name="type">Formula.</param>
    /// <param name="durationsMinutes">Durations t, minutes.</param>
    /// <param name="intensities">Intensities I, mm/h.</param>
    public static IdfFormula Fit(IdfFormulaType type, IReadOnlyList<double> durationsMinutes, IReadOnlyList<double> intensities)
    {
        ArgumentNullException.ThrowIfNull(durationsMinutes);
        ArgumentNullException.ThrowIfNull(intensities);
        int n = durationsMinutes.Count;
        if (n != intensities.Count) throw new ArgumentException("Durations and intensities must have the same length.", nameof(intensities));
        if (n < 2) throw new ArgumentException("At least two points are required.", nameof(durationsMinutes));
        for (int k = 0; k < n; k++)
            if (!(durationsMinutes[k] > 0) || !(intensities[k] > 0)) throw new ArgumentException("Durations and intensities must be positive.", nameof(durationsMinutes));
        double a, b = 0, nn = 0;
        if (type == IdfFormulaType.Sherman)
        {
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            for (int k = 0; k < n; k++)
            {
                double x = Math.Log10(durationsMinutes[k]), y = Math.Log10(intensities[k]);
                sx += x; sy += y; sxx += x * x; sxy += x * y;
            }
            double slope = (n * sxy - sx * sy) / (n * sxx - sx * sx);
            nn = -slope;
            a = Math.Pow(10, (sy - slope * sx) / n);
        }
        else
        {
            // I·g(t) = a − b·I with g(t) = t (Talbot) or √t (Ishiguro): least squares on [I], [I²], [I·g], [I²·g].
            double si = 0, si2 = 0, sig = 0, si2g = 0;
            for (int k = 0; k < n; k++)
            {
                double i = intensities[k], g = type == IdfFormulaType.Talbot ? durationsMinutes[k] : Math.Sqrt(durationsMinutes[k]);
                si += i; si2 += i * i; sig += i * g; si2g += i * i * g;
            }
            double den = n * si2 - si * si;
            if (Math.Abs(den) < 1e-300) throw new ArgumentException("Intensities are all equal; the formula is undetermined.", nameof(intensities));
            a = (sig * si2 - si2g * si) / den;
            b = (si * sig - n * si2g) / den;
        }
        var f = new IdfFormula(type, a, b, nn, 0);
        double ss = 0;
        for (int k = 0; k < n; k++)
        {
            double e = f.Intensity(durationsMinutes[k]) - intensities[k];
            ss += e * e;
        }
        return f with { RootMeanSquareError = Math.Sqrt(ss / n) };
    }

    /// <summary>Fits Talbot, Sherman and Ishiguro and returns them ordered by RMS error (best first).</summary>
    public static IReadOnlyList<IdfFormula> FitAll(IReadOnlyList<double> durationsMinutes, IReadOnlyList<double> intensities) =>
        new[] { IdfFormulaType.Talbot, IdfFormulaType.Sherman, IdfFormulaType.Ishiguro }
            .Select(t => Fit(t, durationsMinutes, intensities)).OrderBy(f => f.RootMeanSquareError).ToArray();

    /// <summary>
    /// Alternating block design hyetograph (Chow et al. 1988, §14.4): incremental depths from the IDF curve for durations
    /// Δt, 2Δt, … are arranged with the largest block in the centre and the rest alternating right/left.
    /// </summary>
    /// <param name="intensityMmPerHour">IDF relation: duration (minutes) → intensity (mm/h).</param>
    /// <param name="totalDurationMinutes">Storm duration, minutes.</param>
    /// <param name="stepMinutes">Block length Δt, minutes.</param>
    public static IReadOnlyList<HyetographBlock> AlternatingBlock(Func<double, double> intensityMmPerHour, double totalDurationMinutes, double stepMinutes)
    {
        ArgumentNullException.ThrowIfNull(intensityMmPerHour);
        if (!(stepMinutes > 0) || !(totalDurationMinutes >= stepMinutes)) throw new ArgumentException("Need 0 < step ≤ total duration.", nameof(stepMinutes));
        int n = (int)Math.Round(totalDurationMinutes / stepMinutes);
        var inc = new double[n];
        double prev = 0;
        for (int k = 1; k <= n; k++)
        {
            double t = k * stepMinutes;
            double cum = intensityMmPerHour(t) * t / 60.0;
            inc[k - 1] = Math.Max(0, cum - prev);
            prev = cum;
        }
        var sorted = inc.OrderByDescending(v => v).ToArray();
        var arranged = new double[n];
        int centre = (n - 1) / 2;
        for (int k = 0; k < n; k++)
        {
            int offset = (k + 1) / 2;
            int pos = k % 2 == 1 ? centre + offset : centre - offset;
            if (pos < 0 || pos >= n) pos = k % 2 == 1 ? centre - offset : centre + offset;
            arranged[pos] = sorted[k];
        }
        var blocks = new HyetographBlock[n];
        for (int k = 0; k < n; k++) blocks[k] = new HyetographBlock(k * stepMinutes, arranged[k], arranged[k] * 60.0 / stepMinutes);
        return blocks;
    }

    /// <summary>
    /// Hourly distribution of a storm of <paramref name="stormHours"/> hours by Mononobe (Indonesian practice, T = 4–6 h):
    /// with I_t = (R/T)·(T/t)^(2/3) the cumulative depth to hour t is t·I_t = R·(t/T)^(1/3), so hour t receives the fraction
    /// (t/T)^(1/3) − ((t−1)/T)^(1/3). For T = 5: 58.5 %, 15.2 %, 10.7 %, 8.5 %, 7.2 %. Fractions sum to 1 (front-loaded).
    /// </summary>
    public static double[] MononobeHourlyFractions(int stormHours)
    {
        if (stormHours < 1) throw new ArgumentException("Storm duration must be at least one hour.", nameof(stormHours));
        var f = new double[stormHours];
        double prev = 0;
        for (int t = 1; t <= stormHours; t++)
        {
            double cum = Math.Pow((double)t / stormHours, 1.0 / 3.0);
            f[t - 1] = cum - prev;
            prev = cum;
        }
        return f;
    }
}
