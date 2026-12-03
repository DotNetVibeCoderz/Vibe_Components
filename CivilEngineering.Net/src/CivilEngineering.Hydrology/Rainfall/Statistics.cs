namespace CivilEngineering.Hydrology.Rainfall;

/// <summary>Sample moments of a data series (used for frequency analysis).</summary>
/// <param name="Count">Sample size n.</param>
/// <param name="Mean">Arithmetic mean.</param>
/// <param name="StandardDeviation">Sample standard deviation (n − 1 denominator).</param>
/// <param name="Skewness">Sample skewness coefficient Cs = n Σ(x − x̄)³ / ((n − 1)(n − 2) s³).</param>
/// <param name="Kurtosis">Sample excess-free kurtosis Ck = n² Σ(x − x̄)⁴ / ((n − 1)(n − 2)(n − 3) s⁴), as tabulated in SNI 2415:2016.</param>
/// <param name="CoefficientOfVariation">Cv = s / x̄.</param>
public sealed record SampleStatistics(int Count, double Mean, double StandardDeviation, double Skewness, double Kurtosis, double CoefficientOfVariation)
{
    /// <summary>Computes sample statistics (n ≥ 4 for skewness and kurtosis; otherwise they are 0).</summary>
    /// <exception cref="ArgumentException">Fewer than two values or non-finite values.</exception>
    public static SampleStatistics Of(IReadOnlyList<double> x)
    {
        ArgumentNullException.ThrowIfNull(x);
        int n = x.Count;
        if (n < 2) throw new ArgumentException("At least two values are required.", nameof(x));
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(x[i])) throw new ArgumentException($"Value at index {i} is not finite.", nameof(x));
            sum += x[i];
        }
        double mean = sum / n, m2 = 0, m3 = 0, m4 = 0;
        for (int i = 0; i < n; i++)
        {
            double d = x[i] - mean, d2 = d * d;
            m2 += d2; m3 += d2 * d; m4 += d2 * d2;
        }
        double s = Math.Sqrt(m2 / (n - 1));
        double cs = n > 2 && s > 0 ? n * m3 / ((n - 1.0) * (n - 2.0) * s * s * s) : 0;
        double ck = n > 3 && s > 0 ? (double)n * n * m4 / ((n - 1.0) * (n - 2.0) * (n - 3.0) * s * s * s * s) : 0;
        return new SampleStatistics(n, mean, s, cs, ck, mean != 0 ? s / mean : 0);
    }
}

/// <summary>Special functions used by the hydrological distributions.</summary>
public static class Distributions
{
    /// <summary>
    /// Standard normal quantile z such that Φ(z) = p, by Wichura's algorithm AS 241 (PPND16, Applied Statistics 37:477–484, 1988),
    /// accurate to about 1e-16.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">p outside (0, 1).</exception>
    public static double NormalQuantile(double p)
    {
        if (!(p > 0 && p < 1)) throw new ArgumentOutOfRangeException(nameof(p), "Probability must be strictly between 0 and 1.");
        double q = p - 0.5;
        double r;
        if (Math.Abs(q) <= 0.425)
        {
            r = 0.180625 - q * q;
            return q * (((((((r * 2509.0809287301226727 + 33430.575583588128105) * r + 67265.770927008700853) * r
                        + 45921.953931549871457) * r + 13731.693765509461125) * r + 1971.5909503065514427) * r
                        + 133.14166789178437745) * r + 3.387132872796366608)
                   / (((((((r * 5226.495278852545925 + 28729.085735721942674) * r + 39307.89580009271061) * r
                        + 21213.794301586595867) * r + 5394.1960214247511077) * r + 687.1870074920579083) * r
                        + 42.313330701600911252) * r + 1.0);
        }
        r = q < 0 ? p : 1 - p;
        r = Math.Sqrt(-Math.Log(r));
        double val;
        if (r <= 5)
        {
            r -= 1.6;
            val = (((((((r * 7.7454501427834140764e-4 + 0.0227238449892691845833) * r + 0.24178072517745061177) * r
                    + 1.27045825245236838258) * r + 3.64784832476320460504) * r + 5.7694972214606914055) * r
                    + 4.6303378461565452959) * r + 1.42343711074968357734)
                  / (((((((r * 1.05075007164441684324e-9 + 5.475938084995344946e-4) * r + 0.0151986665636164571966) * r
                    + 0.14810397642748007459) * r + 0.68976733498510000455) * r + 1.6763848301838038494) * r
                    + 2.05319162663775882187) * r + 1.0);
        }
        else
        {
            r -= 5;
            val = (((((((r * 2.01033439929228813265e-7 + 2.71155556874348757815e-5) * r + 0.0012426609473880784386) * r
                    + 0.026532189526576123093) * r + 0.29656057182850489123) * r + 1.7848265399172913358) * r
                    + 5.4637849111641143699) * r + 6.6579046435011037772)
                  / (((((((r * 2.04426310338993978564e-15 + 1.4215117583164458887e-7) * r + 1.8463183175100546818e-5) * r
                    + 7.868691311456132591e-4) * r + 0.0148753612908506148525) * r + 0.13692988092273580531) * r
                    + 0.59983220655588793769) * r + 1.0);
        }
        return q < 0 ? -val : val;
    }

    /// <summary>Standard normal CDF Φ(z) = ½·erfc(−z/√2).</summary>
    public static double NormalCdf(double z) => 0.5 * Erfc(-z / Math.Sqrt(2));

    /// <summary>
    /// Complementary error function. For x &lt; 3 uses the positive-term series
    /// erf x = (2/√π)·e^(−x²)·Σ 2ⁿx^(2n+1)/(1·3·…·(2n+1)) (Abramowitz &amp; Stegun 7.1.6); beyond, the Laplace
    /// continued fraction (A&amp;S 7.1.14) evaluated backwards over 80 terms. Absolute error ~1e-15.
    /// </summary>
    public static double Erfc(double x)
    {
        if (double.IsNaN(x)) return double.NaN;
        if (x < 0) return 2 - Erfc(-x);
        if (x < 3)
        {
            double term = x, sum = x, x2 = x * x;
            for (int n = 1; n < 300; n++)
            {
                term *= 2 * x2 / (2 * n + 1);
                sum += term;
                if (term < 1e-17 * sum) break;
            }
            return 1 - 2 / Math.Sqrt(Math.PI) * Math.Exp(-x2) * sum;
        }
        double f = x;
        for (int n = 80; n >= 1; n--) f = x + n / 2.0 / f;
        return Math.Exp(-x * x) / (Math.Sqrt(Math.PI) * f);
    }

    /// <summary>
    /// Pearson type III frequency factor K(Cs, T) by the Wilson–Hilferty transformation
    /// K = (2/Cs)·[(1 + Cs·z/6 − Cs²/36)³ − 1] (Chow, Maidment &amp; Mays 1988, eq. 12.3.8), where z is the standard normal
    /// variate for exceedance probability 1/T. Within ±0.01 of the USWRC Bulletin 17B tables for |Cs| ≤ 1.
    /// </summary>
    public static double PearsonIIIFrequencyFactor(double skew, double returnPeriod)
    {
        double z = NormalQuantile(1 - 1 / CheckT(returnPeriod));
        if (Math.Abs(skew) < 1e-9) return z;
        double k = skew / 6;
        return 2 / skew * (Math.Pow(1 + z * k - k * k, 3) - 1);
    }

    /// <summary>
    /// Gumbel (EV1) frequency factor for an infinite sample by the method of moments:
    /// K_T = −(√6/π)·[0.5772 + ln(ln(T/(T − 1)))] (Chow et al. 1988, eq. 12.3.6).
    /// </summary>
    public static double GumbelFrequencyFactor(double returnPeriod)
    {
        double t = CheckT(returnPeriod);
        return -Math.Sqrt(6) / Math.PI * (0.5772 + Math.Log(Math.Log(t / (t - 1))));
    }

    /// <summary>Gumbel reduced variate Y_T = −ln(−ln((T − 1)/T)).</summary>
    public static double GumbelReducedVariate(double returnPeriod)
    {
        double t = CheckT(returnPeriod);
        return -Math.Log(-Math.Log((t - 1) / t));
    }

    /// <summary>
    /// Reduced mean Y_n and reduced standard deviation S_n of the Gumbel variate for sample size n, computed exactly from
    /// Weibull plotting positions y_m = −ln(−ln(m/(n + 1))) (the values tabulated in SNI 2415:2016 / Soemarto 1987;
    /// e.g. n = 10: Y_n = 0.4952, S_n = 0.9497). S_n uses the population (1/n) form, as in Gumbel's original tables.
    /// </summary>
    public static (double Yn, double Sn) GumbelReducedMeanAndStd(int n)
    {
        if (n < 2) throw new ArgumentException("Sample size must be at least 2.", nameof(n));
        double sum = 0;
        var y = new double[n];
        for (int m = 1; m <= n; m++)
        {
            y[m - 1] = -Math.Log(-Math.Log((double)m / (n + 1)));
            sum += y[m - 1];
        }
        double mean = sum / n, ss = 0;
        foreach (double v in y) ss += (v - mean) * (v - mean);
        return (mean, Math.Sqrt(ss / n));
    }

    internal static double CheckT(double t) =>
        t > 1 && double.IsFinite(t) ? t : throw new ArgumentOutOfRangeException(nameof(t), "Return period must be greater than 1 year.");
}
