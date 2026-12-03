namespace CivilEngineering.DigitalTwin.Shm;

/// <summary>Result of scoring one sample.</summary>
/// <param name="Value">The sample.</param>
/// <param name="Score">Detector statistic (standard scores for z-score / EWMA).</param>
/// <param name="IsAnomaly">True when the score exceeds the detector limit.</param>
/// <param name="Expected">Baseline estimate the sample was compared with.</param>
public readonly record struct AnomalyScore(double Value, double Score, bool IsAnomaly, double Expected);

/// <summary>
/// Rolling-window z-score detector: z = (x − μ) / σ over the previous <see cref="Window"/> samples
/// (the sample being scored is excluded from its own baseline). O(1) per update using running sums over a
/// ring buffer, with periodic exact recomputation to bound floating-point drift.
/// </summary>
public sealed class ZScoreDetector
{
    private readonly double[] _ring;
    private int _head, _count, _sinceRecompute;
    private double _sum, _sumSq;

    /// <summary>Creates a detector.</summary>
    /// <param name="window">Baseline window length (samples), ≥ 2.</param>
    /// <param name="threshold">|z| limit (3 ≈ 0.27 % false-alarm rate for Gaussian noise).</param>
    /// <param name="minSamples">Samples required before anomalies can be flagged.</param>
    public ZScoreDetector(int window = 256, double threshold = 3.0, int minSamples = 30)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(window, 2);
        _ring = new double[window];
        Threshold = threshold;
        MinSamples = Math.Clamp(minSamples, 2, window);
    }

    /// <summary>Window length.</summary>
    public int Window => _ring.Length;

    /// <summary>|z| limit.</summary>
    public double Threshold { get; }

    /// <summary>Warm-up length.</summary>
    public int MinSamples { get; }

    /// <summary>When true (default), flagged samples are not added to the baseline so a fault cannot mask itself.</summary>
    public bool ExcludeAnomaliesFromBaseline { get; init; } = true;

    /// <summary>Scores a sample and updates the baseline.</summary>
    public AnomalyScore Update(double x)
    {
        double mean = _count > 0 ? _sum / _count : x;
        double variance = _count > 1 ? Math.Max(0, (_sumSq - _sum * _sum / _count) / (_count - 1)) : 0;
        double sd = Math.Sqrt(variance);
        double z = sd > 0 ? (x - mean) / sd : 0;
        bool anomaly = _count >= MinSamples && Math.Abs(z) > Threshold;
        if (!(anomaly && ExcludeAnomaliesFromBaseline)) Push(x);
        return new AnomalyScore(x, z, anomaly, mean);
    }

    /// <summary>Scores a whole series with a fresh detector; returns indices of anomalous samples.</summary>
    public static List<int> Detect(ReadOnlySpan<double> series, int window = 256, double threshold = 3.0, int minSamples = 30)
    {
        var d = new ZScoreDetector(window, threshold, minSamples);
        var hits = new List<int>();
        for (int i = 0; i < series.Length; i++) if (d.Update(series[i]).IsAnomaly) hits.Add(i);
        return hits;
    }

    private void Push(double x)
    {
        if (_count == _ring.Length)
        {
            double old = _ring[_head];
            _sum -= old; _sumSq -= old * old;
            _ring[_head] = x;
            _head = (_head + 1) % _ring.Length;
        }
        else
        {
            _ring[(_head + _count) % _ring.Length] = x;
            _count++;
        }
        _sum += x; _sumSq += x * x;
        if (++_sinceRecompute >= 4096) Recompute();
    }

    private void Recompute()
    {
        _sinceRecompute = 0;
        double s = 0, sq = 0;
        for (int i = 0; i < _count; i++) { double v = _ring[(_head + i) % _ring.Length]; s += v; sq += v * v; }
        _sum = s; _sumSq = sq;
    }
}

/// <summary>
/// Exponentially weighted moving average control chart (Roberts 1959; Lucas &amp; Saccucci 1990).
/// z_t = λx_t + (1 − λ)z_{t−1}; the in-control process mean μ and σ are learned from the first
/// <see cref="WarmUp"/> samples. The chart signals when |z_t − μ| &gt; L·σ·sqrt(λ/(2 − λ)·(1 − (1 − λ)^{2t})).
/// Small λ (0.05–0.25) detects small persistent shifts (e.g. strain drift) that a z-score misses.
/// </summary>
public sealed class EwmaDetector
{
    private double _z, _mean, _m2;
    private long _n, _t;

    /// <summary>Creates the chart.</summary>
    /// <param name="lambda">Smoothing constant in (0, 1].</param>
    /// <param name="l">Control-limit width in sigmas (typically 2.7–3).</param>
    /// <param name="warmUp">Samples used to estimate the in-control mean and σ.</param>
    public EwmaDetector(double lambda = 0.1, double l = 3.0, int warmUp = 100)
    {
        if (lambda is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(lambda));
        ArgumentOutOfRangeException.ThrowIfLessThan(warmUp, 2);
        Lambda = lambda; L = l; WarmUp = warmUp;
    }

    /// <summary>Smoothing constant λ.</summary>
    public double Lambda { get; }

    /// <summary>Limit width L.</summary>
    public double L { get; }

    /// <summary>Warm-up length.</summary>
    public int WarmUp { get; }

    /// <summary>Current EWMA statistic.</summary>
    public double Statistic => _z;

    /// <summary>Estimated in-control mean.</summary>
    public double Mean => _mean;

    /// <summary>Estimated in-control standard deviation.</summary>
    public double Sigma => _n > 1 ? Math.Sqrt(_m2 / (_n - 1)) : 0;

    /// <summary>Scores a sample. During warm-up the baseline is learned (Welford) and nothing is flagged.</summary>
    public AnomalyScore Update(double x)
    {
        if (_n < WarmUp)
        {
            _n++;
            double d = x - _mean;
            _mean += d / _n;
            _m2 += d * (x - _mean);
            _z = _mean;
            return new AnomalyScore(x, 0, false, _mean);
        }
        _t++;
        _z = Lambda * x + (1 - Lambda) * _z;
        double sigma = Sigma;
        double factor = Math.Sqrt(Lambda / (2 - Lambda) * (1 - Math.Pow(1 - Lambda, 2 * _t)));
        double limit = L * sigma * factor;
        double score = limit > 0 ? (_z - _mean) / (sigma * factor) : 0;
        return new AnomalyScore(x, score, limit > 0 && Math.Abs(_z - _mean) > limit, _mean);
    }

    /// <summary>Runs a fresh chart over a series; returns indices where it signals.</summary>
    public static List<int> Detect(ReadOnlySpan<double> series, double lambda = 0.1, double l = 3.0, int warmUp = 100)
    {
        var d = new EwmaDetector(lambda, l, warmUp);
        var hits = new List<int>();
        for (int i = 0; i < series.Length; i++) if (d.Update(series[i]).IsAnomaly) hits.Add(i);
        return hits;
    }
}
