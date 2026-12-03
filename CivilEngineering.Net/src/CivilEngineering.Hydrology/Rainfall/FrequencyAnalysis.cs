namespace CivilEngineering.Hydrology.Rainfall;

/// <summary>Probability distributions for annual-maximum frequency analysis.</summary>
public enum FrequencyDistribution
{
    /// <summary>Normal (Gaussian).</summary>
    Normal,
    /// <summary>Two-parameter log-normal (moments of ln x).</summary>
    LogNormal,
    /// <summary>Gumbel / Extreme Value type I.</summary>
    Gumbel,
    /// <summary>Log-Pearson type III (moments of log₁₀ x, US WRC Bulletin 17B).</summary>
    LogPearsonIII,
}

/// <summary>How the Gumbel frequency factor is computed.</summary>
public enum GumbelMethod
{
    /// <summary>K = (Y_T − Y_n)/S_n with the reduced mean/std for the sample size n (SNI 2415:2016, common Indonesian practice).</summary>
    SampleSize,
    /// <summary>Method of moments for an infinite sample, K = −(√6/π)[0.5772 + ln ln(T/(T−1))] (Chow et al. 1988, eq. 12.3.6).</summary>
    Moments,
}

/// <summary>A design value for one return period.</summary>
/// <param name="ReturnPeriod">Return period T, years.</param>
/// <param name="Value">Design magnitude (same units as the data, e.g. mm/day).</param>
/// <param name="FrequencyFactor">Frequency factor K_T used in x_T = x̄ + K_T·s (in log space for the log distributions).</param>
public sealed record DesignValue(double ReturnPeriod, double Value, double FrequencyFactor);

/// <summary>An empirical plotting position.</summary>
/// <param name="Rank">Rank m (1 = largest).</param>
/// <param name="Value">Observed value.</param>
/// <param name="ExceedanceProbability">Weibull P = m/(n + 1).</param>
/// <param name="ReturnPeriod">Empirical return period (n + 1)/m, years.</param>
public sealed record PlottingPosition(int Rank, double Value, double ExceedanceProbability, double ReturnPeriod);

/// <summary>Result of fitting one distribution to annual maxima.</summary>
/// <param name="Distribution">Fitted distribution.</param>
/// <param name="Statistics">Statistics of the raw data.</param>
/// <param name="LogStatistics">Statistics of the transformed data (ln for log-normal, log₁₀ for LP III), else null.</param>
/// <param name="DesignValues">Design values for the requested return periods.</param>
/// <param name="KolmogorovSmirnovD">Smirnov–Kolmogorov statistic D_max between Weibull plotting positions and the fitted CDF.</param>
/// <param name="KolmogorovSmirnovCritical">Critical D at 5 % significance, 1.36/√n (asymptotic; slightly conservative for n &lt; 35).</param>
public sealed record FrequencyResult(
    FrequencyDistribution Distribution, SampleStatistics Statistics, SampleStatistics? LogStatistics,
    IReadOnlyList<DesignValue> DesignValues, double KolmogorovSmirnovD, double KolmogorovSmirnovCritical)
{
    internal Func<double, double> Quantile { get; init; } = _ => double.NaN;

    /// <summary>True when the fit passes the Smirnov–Kolmogorov test at 5 %.</summary>
    public bool PassesKolmogorovSmirnov => KolmogorovSmirnovD < KolmogorovSmirnovCritical;

    /// <summary>Design value for any return period T &gt; 1 year.</summary>
    public double ValueFor(double returnPeriod) => Quantile(1 - 1 / Distributions.CheckT(returnPeriod));
}

/// <summary>
/// Frequency analysis of annual maximum series (e.g. annual maximum daily rainfall, mm) for design return periods,
/// following SNI 2415:2016 (Tata cara perhitungan debit banjir rencana) and Chow, Maidment &amp; Mays (1988) ch. 12.
/// All distributions use x_T = x̄ + K_T·s.
/// </summary>
public static class FrequencyAnalysis
{
    /// <summary>Return periods customarily reported in Indonesian drainage studies: 2, 5, 10, 25, 50, 100 years.</summary>
    public static IReadOnlyList<double> StandardReturnPeriods { get; } = [2, 5, 10, 25, 50, 100];

    /// <summary>Normal distribution: K_T = z_(1−1/T).</summary>
    public static FrequencyResult Normal(IReadOnlyList<double> annualMaxima, IReadOnlyList<double>? returnPeriods = null)
    {
        var st = SampleStatistics.Of(annualMaxima);
        double Q(double p) => st.Mean + Distributions.NormalQuantile(p) * st.StandardDeviation;
        return Build(FrequencyDistribution.Normal, annualMaxima, st, null, returnPeriods, Q,
            t => Distributions.NormalQuantile(1 - 1 / t));
    }

    /// <summary>Two-parameter log-normal: ln x_T = μ_ln + z·σ_ln.</summary>
    /// <exception cref="ArgumentException">Any value ≤ 0.</exception>
    public static FrequencyResult LogNormal(IReadOnlyList<double> annualMaxima, IReadOnlyList<double>? returnPeriods = null)
    {
        var st = SampleStatistics.Of(annualMaxima);
        var ls = SampleStatistics.Of(Transform(annualMaxima, Math.Log));
        double Q(double p) => Math.Exp(ls.Mean + Distributions.NormalQuantile(p) * ls.StandardDeviation);
        return Build(FrequencyDistribution.LogNormal, annualMaxima, st, ls, returnPeriods, Q,
            t => Distributions.NormalQuantile(1 - 1 / t));
    }

    /// <summary>Gumbel (EV1) distribution.</summary>
    /// <param name="annualMaxima">Annual maximum series.</param>
    /// <param name="returnPeriods">Return periods (years); defaults to <see cref="StandardReturnPeriods"/>.</param>
    /// <param name="method">Frequency factor method.</param>
    public static FrequencyResult Gumbel(IReadOnlyList<double> annualMaxima, IReadOnlyList<double>? returnPeriods = null, GumbelMethod method = GumbelMethod.SampleSize)
    {
        var st = SampleStatistics.Of(annualMaxima);
        Func<double, double> k;
        if (method == GumbelMethod.SampleSize)
        {
            var (yn, sn) = Distributions.GumbelReducedMeanAndStd(st.Count);
            k = t => (Distributions.GumbelReducedVariate(t) - yn) / sn;
        }
        else k = Distributions.GumbelFrequencyFactor;
        double Q(double p) => st.Mean + k(1 / (1 - p)) * st.StandardDeviation;
        return Build(FrequencyDistribution.Gumbel, annualMaxima, st, null, returnPeriods, Q, k);
    }

    /// <summary>
    /// Log-Pearson type III with the sample skew of log₁₀ x and Wilson–Hilferty frequency factors
    /// (<see cref="Distributions.PearsonIIIFrequencyFactor"/>).
    /// </summary>
    /// <exception cref="ArgumentException">Any value ≤ 0, or fewer than three values.</exception>
    public static FrequencyResult LogPearsonIII(IReadOnlyList<double> annualMaxima, IReadOnlyList<double>? returnPeriods = null)
    {
        var st = SampleStatistics.Of(annualMaxima);
        if (st.Count < 3) throw new ArgumentException("Log-Pearson III needs at least three values to estimate skew.", nameof(annualMaxima));
        var ls = SampleStatistics.Of(Transform(annualMaxima, Math.Log10));
        double K(double t) => Distributions.PearsonIIIFrequencyFactor(ls.Skewness, t);
        double Q(double p) => Math.Pow(10, ls.Mean + K(1 / (1 - p)) * ls.StandardDeviation);
        return Build(FrequencyDistribution.LogPearsonIII, annualMaxima, st, ls, returnPeriods, Q, K);
    }

    /// <summary>Fits all four distributions, ordered by increasing Kolmogorov–Smirnov D (best fit first).</summary>
    public static IReadOnlyList<FrequencyResult> FitAll(IReadOnlyList<double> annualMaxima, IReadOnlyList<double>? returnPeriods = null) =>
        new[]
        {
            Normal(annualMaxima, returnPeriods),
            LogNormal(annualMaxima, returnPeriods),
            Gumbel(annualMaxima, returnPeriods),
            LogPearsonIII(annualMaxima, returnPeriods),
        }.OrderBy(r => r.KolmogorovSmirnovD).ToArray();

    /// <summary>Weibull plotting positions of the data, largest first (for probability-paper charts).</summary>
    public static IReadOnlyList<PlottingPosition> PlottingPositions(IReadOnlyList<double> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var sorted = data.OrderByDescending(v => v).ToArray();
        int n = sorted.Length;
        var r = new PlottingPosition[n];
        for (int m = 1; m <= n; m++) r[m - 1] = new PlottingPosition(m, sorted[m - 1], m / (n + 1.0), (n + 1.0) / m);
        return r;
    }

    private static double[] Transform(IReadOnlyList<double> x, Func<double, double> f)
    {
        var r = new double[x.Count];
        for (int i = 0; i < r.Length; i++)
        {
            if (!(x[i] > 0)) throw new ArgumentException("Log-transformed distributions require strictly positive values.", nameof(x));
            r[i] = f(x[i]);
        }
        return r;
    }

    private static FrequencyResult Build(FrequencyDistribution dist, IReadOnlyList<double> data, SampleStatistics st, SampleStatistics? ls,
        IReadOnlyList<double>? returnPeriods, Func<double, double> quantile, Func<double, double> factor)
    {
        var ts = returnPeriods ?? StandardReturnPeriods;
        var values = new DesignValue[ts.Count];
        for (int i = 0; i < ts.Count; i++)
        {
            double t = Distributions.CheckT(ts[i]);
            values[i] = new DesignValue(t, quantile(1 - 1 / t), factor(t));
        }
        // Smirnov–Kolmogorov: compare Weibull non-exceedance with the fitted CDF (CDF found by bisection on the quantile).
        var sorted = data.OrderBy(v => v).ToArray();
        int n = sorted.Length;
        double dmax = 0;
        for (int i = 0; i < n; i++)
        {
            double pEmp = (i + 1.0) / (n + 1);
            double pFit = Cdf(quantile, sorted[i]);
            dmax = Math.Max(dmax, Math.Abs(pEmp - pFit));
        }
        return new FrequencyResult(dist, st, ls, values, dmax, 1.36 / Math.Sqrt(n)) { Quantile = quantile };
    }

    private static double Cdf(Func<double, double> quantile, double x)
    {
        double lo = 1e-9, hi = 1 - 1e-9;
        if (x <= quantile(lo)) return 0;
        if (x >= quantile(hi)) return 1;
        for (int i = 0; i < 80; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (quantile(mid) < x) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }
}
