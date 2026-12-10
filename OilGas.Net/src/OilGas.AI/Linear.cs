using OilGas.Numerics;

namespace OilGas.AI;

/// <summary>Ordinary least squares / ridge (L2) linear regression with an unpenalised intercept.</summary>
public sealed class LinearRegression(double ridgeLambda = 0) : IRegressor
{
    public double Lambda { get; } = ridgeLambda;
    public double[] Weights { get; private set; } = [];
    public double Intercept { get; private set; }

    public void Fit(double[][] x, double[] y)
    {
        int n = x.Length, d = x[0].Length;
        // centre data so the intercept is not penalised
        var mx = new double[d]; double my = 0;
        for (int i = 0; i < n; i++) { for (int j = 0; j < d; j++) mx[j] += x[i][j]; my += y[i]; }
        for (int j = 0; j < d; j++) mx[j] /= n;
        my /= n;
        var a = new Matrix(d, d);
        var b = new double[d];
        for (int i = 0; i < n; i++)
        {
            var r = x[i];
            double yc = y[i] - my;
            for (int j = 0; j < d; j++)
            {
                double xj = r[j] - mx[j];
                b[j] += xj * yc;
                for (int k = j; k < d; k++) a[j, k] += xj * (r[k] - mx[k]);
            }
        }
        for (int j = 0; j < d; j++)
        {
            for (int k = 0; k < j; k++) a[j, k] = a[k, j];
            a[j, j] += Lambda + 1e-12;
        }
        Weights = Solvers.Solve(a, b);
        double c = my;
        for (int j = 0; j < d; j++) c -= Weights[j] * mx[j];
        Intercept = c;
    }

    public double Predict(ReadOnlySpan<double> x)
    {
        double s = Intercept;
        for (int j = 0; j < Weights.Length; j++) s += Weights[j] * x[j];
        return s;
    }
}

/// <summary>Binary logistic regression (labels 0/1) trained by full-batch gradient descent with L2 regularisation on standardised features.</summary>
public sealed class LogisticRegression(double l2 = 1e-3, double learningRate = 0.5, int iterations = 2000) : IClassifier
{
    private readonly Standardizer _scaler = new();
    public double[] Weights { get; private set; } = [];
    public double Intercept { get; private set; }
    /// <summary>Decision threshold on P(class 1).</summary>
    public double Threshold { get; set; } = 0.5;

    public void Fit(double[][] x, int[] y)
    {
        _scaler.Fit(x);
        var xs = _scaler.Transform(x);
        int n = xs.Length, d = xs[0].Length;
        var w = new double[d]; double b = 0;
        var g = new double[d];
        for (int it = 0; it < iterations; it++)
        {
            Array.Clear(g);
            double gb = 0;
            for (int i = 0; i < n; i++)
            {
                double z = b;
                for (int j = 0; j < d; j++) z += w[j] * xs[i][j];
                double err = Sigmoid(z) - y[i];
                for (int j = 0; j < d; j++) g[j] += err * xs[i][j];
                gb += err;
            }
            for (int j = 0; j < d; j++) w[j] -= learningRate * (g[j] / n + l2 * w[j]);
            b -= learningRate * gb / n;
        }
        Weights = w; Intercept = b;
    }

    private static double Sigmoid(double z) => 1 / (1 + Math.Exp(-z));

    public double ProbabilityPositive(ReadOnlySpan<double> x)
    {
        Span<double> s = x.Length <= 64 ? stackalloc double[x.Length] : new double[x.Length];
        _scaler.Transform(x, s);
        double z = Intercept;
        for (int j = 0; j < Weights.Length; j++) z += Weights[j] * s[j];
        return Sigmoid(z);
    }

    public double[] PredictProba(ReadOnlySpan<double> x) { double p = ProbabilityPositive(x); return [1 - p, p]; }
    public int Predict(ReadOnlySpan<double> x) => ProbabilityPositive(x) >= Threshold ? 1 : 0;
}

/// <summary>k-means clustering with k-means++ initialisation (Lloyd iterations).</summary>
public sealed class KMeans(int k, int maxIterations = 300, int seed = 42)
{
    public int K { get; } = k;
    public double[][] Centroids { get; private set; } = [];
    /// <summary>Sum of squared distances to the nearest centroid.</summary>
    public double Inertia { get; private set; }
    public int Iterations { get; private set; }

    private static double Dist2(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) { double d = a[i] - b[i]; s += d * d; }
        return s;
    }

    /// <summary>Fit and return cluster labels.</summary>
    public int[] Fit(double[][] x)
    {
        int n = x.Length, d = x[0].Length;
        if (n < K) throw new ArgumentException("Fewer samples than clusters.");
        var rng = new Random(seed);
        var cents = new double[K][];
        cents[0] = (double[])x[rng.Next(n)].Clone();
        var dist = new double[n];
        for (int c = 1; c < K; c++)
        {
            double total = 0;
            for (int i = 0; i < n; i++)
            {
                double m = double.MaxValue;
                for (int j = 0; j < c; j++) m = Math.Min(m, Dist2(x[i], cents[j]));
                dist[i] = m; total += m;
            }
            double r = rng.NextDouble() * total; int pick = n - 1;
            for (int i = 0; i < n; i++) { r -= dist[i]; if (r <= 0) { pick = i; break; } }
            cents[c] = (double[])x[pick].Clone();
        }
        var labels = new int[n];
        int it;
        for (it = 0; it < maxIterations; it++)
        {
            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                int best = 0; double bd = double.MaxValue;
                for (int c = 0; c < K; c++) { double dd = Dist2(x[i], cents[c]); if (dd < bd) { bd = dd; best = c; } }
                if (labels[i] != best || it == 0) { changed |= labels[i] != best; labels[i] = best; }
            }
            var sums = new double[K][]; var counts = new int[K];
            for (int c = 0; c < K; c++) sums[c] = new double[d];
            for (int i = 0; i < n; i++) { counts[labels[i]]++; for (int j = 0; j < d; j++) sums[labels[i]][j] += x[i][j]; }
            for (int c = 0; c < K; c++)
                if (counts[c] > 0) for (int j = 0; j < d; j++) cents[c][j] = sums[c][j] / counts[c];
            if (!changed && it > 0) break;
        }
        Centroids = cents;
        Iterations = it;
        double inertia = 0;
        for (int i = 0; i < n; i++) inertia += Dist2(x[i], cents[labels[i]]);
        Inertia = inertia;
        return labels;
    }

    public int Predict(ReadOnlySpan<double> x)
    {
        int best = 0; double bd = double.MaxValue;
        for (int c = 0; c < Centroids.Length; c++) { double dd = Dist2(x, Centroids[c]); if (dd < bd) { bd = dd; best = c; } }
        return best;
    }
}
