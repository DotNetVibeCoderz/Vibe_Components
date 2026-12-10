using Gravicode.Science.GraviFrame;
using Gravicode.Science.GraviNum;
using OilGas.Core.Data;
using OilGas.Thermo;

namespace OilGas.Integrations.Science;

/// <summary>Helpers bridging OilGas numeric data and GravicodeScience GraviNum <see cref="NdArray"/>s.</summary>
public static class NumBridge
{
    /// <summary>Copies values into a 1-D array.</summary>
    public static NdArray ToNdArray(ReadOnlySpan<double> values) => new(values.ToArray(), [values.Length]);

    /// <summary>Time-series values → 1-D array.</summary>
    public static NdArray ToNdArray(TimeSeries series)
    {
        ArgumentNullException.ThrowIfNull(series);
        return ToNdArray(series.Values);
    }

    /// <summary>Time-series timestamps → 1-D array of elapsed days since the first sample.</summary>
    public static NdArray ElapsedDays(TimeSeries series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var ticks = series.Ticks;
        var d = new double[ticks.Length];
        for (int i = 0; i < d.Length; i++) d[i] = (ticks[i] - ticks[0]) / (double)TimeSpan.TicksPerDay;
        return new NdArray(d, [d.Length]);
    }

    /// <summary>PVT table → (rows × 17) matrix with columns in <see cref="ScienceFrames.PvtColumns"/> order.</summary>
    public static NdArray ToMatrix(IReadOnlyList<PvtRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int nc = ScienceFrames.PvtColumns.Count;
        var data = new double[rows.Count * nc];
        for (int r = 0; r < rows.Count; r++) ScienceFrames.PvtValues(rows[r]).CopyTo(data, r * nc);
        return new NdArray(data, [rows.Count, nc]);
    }

    /// <summary>Numeric columns of a frame → (rows × columns) matrix (missing values become NaN).</summary>
    public static NdArray ToMatrix(DataFrame frame, params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return columns.Length == 0 ? frame.ToNdArray() : frame.ToNdArray(columns);
    }

    /// <summary>1-D array + timestamps → time series.</summary>
    public static TimeSeries ToTimeSeries(string name, IReadOnlyList<DateTime> times, NdArray values, string unit = "")
    {
        ArgumentNullException.ThrowIfNull(times);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Size != times.Count) throw new ArgumentException("values and times must have the same length.");
        var v = values.ToArray();
        var ts = new TimeSeries(name, unit, v.Length);
        for (int i = 0; i < v.Length; i++) ts.Add(times[i], v[i]);
        return ts;
    }

    /// <summary>Row-major 2-D grid (e.g. <c>SurfaceGrid.Values</c> with <c>nx</c> columns) → (ny × nx) matrix.</summary>
    public static NdArray ToGrid(double[] values, int nx, int ny)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length != nx * ny) throw new ArgumentException("values length must equal nx·ny.");
        return new NdArray((double[])values.Clone(), [ny, nx]);
    }
}
