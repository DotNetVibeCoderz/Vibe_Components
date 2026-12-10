using OilGas.Numerics;

namespace OilGas.Seismic;

/// <summary>Convolution utilities.</summary>
public static class Convolution
{
    /// <summary>Full linear convolution (length n + m − 1).</summary>
    public static double[] Full(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        if (a.Length == 0 || b.Length == 0) return Array.Empty<double>();
        var r = new double[a.Length + b.Length - 1];
        for (int i = 0; i < a.Length; i++)
        {
            double ai = a[i];
            if (ai == 0) continue;
            for (int j = 0; j < b.Length; j++) r[i + j] += ai * b[j];
        }
        return r;
    }

    /// <summary>Convolution with a centred (zero-phase) wavelet, output aligned with and the same length as the signal.</summary>
    public static double[] Same(ReadOnlySpan<double> signal, ReadOnlySpan<double> wavelet)
    {
        var full = Full(signal, wavelet);
        int c = wavelet.Length / 2;
        return full.AsSpan(c, signal.Length).ToArray();
    }

    /// <summary>Normalized cross-correlation coefficient of two equal-length windows.</summary>
    public static double Correlation(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < a.Length; i++) { sab += a[i] * b[i]; saa += a[i] * a[i]; sbb += b[i] * b[i]; }
        return saa > 0 && sbb > 0 ? sab / System.Math.Sqrt(saa * sbb) : 0;
    }
}

/// <summary>Acoustic impedance and reflection coefficients.</summary>
public static class Reflectivity
{
    /// <summary>Velocity (depth units per second) from sonic slowness in µs per depth unit.</summary>
    public static double VelocityFromSonic(double dtUsPerUnit) => 1e6 / dtUsPerUnit;

    /// <summary>Acoustic impedance Z = ρ·V from sonic slowness (µs/unit) and density (g/cc). Result in (g/cc)·(unit/s).</summary>
    public static double[] ImpedanceFromLogs(ReadOnlySpan<double> dtUsPerUnit, ReadOnlySpan<double> rhobGcc)
    {
        var z = new double[dtUsPerUnit.Length];
        for (int i = 0; i < z.Length; i++) z[i] = rhobGcc[i] * 1e6 / dtUsPerUnit[i];
        return FillGaps(z);
    }

    /// <summary>Normal-incidence reflection coefficients r_i = (Z_{i+1} − Z_i)/(Z_{i+1} + Z_i); last sample 0.</summary>
    public static double[] Coefficients(ReadOnlySpan<double> impedance)
    {
        var r = new double[impedance.Length];
        for (int i = 0; i + 1 < impedance.Length; i++)
        {
            double s = impedance[i + 1] + impedance[i];
            r[i] = s != 0 && double.IsFinite(s) ? (impedance[i + 1] - impedance[i]) / s : 0;
        }
        return r;
    }

    /// <summary>Resample a depth-domain impedance log onto a regular two-way-time axis and compute reflectivity in time.</summary>
    public static (double[] TimeMs, double[] Impedance, double[] Reflectivity) ToTime(ReadOnlySpan<double> depth, ReadOnlySpan<double> impedance,
        TimeDepthRelation td, double dtMs)
    {
        double t0 = td.TwtAtDepth(depth[0]), t1 = td.TwtAtDepth(depth[^1]);
        int n = (int)System.Math.Floor((t1 - t0) / dtMs) + 1;
        var time = new double[n]; var zt = new double[n];
        var d = depth.ToArray(); var z = impedance.ToArray();
        for (int k = 0; k < n; k++)
        {
            time[k] = t0 + k * dtMs;
            zt[k] = Interp.Linear(d, z, td.DepthAtTwt(time[k]));
        }
        return (time, zt, Coefficients(zt));
    }

    internal static double[] FillGaps(double[] v)
    {
        double last = double.NaN;
        for (int i = 0; i < v.Length; i++) { if (double.IsFinite(v[i])) last = v[i]; else v[i] = last; }
        last = double.NaN;
        for (int i = v.Length - 1; i >= 0; i--) { if (double.IsFinite(v[i])) last = v[i]; else v[i] = last; }
        return v;
    }
}

/// <summary>
/// Time-depth relationship (monotonic), e.g. from checkshots or integrated sonic. Depths in any unit, two-way time in ms.
/// </summary>
public sealed record TimeDepthRelation(double[] Depth, double[] TwtMs)
{
    public double TwtAtDepth(double depth) => Interp.Linear(Depth, TwtMs, depth);
    public double DepthAtTwt(double twtMs) => Interp.Linear(TwtMs, Depth, twtMs);

    /// <summary>From checkshot (or VSP first-break) one-way times in ms at measured depths below datum.</summary>
    public static TimeDepthRelation FromCheckshots(ReadOnlySpan<double> depth, ReadOnlySpan<double> oneWayTimeMs)
    {
        var dd = depth.ToArray();
        var idx = Enumerable.Range(0, dd.Length).OrderBy(i => dd[i]).ToArray();
        var d = new double[idx.Length]; var t = new double[idx.Length];
        for (int k = 0; k < idx.Length; k++) { d[k] = depth[idx[k]]; t[k] = 2 * oneWayTimeMs[idx[k]]; }
        return new TimeDepthRelation(d, t);
    }

    /// <summary>
    /// Integrate a sonic log: TWT(z) = TWT(z0) + 2 Σ Δt·Δz. <paramref name="dtUsPerDepthUnit"/> must be in µs per depth unit
    /// (convert µs/ft to µs/m by dividing by 0.3048). NaN sonic samples are filled by neighbours.
    /// </summary>
    public static TimeDepthRelation FromSonic(ReadOnlySpan<double> depth, ReadOnlySpan<double> dtUsPerDepthUnit, double startTwtMs)
    {
        var dt = Reflectivity.FillGaps(dtUsPerDepthUnit.ToArray());
        var d = depth.ToArray();
        var t = new double[d.Length];
        t[0] = startTwtMs;
        for (int i = 1; i < d.Length; i++) t[i] = t[i - 1] + 2 * 0.5 * (dt[i] + dt[i - 1]) * (d[i] - d[i - 1]) * 1e-3; // µs→ms
        return new TimeDepthRelation(d, t);
    }

    /// <summary>
    /// Calibrate this (sonic) relation to checkshots: drift = TWT_checkshot − TWT_sonic at checkshot depths, linearly
    /// interpolated in depth (held constant outside) and added to the sonic times.
    /// </summary>
    public TimeDepthRelation CalibrateTo(TimeDepthRelation checkshots)
    {
        var drift = new double[checkshots.Depth.Length];
        for (int i = 0; i < drift.Length; i++) drift[i] = checkshots.TwtMs[i] - TwtAtDepth(checkshots.Depth[i]);
        var t = new double[Depth.Length];
        for (int i = 0; i < t.Length; i++) t[i] = TwtMs[i] + Interp.Linear(checkshots.Depth, drift, Depth[i]);
        return new TimeDepthRelation(Depth, t);
    }

    /// <summary>Interval velocity (depth units/s) between consecutive samples.</summary>
    public double[] IntervalVelocity()
    {
        var v = new double[Depth.Length];
        for (int i = 1; i < v.Length; i++) v[i] = 2 * (Depth[i] - Depth[i - 1]) / ((TwtMs[i] - TwtMs[i - 1]) / 1000);
        if (v.Length > 1) v[0] = v[1];
        return v;
    }

    /// <summary>Average velocity (depth units/s) from datum: Vavg = 2 z / TWT.</summary>
    public double AverageVelocityAt(double depth) => 2 * depth / (TwtAtDepth(depth) / 1000);
}

/// <summary>Result of a synthetic seismogram computation.</summary>
public sealed record SyntheticSeismogram(double[] TimeMs, double[] Impedance, double[] Reflectivity, double[] Trace, double[] Wavelet, TimeDepthRelation TimeDepth);

/// <summary>Well-tie synthetic seismogram builder (convolutional model).</summary>
public static class WellTie
{
    /// <summary>
    /// Build a synthetic: AI from sonic/density → time conversion (via <paramref name="timeDepth"/> or integrated sonic)
    /// → reflectivity → convolution with <paramref name="wavelet"/>.
    /// </summary>
    public static SyntheticSeismogram Synthetic(ReadOnlySpan<double> depth, ReadOnlySpan<double> dtUsPerDepthUnit, ReadOnlySpan<double> rhobGcc,
        double[] wavelet, double dtMs, TimeDepthRelation? timeDepth = null, double startTwtMs = 0)
    {
        var td = timeDepth ?? TimeDepthRelation.FromSonic(depth, dtUsPerDepthUnit, startTwtMs);
        var ai = Reflectivity.ImpedanceFromLogs(dtUsPerDepthUnit, rhobGcc);
        var (t, aiT, rc) = Reflectivity.ToTime(depth, ai, td, dtMs);
        var syn = Convolution.Same(rc, wavelet);
        return new SyntheticSeismogram(t, aiT, rc, syn, wavelet, td);
    }

    /// <summary>
    /// Find the bulk time shift (ms) maximizing the correlation between a synthetic and a seismic trace
    /// (both on the same time axis) within ±maxShiftMs. Returns (shiftMs, correlation).
    /// </summary>
    public static (double ShiftMs, double Correlation) BestShift(ReadOnlySpan<double> synthetic, ReadOnlySpan<double> seismic, double dtMs, double maxShiftMs)
    {
        int maxLag = (int)(maxShiftMs / dtMs);
        double best = double.NegativeInfinity; int bestLag = 0;
        for (int lag = -maxLag; lag <= maxLag; lag++)
        {
            double sab = 0, saa = 0, sbb = 0;
            for (int i = 0; i < synthetic.Length; i++)
            {
                int j = i + lag;
                if (j < 0 || j >= seismic.Length) continue;
                sab += synthetic[i] * seismic[j]; saa += synthetic[i] * synthetic[i]; sbb += seismic[j] * seismic[j];
            }
            double c = saa > 0 && sbb > 0 ? sab / System.Math.Sqrt(saa * sbb) : 0;
            if (c > best) { best = c; bestLag = lag; }
        }
        return (bestLag * dtMs, best);
    }
}
