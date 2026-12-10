using System.Numerics.Tensors;

namespace OilGas.Numerics;

/// <summary>Descriptive statistics, regression and distributions (SIMD-accelerated where possible).</summary>
public static class Stats
{
    public static double Mean(ReadOnlySpan<double> x) => x.Length == 0 ? double.NaN : TensorPrimitives.Sum(x) / x.Length;

    public static double Variance(ReadOnlySpan<double> x, bool sample = true)
    {
        if (x.Length < 2) return 0;
        double m = Mean(x), s = 0;
        foreach (var v in x) s += (v - m) * (v - m);
        return s / (sample ? x.Length - 1 : x.Length);
    }

    public static double StdDev(ReadOnlySpan<double> x, bool sample = true) => System.Math.Sqrt(Variance(x, sample));

    public static double Min(ReadOnlySpan<double> x) => TensorPrimitives.Min(x);
    public static double Max(ReadOnlySpan<double> x) => TensorPrimitives.Max(x);

    /// <summary>Percentile with linear interpolation, p in [0, 100].</summary>
    public static double Percentile(ReadOnlySpan<double> x, double p)
    {
        if (x.Length == 0) return double.NaN;
        var s = x.ToArray();
        Array.Sort(s);
        double rank = p / 100.0 * (s.Length - 1);
        int lo = (int)System.Math.Floor(rank);
        int hi = System.Math.Min(lo + 1, s.Length - 1);
        return s[lo] + (rank - lo) * (s[hi] - s[lo]);
    }

    public static double Median(ReadOnlySpan<double> x) => Percentile(x, 50);

    /// <summary>Oil &amp; gas convention: P90 = 10th percentile (90% probability of exceeding).</summary>
    public static (double P90, double P50, double P10) ProbabilisticRange(ReadOnlySpan<double> x) =>
        (Percentile(x, 10), Percentile(x, 50), Percentile(x, 90));

    public static double Covariance(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        double mx = Mean(x), my = Mean(y), s = 0;
        for (int i = 0; i < x.Length; i++) s += (x[i] - mx) * (y[i] - my);
        return s / (x.Length - 1);
    }

    public static double Correlation(ReadOnlySpan<double> x, ReadOnlySpan<double> y) =>
        Covariance(x, y) / (StdDev(x) * StdDev(y));

    /// <summary>Ordinary least-squares line y = a + b x.</summary>
    public static LinearFit LinearRegression(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        int n = x.Length;
        double mx = Mean(x), my = Mean(y), sxx = 0, sxy = 0, syy = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = x[i] - mx, dy = y[i] - my;
            sxx += dx * dx; sxy += dx * dy; syy += dy * dy;
        }
        double b = sxy / sxx;
        double a = my - b * mx;
        double r2 = syy > 0 ? sxy * sxy / (sxx * syy) : 1;
        return new LinearFit(a, b, r2);
    }

    /// <summary>Polynomial least-squares fit; returns coefficients c0..c_degree.</summary>
    public static double[] PolyFit(ReadOnlySpan<double> x, ReadOnlySpan<double> y, int degree)
    {
        var a = new Matrix(x.Length, degree + 1);
        for (int i = 0; i < x.Length; i++)
        {
            double p = 1;
            for (int j = 0; j <= degree; j++) { a[i, j] = p; p *= x[i]; }
        }
        return Solvers.LeastSquares(a, y);
    }

    public static double PolyVal(ReadOnlySpan<double> c, double x)
    {
        double r = 0;
        for (int i = c.Length - 1; i >= 0; i--) r = r * x + c[i];
        return r;
    }

    /// <summary>Coefficient of determination between observed and predicted.</summary>
    public static double RSquared(ReadOnlySpan<double> observed, ReadOnlySpan<double> predicted)
    {
        double m = Mean(observed), ssr = 0, sst = 0;
        for (int i = 0; i < observed.Length; i++)
        {
            ssr += (observed[i] - predicted[i]) * (observed[i] - predicted[i]);
            sst += (observed[i] - m) * (observed[i] - m);
        }
        return sst > 0 ? 1 - ssr / sst : 1;
    }

    public static double Rmse(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += (a[i] - b[i]) * (a[i] - b[i]);
        return System.Math.Sqrt(s / a.Length);
    }

    /// <summary>Histogram with <paramref name="bins"/> equal-width bins.</summary>
    public static (double[] Edges, int[] Counts) Histogram(ReadOnlySpan<double> x, int bins)
    {
        double lo = Min(x), hi = Max(x);
        if (hi <= lo) hi = lo + 1;
        var edges = new double[bins + 1];
        var counts = new int[bins];
        double w = (hi - lo) / bins;
        for (int i = 0; i <= bins; i++) edges[i] = lo + i * w;
        foreach (var v in x) counts[System.Math.Clamp((int)((v - lo) / w), 0, bins - 1)]++;
        return (edges, counts);
    }

    /// <summary>Standard normal CDF (Abramowitz-Stegun 7.1.26 erf approximation).</summary>
    public static double NormalCdf(double z)
    {
        double t = 1 / (1 + 0.3275911 * System.Math.Abs(z) / System.Math.Sqrt(2));
        double erf = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t
                     * System.Math.Exp(-z * z / 2);
        return 0.5 * (1 + System.Math.Sign(z) * erf);
    }
}

public readonly record struct LinearFit(double Intercept, double Slope, double RSquared)
{
    public double Predict(double x) => Intercept + Slope * x;
}
