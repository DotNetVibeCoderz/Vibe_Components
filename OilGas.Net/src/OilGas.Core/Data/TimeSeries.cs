namespace OilGas.Core.Data;

/// <summary>A single time-stamped sample with OPC-style quality.</summary>
public readonly record struct Sample(DateTime Time, double Value, Quality Quality = Quality.Good);

public enum Quality : byte { Good = 0, Uncertain = 1, Bad = 2 }

public enum Aggregate { Average, Min, Max, Sum, Count, First, Last, TimeWeightedAverage }

/// <summary>
/// Memory-efficient time series stored as parallel arrays (struct-of-arrays) of ticks and values.
/// Samples must be appended in non-decreasing time order.
/// </summary>
public sealed class TimeSeries
{
    private long[] _ticks;
    private double[] _values;
    private int _count;

    public TimeSeries(string name, string unit = "", int capacity = 256)
    {
        Name = name;
        Unit = unit;
        _ticks = new long[Math.Max(4, capacity)];
        _values = new double[Math.Max(4, capacity)];
    }

    public string Name { get; }
    public string Unit { get; }
    public int Count => _count;
    public ReadOnlySpan<long> Ticks => _ticks.AsSpan(0, _count);
    public ReadOnlySpan<double> Values => _values.AsSpan(0, _count);
    public DateTime Start => _count > 0 ? new DateTime(_ticks[0], DateTimeKind.Utc) : default;
    public DateTime End => _count > 0 ? new DateTime(_ticks[_count - 1], DateTimeKind.Utc) : default;

    public Sample this[int index] => (uint)index < (uint)_count
        ? new Sample(new DateTime(_ticks[index], DateTimeKind.Utc), _values[index])
        : throw new ArgumentOutOfRangeException(nameof(index));

    public void Add(DateTime time, double value)
    {
        long t = time.Ticks;
        if (_count > 0 && t < _ticks[_count - 1])
            throw new ArgumentException("Samples must be appended in chronological order.", nameof(time));
        if (_count == _ticks.Length)
        {
            Array.Resize(ref _ticks, _count * 2);
            Array.Resize(ref _values, _count * 2);
        }
        _ticks[_count] = t;
        _values[_count++] = value;
    }

    public void AddRange(IEnumerable<Sample> samples)
    {
        foreach (var s in samples) Add(s.Time, s.Value);
    }

    /// <summary>Index of the first sample with time >= t (binary search).</summary>
    public int LowerBound(DateTime t)
    {
        var ticks = Ticks;
        int lo = 0, hi = ticks.Length;
        long x = t.Ticks;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (ticks[mid] < x) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>Linearly interpolated value at time t (clamped to the series ends).</summary>
    public double Interpolate(DateTime t)
    {
        if (_count == 0) return double.NaN;
        long x = t.Ticks;
        if (x <= _ticks[0]) return _values[0];
        if (x >= _ticks[_count - 1]) return _values[_count - 1];
        int i = LowerBound(t);
        if (_ticks[i] == x) return _values[i];
        double f = (double)(x - _ticks[i - 1]) / (_ticks[i] - _ticks[i - 1]);
        return _values[i - 1] + f * (_values[i] - _values[i - 1]);
    }

    /// <summary>Slice [from, to) as a new series.</summary>
    public TimeSeries Slice(DateTime from, DateTime to)
    {
        int a = LowerBound(from), b = LowerBound(to);
        int n = Math.Max(0, b - a);
        var ts = new TimeSeries(Name, Unit, n);
        _ticks.AsSpan(a, n).CopyTo(ts._ticks);
        _values.AsSpan(a, n).CopyTo(ts._values);
        ts._count = n;
        return ts;
    }

    /// <summary>Aggregate into fixed buckets of <paramref name="interval"/> starting at <paramref name="origin"/>.</summary>
    public TimeSeries Resample(TimeSpan interval, Aggregate aggregate = Aggregate.Average, DateTime? origin = null)
    {
        var result = new TimeSeries(Name, Unit);
        if (_count == 0) return result;
        long step = interval.Ticks;
        long org = (origin ?? Start).Ticks;
        int i = 0;
        while (i < _count)
        {
            long bucket = org + (_ticks[i] - org) / step * step;
            int j = i;
            while (j < _count && _ticks[j] < bucket + step) j++;
            result.Add(new DateTime(bucket, DateTimeKind.Utc), Reduce(i, j, aggregate));
            i = j;
        }
        return result;
    }

    /// <summary>Aggregate over the whole series.</summary>
    public double Reduce(Aggregate aggregate) => _count == 0 ? double.NaN : Reduce(0, _count, aggregate);

    private double Reduce(int a, int b, Aggregate agg)
    {
        var v = _values.AsSpan(a, b - a);
        switch (agg)
        {
            case Aggregate.Count: return v.Length;
            case Aggregate.First: return v[0];
            case Aggregate.Last: return v[^1];
            case Aggregate.Min: { double m = double.MaxValue; foreach (var x in v) if (x < m) m = x; return m; }
            case Aggregate.Max: { double m = double.MinValue; foreach (var x in v) if (x > m) m = x; return m; }
            case Aggregate.Sum: { double s = 0; foreach (var x in v) s += x; return s; }
            case Aggregate.TimeWeightedAverage:
                {
                    double area = 0; long span = 0;
                    for (int k = a; k < b - 1; k++)
                    {
                        long dt = _ticks[k + 1] - _ticks[k];
                        area += 0.5 * (_values[k] + _values[k + 1]) * dt;
                        span += dt;
                    }
                    if (span > 0) return area / span;
                    goto default;
                }
            default: { double s = 0; foreach (var x in v) s += x; return s / v.Length; }
        }
    }

    public IEnumerable<Sample> AsEnumerable()
    {
        for (int i = 0; i < _count; i++) yield return this[i];
    }
}
