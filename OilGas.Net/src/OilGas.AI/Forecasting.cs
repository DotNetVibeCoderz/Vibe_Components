using OilGas.Numerics;

namespace OilGas.AI;

/// <summary>Holt's linear-trend exponential smoothing.</summary>
public sealed class HoltLinear(double alpha = 0.5, double beta = 0.1)
{
    public double Alpha { get; private set; } = alpha;
    public double Beta { get; private set; } = beta;
    public double Level { get; private set; }
    public double Trend { get; private set; }
    /// <summary>Sum of squared one-step-ahead errors on the fitted data.</summary>
    public double Sse { get; private set; }

    public HoltLinear Fit(ReadOnlySpan<double> y)
    {
        if (y.Length < 2) throw new ArgumentException("Need at least two points.");
        double l = y[0], b = y[1] - y[0], sse = 0;
        for (int t = 1; t < y.Length; t++)
        {
            double f = l + b;
            sse += (y[t] - f) * (y[t] - f);
            double ln = Alpha * y[t] + (1 - Alpha) * (l + b);
            b = Beta * (ln - l) + (1 - Beta) * b;
            l = ln;
        }
        Level = l; Trend = b; Sse = sse;
        return this;
    }

    public double[] Forecast(int horizon)
    {
        var r = new double[horizon];
        for (int h = 1; h <= horizon; h++) r[h - 1] = Level + h * Trend;
        return r;
    }

    /// <summary>Fit with α, β chosen by Nelder–Mead minimisation of the one-step SSE.</summary>
    public static HoltLinear FitOptimal(double[] y)
    {
        var res = Optimize.NelderMead(p => new HoltLinear(p[0], p[1]).Fit(y).Sse, [0.5, 0.1], [0.2, 0.05], lower: [0.01, 0.0], upper: [1, 1]);
        return new HoltLinear(res.X[0], res.X[1]).Fit(y);
    }
}

public enum Seasonality : byte { Additive, Multiplicative }

/// <summary>Holt–Winters triple exponential smoothing (additive or multiplicative seasonality).</summary>
public sealed class HoltWinters(int seasonLength, double alpha = 0.3, double beta = 0.05, double gamma = 0.2, Seasonality seasonality = Seasonality.Additive)
{
    private double[] _season = [];
    private int _n;

    public int SeasonLength { get; } = seasonLength;
    public double Alpha { get; } = alpha;
    public double Beta { get; } = beta;
    public double Gamma { get; } = gamma;
    public Seasonality Seasonality { get; } = seasonality;
    public double Level { get; private set; }
    public double Trend { get; private set; }
    public double Sse { get; private set; }
    public double[] Fitted { get; private set; } = [];

    public HoltWinters Fit(ReadOnlySpan<double> y)
    {
        int m = SeasonLength;
        if (y.Length < 2 * m) throw new ArgumentException("Need at least two full seasons.");
        bool mul = Seasonality == Seasonality.Multiplicative;
        double s1 = 0, s2 = 0;
        for (int i = 0; i < m; i++) { s1 += y[i]; s2 += y[m + i]; }
        s1 /= m; s2 /= m;
        double l = s1, b = (s2 - s1) / m;
        var s = new double[m];
        for (int i = 0; i < m; i++) s[i] = mul ? y[i] / s1 : y[i] - s1;
        var fitted = new double[y.Length];
        double sse = 0;
        for (int t = 0; t < y.Length; t++)
        {
            int si = t % m;
            double f = mul ? (l + b) * s[si] : l + b + s[si];
            if (t >= m) { fitted[t] = f; sse += (y[t] - f) * (y[t] - f); } else fitted[t] = y[t];
            if (t < m) continue;
            double ln = mul ? Alpha * y[t] / s[si] + (1 - Alpha) * (l + b) : Alpha * (y[t] - s[si]) + (1 - Alpha) * (l + b);
            double bn = Beta * (ln - l) + (1 - Beta) * b;
            s[si] = mul ? Gamma * y[t] / ln + (1 - Gamma) * s[si] : Gamma * (y[t] - ln) + (1 - Gamma) * s[si];
            l = ln; b = bn;
        }
        Level = l; Trend = b; _season = s; _n = y.Length; Sse = sse; Fitted = fitted;
        return this;
    }

    public double[] Forecast(int horizon)
    {
        var r = new double[horizon];
        for (int h = 1; h <= horizon; h++)
        {
            double s = _season[(_n + h - 1) % SeasonLength];
            r[h - 1] = Seasonality == Seasonality.Multiplicative ? (Level + h * Trend) * s : Level + h * Trend + s;
        }
        return r;
    }

    /// <summary>Fit with α, β, γ optimised by Nelder–Mead.</summary>
    public static HoltWinters FitOptimal(double[] y, int seasonLength, Seasonality seasonality = Seasonality.Additive)
    {
        var res = Optimize.NelderMead(p => new HoltWinters(seasonLength, p[0], p[1], p[2], seasonality).Fit(y).Sse,
            [0.3, 0.05, 0.2], [0.1, 0.05, 0.1], lower: [0.01, 0, 0.01], upper: [1, 1, 1]);
        return new HoltWinters(seasonLength, res.X[0], res.X[1], res.X[2], seasonality).Fit(y);
    }
}

/// <summary>
/// ARIMA(p, d, 0) "lite": d-th order differencing followed by an AR(p) model with intercept fitted by least squares
/// (conditional likelihood). Forecasts are generated recursively and integrated back.
/// </summary>
public sealed class ArimaLite(int p, int d = 0)
{
    private double[] _tail = [];
    private double[] _lastLevels = [];

    public int P { get; } = p;
    public int D { get; } = d;
    public double Intercept { get; private set; }
    /// <summary>AR coefficients φ1..φp.</summary>
    public double[] Coefficients { get; private set; } = [];
    public double ResidualStdDev { get; private set; }

    public ArimaLite Fit(ReadOnlySpan<double> y)
    {
        var z = y.ToArray();
        _lastLevels = new double[D];
        for (int k = 0; k < D; k++)
        {
            _lastLevels[k] = z[^1];
            z = FeatureEngineering.Diff(z);
        }
        if (z.Length <= P + 1) throw new ArgumentException("Series too short.");
        if (P == 0)
        {
            Intercept = Stats.Mean(z);
            Coefficients = [];
            ResidualStdDev = Stats.StdDev(z);
            _tail = [];
            return this;
        }
        var (x, t) = FeatureEngineering.LagMatrix(z, P);
        var lr = new LinearRegression(1e-9);
        lr.Fit(x, t);
        Intercept = lr.Intercept;
        Coefficients = lr.Weights;
        double ss = 0;
        for (int i = 0; i < x.Length; i++) { double e = t[i] - lr.Predict(x[i]); ss += e * e; }
        ResidualStdDev = Math.Sqrt(ss / Math.Max(1, x.Length - P - 1));
        _tail = z[^P..];
        return this;
    }

    public double[] Forecast(int horizon)
    {
        var hist = new List<double>(_tail);
        var dz = new double[horizon];
        for (int h = 0; h < horizon; h++)
        {
            double v = Intercept;
            for (int k = 0; k < P; k++) v += Coefficients[k] * hist[hist.Count - 1 - k];
            dz[h] = v;
            hist.Add(v);
        }
        // integrate back (innermost difference first)
        var r = dz;
        for (int k = D - 1; k >= 0; k--)
        {
            var lev = new double[horizon];
            double last = _lastLevels[k];
            for (int h = 0; h < horizon; h++) { last += r[h]; lev[h] = last; }
            r = lev;
        }
        return r;
    }
}
