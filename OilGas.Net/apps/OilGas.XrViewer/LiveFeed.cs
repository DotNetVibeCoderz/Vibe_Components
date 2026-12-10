using System.Globalization;
using OilGas.DigitalTwin;
using OilGas.Gallery.Shared;

namespace OilGas.XrViewer;

/// <summary>An immutable view of the live field for the HUD (built off the render thread).</summary>
public sealed record FeedSnapshot(
    int Version, DateTime SimulationTime, IReadOnlyList<Readout> Kpis, int ActiveAlarms, int UnackedAlarms,
    IReadOnlyDictionary<string, NodeHealth> Health, IReadOnlyDictionary<string, string> Labels, string? TopAlarm);

/// <summary>
/// Steps a <see cref="LiveField"/> (OilGas.DigitalTwin DemoOilfield) in the background and publishes snapshots
/// for the overlay: 60 s of simulated time every refresh period.
/// </summary>
public sealed class LiveFeed : IAsyncDisposable
{
    private readonly LiveField _live = new(wellCount: 4, seed: 7);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private volatile FeedSnapshot? _latest;
    private int _version;

    public int WellCount => _live.WellCount;
    public FeedSnapshot? Latest => _latest;

    /// <summary>Inject a DemoOilfield fault scenario by name (case-insensitive); returns false when unknown.</summary>
    public bool Inject(string scenario)
    {
        if (!Enum.TryParse<DemoScenario>(scenario, true, out var s)) return false;
        _live.Inject(s, 0);
        return true;
    }

    /// <summary>Warm the historian/twin up (10 simulated minutes) and publish the first snapshot.</summary>
    public async Task WarmUpAsync()
    {
        await _live.WarmUpAsync(TimeSpan.FromMinutes(10)).ConfigureAwait(false);
        Publish();
    }

    public void Start(TimeSpan period)
    {
        _loop = Task.Run(async () =>
        {
            try
            {
                if (_latest is null) await WarmUpAsync().ConfigureAwait(false);
                using var timer = new PeriodicTimer(period);
                while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
                {
                    if (await _live.StepAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false)) Publish();
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private void Publish()
    {
        var frame = _live.Frame(TimeSpan.FromMinutes(30));
        var snap = _live.Field.GetSnapshot();
        var state = _live.Field.Twin.State;
        var health = snap.Nodes.ToDictionary(n => n.Id, n => n.Health, StringComparer.OrdinalIgnoreCase);
        string V(string tag, string fmt = "N0") { var v = state.Value(tag); return double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—"; }

        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in frame.Wells)
            labels[w.Name] = $"{w.Name}  {Fmt.N(w.Whp, 0)} psi · {Fmt.N(w.OilRate, 0)} bbl/d";
        labels["MAN-01"] = $"MAN-01  {V("MAN-01.PRES")} psi";
        labels["SEP-01"] = $"SEP-01  {V("SEP-01.PRES")} psi · LVL {V("SEP-01.LEVEL", "N1")} %";
        labels["COMP-01"] = $"COMP-01  {V("COMP-01.DISCH")} psi · {V("COMP-01.VIB", "N1")} mm/s";
        labels["FLARE"] = $"FLARE  {V("FLARE.QG")} Mscf/d";
        labels["PIPE-01"] = $"PIPE-01  out {V("PIPE-01.POUT")} psi";

        var unacked = frame.Alarms.Count(a => a.State is OilGas.SCADA.AlarmState.ActiveUnacked or OilGas.SCADA.AlarmState.ReturnedUnacked);
        var top = frame.Alarms.OrderByDescending(a => a.Priority).FirstOrDefault();
        _latest = new FeedSnapshot(Interlocked.Increment(ref _version), frame.SimulationTime, frame.Kpis, frame.Alarms.Count, unacked,
            health, labels, top is null ? null : $"{top.Priority.ToString().ToUpperInvariant()}  {top.Message}");
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch { /* shutting down */ } }
        await _live.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
