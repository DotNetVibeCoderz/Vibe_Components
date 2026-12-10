namespace OilGas.AI;

/// <summary>A supervised regression model.</summary>
public interface IRegressor
{
    /// <summary>Fit on rows <paramref name="x"/> (samples × features) and targets <paramref name="y"/>.</summary>
    void Fit(double[][] x, double[] y);
    double Predict(ReadOnlySpan<double> x);
}

/// <summary>A supervised classifier with integer labels 0..K−1.</summary>
public interface IClassifier
{
    void Fit(double[][] x, int[] y);
    int Predict(ReadOnlySpan<double> x);
    /// <summary>Class membership probabilities (length = number of classes).</summary>
    double[] PredictProba(ReadOnlySpan<double> x);
}

public static class ModelExtensions
{
    public static double[] PredictMany(this IRegressor model, double[][] x)
    {
        var r = new double[x.Length];
        for (int i = 0; i < x.Length; i++) r[i] = model.Predict(x[i]);
        return r;
    }

    public static int[] PredictMany(this IClassifier model, double[][] x)
    {
        var r = new int[x.Length];
        for (int i = 0; i < x.Length; i++) r[i] = model.Predict(x[i]);
        return r;
    }
}

/// <summary>Regression and classification metrics.</summary>
public static class Metrics
{
    public static double Rmse(ReadOnlySpan<double> actual, ReadOnlySpan<double> predicted)
    {
        double s = 0;
        for (int i = 0; i < actual.Length; i++) { double d = actual[i] - predicted[i]; s += d * d; }
        return Math.Sqrt(s / actual.Length);
    }

    public static double Mae(ReadOnlySpan<double> actual, ReadOnlySpan<double> predicted)
    {
        double s = 0;
        for (int i = 0; i < actual.Length; i++) s += Math.Abs(actual[i] - predicted[i]);
        return s / actual.Length;
    }

    /// <summary>Mean absolute percentage error (%), skipping zero actuals.</summary>
    public static double Mape(ReadOnlySpan<double> actual, ReadOnlySpan<double> predicted)
    {
        double s = 0; int n = 0;
        for (int i = 0; i < actual.Length; i++) if (actual[i] != 0) { s += Math.Abs((actual[i] - predicted[i]) / actual[i]); n++; }
        return n > 0 ? 100 * s / n : double.NaN;
    }

    public static double R2(ReadOnlySpan<double> actual, ReadOnlySpan<double> predicted)
    {
        double m = 0;
        foreach (var a in actual) m += a;
        m /= actual.Length;
        double ssr = 0, sst = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            ssr += (actual[i] - predicted[i]) * (actual[i] - predicted[i]);
            sst += (actual[i] - m) * (actual[i] - m);
        }
        return sst > 0 ? 1 - ssr / sst : 1;
    }

    public static double Accuracy(ReadOnlySpan<int> actual, ReadOnlySpan<int> predicted)
    {
        int ok = 0;
        for (int i = 0; i < actual.Length; i++) if (actual[i] == predicted[i]) ok++;
        return (double)ok / actual.Length;
    }

    public static double Precision(ReadOnlySpan<int> actual, ReadOnlySpan<int> predicted, int positive = 1)
    {
        int tp = 0, fp = 0;
        for (int i = 0; i < actual.Length; i++)
            if (predicted[i] == positive) { if (actual[i] == positive) tp++; else fp++; }
        return tp + fp > 0 ? (double)tp / (tp + fp) : 0;
    }

    public static double Recall(ReadOnlySpan<int> actual, ReadOnlySpan<int> predicted, int positive = 1)
    {
        int tp = 0, fn = 0;
        for (int i = 0; i < actual.Length; i++)
            if (actual[i] == positive) { if (predicted[i] == positive) tp++; else fn++; }
        return tp + fn > 0 ? (double)tp / (tp + fn) : 0;
    }

    public static double F1(ReadOnlySpan<int> actual, ReadOnlySpan<int> predicted, int positive = 1)
    {
        double p = Precision(actual, predicted, positive), r = Recall(actual, predicted, positive);
        return p + r > 0 ? 2 * p * r / (p + r) : 0;
    }

    /// <summary>Confusion matrix [actual, predicted].</summary>
    public static int[,] ConfusionMatrix(ReadOnlySpan<int> actual, ReadOnlySpan<int> predicted, int classes)
    {
        var m = new int[classes, classes];
        for (int i = 0; i < actual.Length; i++) m[actual[i], predicted[i]]++;
        return m;
    }
}

/// <summary>Classification report.</summary>
public sealed record ClassificationReport(double Accuracy, double Precision, double Recall, double F1, int[,] ConfusionMatrix)
{
    public static ClassificationReport Create(int[] actual, int[] predicted, int classes = 2, int positive = 1) => new(
        Metrics.Accuracy(actual, predicted), Metrics.Precision(actual, predicted, positive), Metrics.Recall(actual, predicted, positive),
        Metrics.F1(actual, predicted, positive), Metrics.ConfusionMatrix(actual, predicted, classes));
}

/// <summary>Regression report.</summary>
public sealed record RegressionReport(double Rmse, double Mae, double R2)
{
    public static RegressionReport Create(double[] actual, double[] predicted) =>
        new(Metrics.Rmse(actual, predicted), Metrics.Mae(actual, predicted), Metrics.R2(actual, predicted));
}

/// <summary>Train/test splitting.</summary>
public static class DataSplit
{
    /// <summary>Random (or ordered when <paramref name="shuffle"/> = false, e.g. time series) split.</summary>
    public static (double[][] XTrain, T[] YTrain, double[][] XTest, T[] YTest) TrainTestSplit<T>(double[][] x, T[] y, double testFraction = 0.2, int seed = 42, bool shuffle = true)
    {
        int n = x.Length;
        var idx = new int[n];
        for (int i = 0; i < n; i++) idx[i] = i;
        if (shuffle)
        {
            var rng = new Random(seed);
            for (int i = n - 1; i > 0; i--) { int j = rng.Next(i + 1); (idx[i], idx[j]) = (idx[j], idx[i]); }
        }
        int nTest = Math.Clamp((int)Math.Round(n * testFraction), 1, n - 1);
        int nTrain = n - nTest;
        var xtr = new double[nTrain][]; var ytr = new T[nTrain]; var xte = new double[nTest][]; var yte = new T[nTest];
        for (int i = 0; i < nTrain; i++) { xtr[i] = x[idx[i]]; ytr[i] = y[idx[i]]; }
        for (int i = 0; i < nTest; i++) { xte[i] = x[idx[nTrain + i]]; yte[i] = y[idx[nTrain + i]]; }
        return (xtr, ytr, xte, yte);
    }
}

/// <summary>Z-score feature scaling.</summary>
public sealed class Standardizer
{
    public double[] Means { get; private set; } = [];
    public double[] Stds { get; private set; } = [];

    public Standardizer Fit(double[][] x)
    {
        int d = x[0].Length, n = x.Length;
        Means = new double[d]; Stds = new double[d];
        foreach (var r in x) for (int j = 0; j < d; j++) Means[j] += r[j];
        for (int j = 0; j < d; j++) Means[j] /= n;
        foreach (var r in x) for (int j = 0; j < d; j++) Stds[j] += (r[j] - Means[j]) * (r[j] - Means[j]);
        for (int j = 0; j < d; j++) { Stds[j] = Math.Sqrt(Stds[j] / Math.Max(1, n - 1)); if (Stds[j] < 1e-12) Stds[j] = 1; }
        return this;
    }

    public void Transform(ReadOnlySpan<double> x, Span<double> dest)
    {
        for (int j = 0; j < x.Length; j++) dest[j] = (x[j] - Means[j]) / Stds[j];
    }

    public double[] Transform(ReadOnlySpan<double> x)
    {
        var r = new double[x.Length];
        Transform(x, r);
        return r;
    }

    public double[][] Transform(double[][] x)
    {
        var r = new double[x.Length][];
        for (int i = 0; i < x.Length; i++) r[i] = Transform(x[i]);
        return r;
    }
}

/// <summary>Time-series feature engineering helpers.</summary>
public static class FeatureEngineering
{
    /// <summary>Design matrix of lags: row t (t ≥ lags) = [y(t−1), …, y(t−lags)], target y(t).</summary>
    public static (double[][] X, double[] Y) LagMatrix(ReadOnlySpan<double> series, int lags)
    {
        int n = series.Length - lags;
        if (n <= 0) throw new ArgumentException("Series too short for the number of lags.");
        var x = new double[n][]; var y = new double[n];
        for (int t = lags; t < series.Length; t++)
        {
            var row = new double[lags];
            for (int k = 1; k <= lags; k++) row[k - 1] = series[t - k];
            x[t - lags] = row;
            y[t - lags] = series[t];
        }
        return (x, y);
    }

    /// <summary>Lagged copy: result[t] = series[t − lag] (NaN for the first <paramref name="lag"/> points).</summary>
    public static double[] Lag(ReadOnlySpan<double> series, int lag)
    {
        var r = new double[series.Length];
        for (int i = 0; i < r.Length; i++) r[i] = i >= lag ? series[i - lag] : double.NaN;
        return r;
    }

    public static double[] Diff(ReadOnlySpan<double> series, int lag = 1)
    {
        var r = new double[Math.Max(0, series.Length - lag)];
        for (int i = 0; i < r.Length; i++) r[i] = series[i + lag] - series[i];
        return r;
    }

    /// <summary>Trailing rolling mean (partial windows at the start).</summary>
    public static double[] RollingMean(ReadOnlySpan<double> s, int window)
    {
        var r = new double[s.Length]; double sum = 0;
        for (int i = 0; i < s.Length; i++)
        {
            sum += s[i];
            if (i >= window) sum -= s[i - window];
            r[i] = sum / Math.Min(i + 1, window);
        }
        return r;
    }

    /// <summary>Trailing rolling sample standard deviation.</summary>
    public static double[] RollingStd(ReadOnlySpan<double> s, int window)
    {
        var r = new double[s.Length]; double sum = 0, sq = 0;
        for (int i = 0; i < s.Length; i++)
        {
            sum += s[i]; sq += s[i] * s[i];
            if (i >= window) { sum -= s[i - window]; sq -= s[i - window] * s[i - window]; }
            int n = Math.Min(i + 1, window);
            r[i] = n > 1 ? Math.Sqrt(Math.Max(0, (sq - sum * sum / n) / (n - 1))) : 0;
        }
        return r;
    }

    public static double[] RollingMin(ReadOnlySpan<double> s, int window)
    {
        var r = new double[s.Length];
        for (int i = 0; i < s.Length; i++)
        {
            double m = double.PositiveInfinity;
            for (int k = Math.Max(0, i - window + 1); k <= i; k++) m = Math.Min(m, s[k]);
            r[i] = m;
        }
        return r;
    }

    public static double[] RollingMax(ReadOnlySpan<double> s, int window)
    {
        var r = new double[s.Length];
        for (int i = 0; i < s.Length; i++)
        {
            double m = double.NegativeInfinity;
            for (int k = Math.Max(0, i - window + 1); k <= i; k++) m = Math.Max(m, s[k]);
            r[i] = m;
        }
        return r;
    }

    /// <summary>Column-stack feature columns into rows.</summary>
    public static double[][] ColumnStack(params double[][] columns)
    {
        int n = columns[0].Length;
        var r = new double[n][];
        for (int i = 0; i < n; i++)
        {
            var row = new double[columns.Length];
            for (int j = 0; j < columns.Length; j++) row[j] = columns[j][i];
            r[i] = row;
        }
        return r;
    }
}
