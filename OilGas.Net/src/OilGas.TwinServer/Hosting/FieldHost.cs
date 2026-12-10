using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OilGas.AI.Llm;
using OilGas.AssetManagement;
using OilGas.Autonomy.Agents;
using OilGas.Autonomy.Safety;
using OilGas.Core.Data;
using OilGas.DigitalTwin;
using OilGas.Historian;
using OilGas.SCADA;
using OilGas.TwinServer.Security;

namespace OilGas.TwinServer.Hosting;

/// <summary>Lifecycle state of a hosted field.</summary>
public enum FieldStatus : byte { Stopped, Starting, Running, Stopping, Faulted }

/// <summary>
/// One hosted field: owns a <see cref="FieldRuntime"/>, runs its tick loop on a background task (scan → twin →
/// snapshot), publishes snapshots and alarm changes, and is the single entry point for every operator action. Each
/// action takes a <see cref="TwinActor"/>, checks the role (defence in depth behind the HTTP/hub policies) and is
/// recorded in the <see cref="AuditTrail"/>. Set-points only reach the process through <see cref="ActionGuard"/> +
/// <see cref="SafetyEnvelope"/>.
/// </summary>
public sealed class FieldHost : IHostedService, IAsyncDisposable
{
    private readonly SemaphoreSlim _ops = new(1, 1);
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly ILogger _log;
    private readonly AuditTrail _audit;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private long _tick;
    private int _consecutiveErrors;
    private OperationsAgent? _agent;
    private AutonomyMode _mode = AutonomyMode.Advisory;
    private volatile FieldSnapshotDto? _latest;

    public FieldHost(FieldOptions options, string dataDirectory, AuditTrail audit, ILogger? logger = null, FieldRuntime? runtime = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Id);
        Options = options;
        _audit = audit;
        _log = logger ?? NullLogger.Instance;
        Runtime = runtime ?? FieldRuntime.Create(options, dataDirectory);
        var e = options.Envelope;
        Envelope = SafetyEnvelope.ForDemoOilfield(options.WellCount, new DemoEnvelopeSettings
        {
            ChokeMin = e.ChokeMin, ChokeMax = e.ChokeMax, ChokeMaxStep = e.ChokeMaxStep,
            FrequencyMin = e.FrequencyMin, FrequencyMax = e.FrequencyMax, FrequencyMaxStep = e.FrequencyMaxStep, AllowPumpStop = e.AllowPumpStop,
        });
        Guard = new ActionGuard(Envelope);
        View = new TagDatabaseProcessView(Runtime.Tags, Runtime.Alarms, () => Runtime.Now);
        Runtime.Alarms.AlarmChanged += OnAlarmChanged;
    }

    public FieldOptions Options { get; }
    public string Id => Options.Id;
    public string Name => string.IsNullOrWhiteSpace(Options.Name) ? Options.Id : Options.Name;
    public FieldRuntime Runtime { get; }
    public SafetyEnvelope Envelope { get; }
    public ActionGuard Guard { get; }
    public TagDatabaseProcessView View { get; }
    public FieldStatus Status { get; private set; } = FieldStatus.Stopped;
    public long Tick => Interlocked.Read(ref _tick);
    public DateTime? LastTickUtc { get; private set; }
    public string? LastError { get; private set; }
    public AutonomyMode AutonomyMode => _mode;

    /// <summary>Most recent snapshot (null before the first tick).</summary>
    public FieldSnapshotDto? Latest => _latest;

    /// <summary>True when the LLM operations agent can be used (demo field + <c>OILGAS_LLM_API_KEY</c>).</summary>
    public bool AgentAvailable => Runtime.Demo is not null && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(LlmOptions.ApiKeyVariable));

    /// <summary>Raised after every tick with the new snapshot.</summary>
    public event Action<FieldHost, FieldSnapshotDto>? SnapshotPublished;

    /// <summary>Raised on every alarm state change.</summary>
    public event Action<FieldHost, AlarmSnapshot>? AlarmChanged;

    /// <summary>Raised when the lifecycle status changes.</summary>
    public event Action<FieldHost, FieldStatus>? StatusChanged;

    // ------------------------------------------------------------------ lifecycle

    /// <summary>Start (warm up, then run the tick loop in the background). Idempotent.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loop is not null) return;
            SetStatus(FieldStatus.Starting);
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _loop = Task.Run(() => RunAsync(ct), CancellationToken.None);
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Stop the loop gracefully (waits for the current tick). Idempotent.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loop is null) return;
            SetStatus(FieldStatus.Stopping);
            _cts!.Cancel();
            try { await _loop.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            try { await Runtime.StopAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log.LogWarning(ex, "Field {Field}: error while stopping the runtime", Id); }
            _cts.Dispose();
            _cts = null;
            _loop = null;
            SetStatus(FieldStatus.Stopped);
            Publish();
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Wait until the field has published at least <paramref name="ticks"/> snapshots (tests and readiness).</summary>
    public async Task WaitForTicksAsync(long ticks, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (Tick < ticks)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"Field '{Id}' did not reach tick {ticks} (at {Tick}, status {Status}, error {LastError}).");
            await Task.Delay(25).ConfigureAwait(false);
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await _ops.WaitAsync(ct).ConfigureAwait(false);
            try { await Runtime.StartAsync(ct).ConfigureAwait(false); }
            finally { _ops.Release(); }
            SetStatus(FieldStatus.Running);
            _log.LogInformation("Field {Field} ({Kind}) running, tick {Interval}", Id, Options.Kind, Options.TickInterval);
            var interval = Options.TickInterval < TimeSpan.FromMilliseconds(20) ? TimeSpan.FromMilliseconds(20) : Options.TickInterval;
            using var timer = new PeriodicTimer(interval);
            do { await TickOnceAsync(ct).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            LastError = ex.Message;
            SetStatus(FieldStatus.Faulted);
            _log.LogError(ex, "Field {Field} failed to start", Id);
        }
    }

    private async Task TickOnceAsync(CancellationToken ct)
    {
        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Runtime.TickAsync(ct).ConfigureAwait(false);
            _consecutiveErrors = 0;
            if (Status == FieldStatus.Faulted) SetStatus(FieldStatus.Running);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            if (++_consecutiveErrors >= 5) SetStatus(FieldStatus.Faulted);
            _log.LogWarning(ex, "Field {Field}: tick failed", Id);
        }
        finally { _ops.Release(); }
        Interlocked.Increment(ref _tick);
        LastTickUtc = DateTime.UtcNow;
        Publish();
    }

    private void Publish()
    {
        FieldSnapshotDto snap;
        try { snap = BuildSnapshot(); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Field {Field}: snapshot failed", Id);
            return;
        }
        _latest = snap;
        var handlers = SnapshotPublished;
        if (handlers is null) return;
        foreach (Action<FieldHost, FieldSnapshotDto> h in handlers.GetInvocationList())
        {
            try { h(this, snap); }
            catch (Exception ex) { _log.LogWarning(ex, "Field {Field}: snapshot subscriber failed", Id); }
        }
    }

    private void SetStatus(FieldStatus s)
    {
        if (Status == s) return;
        Status = s;
        try { StatusChanged?.Invoke(this, s); } catch (Exception ex) { _log.LogWarning(ex, "Field {Field}: status subscriber failed", Id); }
    }

    private void OnAlarmChanged(AlarmSnapshot s)
    {
        var handlers = AlarmChanged;
        if (handlers is null) return;
        foreach (Action<FieldHost, AlarmSnapshot> h in handlers.GetInvocationList())
        {
            try { h(this, s); }
            catch (Exception ex) { _log.LogWarning(ex, "Field {Field}: alarm subscriber failed", Id); }
        }
    }

    // ------------------------------------------------------------------ snapshots

    private double TagValue(string tag) =>
        Runtime.Tags.TryGet(tag, out var t) && t.Current.Quality != Quality.Bad && t.Current.Timestamp != default ? t.Current.Value : double.NaN;

    /// <summary>Compute a fresh snapshot (also evaluates KPIs, models and rules).</summary>
    public FieldSnapshotDto BuildSnapshot()
    {
        var rt = Runtime;
        var snap = rt.Twin.GetSnapshot();
        var kpis = snap.Kpis.Select(k => new KpiDto(k.Key, Dto.N(k.Value), rt.Twin.KpiUnit(k.Key))).ToList();

        var wells = new List<WellDto>();
        foreach (var n in snap.Nodes)
        {
            if (n.Kind != TwinNodeKind.Well) continue;
            double T(string signal) => n.Telemetry.TryGetValue(signal, out var v) && v.Quality != Quality.Bad ? v.Value : double.NaN;
            wells.Add(new WellDto(n.Id, n.Name, n.Health.ToString(), Dto.N(T("WHP")), Dto.N(T("QO")), Dto.N(T("QG")), Dto.N(T("QW")),
                Dto.N(T("CHOKE")), Dto.N(TagValue($"{n.Id}.CHOKE_SP")), Dto.N(T("ESP.FREQ")), Dto.N(TagValue($"{n.Id}.ESP.FREQ_SP")),
                Dto.N(T("ESP.AMPS")), Dto.N(T("ESP.PIP")), Dto.N(T("ESP.TEMP")), Dto.N(T("ESP.VIB")), T("RUN") > 0.5));
        }

        var active = rt.Alarms.ActiveAlarms;
        int unacked = active.Count(a => a.State is AlarmState.ActiveUnacked or AlarmState.ReturnedUnacked);
        var alarms = active.Take(50).Select(AlarmDto.From).ToList();
        var wos = rt.WorkOrders.All.OrderByDescending(w => w.CreatedAt).Take(25).Select(WorkOrderDto.From).ToList();
        var models = snap.Models.Select(m => new ModelDto(m.Name, m.ActualTag, Dto.N(m.Predicted), Dto.N(m.Actual), Dto.N(m.RelativeError), m.Deviating)).ToList();
        string health = Status is FieldStatus.Stopped or FieldStatus.Faulted ? "Offline"
            : active.Any(a => a.Priority >= AlarmPriority.High && a.State == AlarmState.ActiveUnacked) ? "Alarm"
            : active.Count > 0 || snap.Alerts.Count > 0 ? "Warning" : "Normal";
        return new FieldSnapshotDto(Id, Name, Options.Kind.ToString(), Status.ToString(), health, Tick, rt.Now, kpis, wells, alarms,
            active.Count, unacked, rt.Alarms.ShelvedAlarms.Count, [.. snap.RecentAnomalies.Take(20).Select(AnomalyDto.From)], wos, models,
            snap.Alerts, rt.ActiveFaults, _mode.ToString(), Envelope.Permissive);
    }

    /// <summary>Summary for the field list.</summary>
    public FieldSummaryDto GetSummary()
    {
        var s = _latest;
        double? Kpi(string n) => s?.Kpis.FirstOrDefault(k => k.Name == n)?.Value;
        string health = Status is FieldStatus.Stopped or FieldStatus.Faulted ? "Offline" : s?.Health ?? "Normal";
        return new FieldSummaryDto(Id, Name, Options.Kind.ToString(), Status.ToString(), health, Tick, s?.Time, LastTickUtc, Options.WellCount,
            s?.ActiveAlarms ?? 0, s?.UnackedAlarms ?? 0, Kpi("Oil rate"), Kpi("Gas rate"), Kpi("Production efficiency"), LastError,
            Runtime.SupportsFaultInjection, AgentAvailable);
    }

    /// <summary>All tags with current values.</summary>
    public IReadOnlyList<TagDto> GetTags() =>
        [.. Runtime.Tags.All.OrderBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => { var c = t.Current; return new TagDto(t.Name, t.Unit, t.Description, t.Writable, Dto.N(c.Value), c.Timestamp, c.Quality.ToString()); })];

    /// <summary>
    /// Tag history from the historian: min/max-per-pixel plot data (<paramref name="aggregate"/> null) or interval
    /// aggregates. Window defaults to the last 30 minutes of process time.
    /// </summary>
    public TagHistoryDto GetHistory(string tag, DateTime? from, DateTime? to, int pixels = 600, HistorianAggregate? aggregate = null, TimeSpan? interval = null)
    {
        var h = Runtime.Historian;
        if (!h.IsRegistered(tag)) throw new KeyNotFoundException($"Tag '{tag}' is not historised in field '{Id}'.");
        var t1 = to ?? Runtime.Now;
        var t0 = from ?? t1.AddMinutes(-30);
        if (t0 >= t1) throw new ArgumentException("'from' must be before 'to'.");
        pixels = Math.Clamp(pixels, 2, 5000);
        Sample[] samples;
        string mode;
        if (aggregate is { } agg)
        {
            var step = interval ?? TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerSecond, (t1 - t0).Ticks / 60));
            if ((t1 - t0).Ticks / step.Ticks > 10_000) throw new ArgumentException("Too many intervals (max 10 000).");
            samples = h.ReadAggregates(tag, t0, t1, step, agg);
            mode = $"{agg} per {step}";
        }
        else
        {
            samples = h.ReadPlot(tag, t0, t1, pixels);
            mode = $"plot ({pixels} px)";
        }
        string unit = Runtime.Tags.TryGet(tag, out var tg) ? tg.Unit : h.CalculatedTags.FirstOrDefault(c => c.Name == tag)?.Unit ?? "";
        return new TagHistoryDto(Id, tag, unit, t0, t1, mode, [.. samples.Select(s => new SampleDto(s.Time, Dto.N(s.Value), s.Quality.ToString()))]);
    }

    /// <summary>Envelope with current set-point values.</summary>
    public EnvelopeDto GetEnvelope()
    {
        var overrides = Envelope.ManualOverrides;
        var cons = Envelope.Constraints.Select(c => new ConstraintDto(c.Tag, Dto.N(c.Min), Dto.N(c.Max), Dto.N(c.MaxStep), c.Writable, c.Directions.ToString(),
            c.SafeDirection.ToString(), c.Unit, Dto.N(TagValue(c.Tag)), Envelope.OverrideReason(c.Tag))).ToList();
        var ils = Envelope.Interlocks.Select(i => new InterlockDto(i.Name, i.TargetTag, i.MonitoredTag, i.Comparison.ToString(), i.Limit, i.Blocks.ToString())).ToList();
        return new EnvelopeDto(Id, Envelope.Permissive, Envelope.LockoutPriority.ToString(), Envelope.AllowSafeDirectionUnderAlarm, cons, ils, overrides);
    }

    // ------------------------------------------------------------------ operator actions (Operator+)

    /// <summary>Acknowledge one alarm (Operator+). Recorded with the user name in the alarm journal and the audit trail.</summary>
    public bool AcknowledgeAlarm(TwinActor actor, string alarmId)
    {
        actor.Demand(TwinRole.Operator, "acknowledge alarm");
        bool ok = Runtime.Alarms.Acknowledge(alarmId, actor.Name, Runtime.Now);
        _audit.Record(actor, Id, Runtime.Now, "alarm.ack", alarmId, ok ? "acknowledged" : "not acknowledgeable (unknown id or already acknowledged)", ok);
        return ok;
    }

    /// <summary>Acknowledge every unacknowledged alarm (Operator+).</summary>
    public int AcknowledgeAll(TwinActor actor)
    {
        actor.Demand(TwinRole.Operator, "acknowledge alarms");
        int n = Runtime.Alarms.AcknowledgeAll(actor.Name, Runtime.Now);
        _audit.Record(actor, Id, Runtime.Now, "alarm.ack-all", "*", $"{n} alarm(s) acknowledged");
        return n;
    }

    /// <summary>Shelve an alarm for a bounded duration (Operator+, max 24 h; reason required by ISA-18.2 practice).</summary>
    public bool ShelveAlarm(TwinActor actor, string alarmId, TimeSpan duration, string? reason)
    {
        actor.Demand(TwinRole.Operator, "shelve alarm");
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromHours(24)) throw new ArgumentException("Shelve duration must be between 0 and 24 hours.");
        var why = string.IsNullOrWhiteSpace(reason) ? $"shelved by {actor.Name}" : reason.Trim();
        bool ok = Runtime.Alarms.Shelve(alarmId, duration, $"{why} ({actor.Name})", Runtime.Now);
        _audit.Record(actor, Id, Runtime.Now, "alarm.shelve", alarmId, ok ? $"shelved {duration.TotalMinutes:0} min: {why}" : "unknown alarm", ok);
        return ok;
    }

    /// <summary>Return a shelved alarm to service (Operator+).</summary>
    public bool UnshelveAlarm(TwinActor actor, string alarmId)
    {
        actor.Demand(TwinRole.Operator, "unshelve alarm");
        bool ok = Runtime.Alarms.Unshelve(alarmId, Runtime.Now);
        _audit.Record(actor, Id, Runtime.Now, "alarm.unshelve", alarmId, ok ? "unshelved" : "not shelved", ok);
        return ok;
    }

    /// <summary>Evaluate a set-point without writing or recording it (Viewer+, read-only what-if).</summary>
    public GuardDecisionDto PreviewSetpoint(TwinActor actor, string tag, double value, GuardMode mode = GuardMode.Check)
    {
        actor.Demand(TwinRole.Viewer, "preview set-point");
        var d = Guard.Preview(new ProposedAction(tag, value, $"hmi:{actor.Name}"), View, mode);
        return GuardDecisionDto.From(Id, d, false, mode, actor.Name);
    }

    /// <summary>
    /// Write a set-point through the <see cref="ActionGuard"/> (Operator+). <see cref="GuardMode.Check"/> (default) rejects
    /// anything outside the envelope; <see cref="GuardMode.Clamp"/> (Engineer+) clamps into it. Hard conditions
    /// (interlocks, alarm lockout, overrides, permissive, stale data) always reject. Every request is audited.
    /// </summary>
    public async Task<GuardDecisionDto> WriteSetpointAsync(TwinActor actor, string tag, double value, GuardMode mode = GuardMode.Check, string? reason = null, CancellationToken ct = default)
    {
        actor.Demand(TwinRole.Operator, "write set-point");
        if (mode == GuardMode.Clamp) actor.Demand(TwinRole.Engineer, "write set-point in clamp mode");
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        GuardDecision d;
        await _ops.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            d = Guard.Apply(new ProposedAction(tag, value, $"hmi:{actor.Name}", reason), View,
                (t, v) => Runtime.Scanner.WriteAsync(t, v, ct).AsTask().GetAwaiter().GetResult(), mode);
        }
        finally { _ops.Release(); }
        bool written = d.Allowed && d.ChangesValue;
        var detail = string.Create(CultureInfo.InvariantCulture,
            $"{d.Verdict}: requested {value:G6}, current {d.Current:G6}{(d.Allowed ? $", applied {d.Value:G6}" : "")}{(written ? " (written)" : "")} — {d.ReasonText}{(string.IsNullOrWhiteSpace(reason) ? "" : $" · reason: {reason}")}");
        _audit.Record(actor, Id, d.Timestamp, "setpoint.write", tag, detail, d.Allowed);
        return GuardDecisionDto.From(Id, d, written, mode, actor.Name);
    }

    // ------------------------------------------------------------------ engineering actions (Engineer+)

    /// <summary>Change a writable constraint's limits (Engineer+). Limits may only be set inside the tag's instrument range.</summary>
    public ConstraintDto UpdateConstraint(TwinActor actor, string tag, double? min, double? max, double? maxStep)
    {
        actor.Demand(TwinRole.Engineer, "change envelope limits");
        var c = Envelope.Find(tag) ?? throw new KeyNotFoundException($"No safety constraint for '{tag}'.");
        if (!c.Writable) throw new ArgumentException($"'{tag}' is a monitored process limit; only set-point constraints can be changed here.");
        var n = c with { Min = min ?? c.Min, Max = max ?? c.Max, MaxStep = maxStep ?? c.MaxStep };
        if (Runtime.Tags.TryGet(tag, out var t))
        {
            if (t.RangeLow is { } lo && n.Min < lo) throw new ArgumentException($"Min {n.Min} is below the instrument range low {lo}.");
            if (t.RangeHigh is { } hi && n.Max > hi) throw new ArgumentException($"Max {n.Max} is above the instrument range high {hi}.");
        }
        Envelope.Add(n); // validates Min <= Max and MaxStep > 0
        _audit.Record(actor, Id, Runtime.Now, "envelope.update", tag, string.Create(CultureInfo.InvariantCulture,
            $"[{c.Min:G5}, {c.Max:G5}] step {c.MaxStep:G5} → [{n.Min:G5}, {n.Max:G5}] step {n.MaxStep:G5}"));
        return GetEnvelope().Constraints.First(x => string.Equals(x.Tag, tag, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Grant or revoke the automation permissive (Engineer+).</summary>
    public void SetPermissive(TwinActor actor, bool permissive)
    {
        actor.Demand(TwinRole.Engineer, "change permissive");
        Envelope.Permissive = permissive;
        _audit.Record(actor, Id, Runtime.Now, "envelope.permissive", "*", permissive ? "permissive granted" : "permissive revoked");
    }

    /// <summary>Place an asset or tag under manual override (Engineer+): no writes reach it until cleared.</summary>
    public void SetOverride(TwinActor actor, string assetOrTag, string? reason)
    {
        actor.Demand(TwinRole.Engineer, "set manual override");
        Envelope.SetManualOverride(assetOrTag, string.IsNullOrWhiteSpace(reason) ? $"manual override by {actor.Name}" : $"{reason.Trim()} ({actor.Name})");
        _audit.Record(actor, Id, Runtime.Now, "envelope.override", assetOrTag, reason ?? "manual override");
    }

    /// <summary>Release a manual override (Engineer+).</summary>
    public bool ClearOverride(TwinActor actor, string assetOrTag)
    {
        actor.Demand(TwinRole.Engineer, "clear manual override");
        bool ok = Envelope.ClearManualOverride(assetOrTag);
        _audit.Record(actor, Id, Runtime.Now, "envelope.override-clear", assetOrTag, ok ? "released" : "no override", ok);
        return ok;
    }

    /// <summary>Change the operations-agent autonomy mode (Engineer+).</summary>
    public void SetAutonomyMode(TwinActor actor, AutonomyMode mode)
    {
        actor.Demand(TwinRole.Engineer, "change autonomy mode");
        var old = _mode;
        _mode = mode;
        if (_agent is not null) _agent.Mode = mode;
        _audit.Record(actor, Id, Runtime.Now, "autonomy.mode", "operations-agent", $"{old} → {mode}");
    }

    /// <summary>Create a work order (Engineer+).</summary>
    public WorkOrderDto CreateWorkOrder(TwinActor actor, string assetId, string title, WorkOrderType type, WorkOrderPriority priority, string? description)
    {
        actor.Demand(TwinRole.Engineer, "create work order");
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var wo = Runtime.WorkOrders.Create(assetId, title.Trim(), type, priority, createdAt: Runtime.Now, description: description,
            source: $"HMI:{actor.Name}");
        _audit.Record(actor, Id, Runtime.Now, "workorder.create", wo.Id, $"{type} {priority} on {assetId}: {wo.Title}");
        return WorkOrderDto.From(wo);
    }

    /// <summary>Move a work order through its life cycle (Engineer+).</summary>
    public WorkOrderDto TransitionWorkOrder(TwinActor actor, string workOrderId, WorkOrderStatus to)
    {
        actor.Demand(TwinRole.Engineer, "change work order status");
        var before = Runtime.WorkOrders.Get(workOrderId).Status;
        var wo = to == WorkOrderStatus.Completed
            ? Runtime.WorkOrders.Complete(workOrderId, Runtime.Now)
            : Runtime.WorkOrders.Transition(workOrderId, to, Runtime.Now, actor.Name);
        _audit.Record(actor, Id, Runtime.Now, "workorder.transition", workOrderId, $"{before} → {wo.Status}");
        return WorkOrderDto.From(wo);
    }

    // ------------------------------------------------------------------ admin actions

    /// <summary>Inject a simulated fault (Admin; demo and simulator fields only).</summary>
    public void InjectFault(TwinActor actor, DemoScenario scenario, int target, double severity)
    {
        actor.Demand(TwinRole.Admin, "inject fault");
        if (!Runtime.SupportsFaultInjection) throw new NotSupportedException($"Field '{Id}' is wired to real drivers; fault injection is disabled.");
        if (target < 0 || target >= Options.WellCount) throw new ArgumentException($"Target must be a well index 0..{Options.WellCount - 1}.");
        severity = Math.Clamp(severity, 0.1, 5);
        Runtime.InjectFault(scenario, target, severity);
        _audit.Record(actor, Id, Runtime.Now, "fault.inject", scenario.ToString(), string.Create(CultureInfo.InvariantCulture, $"target {target}, severity {severity:G3}"));
    }

    /// <summary>Clear injected faults (Admin).</summary>
    public void ClearFaults(TwinActor actor)
    {
        actor.Demand(TwinRole.Admin, "clear faults");
        Runtime.ClearFaults();
        _audit.Record(actor, Id, Runtime.Now, "fault.clear", "*", "all injected faults cleared");
    }

    /// <summary>Start the field on behalf of a user (Admin).</summary>
    public async Task StartAsync(TwinActor actor, CancellationToken ct = default)
    {
        actor.Demand(TwinRole.Admin, "start field");
        await StartAsync(ct).ConfigureAwait(false);
        _audit.Record(actor, Id, Runtime.Now, "field.start", Id, "started");
    }

    /// <summary>Stop the field on behalf of a user (Admin).</summary>
    public async Task StopAsync(TwinActor actor, CancellationToken ct = default)
    {
        actor.Demand(TwinRole.Admin, "stop field");
        await StopAsync(ct).ConfigureAwait(false);
        _audit.Record(actor, Id, Runtime.Now, "field.stop", Id, "stopped");
    }

    // ------------------------------------------------------------------ operations agent

    /// <summary>
    /// Ask the LLM operations agent about this field (Operator+; needs <c>OILGAS_LLM_*</c> and a demo field). Agent
    /// set-point tools go through the agent's own <see cref="ActionGuard"/> over this field's envelope and are audited.
    /// </summary>
    public async Task<AgentAnswerDto> AskAgentAsync(TwinActor actor, string question, CancellationToken ct = default)
    {
        actor.Demand(TwinRole.Operator, "ask operations agent");
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        if (!AgentAvailable) throw new NotSupportedException("The operations agent needs a demo field and OILGAS_LLM_API_KEY (+ OILGAS_LLM_BASE_URL / OILGAS_LLM_MODEL).");
        var agent = GetOrCreateAgent();
        _audit.Record(actor, Id, Runtime.Now, "agent.ask", "operations-agent", question.Length > 300 ? question[..300] + "…" : question);
        var answer = await agent.AskAsync(question, ct).ConfigureAwait(false);
        return new AgentAnswerDto(Id, question, answer, _mode.ToString(), Runtime.Now);
    }

    private OperationsAgent GetOrCreateAgent()
    {
        lock (_ops)
        {
            if (_agent is not null) return _agent;
            var client = new OpenAiChatClient(LlmOptions.FromEnvironment());
            var agent = new OperationsAgent(Runtime.Demo!, client, Envelope, _mode);
            agent.Guard.Audit.EntryAdded += e => _audit.Record("operations-agent", _mode.ToString(), Id, e.Timestamp, "agent.setpoint", e.Tag,
                $"{e.Verdict}: proposed {e.Proposed:G6}{(e.Written ? $", written {e.Allowed:G6}" : "")} — {e.Reasons}", e.Verdict != GuardVerdict.Rejected);
            return _agent = agent;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
        Runtime.Alarms.AlarmChanged -= OnAlarmChanged;
        await Runtime.DisposeAsync().ConfigureAwait(false);
        _ops.Dispose();
        _lifecycle.Dispose();
    }
}
