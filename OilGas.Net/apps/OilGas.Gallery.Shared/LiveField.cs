using OilGas.AssetManagement;
using OilGas.DigitalTwin;
using OilGas.SCADA;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared;

/// <summary>One rendered frame of the live digital oilfield.</summary>
public sealed record LiveFrame(
    DateTime SimulationTime,
    IReadOnlyList<Readout> Kpis,
    IReadOnlyList<(string Name, string Health, double Whp, double OilRate, double EspAmps, double EspVibration)> Wells,
    IReadOnlyList<AlarmSnapshot> Alarms,
    IReadOnlyList<AnomalyRecord> Anomalies,
    IReadOnlyList<(string Id, string Asset, string Title, string Status, string Priority)> WorkOrders,
    IReadOnlyList<Chart> Trends,
    IReadOnlyList<string> Alerts,
    IReadOnlyList<string> ActiveFaults);

/// <summary>
/// Drives the OilGas.DigitalTwin <see cref="DemoOilfield"/> (SCADA simulator → scanner → alarms → historian → twin →
/// anomaly detection → automatic work orders) step by step for the Gallery dashboards.
/// </summary>
public sealed class LiveField : IAsyncDisposable
{
    private readonly DemoOilfield _field;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _faults = [];

    public LiveField(int wellCount = 4, int seed = 7)
    {
        _field = DemoOilfield.Create(new DemoOilfieldOptions { WellCount = wellCount, Seed = seed, RandomUpsets = true, AutoWorkOrders = true });
    }

    public int WellCount => _field.Options.WellCount;
    public DemoOilfield Field => _field;

    /// <summary>Advance simulation time in 30-second scan steps so the historian and detectors see every scan.</summary>
    public async Task WarmUpAsync(TimeSpan duration)
    {
        for (var t = TimeSpan.Zero; t < duration; t += TimeSpan.FromSeconds(30)) await StepAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>Advance simulation time (thread-safe; overlapping calls are skipped).</summary>
    public async Task<bool> StepAsync(TimeSpan simulated)
    {
        if (!await _gate.WaitAsync(0)) return false;
        try { await _field.StepAsync(simulated); return true; }
        finally { _gate.Release(); }
    }

    public void Inject(DemoScenario scenario, int target = 0)
    {
        _field.InjectFault(scenario, target, 1);
        _faults.Add(scenario.ToString());
    }

    public void ClearFaults()
    {
        _field.ClearFaults();
        _faults.Clear();
    }

    public void AcknowledgeAll() => _field.Alarms.AcknowledgeAll("gallery-operator");

    public LiveFrame Frame(TimeSpan trendWindow)
    {
        var snap = _field.GetSnapshot();
        var t = _field.SimulationTime;
        var state = _field.Twin.State;

        var kpis = new List<Readout>();
        foreach (var (name, value) in snap.Kpis)
        {
            var unit = _field.Twin.KpiUnit(name);
            var st = name switch
            {
                "Production efficiency" => value < 85 ? ReadoutState.Warn : ReadoutState.Good,
                "PIPE-01 imbalance" => Math.Abs(value) > 2 ? ReadoutState.Alarm : ReadoutState.Normal,
                "Compressor uptime" => value < 95 ? ReadoutState.Warn : ReadoutState.Normal,
                _ => ReadoutState.Normal
            };
            kpis.Add(new Readout(name, value, unit, Math.Abs(value) >= 1000 ? "N0" : "N2", st));
        }
        kpis.Add(new Readout("Active alarms", snap.ActiveAlarms, "", "N0", snap.ActiveAlarms > 0 ? ReadoutState.Alarm : ReadoutState.Good));

        var wells = new List<(string, string, double, double, double, double)>();
        for (int i = 1; i <= WellCount; i++)
        {
            string w = $"WELL-{i:00}";
            var node = snap.Nodes.FirstOrDefault(n => n.Id.Contains(w, StringComparison.OrdinalIgnoreCase));
            wells.Add((w, node?.Health.ToString() ?? "Normal", state.Value($"{w}.WHP"), state.Value($"{w}.QO"), state.Value($"{w}.ESP.AMPS"), state.Value($"{w}.ESP.VIB")));
        }

        var alarms = _field.Alarms.ActiveAlarms.Select(a => new AlarmSnapshot(a.Id, a.TagName, a.Type, a.Priority, a.State, a.Value, a.Limit, a.ActivatedAt ?? t, a.Message)).OrderBy(a => a.Priority).ThenByDescending(a => a.Timestamp).Take(12).ToList();
        var wos = _field.WorkOrders.All.OrderByDescending(w => w.CreatedAt).Take(8)
            .Select(w => (w.Id, w.AssetId, w.Title, w.Status.ToString(), w.Priority.ToString())).ToList();

        var from = t - trendWindow;
        var trends = new List<Chart>
        {
            Trend("Field oil rate", "STB/d", from, t, [("FIELD.QO", "Actual"), ("FIELD.QO_POTENTIAL", "Potential")]),
            Trend("Wellhead pressures", "psi", from, t, Enumerable.Range(1, WellCount).Select(i => ($"WELL-{i:00}.WHP", $"W{i:00}")).ToArray()),
            Trend("ESP vibration", "mm/s", from, t, Enumerable.Range(1, WellCount).Select(i => ($"WELL-{i:00}.ESP.VIB", $"W{i:00}")).ToArray()),
            Trend("Export pipeline pressures", "psi", from, t, [("PIPE-01.PIN", "Inlet"), ("PIPE-01.P2", "P2"), ("PIPE-01.P4", "P4"), ("PIPE-01.POUT", "Outlet")]),
        };
        return new LiveFrame(t, kpis, wells, alarms, snap.RecentAnomalies.TakeLast(8).Reverse().ToList(), wos, trends, snap.Alerts, _faults.ToList());
    }

    private Chart Trend(string title, string unit, DateTime from, DateTime to, (string Tag, string Label)[] tags)
    {
        var c = new Chart { Title = title, Height = 260, XAxis = new Axis("Minutes ago"), YAxis = new Axis(unit) };
        foreach (var (tag, label) in tags)
        {
            OilGas.Core.Data.Sample[] s;
            try { s = _field.Historian.ReadPlot(tag, from, to, 240); }
            catch (KeyNotFoundException) { continue; }
            if (s.Length == 0) continue;
            c.Add(new Series(label, s.Select(x => -(to - x.Time).TotalMinutes).ToArray(), s.Select(x => x.Value).ToArray()) { StrokeWidth = 1.6 });
        }
        return c;
    }

    public async ValueTask DisposeAsync()
    {
        await _field.DisposeAsync();
        _gate.Dispose();
    }
}
