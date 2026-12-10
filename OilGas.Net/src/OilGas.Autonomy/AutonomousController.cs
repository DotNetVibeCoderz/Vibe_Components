using System.Globalization;
using OilGas.AssetManagement;
using OilGas.Autonomy.Agents;
using OilGas.Autonomy.Environment;
using OilGas.Autonomy.Safety;
using OilGas.DigitalTwin;

namespace OilGas.Autonomy;

/// <summary>Supervisor loop options.</summary>
public sealed record AutonomousControllerOptions
{
    /// <summary>Run the policy every N scan cycles.</summary>
    public int ScanCyclesPerDecision { get; init; } = 3;
    /// <summary>Motor temperature above which ESP frequency is reduced (°F).</summary>
    public double TemperatureSoftLimit { get; init; } = 235;
    /// <summary>Vibration above which ESP frequency is reduced (mm/s).</summary>
    public double VibrationSoftLimit { get; init; } = 4.0;
    /// <summary>Motor current above which ESP frequency is reduced (A).</summary>
    public double AmpsSoftLimit { get; init; } = 74;
    /// <summary>Motor temperature at which the pump is stopped (°F; below the 280 °F HiHi trip).</summary>
    public double TemperatureTripLimit { get; init; } = 265;
    /// <summary>Create maintenance work orders for degraded / stopped ESPs.</summary>
    public bool CreateWorkOrders { get; init; } = true;
    /// <summary>Treat recent digital-twin anomalies on ESP tags as degradation (work order + no increases).</summary>
    public bool ReactToAnomalies { get; init; } = true;
    /// <summary>Anomaly look-back window.</summary>
    public TimeSpan AnomalyWindow { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>Kind of controller event.</summary>
public enum ControllerEventKind : byte
{
    /// <summary>A policy action was applied (or held).</summary>
    PolicyAction,
    /// <summary>A protective response to ESP degradation (frequency reduction).</summary>
    FaultResponse,
    /// <summary>A pump was stopped.</summary>
    PumpStop,
    /// <summary>A work order was created.</summary>
    WorkOrder,
    /// <summary>The guard rejected an action.</summary>
    Rejected,
}

/// <summary>One controller event.</summary>
/// <param name="Timestamp">Process time.</param>
/// <param name="Kind">Kind.</param>
/// <param name="Well">Well concerned (empty for field-wide).</param>
/// <param name="Message">Description.</param>
/// <param name="Decision">Guard decision, if an action was evaluated.</param>
public sealed record ControllerEvent(DateTime Timestamp, ControllerEventKind Kind, string Well, string Message, GuardDecision? Decision = null);

/// <summary>
/// Supervisory autonomous controller: every <see cref="AutonomousControllerOptions.ScanCyclesPerDecision"/> scan cycles
/// it (1) checks each ESP for degradation (motor temperature, vibration, current, twin anomalies) and responds within the
/// envelope — lowering frequency, stopping the pump above the trip limit and raising work orders — and (2) runs the
/// control policy (RL or optimiser) on the healthy wells. All writes go through the <see cref="ActionGuard"/>.
/// </summary>
public sealed class AutonomousController : IAsyncDisposable
{
    private readonly List<ControllerEvent> _events = [];
    private readonly HashSet<string> _degraded = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private long _cycles;

    /// <summary>Create a controller over a demo oilfield.</summary>
    public AutonomousController(DemoOilfield field, IControlPolicy policy, SafetyEnvelope? envelope = null, AutonomousControllerOptions? options = null)
    {
        Field = field ?? throw new ArgumentNullException(nameof(field));
        Policy = policy ?? throw new ArgumentNullException(nameof(policy));
        Options = options ?? new AutonomousControllerOptions();
        if (Options.ScanCyclesPerDecision < 1) throw new ArgumentOutOfRangeException(nameof(options), "ScanCyclesPerDecision must be ≥ 1.");
        Env = new OilfieldControlEnv(field, envelope: envelope ?? SafetyEnvelope.ForDemoOilfield(field.Driver.WellCount));
        Policy.Reset(Env);
    }

    /// <summary>The oilfield.</summary>
    public DemoOilfield Field { get; }
    /// <summary>Policy run on healthy wells.</summary>
    public IControlPolicy Policy { get; }
    /// <summary>Options.</summary>
    public AutonomousControllerOptions Options { get; }
    /// <summary>Attached environment (observation, actuator, guard).</summary>
    public OilfieldControlEnv Env { get; }
    /// <summary>Guard and audit log.</summary>
    public ActionGuard Guard => Env.Guard;
    /// <summary>Envelope.</summary>
    public SafetyEnvelope Envelope => Env.Envelope;
    /// <summary>Master enable; when false scan cycles are counted but nothing is written.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Scan cycles seen.</summary>
    public long Cycles => Interlocked.Read(ref _cycles);
    /// <summary>Wells currently treated as degraded.</summary>
    public IReadOnlyCollection<string> DegradedWells { get { lock (_events) return [.. _degraded]; } }
    /// <summary>Event log.</summary>
    public IReadOnlyList<ControllerEvent> Events { get { lock (_events) return [.. _events]; } }

    /// <summary>Raised for every event.</summary>
    public event Action<ControllerEvent>? EventRaised;

    /// <summary>Step the field by <paramref name="dt"/> (one scan cycle) and decide when due.</summary>
    public async Task StepAsync(TimeSpan dt, CancellationToken ct = default)
    {
        await Field.StepAsync(dt, ct).ConfigureAwait(false);
        OnScanCycle();
    }

    /// <summary>Run <paramref name="duration"/> of simulated time in steps of <paramref name="step"/>.</summary>
    public async Task RunAsync(TimeSpan duration, TimeSpan step, CancellationToken ct = default)
    {
        for (var t = TimeSpan.Zero; t < duration; t += step) await StepAsync(step, ct).ConfigureAwait(false);
    }

    /// <summary>Notify the controller that one scan cycle completed (live mode or external stepping).</summary>
    public void OnScanCycle()
    {
        long c = Interlocked.Increment(ref _cycles);
        if (c % Options.ScanCyclesPerDecision == 0) Decide();
    }

    /// <summary>Start a background loop calling <see cref="OnScanCycle"/> every scan interval of a live field.</summary>
    public void Start(TimeSpan? scanInterval = null)
    {
        if (_loop is not null) return;
        var period = scanInterval ?? Field.Options.ScanInterval;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(period);
            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    try { OnScanCycle(); }
                    catch (Exception ex) { Raise(ControllerEventKind.Rejected, "", "controller error: " + ex.Message); }
                }
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    /// <summary>Stop the background loop.</summary>
    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop is not null) await _loop.ConfigureAwait(false);
        _cts.Dispose();
        _cts = null; _loop = null;
    }

    /// <summary>Run one decision now: fault responses first, then one policy action on healthy wells.</summary>
    public IReadOnlyList<ControllerEvent> Decide()
    {
        var produced = new List<ControllerEvent>();
        if (!Enabled) return produced;
        var a = Env.Actuator;
        var now = Field.SimulationTime;
        var recent = Options.ReactToAnomalies ? Field.Twin.RecentAnomalies(200) : [];
        for (int i = 0; i < Env.WellCount; i++)
        {
            var w = Env.Wells[i];
            var s = Env.GetWellState(i);
            if (!s.Running) continue;
            string? cause = null;
            if (s.MotorTemperature > Options.TemperatureSoftLimit) cause = F($"motor temperature {s.MotorTemperature:F1} °F > {Options.TemperatureSoftLimit:F0}");
            else if (s.Vibration > Options.VibrationSoftLimit) cause = F($"vibration {s.Vibration:F2} mm/s > {Options.VibrationSoftLimit:F1}");
            else if (s.Amps > Options.AmpsSoftLimit) cause = F($"motor current {s.Amps:F1} A > {Options.AmpsSoftLimit:F0}");
            bool anomaly = false;
            foreach (var an in recent)
                if (now - an.Timestamp <= Options.AnomalyWindow && an.Tag.StartsWith(w + ".ESP.", StringComparison.OrdinalIgnoreCase)) { anomaly = true; break; }

            if (s.MotorTemperature >= Options.TemperatureTripLimit)
            {
                var d = a.Apply(new ProposedAction($"{w}.RUN", 0, "autonomous-controller", "motor temperature at trip limit"));
                produced.Add(Raise(d.Allowed ? ControllerEventKind.PumpStop : ControllerEventKind.Rejected, w,
                    F($"motor temperature {s.MotorTemperature:F1} °F ≥ trip {Options.TemperatureTripLimit:F0}: stop pump — {d}"), d));
                MaybeWorkOrder(produced, i, WorkOrderType.Corrective, WorkOrderPriority.Emergency, "ESP stopped by autonomy: motor over-temperature");
                lock (_events) _degraded.Add(w);
                continue;
            }
            if (cause is not null)
            {
                lock (_events) _degraded.Add(w);
                var d = a.Apply(new ProposedAction($"{w}.ESP.FREQ_SP", s.FrequencySetpoint - Env.Options.FrequencyStep, "autonomous-controller", "ESP degradation: " + cause));
                produced.Add(Raise(d.Allowed ? ControllerEventKind.FaultResponse : ControllerEventKind.Rejected, w, $"ESP degradation ({cause}) — {d}", d));
                MaybeWorkOrder(produced, i, WorkOrderType.Predictive, WorkOrderPriority.High, $"ESP degradation on {w}: {cause}");
            }
            else if (anomaly)
            {
                lock (_events) _degraded.Add(w);
                MaybeWorkOrder(produced, i, WorkOrderType.Predictive, WorkOrderPriority.Medium, $"Digital twin anomaly on {w} ESP");
            }
            else if (s.MotorTemperature < Options.TemperatureSoftLimit - 10 && s.Vibration < Options.VibrationSoftLimit - 0.5 && s.Amps < Options.AmpsSoftLimit - 4)
            {
                lock (_events) _degraded.Remove(w); // recovered with hysteresis (e.g. ESP replaced)
            }
        }

        // policy on healthy wells (no increases on degraded wells; the guard enforces the envelope regardless)
        Env.UpdateObservation();
        int action = Policy.SelectAction(Env);
        var ca = OilfieldControlEnv.Decode(action);
        if (ca.Move != SetpointMove.Hold)
        {
            var w = Env.Wells[ca.Well];
            bool degraded;
            lock (_events) degraded = _degraded.Contains(w);
            bool increase = ca.Move is SetpointMove.ChokeUp or SetpointMove.FrequencyUp;
            if (degraded && increase)
                produced.Add(Raise(ControllerEventKind.PolicyAction, w, $"policy {ca} suppressed: well is degraded"));
            else
                foreach (var d in Env.ApplyAction(action, Policy.Name))
                    produced.Add(Raise(d.Allowed ? ControllerEventKind.PolicyAction : ControllerEventKind.Rejected, w, $"policy {ca} — {d}", d));
        }
        return produced;
    }

    private void MaybeWorkOrder(List<ControllerEvent> produced, int well, WorkOrderType type, WorkOrderPriority priority, string title)
    {
        if (!Options.CreateWorkOrders || Field.WorkOrders is null) return;
        var asset = FacilityTwin.EspAssetId(well);
        var source = "AUTONOMY:" + Env.Wells[well] + ":" + type;
        if (Field.WorkOrders.HasOpen(asset, source)) return;
        try
        {
            var wo = Field.WorkOrders.Create(asset, title, type, priority, createdAt: Field.SimulationTime, dueDate: Field.SimulationTime.AddDays(priority >= WorkOrderPriority.High ? 2 : 7),
                description: "Raised by the OilGas.Autonomy supervisory controller.", source: source, estimatedHours: 6);
            produced.Add(Raise(ControllerEventKind.WorkOrder, Env.Wells[well], $"work order {wo.Id}: {title}"));
        }
        catch (KeyNotFoundException) { /* asset not registered */ }
    }

    private ControllerEvent Raise(ControllerEventKind kind, string well, string message, GuardDecision? d = null)
    {
        var e = new ControllerEvent(Field.SimulationTime, kind, well, message, d);
        lock (_events)
        {
            _events.Add(e);
            if (_events.Count > 20_000) _events.RemoveRange(0, 2_000);
        }
        EventRaised?.Invoke(e);
        return e;
    }

    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>Stop the loop.</summary>
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
