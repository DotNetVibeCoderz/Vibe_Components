namespace OilGas.AI;

/// <summary>Result of a streaming anomaly check.</summary>
/// <param name="Score">Detector-specific anomaly score (e.g. |z|).</param>
/// <param name="Expected">Baseline/expected value.</param>
public readonly record struct AnomalyResult(bool IsAnomaly, double Score, double Expected, double Value);

/// <summary>Online (per-sample) univariate anomaly detector.</summary>
public interface IStreamingAnomalyDetector
{
    string Name { get; }
    AnomalyResult Update(double value);
    void Reset();
}

/// <summary>Rolling z-score detector: |x − mean| / std over a trailing window.</summary>
public sealed class ZScoreDetector(int window = 60, double threshold = 3.0, int minSamples = 10) : IStreamingAnomalyDetector
{
    private readonly double[] _buf = new double[Math.Max(2, window)];
    private int _count, _pos;
    private double _sum, _sq;

    public string Name => $"ZScore(w={_buf.Length}, k={Threshold})";
    public double Threshold { get; } = threshold;
    /// <summary>Do not add anomalous samples to the baseline window (prevents masking).</summary>
    public bool ExcludeAnomalies { get; init; } = true;
    /// <summary>Lower bound on the standard deviation (avoids alarms on perfectly flat signals).</summary>
    public double MinStdDev { get; init; } = 1e-6;

    public AnomalyResult Update(double x)
    {
        if (double.IsNaN(x)) return new AnomalyResult(false, 0, double.NaN, x);
        double mean = _count > 0 ? _sum / _count : x;
        double std = _count > 1 ? Math.Sqrt(Math.Max(0, (_sq - _sum * _sum / _count) / (_count - 1))) : 0;
        std = Math.Max(std, MinStdDev);
        double z = Math.Abs(x - mean) / std;
        bool anomaly = _count >= minSamples && z > Threshold;
        if (!(anomaly && ExcludeAnomalies)) Push(x);
        return new AnomalyResult(anomaly, _count >= minSamples ? z : 0, mean, x);
    }

    private void Push(double x)
    {
        if (_count == _buf.Length) { double old = _buf[_pos]; _sum -= old; _sq -= old * old; } else _count++;
        _buf[_pos] = x; _sum += x; _sq += x * x;
        _pos = (_pos + 1) % _buf.Length;
    }

    public void Reset() { _count = 0; _pos = 0; _sum = 0; _sq = 0; }
}

/// <summary>
/// EWMA control chart (Roberts 1959): statistic zₜ = λxₜ + (1−λ)zₜ₋₁ compared to a slowly-adapting baseline
/// mean/σ with limits ±L·σ·√(λ/(2−λ)). Sensitive to small persistent shifts (e.g. gradual ESP degradation).
/// </summary>
public sealed class EwmaDetector(double lambda = 0.2, double l = 3.0, int warmup = 30, double baselineAlpha = 0.01) : IStreamingAnomalyDetector
{
    private double _z, _mu, _var;
    private int _n;

    public string Name => $"EWMA(λ={lambda}, L={l})";
    public double MinStdDev { get; init; } = 1e-6;

    public AnomalyResult Update(double x)
    {
        if (double.IsNaN(x)) return new AnomalyResult(false, 0, _mu, x);
        _n++;
        if (_n == 1) { _z = x; _mu = x; _var = 0; return new AnomalyResult(false, 0, x, x); }
        _z = lambda * x + (1 - lambda) * _z;
        if (_n <= warmup)
        {
            // Welford-style running mean/var during warm-up
            double d = x - _mu;
            _mu += d / _n;
            _var += (d * (x - _mu) - _var) / _n;
            return new AnomalyResult(false, 0, _mu, x);
        }
        double sigma = Math.Max(Math.Sqrt(_var), MinStdDev);
        double limit = sigma * Math.Sqrt(lambda / (2 - lambda));
        double score = Math.Abs(_z - _mu) / limit;
        bool anomaly = score > l;
        if (!anomaly)
        {
            double d = x - _mu;
            _mu += baselineAlpha * d;
            _var = (1 - baselineAlpha) * (_var + baselineAlpha * d * d);
        }
        return new AnomalyResult(anomaly, score, _mu, x);
    }

    public void Reset() { _n = 0; _z = _mu = _var = 0; }
}

/// <summary>Fixed high/low threshold detector (e.g. vibration limit) usable alongside statistical detectors.</summary>
public sealed class ThresholdDetector(double low = double.NegativeInfinity, double high = double.PositiveInfinity) : IStreamingAnomalyDetector
{
    public string Name => $"Threshold[{low}, {high}]";
    public AnomalyResult Update(double x)
    {
        bool a = x < low || x > high;
        double score = x > high ? x - high : x < low ? low - x : 0;
        return new AnomalyResult(a, score, double.IsFinite(high) ? high : low, x);
    }
    public void Reset() { }
}

/// <summary>
/// Isolation Forest (Liu, Ting &amp; Zhou 2008) for multivariate anomaly detection. Score s(x) = 2^(−E[h(x)]/c(ψ)),
/// close to 1 for anomalies and ≤ 0.5 for normal points.
/// </summary>
public sealed class IsolationForest(int trees = 100, int sampleSize = 256, double contamination = 0.05, int seed = 42)
{
    private sealed class Node
    {
        public int Feature = -1;
        public double Split;
        public Node? Left, Right;
        public int Size;
    }

    private Node[] _roots = [];
    private int _psi;

    /// <summary>Score above which a point is flagged (set by <see cref="Fit"/> from the contamination quantile).</summary>
    public double Threshold { get; set; } = 0.6;

    public void Fit(double[][] x)
    {
        int n = x.Length;
        _psi = Math.Min(sampleSize, n);
        int maxH = (int)Math.Ceiling(Math.Log2(Math.Max(2, _psi)));
        var roots = new Node[trees];
        Parallel.For(0, trees, t =>
        {
            var rng = new Random(seed + 104729 * t);
            var idx = new int[_psi];
            for (int i = 0; i < _psi; i++) idx[i] = rng.Next(n);
            roots[t] = Build(x, idx, 0, _psi, 0, maxH, rng);
        });
        _roots = roots;
        var scores = new double[n];
        for (int i = 0; i < n; i++) scores[i] = Score(x[i]);
        Array.Sort(scores);
        Threshold = scores[Math.Clamp((int)Math.Floor((1 - contamination) * (n - 1)), 0, n - 1)];
    }

    private static Node Build(double[][] x, int[] idx, int start, int end, int depth, int maxH, Random rng)
    {
        int n = end - start;
        var node = new Node { Size = n };
        if (depth >= maxH || n <= 1) return node;
        int d = x[0].Length;
        for (int attempt = 0; attempt < d; attempt++)
        {
            int f = rng.Next(d);
            double min = double.MaxValue, max = double.MinValue;
            for (int i = start; i < end; i++) { double v = x[idx[i]][f]; if (v < min) min = v; if (v > max) max = v; }
            if (max <= min) continue;
            double split = min + rng.NextDouble() * (max - min);
            int lo = start, hi = end - 1;
            while (lo <= hi) { if (x[idx[lo]][f] < split) lo++; else { (idx[lo], idx[hi]) = (idx[hi], idx[lo]); hi--; } }
            node.Feature = f; node.Split = split;
            node.Left = Build(x, idx, start, lo, depth + 1, maxH, rng);
            node.Right = Build(x, idx, lo, end, depth + 1, maxH, rng);
            return node;
        }
        return node;
    }

    /// <summary>Average path length of an unsuccessful BST search, c(n).</summary>
    public static double C(int n) => n <= 1 ? 0 : 2 * (Math.Log(n - 1) + 0.5772156649) - 2.0 * (n - 1) / n;

    private static double PathLength(Node node, ReadOnlySpan<double> x, int depth)
    {
        while (node.Feature >= 0)
        {
            node = x[node.Feature] < node.Split ? node.Left! : node.Right!;
            depth++;
        }
        return depth + C(node.Size);
    }

    /// <summary>Anomaly score in (0, 1].</summary>
    public double Score(ReadOnlySpan<double> x)
    {
        if (_roots.Length == 0) throw new InvalidOperationException("Model not fitted.");
        double h = 0;
        foreach (var r in _roots) h += PathLength(r, x, 0);
        h /= _roots.Length;
        return Math.Pow(2, -h / C(_psi));
    }

    public bool IsAnomaly(ReadOnlySpan<double> x) => Score(x) > Threshold;
}
