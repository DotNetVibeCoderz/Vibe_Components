using OilGas.Exploration;

namespace OilGas.Seismic;

/// <summary>Seismic event followed by the horizon tracker.</summary>
public enum HorizonEvent { Peak, Trough }

/// <summary>Horizon auto-tracking parameters.</summary>
/// <param name="Event">Peak (maximum) or trough (minimum).</param>
/// <param name="SearchWindow">± samples searched around the predicted position on the next trace.</param>
/// <param name="CorrelationHalfWindow">± samples of the waveform used for cross-correlation between traces.</param>
/// <param name="MinCorrelation">Minimum normalized cross-correlation to accept a pick.</param>
public sealed record HorizonTrackingOptions(HorizonEvent Event = HorizonEvent.Peak, int SearchWindow = 3, int CorrelationHalfWindow = 5, double MinCorrelation = 0.7);

/// <summary>A tracked 3D horizon: fractional sample index per (inline index, crossline index), NaN where untracked.</summary>
public sealed record HorizonGrid(int InlineCount, int CrosslineCount, double[] Samples, double[] Quality)
{
    public double this[int i, int j] => Samples[i * CrosslineCount + j];
    public int TrackedCount => Samples.Count(v => !double.IsNaN(v));
    public double Coverage => (double)TrackedCount / Samples.Length;

    /// <summary>Convert sample indices to two-way time (ms).</summary>
    public double[] ToTimeMs(double dtMs, double startMs = 0) => Samples.Select(s => double.IsNaN(s) ? double.NaN : startMs + s * dtMs).ToArray();
}

/// <summary>
/// Seed-based horizon auto-tracking (waveform-correlation tracking): from a seed, follow the nearest peak/trough on
/// neighbouring traces within a search window, accepting the candidate whose waveform best correlates with the
/// previously picked trace. The 3D tracker is quality-guided (best-correlated neighbours first, priority queue).
/// Picks are refined to sub-sample precision by parabolic interpolation.
/// </summary>
public static class HorizonTracker
{
    /// <summary>Track a horizon across a 2D section [trace][sample]. Returns fractional sample index per trace (NaN = not tracked).</summary>
    public static double[] Track2D(ReadOnlySpan<float> section, int traceCount, int samplesPerTrace, int seedTrace, double seedSample, HorizonTrackingOptions? options = null)
    {
        var o = options ?? new HorizonTrackingOptions();
        int ns = samplesPerTrace;
        var data = section.ToArray();
        var picks = new double[traceCount];
        Array.Fill(picks, double.NaN);
        double seed = SnapToEvent(data.AsSpan(seedTrace * ns, ns), seedSample, o.SearchWindow, o.Event);
        if (double.IsNaN(seed)) return picks;
        picks[seedTrace] = seed;
        foreach (int dir in new[] { 1, -1 })
        {
            int prev = seedTrace;
            for (int t = seedTrace + dir; t >= 0 && t < traceCount; t += dir)
            {
                var (pick, corr) = FollowNext(data.AsSpan(prev * ns, ns), picks[prev], data.AsSpan(t * ns, ns), o);
                if (double.IsNaN(pick) || corr < o.MinCorrelation) break;
                picks[t] = pick;
                prev = t;
            }
        }
        return picks;
    }

    /// <summary>Track a horizon through a 3D volume from a seed (inline index, crossline index, sample).</summary>
    public static HorizonGrid Track3D(SeismicVolume volume, int seedInlineIndex, int seedCrosslineIndex, double seedSample, HorizonTrackingOptions? options = null)
    {
        var o = options ?? new HorizonTrackingOptions();
        int ni = volume.InlineCount, nj = volume.CrosslineCount;
        var picks = new double[ni * nj];
        var quality = new double[ni * nj];
        Array.Fill(picks, double.NaN);
        double seed = SnapToEvent(volume.Trace(seedInlineIndex, seedCrosslineIndex), seedSample, o.SearchWindow, o.Event);
        if (double.IsNaN(seed)) return new HorizonGrid(ni, nj, picks, quality);
        var pq = new PriorityQueue<(int I, int J, double Pick, double Corr), double>();
        int s0 = seedInlineIndex * nj + seedCrosslineIndex;
        picks[s0] = seed; quality[s0] = 1;
        void Expand(int i, int j)
        {
            ReadOnlySpan<(int, int)> nb = [(1, 0), (-1, 0), (0, 1), (0, -1)];
            foreach (var (di, dj) in nb)
            {
                int a = i + di, b = j + dj;
                if (a < 0 || b < 0 || a >= ni || b >= nj || !double.IsNaN(picks[a * nj + b])) continue;
                var (pick, corr) = FollowNext(volume.Trace(i, j), picks[i * nj + j], volume.Trace(a, b), o);
                if (!double.IsNaN(pick) && corr >= o.MinCorrelation) pq.Enqueue((a, b, pick, corr), -corr);
            }
        }
        Expand(seedInlineIndex, seedCrosslineIndex);
        while (pq.TryDequeue(out var c, out _))
        {
            int idx = c.I * nj + c.J;
            if (!double.IsNaN(picks[idx])) continue;
            picks[idx] = c.Pick; quality[idx] = c.Corr;
            Expand(c.I, c.J);
        }
        return new HorizonGrid(ni, nj, picks, quality);
    }

    private static (double Pick, double Corr) FollowNext(ReadOnlySpan<float> refTrace, double refPick, ReadOnlySpan<float> next, HorizonTrackingOptions o)
    {
        int ns = next.Length, c = (int)System.Math.Round(refPick), hw = o.CorrelationHalfWindow;
        double best = double.NegativeInfinity, bestPick = double.NaN;
        for (int k = System.Math.Max(1, c - o.SearchWindow); k <= System.Math.Min(ns - 2, c + o.SearchWindow); k++)
        {
            if (!IsEvent(next, k, o.Event)) continue;
            double corr = WindowCorrelation(refTrace, c, next, k, hw);
            if (corr > best) { best = corr; bestPick = Refine(next, k); }
        }
        return (bestPick, best);
    }

    private static bool IsEvent(ReadOnlySpan<float> t, int k, HorizonEvent e) =>
        e == HorizonEvent.Peak ? t[k] >= t[k - 1] && t[k] > t[k + 1] && t[k] > 0 : t[k] <= t[k - 1] && t[k] < t[k + 1] && t[k] < 0;

    private static double WindowCorrelation(ReadOnlySpan<float> a, int ca, ReadOnlySpan<float> b, int cb, int hw)
    {
        double sab = 0, saa = 0, sbb = 0;
        for (int w = -hw; w <= hw; w++)
        {
            int ia = ca + w, ib = cb + w;
            if (ia < 0 || ib < 0 || ia >= a.Length || ib >= b.Length) continue;
            sab += a[ia] * b[ib]; saa += a[ia] * a[ia]; sbb += b[ib] * b[ib];
        }
        return saa > 0 && sbb > 0 ? sab / System.Math.Sqrt(saa * sbb) : 0;
    }

    /// <summary>Snap a position to the nearest extremum of the requested type within ±window samples.</summary>
    public static double SnapToEvent(ReadOnlySpan<float> trace, double sample, int window, HorizonEvent e)
    {
        int c = (int)System.Math.Round(sample);
        for (int d = 0; d <= window; d++)
            foreach (int k in new[] { c - d, c + d })
                if (k >= 1 && k < trace.Length - 1 && IsEvent(trace, k, e)) return Refine(trace, k);
        return double.NaN;
    }

    /// <summary>Parabolic sub-sample refinement of an extremum at integer index k.</summary>
    public static double Refine(ReadOnlySpan<float> t, int k)
    {
        if (k <= 0 || k >= t.Length - 1) return k;
        double ym = t[k - 1], y0 = t[k], yp = t[k + 1];
        double den = ym - 2 * y0 + yp;
        return System.Math.Abs(den) < 1e-20 ? k : k + 0.5 * (ym - yp) / den;
    }
}
