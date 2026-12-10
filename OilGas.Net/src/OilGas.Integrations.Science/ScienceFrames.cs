using Gravicode.Science.GraviFrame;
using OilGas.Core.Data;
using OilGas.Production;
using OilGas.Thermo;
using OilGas.WellLog;

namespace OilGas.Integrations.Science;

/// <summary>Petrophysical curves recovered from a DataFrame (the depth-indexed part of a <see cref="PetrophysicalResult"/>).</summary>
public sealed record PetrophysicalCurves(
    double[] Depth, double[] Vsh, double[] PhiTotal, double[] PhiEffective, double[] Sw, double[] PermeabilityMd,
    double[] BulkVolumeWater, Lithology[] Lithology, bool[] NetReservoir, bool[] NetPay);

/// <summary>
/// Converts OilGas data (time series, PVT tables, petrophysics, decline forecasts) to GravicodeScience GraviFrame
/// <see cref="DataFrame"/>s and back. Column names are stable snake_case identifiers (listed as constants) so frames
/// can be written to CSV/Excel/Arrow with GraviFrame IO and read back.
/// </summary>
public static class ScienceFrames
{
    /// <summary>Default timestamp column name.</summary>
    public const string TimeColumn = "time";

    /// <summary>PVT table column names, in <see cref="PvtRow"/> parameter order.</summary>
    public static IReadOnlyList<string> PvtColumns { get; } =
    [
        "pressure_psia", "temperature_f", "rs_scf_stb", "bo_rb_stb", "mu_o_cp", "rho_o_lbm_ft3", "co_per_psi",
        "z_factor", "bg_ft3_scf", "mu_g_cp", "rho_g_lbm_ft3", "bw_rb_stb", "mu_w_cp", "rho_w_lbm_ft3",
        "ift_og_dyn_cm", "ift_wg_dyn_cm", "pb_psia",
    ];

    /// <summary>Forecast column names, in <see cref="ForecastPeriod"/> parameter order.</summary>
    public static IReadOnlyList<string> ForecastColumns { get; } =
        ["period", "start_day", "end_day", "uptime", "calendar_rate", "volume", "cumulative_volume"];

    // ---------------------------------------------------------------- time series

    /// <summary>One time series → two columns (<c>time</c>, <c>&lt;series name&gt;</c>).</summary>
    public static DataFrame ToDataFrame(TimeSeries series, string timeColumn = TimeColumn)
    {
        ArgumentNullException.ThrowIfNull(series);
        var times = new DateTime[series.Count];
        var ticks = series.Ticks;
        for (int i = 0; i < times.Length; i++) times[i] = new DateTime(ticks[i], DateTimeKind.Utc);
        return new DataFrame([new DateTimeSeries(timeColumn, times), new NumericSeries(series.Name, series.Values.ToArray())]);
    }

    /// <summary>
    /// Several time series → one wide frame on the union of timestamps; a series without a sample at a timestamp gets a
    /// missing value (NaN). Duplicate names get a numeric suffix.
    /// </summary>
    public static DataFrame ToDataFrame(IReadOnlyList<TimeSeries> series, string timeColumn = TimeColumn)
    {
        ArgumentNullException.ThrowIfNull(series);
        var allTicks = new SortedSet<long>();
        foreach (var s in series) foreach (var t in s.Ticks) allTicks.Add(t);
        var ticks = allTicks.ToArray();
        var index = new Dictionary<long, int>(ticks.Length);
        for (int i = 0; i < ticks.Length; i++) index[ticks[i]] = i;
        var cols = new List<Series> { new DateTimeSeries(timeColumn, ticks.Select(t => new DateTime(t, DateTimeKind.Utc)).ToArray()) };
        var names = new HashSet<string>(StringComparer.Ordinal) { timeColumn };
        foreach (var s in series)
        {
            var values = new double[ticks.Length];
            Array.Fill(values, double.NaN);
            var st = s.Ticks; var sv = s.Values;
            for (int i = 0; i < st.Length; i++) values[index[st[i]]] = sv[i];
            string name = s.Name;
            for (int k = 2; !names.Add(name); k++) name = $"{s.Name}_{k}";
            cols.Add(new NumericSeries(name, values));
        }
        return new DataFrame(cols);
    }

    /// <summary>A numeric column + timestamp column → time series (missing values are skipped; rows are sorted by time).</summary>
    public static TimeSeries ToTimeSeries(DataFrame frame, string valueColumn, string timeColumn = TimeColumn, string unit = "")
    {
        ArgumentNullException.ThrowIfNull(frame);
        var t = frame.DateTimes(timeColumn);
        var v = frame.Numeric(valueColumn);
        var rows = new List<(DateTime T, double V)>(frame.RowCount);
        for (int i = 0; i < frame.RowCount; i++)
        {
            if (t.IsMissing(i) || v.IsMissing(i) || double.IsNaN(v[i])) continue;
            var time = t[i]!.Value;
            rows.Add((time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time.ToUniversalTime(), v[i]));
        }
        rows.Sort((a, b) => a.T.CompareTo(b.T));
        var ts = new TimeSeries(valueColumn, unit, rows.Count);
        foreach (var (time, value) in rows) ts.Add(time, value);
        return ts;
    }

    /// <summary>Every numeric column of a frame (except <paramref name="timeColumn"/>) → time series.</summary>
    public static IReadOnlyList<TimeSeries> ToTimeSeriesList(DataFrame frame, string timeColumn = TimeColumn) =>
        frame.NumericColumns.Where(c => c.Name != timeColumn).Select(c => ToTimeSeries(frame, c.Name, timeColumn)).ToList();

    // ---------------------------------------------------------------- PVT

    /// <summary>PVT table → frame with the columns in <see cref="PvtColumns"/>.</summary>
    public static DataFrame ToDataFrame(IReadOnlyList<PvtRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var data = new double[PvtColumns.Count][];
        for (int c = 0; c < data.Length; c++) data[c] = new double[rows.Count];
        for (int r = 0; r < rows.Count; r++)
        {
            var v = PvtValues(rows[r]);
            for (int c = 0; c < v.Length; c++) data[c][r] = v[c];
        }
        return new DataFrame(PvtColumns.Select((n, c) => (Series)new NumericSeries(n, data[c])));
    }

    /// <summary>Frame with <see cref="PvtColumns"/> → PVT rows (missing columns read as NaN).</summary>
    public static PvtRow[] ToPvtRows(DataFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var cols = PvtColumns.Select(n => frame.HasColumn(n) ? frame.Numeric(n) : null).ToArray();
        var rows = new PvtRow[frame.RowCount];
        for (int r = 0; r < rows.Length; r++)
        {
            double V(int c) => cols[c] is { } s && !s.IsMissing(r) ? s[r] : double.NaN;
            rows[r] = new PvtRow(V(0), V(1), V(2), V(3), V(4), V(5), V(6), V(7), V(8), V(9), V(10), V(11), V(12), V(13), V(14), V(15), V(16));
        }
        return rows;
    }

    // ---------------------------------------------------------------- petrophysics

    /// <summary>
    /// Petrophysical result → depth-indexed frame: <c>depth, vsh, phit, phie, sw, perm_md, bvw</c> (numeric),
    /// <c>lithology</c> (text) and <c>net_reservoir, net_pay</c> (boolean).
    /// </summary>
    public static DataFrame ToDataFrame(PetrophysicalResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new DataFrame(
        [
            new NumericSeries("depth", result.Depth), new NumericSeries("vsh", result.Vsh), new NumericSeries("phit", result.PhiTotal),
            new NumericSeries("phie", result.PhiEffective), new NumericSeries("sw", result.Sw), new NumericSeries("perm_md", result.PermeabilityMd),
            new NumericSeries("bvw", result.BulkVolumeWater),
            new TextSeries("lithology", result.Lithology.Select(l => l.ToString()).ToArray()),
            new BooleanSeries("net_reservoir", result.NetReservoir), new BooleanSeries("net_pay", result.NetPay),
        ]);
    }

    /// <summary>Frame produced by <see cref="ToDataFrame(PetrophysicalResult)"/> (or the same columns from CSV) → curves.</summary>
    public static PetrophysicalCurves ToPetrophysicalCurves(DataFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        double[] N(string n) => frame.HasColumn(n) ? frame.Numeric(n).Values.ToArray() : Enumerable.Repeat(double.NaN, frame.RowCount).ToArray();
        bool[] B(string n)
        {
            var r = new bool[frame.RowCount];
            if (!frame.HasColumn(n)) return r;
            var s = frame[n];
            for (int i = 0; i < r.Length; i++)
                r[i] = !s.IsMissing(i) && s.GetValue(i) switch { bool b => b, double d => d != 0, string t => bool.TryParse(t, out var x) && x, _ => false };
            return r;
        }
        var lith = new Lithology[frame.RowCount];
        if (frame.HasColumn("lithology"))
        {
            var s = frame["lithology"];
            for (int i = 0; i < lith.Length; i++)
                lith[i] = !s.IsMissing(i) && Enum.TryParse<Lithology>(Convert.ToString(s.GetValue(i), System.Globalization.CultureInfo.InvariantCulture), true, out var l) ? l : Lithology.Unknown;
        }
        return new PetrophysicalCurves(N("depth"), N("vsh"), N("phit"), N("phie"), N("sw"), N("perm_md"), N("bvw"), lith, B("net_reservoir"), B("net_pay"));
    }

    // ---------------------------------------------------------------- decline

    /// <summary>Forecast periods → frame with <see cref="ForecastColumns"/>.</summary>
    public static DataFrame ToDataFrame(IReadOnlyList<ForecastPeriod> forecast)
    {
        ArgumentNullException.ThrowIfNull(forecast);
        return new DataFrame(
        [
            new NumericSeries("period", forecast.Select(p => (double)p.Period).ToArray()),
            new NumericSeries("start_day", forecast.Select(p => p.StartDay).ToArray()),
            new NumericSeries("end_day", forecast.Select(p => p.EndDay).ToArray()),
            new NumericSeries("uptime", forecast.Select(p => p.UptimeFraction).ToArray()),
            new NumericSeries("calendar_rate", forecast.Select(p => p.CalendarRate).ToArray()),
            new NumericSeries("volume", forecast.Select(p => p.Volume).ToArray()),
            new NumericSeries("cumulative_volume", forecast.Select(p => p.CumulativeVolume).ToArray()),
        ]);
    }

    /// <summary>Frame with <see cref="ForecastColumns"/> → forecast periods.</summary>
    public static ForecastPeriod[] ToForecast(DataFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var c = ForecastColumns.Select(n => frame.Numeric(n)).ToArray();
        var result = new ForecastPeriod[frame.RowCount];
        for (int r = 0; r < result.Length; r++)
            result[r] = new ForecastPeriod((int)Math.Round(c[0][r]), c[1][r], c[2][r], c[3][r], c[4][r], c[5][r], c[6][r]);
        return result;
    }

    /// <summary>
    /// Samples a decline model: columns <c>time_days</c>, <c>rate</c>, <c>cumulative</c>
    /// (and <c>time</c> when <paramref name="startDate"/> is given).
    /// </summary>
    public static DataFrame DeclineCurve(IDeclineModel model, IReadOnlyList<double> timeDays, DateTime? startDate = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(timeDays);
        var t = timeDays.ToArray();
        var cols = new List<Series>();
        if (startDate is { } s) cols.Add(new DateTimeSeries(TimeColumn, t.Select(d => s.AddDays(d)).ToArray()));
        cols.Add(new NumericSeries("time_days", t));
        cols.Add(new NumericSeries("rate", t.Select(model.Rate).ToArray()));
        cols.Add(new NumericSeries("cumulative", t.Select(model.Cumulative).ToArray()));
        return new DataFrame(cols);
    }

    /// <summary>Fits an Arps decline to the <c>time_days</c>/<c>rate</c> (or named) columns of a frame.</summary>
    public static ArpsFitResult FitArps(DataFrame frame, string timeColumn = "time_days", string rateColumn = "rate", DeclineType? fixedType = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var clean = frame.SelectColumns(timeColumn, rateColumn).DropMissing();
        return DeclineFit.FitArps(clean.Numeric(timeColumn).Values, clean.Numeric(rateColumn).Values, fixedType);
    }

    internal static double[] PvtValues(PvtRow r) =>
    [
        r.PressurePsia, r.TemperatureF, r.SolutionGorScfStb, r.OilFvfRbStb, r.OilViscosityCp, r.OilDensityLbmFt3, r.OilCompressibilityPerPsi,
        r.GasZFactor, r.GasFvfFt3PerScf, r.GasViscosityCp, r.GasDensityLbmFt3, r.WaterFvfRbStb, r.WaterViscosityCp, r.WaterDensityLbmFt3,
        r.OilGasTensionDynCm, r.WaterGasTensionDynCm, r.BubblePointPsia,
    ];
}
