using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

namespace OilGas.Interop.Formats.Eclipse;

/// <summary>
/// Everything needed to build a <see cref="BlackOilSimulator"/> (oilfield units): the exchange model between decks and the simulator.
/// </summary>
/// <param name="Grid">Cartesian grid (ft).</param>
/// <param name="Rock">Rock properties (porosity, mD, 1/psi).</param>
/// <param name="Pvt">Dead-oil / water PVT.</param>
/// <param name="RelPerm">Corey oil-water relative permeability.</param>
/// <param name="Wells">Wells (vertical, 0-based indices).</param>
/// <param name="InitialPressurePsi">Initial pressure at <paramref name="DatumDepthFt"/>, psia.</param>
/// <param name="InitialWaterSaturation">Initial water saturation (uniform).</param>
/// <param name="DatumDepthFt">Datum depth (null = grid top).</param>
/// <param name="ReportTimesDays">Cumulative report times, days (null = a single 365-day step).</param>
public sealed record ReservoirSimulationCase(CartesianGrid Grid, RockProperties Rock, BlackOilPvt Pvt, CoreyRelPerm RelPerm,
    IReadOnlyList<SimWell> Wells, double InitialPressurePsi, double InitialWaterSaturation, double? DatumDepthFt = null,
    IReadOnlyList<double>? ReportTimesDays = null)
{
    /// <summary>Case title.</summary>
    public string Title { get; init; } = "OilGas.Net case";
    /// <summary>Simulation start date (written as START).</summary>
    public DateTime StartDate { get; init; } = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    /// <summary>Tabulated SWOF the relative permeability was fitted from (null when the case was built in code).</summary>
    public IReadOnlyList<SwofRow>? SwofTable { get; init; }
    /// <summary>Conversion warnings (approximations made when importing a deck).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Well control changes after the start (from later WCONPROD/WCONINJE/WCONHIST records), in time order.</summary>
    public IReadOnlyList<WellControlEvent> ControlEvents { get; init; } = [];

    /// <summary>Report times with the default applied.</summary>
    public IReadOnlyList<double> EffectiveReportTimes => ReportTimesDays is { Count: > 0 } r ? r : [365.0];

    /// <summary>End time of the schedule, days.</summary>
    public double EndTimeDays => EffectiveReportTimes[^1];

    /// <summary>Create a simulator for this case.</summary>
    public BlackOilSimulator CreateSimulator(SimulationOptions? options = null, IPressureSolver? solver = null) =>
        new(Grid, Rock, Pvt, RelPerm, Wells, InitialPressurePsi, InitialWaterSaturation, DatumDepthFt, options, solver);

    /// <summary>
    /// Run <paramref name="sim"/> through the schedule: it stops at every report time and control-change time, applies
    /// <see cref="ControlEvents"/> with <see cref="BlackOilSimulator.SetWellControl"/>, and returns the last time-step report at
    /// each report time.
    /// </summary>
    public IReadOnlyList<TimeStepReport> RunSchedule(BlackOilSimulator sim)
    {
        var events = ControlEvents.OrderBy(e => e.TimeDays).ToList();
        int next = 0;
        void Apply(double t)
        {
            while (next < events.Count && events[next].TimeDays <= t + 1e-9)
            {
                var e = events[next++];
                sim.SetWellControl(e.Well, e.Control, e.Target);
            }
        }
        var reportTimes = EffectiveReportTimes;
        var stops = reportTimes.Concat(events.Select(e => e.TimeDays)).Where(t => t > sim.TimeDays + 1e-9).Distinct().Order().ToList();
        var output = new List<TimeStepReport>();
        Apply(sim.TimeDays);
        foreach (double t in stops)
        {
            var r = sim.Run(t);
            if (r.Count > 0 && reportTimes.Any(x => Math.Abs(x - t) < 1e-9)) output.Add(r[^1]);
            Apply(t);
        }
        return output;
    }
}

/// <summary>A well control change at <paramref name="TimeDays"/> (oilfield units: STB/d for rates, psia for BHP).</summary>
/// <param name="TimeDays">Time the control takes effect, days from start.</param>
/// <param name="Well">Well name.</param>
/// <param name="Control">New control mode (a shut well is a zero-rate target).</param>
/// <param name="Target">Rate target (STB/d) or BHP (psia).</param>
public sealed record WellControlEvent(double TimeDays, string Well, SimWellControl Control, double Target);

/// <summary>Conversions between Corey parameters and tabulated SWOF.</summary>
public static class CoreyFit
{
    /// <summary>
    /// Fit Corey parameters to a SWOF table: Swc = last Sw with krw = 0, Sor = 1 − first Sw with kro = 0, end points read from the
    /// table and exponents by least squares on ln kr vs ln Swn (through the end point).
    /// </summary>
    public static CoreyRelPerm FromSwof(IReadOnlyList<SwofRow> table)
    {
        if (table.Count < 2) throw new ArgumentException("SWOF table needs at least two rows.", nameof(table));
        var t = table.OrderBy(r => r.Sw).ToArray();
        const double eps = 1e-9;
        double swc = t[0].Sw;
        foreach (var r in t) { if (r.Krw <= eps) swc = r.Sw; else break; }
        double swMax = t[^1].Sw;
        foreach (var r in t) if (r.Sw > swc && r.Kro <= eps) { swMax = r.Sw; break; }
        double sor = Math.Max(0, 1 - swMax);
        double krwMax = Interp(t, swMax, r => r.Krw);
        double kroMax = Interp(t, swc, r => r.Kro);
        double span = swMax - swc;
        double sxyW = 0, sxxW = 0, sxyO = 0, sxxO = 0;
        foreach (var r in t)
        {
            double swn = span > 0 ? (r.Sw - swc) / span : 0;
            if (swn <= 1e-6 || swn >= 1 - 1e-6) continue;
            if (r.Krw > eps && krwMax > eps) { double x = Math.Log(swn), y = Math.Log(r.Krw / krwMax); sxyW += x * y; sxxW += x * x; }
            if (r.Kro > eps && kroMax > eps) { double x = Math.Log(1 - swn), y = Math.Log(r.Kro / kroMax); sxyO += x * y; sxxO += x * x; }
        }
        double nw = sxxW > 0 ? sxyW / sxxW : 2, no = sxxO > 0 ? sxyO / sxxO : 2;
        return new CoreyRelPerm(swc, sor, krwMax, kroMax, nw, no);
    }

    /// <summary>Tabulate Corey curves as SWOF rows from Swc to 1 − Sor (plus Sw = 1 when Sor &gt; 0), Pcow = 0.</summary>
    public static List<SwofRow> ToSwof(CoreyRelPerm kr, int rows = 21)
    {
        rows = Math.Max(rows, 2);
        var list = new List<SwofRow>(rows + 1);
        double sw1 = 1 - kr.Sor;
        for (int i = 0; i < rows; i++)
        {
            double sw = i == rows - 1 ? sw1 : kr.Swc + (sw1 - kr.Swc) * i / (rows - 1);
            list.Add(new SwofRow(sw, kr.Krw(sw), i == rows - 1 ? 0 : kr.Kro(sw), 0));
        }
        if (sw1 < 1 - 1e-9) list.Add(new SwofRow(1.0, kr.KrwMax, 0, 0));
        return list;
    }

    private static double Interp(SwofRow[] t, double sw, Func<SwofRow, double> f)
    {
        if (sw <= t[0].Sw) return f(t[0]);
        for (int i = 1; i < t.Length; i++)
            if (sw <= t[i].Sw)
            {
                double w = t[i].Sw == t[i - 1].Sw ? 1 : (sw - t[i - 1].Sw) / (t[i].Sw - t[i - 1].Sw);
                return f(t[i - 1]) + w * (f(t[i]) - f(t[i - 1]));
            }
        return f(t[^1]);
    }
}
