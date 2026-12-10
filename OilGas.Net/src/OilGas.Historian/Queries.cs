using OilGas.Core.Data;

namespace OilGas.Historian;

/// <summary>Aggregate functions over a time interval.</summary>
public enum HistorianAggregate : byte
{
    /// <summary>Arithmetic mean of good samples in the interval.</summary>
    Average,
    /// <summary>Time-weighted average with linear interpolation (boundary values interpolated).</summary>
    TimeWeightedAverage,
    Min,
    Max,
    Count,
    /// <summary>Max − Min.</summary>
    Range,
    /// <summary>Sample standard deviation.</summary>
    StdDev,
    /// <summary>Totalizer: time integral divided by the tag's rate unit (e.g. bbl/d × days → bbl).</summary>
    Total,
    First,
    Last,
    /// <summary>Last − First.</summary>
    Delta,
}

/// <summary>All aggregates for one interval.</summary>
public sealed record AggregateSummary(DateTime From, DateTime To, int Count, double Average, double TimeWeightedAverage,
    double Min, double Max, double Range, double StdDev, double Total, double First, double Last);

/// <summary>Aggregation primitives over time-ordered samples.</summary>
public static class Aggregation
{
    /// <summary>
    /// Build the time-weighting support: neighbours outside the interval plus good samples inside, with the last
    /// value held flat to <paramref name="to"/> when there is no later sample.
    /// </summary>
    internal static List<Sample> Support(IReadOnlyList<Sample> inside, Sample? before, Sample? after, DateTime to)
    {
        var l = new List<Sample>(inside.Count + 3);
        if (before is { } b && b.Quality != Quality.Bad && !double.IsNaN(b.Value)) l.Add(b);
        foreach (var s in inside) if (s.Quality != Quality.Bad && !double.IsNaN(s.Value)) l.Add(s);
        if (after is { } a && a.Quality != Quality.Bad && !double.IsNaN(a.Value)) l.Add(a);
        if (after is null && l.Count > 0 && l[^1].Time < to) l.Add(l[^1] with { Time = to });
        return l;
    }

    /// <summary>Integral (value × seconds) and covered seconds of a piecewise-linear series over [from, to].</summary>
    public static (double Area, double Seconds) Integrate(IReadOnlyList<Sample> pts, DateTime from, DateTime to)
    {
        double area = 0, secs = 0;
        long a = from.Ticks, b = to.Ticks;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            long t0 = pts[i].Time.Ticks, t1 = pts[i + 1].Time.Ticks;
            if (t1 <= a || t0 >= b || t1 <= t0) continue;
            long c0 = Math.Max(t0, a), c1 = Math.Min(t1, b);
            double v0 = Lerp(pts[i], pts[i + 1], c0), v1 = Lerp(pts[i], pts[i + 1], c1);
            double dt = (c1 - c0) / (double)TimeSpan.TicksPerSecond;
            area += 0.5 * (v0 + v1) * dt;
            secs += dt;
        }
        return (area, secs);
    }

    internal static double Lerp(in Sample p0, in Sample p1, long t)
    {
        long d = p1.Time.Ticks - p0.Time.Ticks;
        if (d == 0) return p1.Value;
        return p0.Value + (p1.Value - p0.Value) * ((t - p0.Time.Ticks) / (double)d);
    }

    /// <summary>Time-weighted average of a series over [from, to].</summary>
    public static double TimeWeightedAverage(IReadOnlyList<Sample> pts, DateTime from, DateTime to)
    {
        var (area, secs) = Integrate(pts, from, to);
        if (secs > 0) return area / secs;
        foreach (var p in pts) if (p.Time >= from && p.Time <= to) return p.Value;
        return double.NaN;
    }

    /// <summary>Compute one aggregate.</summary>
    public static double Compute(HistorianAggregate agg, IReadOnlyList<Sample> inside, Sample? before, Sample? after,
        DateTime from, DateTime to, TimeSpan totalizerUnit)
    {
        if (agg is HistorianAggregate.TimeWeightedAverage or HistorianAggregate.Total)
        {
            var sup = Support(inside, before, after, to);
            if (agg == HistorianAggregate.TimeWeightedAverage) return TimeWeightedAverage(sup, from, to);
            return Integrate(sup, from, to).Area / totalizerUnit.TotalSeconds;
        }
        int n = 0; double sum = 0, sum2 = 0, min = double.PositiveInfinity, max = double.NegativeInfinity, first = double.NaN, last = double.NaN;
        foreach (var s in inside)
        {
            if (s.Quality == Quality.Bad || double.IsNaN(s.Value)) continue;
            double v = s.Value;
            if (n == 0) first = v;
            last = v;
            n++; sum += v; sum2 += v * v;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        if (agg == HistorianAggregate.Count) return n;
        if (n == 0) return double.NaN;
        double mean = sum / n;
        return agg switch
        {
            HistorianAggregate.Average => mean,
            HistorianAggregate.Min => min,
            HistorianAggregate.Max => max,
            HistorianAggregate.Range => max - min,
            HistorianAggregate.StdDev => n > 1 ? Math.Sqrt(Math.Max(0, (sum2 - n * mean * mean) / (n - 1))) : 0,
            HistorianAggregate.First => first,
            HistorianAggregate.Last => last,
            HistorianAggregate.Delta => last - first,
            _ => double.NaN,
        };
    }
}

/// <summary>Plot-optimised downsampling.</summary>
public static class Downsampling
{
    /// <summary>
    /// Largest-Triangle-Three-Buckets (Steinarsson 2013): selects <paramref name="threshold"/> points that preserve
    /// the visual shape of the series.
    /// </summary>
    public static Sample[] Lttb(IReadOnlyList<Sample> data, int threshold)
    {
        int n = data.Count;
        if (threshold >= n || threshold < 3)
        {
            var copy = new Sample[n];
            for (int i = 0; i < n; i++) copy[i] = data[i];
            return copy;
        }
        long t0 = data[0].Time.Ticks;
        double X(int i) => (data[i].Time.Ticks - t0) / (double)TimeSpan.TicksPerSecond;
        var result = new Sample[threshold];
        int r = 0;
        result[r++] = data[0];
        double every = (double)(n - 2) / (threshold - 2);
        int a = 0;
        for (int i = 0; i < threshold - 2; i++)
        {
            int avgStart = (int)Math.Floor((i + 1) * every) + 1;
            int avgEnd = Math.Min((int)Math.Floor((i + 2) * every) + 1, n);
            double avgX = 0, avgY = 0;
            int len = avgEnd - avgStart;
            for (int k = avgStart; k < avgEnd; k++) { avgX += X(k); avgY += data[k].Value; }
            if (len > 0) { avgX /= len; avgY /= len; } else { avgX = X(n - 1); avgY = data[n - 1].Value; }

            int rangeStart = (int)Math.Floor(i * every) + 1;
            int rangeEnd = (int)Math.Floor((i + 1) * every) + 1;
            double ax = X(a), ay = data[a].Value;
            double maxArea = -1; int next = rangeStart;
            for (int k = rangeStart; k < rangeEnd; k++)
            {
                double area = Math.Abs((ax - avgX) * (data[k].Value - ay) - (ax - X(k)) * (avgY - ay));
                if (area > maxArea) { maxArea = area; next = k; }
            }
            result[r++] = data[next];
            a = next;
        }
        result[r] = data[n - 1];
        return result;
    }

    /// <summary>
    /// Min/max per pixel (M4-style): for each of <paramref name="pixels"/> time buckets keeps the first, min, max and
    /// last samples (deduplicated, chronological). Guarantees pixel-exact line rendering of extremes.
    /// </summary>
    public static Sample[] MinMaxPerPixel(IReadOnlyList<Sample> data, DateTime from, DateTime to, int pixels)
    {
        var result = new List<Sample>(pixels * 4);
        if (data.Count == 0 || pixels <= 0 || to <= from) return [];
        long a = from.Ticks; double w = (to.Ticks - a) / (double)pixels;
        int i = 0;
        while (i < data.Count && data[i].Time.Ticks < a) i++;
        while (i < data.Count && data[i].Time.Ticks <= to.Ticks)
        {
            int bucket = Math.Min(pixels - 1, (int)((data[i].Time.Ticks - a) / w));
            int first = i, minI = i, maxI = i, last = i;
            while (i < data.Count && data[i].Time.Ticks <= to.Ticks && Math.Min(pixels - 1, (int)((data[i].Time.Ticks - a) / w)) == bucket)
            {
                if (data[i].Value < data[minI].Value) minI = i;
                if (data[i].Value > data[maxI].Value) maxI = i;
                last = i;
                i++;
            }
            Span<int> idx = [first, minI, maxI, last];
            idx.Sort();
            int prev = -1;
            foreach (var k in idx) if (k != prev) { result.Add(data[k]); prev = k; }
        }
        return [.. result];
    }
}
