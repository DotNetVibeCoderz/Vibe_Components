namespace CivilEngineering.DigitalTwin.TimeSeries;

/// <summary>Aggregate of the samples falling in one downsampling bucket.</summary>
/// <param name="Start">Bucket start (inclusive).</param>
/// <param name="Min">Minimum value.</param>
/// <param name="Max">Maximum value.</param>
/// <param name="Mean">Arithmetic mean.</param>
/// <param name="Count">Number of samples.</param>
public readonly record struct DownsampleBucket(DateTimeOffset Start, double Min, double Max, double Mean, int Count);

/// <summary>A contiguous copy of samples returned by range queries (struct-of-arrays layout).</summary>
/// <param name="Timestamps">UTC timestamps.</param>
/// <param name="Values">Values, aligned with <paramref name="Timestamps"/>.</param>
public sealed record TimeSeriesSlice(DateTimeOffset[] Timestamps, double[] Values)
{
    /// <summary>Number of samples.</summary>
    public int Count => Values.Length;

    /// <summary>An empty slice.</summary>
    public static TimeSeriesSlice Empty { get; } = new([], []);
}

/// <summary>
/// A fixed-capacity ring buffer of (timestamp, value) samples stored as parallel <c>long</c> (UTC ticks) and
/// <c>double</c> arrays. When full, the oldest sample is overwritten. Samples must arrive in non-decreasing time
/// order; late samples are rejected and counted in <see cref="RejectedOutOfOrder"/> so that range queries can
/// binary-search. Not thread-safe; <see cref="TimeSeriesStore"/> adds per-series locking.
/// </summary>
public sealed class TimeSeriesBuffer
{
    private readonly long[] _ticks;
    private readonly double[] _values;
    private int _head; // index of the oldest sample
    private int _count;

    /// <summary>Creates a buffer holding up to <paramref name="capacity"/> samples.</summary>
    public TimeSeriesBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _ticks = new long[capacity];
        _values = new double[capacity];
    }

    /// <summary>Maximum number of samples kept.</summary>
    public int Capacity => _values.Length;

    /// <summary>Current number of samples.</summary>
    public int Count => _count;

    /// <summary>Samples rejected because they were older than the newest sample.</summary>
    public long RejectedOutOfOrder { get; private set; }

    /// <summary>Total samples ever accepted (including overwritten ones).</summary>
    public long TotalAppended { get; private set; }

    /// <summary>Appends a sample. Returns false (and counts it) when older than the newest stored sample.</summary>
    public bool Append(DateTimeOffset timestamp, double value) => Append(timestamp.UtcTicks, value);

    /// <summary>Appends a sample given UTC ticks.</summary>
    public bool Append(long utcTicks, double value)
    {
        if (_count > 0 && utcTicks < _ticks[Physical(_count - 1)]) { RejectedOutOfOrder++; return false; }
        int cap = _values.Length;
        int idx;
        if (_count < cap) { idx = Physical(_count); _count++; }
        else { idx = _head; _head = _head + 1 == cap ? 0 : _head + 1; }
        _ticks[idx] = utcTicks;
        _values[idx] = value;
        TotalAppended++;
        return true;
    }

    /// <summary>Removes all samples.</summary>
    public void Clear() { _head = 0; _count = 0; }

    /// <summary>The newest sample, or null when empty.</summary>
    public (DateTimeOffset Timestamp, double Value)? Latest =>
        _count == 0 ? null : (new DateTimeOffset(_ticks[Physical(_count - 1)], TimeSpan.Zero), _values[Physical(_count - 1)]);

    /// <summary>The oldest sample, or null when empty.</summary>
    public (DateTimeOffset Timestamp, double Value)? Oldest =>
        _count == 0 ? null : (new DateTimeOffset(_ticks[_head], TimeSpan.Zero), _values[_head]);

    /// <summary>Sample at logical index (0 = oldest).</summary>
    public (DateTimeOffset Timestamp, double Value) this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            int p = Physical(index);
            return (new DateTimeOffset(_ticks[p], TimeSpan.Zero), _values[p]);
        }
    }

    /// <summary>Logical index range [start, end) of samples with <paramref name="from"/> ≤ t &lt; <paramref name="to"/>.</summary>
    public (int Start, int End) IndexRange(DateTimeOffset from, DateTimeOffset to)
    {
        int start = LowerBound(from.UtcTicks);
        int end = LowerBound(to.UtcTicks);
        return (start, Math.Max(start, end));
    }

    /// <summary>Copies samples in [from, to) into a new slice.</summary>
    public TimeSeriesSlice Range(DateTimeOffset from, DateTimeOffset to)
    {
        var (s, e) = IndexRange(from, to);
        int n = e - s;
        if (n == 0) return TimeSeriesSlice.Empty;
        var ts = new DateTimeOffset[n];
        var vs = new double[n];
        for (int i = 0; i < n; i++)
        {
            int p = Physical(s + i);
            ts[i] = new DateTimeOffset(_ticks[p], TimeSpan.Zero);
            vs[i] = _values[p];
        }
        return new TimeSeriesSlice(ts, vs);
    }

    /// <summary>Copies the values in [from, to) into <paramref name="destination"/>; returns the count written.</summary>
    public int CopyValues(DateTimeOffset from, DateTimeOffset to, Span<double> destination)
    {
        var (s, e) = IndexRange(from, to);
        int n = Math.Min(e - s, destination.Length);
        if (n <= 0) return 0;
        int p = Physical(s);
        int first = Math.Min(n, _values.Length - p);
        _values.AsSpan(p, first).CopyTo(destination);
        if (first < n) _values.AsSpan(0, n - first).CopyTo(destination[first..]);
        return n;
    }

    /// <summary>The most recent <paramref name="n"/> values (fewer when not available), oldest first.</summary>
    public double[] LastValues(int n)
    {
        n = Math.Clamp(n, 0, _count);
        var result = new double[n];
        for (int i = 0; i < n; i++) result[i] = _values[Physical(_count - n + i)];
        return result;
    }

    /// <summary>
    /// Aggregates samples in [from, to) into fixed-width buckets aligned to <paramref name="from"/>.
    /// Empty buckets are omitted. Single pass, no allocation besides the result.
    /// </summary>
    public List<DownsampleBucket> Downsample(DateTimeOffset from, DateTimeOffset to, TimeSpan bucket)
    {
        if (bucket <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(bucket));
        var result = new List<DownsampleBucket>();
        var (s, e) = IndexRange(from, to);
        long origin = from.UtcTicks, width = bucket.Ticks;
        long current = long.MinValue;
        double min = 0, max = 0, sum = 0;
        int count = 0;
        for (int i = s; i < e; i++)
        {
            int p = Physical(i);
            long b = (_ticks[p] - origin) / width;
            if (b != current)
            {
                if (count > 0) result.Add(new DownsampleBucket(new DateTimeOffset(origin + current * width, TimeSpan.Zero), min, max, sum / count, count));
                current = b; min = double.PositiveInfinity; max = double.NegativeInfinity; sum = 0; count = 0;
            }
            double v = _values[p];
            if (v < min) min = v;
            if (v > max) max = v;
            sum += v;
            count++;
        }
        if (count > 0) result.Add(new DownsampleBucket(new DateTimeOffset(origin + current * width, TimeSpan.Zero), min, max, sum / count, count));
        return result;
    }

    private int Physical(int logical)
    {
        int p = _head + logical;
        return p >= _values.Length ? p - _values.Length : p;
    }

    private int LowerBound(long ticks)
    {
        int lo = 0, hi = _count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_ticks[Physical(mid)] < ticks) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}
