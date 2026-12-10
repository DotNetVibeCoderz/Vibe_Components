using System.Collections.Concurrent;
using OilGas.SCADA;
using OilGas.SCADA.Simulation;

namespace OilGas.Autonomy.Safety;

/// <summary>Direction of a set-point change.</summary>
public enum ActionDirection : byte
{
    /// <summary>No direction (no change, or no preferred direction).</summary>
    None,
    /// <summary>The value increases.</summary>
    Increase,
    /// <summary>The value decreases.</summary>
    Decrease,
    /// <summary>Either direction (used by interlocks that block every change).</summary>
    Any,
}

/// <summary>Which directions of change automation may apply to a tag.</summary>
public enum AllowedDirections : byte
{
    /// <summary>Increases and decreases are allowed.</summary>
    Both,
    /// <summary>Only increases (e.g. opening a relief path).</summary>
    IncreaseOnly,
    /// <summary>Only decreases (e.g. a run command: automation may stop a pump but never start one).</summary>
    DecreaseOnly,
}

/// <summary>
/// Hard limits for one tag. For a writable set-point the guard enforces <see cref="Min"/>/<see cref="Max"/>, the maximum
/// change per action (<see cref="MaxStep"/>), the minimum interval between writes and the allowed directions. For a
/// measured tag (<see cref="Writable"/> = false) <see cref="Min"/>/<see cref="Max"/> are process limits used to count
/// envelope violations (<see cref="SafetyEnvelope.FindViolations"/>).
/// </summary>
/// <param name="Tag">Tag name, e.g. <c>WELL-01.ESP.FREQ_SP</c>.</param>
public sealed record SafetyConstraint(string Tag)
{
    /// <summary>Lowest allowed value.</summary>
    public double Min { get; init; } = double.NegativeInfinity;
    /// <summary>Highest allowed value.</summary>
    public double Max { get; init; } = double.PositiveInfinity;
    /// <summary>Maximum absolute change per action relative to the current set-point.</summary>
    public double MaxStep { get; init; } = double.PositiveInfinity;
    /// <summary>Minimum process time between two applied writes to this tag.</summary>
    public TimeSpan MinWriteInterval { get; init; } = TimeSpan.Zero;
    /// <summary>True for set-points automation may write; false for monitored process limits.</summary>
    public bool Writable { get; init; } = true;
    /// <summary>Directions automation may move this tag.</summary>
    public AllowedDirections Directions { get; init; } = AllowedDirections.Both;
    /// <summary>
    /// Direction that moves the process towards its safe state (e.g. lower ESP frequency). When
    /// <see cref="SafetyEnvelope.AllowSafeDirectionUnderAlarm"/> is set, moves in this direction remain allowed while a
    /// High/Critical alarm is active on the asset.
    /// </summary>
    public ActionDirection SafeDirection { get; init; } = ActionDirection.None;
    /// <summary>Engineering unit (documentation).</summary>
    public string Unit { get; init; } = "";
}

/// <summary>Interlock comparison.</summary>
public enum InterlockComparison : byte
{
    /// <summary>Trips when the monitored value is above the limit.</summary>
    Above,
    /// <summary>Trips when the monitored value is below the limit.</summary>
    Below,
}

/// <summary>
/// Interlock: blocks moves of <see cref="TargetTag"/> in direction <see cref="Blocks"/> while
/// <see cref="MonitoredTag"/> is <see cref="Comparison"/> <see cref="Limit"/>. Unreadable monitored data trips the
/// interlock (fail-safe). Example: do not raise ESP frequency while motor temperature &gt; 235 °F.
/// </summary>
/// <param name="Name">Interlock name used in audit reasons.</param>
/// <param name="TargetTag">Set-point tag the interlock protects.</param>
/// <param name="MonitoredTag">Process tag evaluated.</param>
/// <param name="Comparison">Trip comparison.</param>
/// <param name="Limit">Trip limit.</param>
/// <param name="Blocks">Blocked direction (<see cref="ActionDirection.Any"/> blocks every change).</param>
public sealed record Interlock(string Name, string TargetTag, string MonitoredTag, InterlockComparison Comparison, double Limit,
    ActionDirection Blocks = ActionDirection.Increase)
{
    /// <summary>True when the interlock condition holds for <paramref name="monitoredValue"/>.</summary>
    public bool IsTripped(double monitoredValue) =>
        !double.IsFinite(monitoredValue) || (Comparison == InterlockComparison.Above ? monitoredValue > Limit : monitoredValue < Limit);

    /// <summary>True when the interlock applies to a move in <paramref name="direction"/>.</summary>
    public bool AppliesTo(ActionDirection direction) =>
        direction != ActionDirection.None && (Blocks == ActionDirection.Any || Blocks == direction);
}

/// <summary>A process-limit breach found by <see cref="SafetyEnvelope.FindViolations"/>.</summary>
/// <param name="Tag">Tag outside its limits (or unreadable).</param>
/// <param name="Value">Measured value (NaN when unreadable).</param>
/// <param name="Min">Lower limit.</param>
/// <param name="Max">Upper limit.</param>
/// <param name="Timestamp">Process time of the check.</param>
public sealed record EnvelopeViolation(string Tag, double Value, double Min, double Max, DateTime Timestamp)
{
    /// <inheritdoc />
    public override string ToString() => double.IsNaN(Value) ? $"{Tag} unreadable" : $"{Tag} = {Value:G5} outside [{Min:G5}, {Max:G5}]";
}

/// <summary>Settings for <see cref="SafetyEnvelope.ForDemoOilfield"/>.</summary>
public sealed record DemoEnvelopeSettings
{
    /// <summary>Choke set-point range (%).</summary>
    public double ChokeMin { get; init; } = 20;
    /// <inheritdoc cref="ChokeMin"/>
    public double ChokeMax { get; init; } = 100;
    /// <summary>Maximum choke change per action (%).</summary>
    public double ChokeMaxStep { get; init; } = 10;
    /// <summary>ESP frequency set-point range (Hz).</summary>
    public double FrequencyMin { get; init; } = 40;
    /// <inheritdoc cref="FrequencyMin"/>
    public double FrequencyMax { get; init; } = 62;
    /// <summary>Maximum ESP frequency change per action (Hz).</summary>
    public double FrequencyMaxStep { get; init; } = 1.5;
    /// <summary>Interlock: block raising frequency/choke above this motor current (A). Hi alarm is 78 A.</summary>
    public double AmpsRaiseLimit { get; init; } = 69;
    /// <summary>Interlock: block raising frequency/choke above this motor temperature (°F). Hi alarm is 250 °F.</summary>
    public double TemperatureRaiseLimit { get; init; } = 235;
    /// <summary>Interlock: block raising frequency/choke above this vibration (mm/s). Hi alarm is 4.5 mm/s.</summary>
    public double VibrationRaiseLimit { get; init; } = 4.0;
    /// <summary>Interlock: block raising frequency/choke below this pump intake pressure (psi). Lo alarm is 400 psi.</summary>
    public double IntakePressureRaiseLimit { get; init; } = 500;
    /// <summary>Process limit: motor current (A).</summary>
    public double AmpsLimit { get; init; } = 78;
    /// <summary>Process limit: motor temperature (°F), the HiHi trip.</summary>
    public double TemperatureLimit { get; init; } = 280;
    /// <summary>Process limit: minimum pump intake pressure (psi), the LoLo trip.</summary>
    public double IntakePressureLimit { get; init; } = 250;
    /// <summary>Process limit: wellhead pressure (psi).</summary>
    public double WellheadPressureLimit { get; init; } = 1500;
    /// <summary>Let automation stop a pump (RUN 1 → 0). Starting a pump is never automated.</summary>
    public bool AllowPumpStop { get; init; } = true;
}

/// <summary>
/// The safety envelope: per-tag hard limits, interlocks, alarm lockout, manual overrides and the automation permissive.
/// Every automated action passes through an <see cref="ActionGuard"/> that evaluates it against this envelope.
/// Fail-safe by default: a tag without a constraint, unreadable data, an active override or a missing permissive
/// rejects the action. Thread-safe.
/// </summary>
public sealed class SafetyEnvelope
{
    private readonly ConcurrentDictionary<string, SafetyConstraint> _constraints = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Interlock> _interlocks = [];
    private readonly ConcurrentDictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Global automation permissive. When false every action is rejected.</summary>
    public bool Permissive { get; set; } = true;

    /// <summary>Reject actions on an asset while it has an active alarm at or above this priority (default High).</summary>
    public AlarmPriority LockoutPriority { get; set; } = AlarmPriority.High;

    /// <summary>
    /// Allow moves in a constraint's <see cref="SafetyConstraint.SafeDirection"/> during alarm lockout (default false:
    /// strict lockout rejects every write).
    /// </summary>
    public bool AllowSafeDirectionUnderAlarm { get; set; }

    /// <summary>Maps a tag to its asset (default: text before the first '.', e.g. <c>WELL-01</c>).</summary>
    public Func<string, string> AssetResolver { get; set; } = DefaultAsset;

    /// <summary>Default asset resolver: prefix before the first '.'.</summary>
    public static string DefaultAsset(string tag)
    {
        int i = tag.IndexOf('.');
        return i > 0 ? tag[..i] : tag;
    }

    /// <summary>All constraints.</summary>
    public IReadOnlyList<SafetyConstraint> Constraints => [.. _constraints.Values.OrderBy(c => c.Tag, StringComparer.OrdinalIgnoreCase)];

    /// <summary>All interlocks.</summary>
    public IReadOnlyList<Interlock> Interlocks { get { lock (_interlocks) return [.. _interlocks]; } }

    /// <summary>Assets or tags currently under manual override (key → reason).</summary>
    public IReadOnlyDictionary<string, string> ManualOverrides => new Dictionary<string, string>(_overrides, StringComparer.OrdinalIgnoreCase);

    /// <summary>Add or replace a constraint.</summary>
    public SafetyEnvelope Add(SafetyConstraint constraint)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        if (constraint.Min > constraint.Max) throw new ArgumentException($"Constraint {constraint.Tag}: Min > Max.");
        if (!(constraint.MaxStep > 0)) throw new ArgumentException($"Constraint {constraint.Tag}: MaxStep must be > 0.");
        _constraints[constraint.Tag] = constraint;
        return this;
    }

    /// <summary>Add an interlock.</summary>
    public SafetyEnvelope Add(Interlock interlock)
    {
        ArgumentNullException.ThrowIfNull(interlock);
        lock (_interlocks) _interlocks.Add(interlock);
        return this;
    }

    /// <summary>Find the constraint of a tag.</summary>
    public SafetyConstraint? Find(string tag) => _constraints.TryGetValue(tag, out var c) ? c : null;

    /// <summary>Interlocks protecting <paramref name="targetTag"/>.</summary>
    public IReadOnlyList<Interlock> InterlocksFor(string targetTag)
    {
        lock (_interlocks) return _interlocks.FindAll(i => string.Equals(i.TargetTag, targetTag, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Put an asset (e.g. <c>WELL-02</c>) or a single tag under manual override: automation may not write to it.</summary>
    public void SetManualOverride(string assetOrTag, string reason = "manual override")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetOrTag);
        _overrides[assetOrTag] = reason;
    }

    /// <summary>Release a manual override.</summary>
    public bool ClearManualOverride(string assetOrTag) => _overrides.TryRemove(assetOrTag, out _);

    /// <summary>Returns the override reason if <paramref name="tag"/> or its asset is under manual override.</summary>
    public string? OverrideReason(string tag)
    {
        if (_overrides.TryGetValue(tag, out var r)) return r;
        return _overrides.TryGetValue(AssetResolver(tag), out r) ? r : null;
    }

    /// <summary>
    /// Check monitored (and set-point) tags against their process limits. Unreadable tags are reported too (fail-safe);
    /// pass <paramref name="includeUnreadable"/> = false to skip them.
    /// </summary>
    public IReadOnlyList<EnvelopeViolation> FindViolations(IProcessView view, bool includeUnreadable = false)
    {
        var list = new List<EnvelopeViolation>();
        foreach (var c in _constraints.Values)
        {
            if (double.IsNegativeInfinity(c.Min) && double.IsPositiveInfinity(c.Max)) continue;
            if (!view.TryRead(c.Tag, out var v))
            {
                if (includeUnreadable) list.Add(new EnvelopeViolation(c.Tag, double.NaN, c.Min, c.Max, view.Now));
                continue;
            }
            if (v < c.Min || v > c.Max) list.Add(new EnvelopeViolation(c.Tag, v, c.Min, c.Max, view.Now));
        }
        return list;
    }

    /// <summary>
    /// Standard envelope for the <see cref="OilGas.DigitalTwin.DemoOilfield"/> / <see cref="SimulatedOilfieldDriver"/> ESP wells:
    /// choke and ESP-frequency set-point limits and rate limits, a stop-only run command, ESP interlocks (motor current,
    /// motor temperature, vibration and intake pressure block raising frequency or opening the choke), process limits and
    /// High+ alarm lockout that still permits lowering ESP frequency or stopping the pump (safe direction).
    /// </summary>
    public static SafetyEnvelope ForDemoOilfield(int wellCount, DemoEnvelopeSettings? settings = null)
    {
        var s = settings ?? new DemoEnvelopeSettings();
        var e = new SafetyEnvelope { AllowSafeDirectionUnderAlarm = true };
        for (int i = 0; i < wellCount; i++)
        {
            var w = SimulatedOilfieldDriver.WellName(i);
            string choke = $"{w}.CHOKE_SP", freq = $"{w}.ESP.FREQ_SP";
            e.Add(new SafetyConstraint(choke) { Min = s.ChokeMin, Max = s.ChokeMax, MaxStep = s.ChokeMaxStep, Unit = "%" });
            e.Add(new SafetyConstraint(freq) { Min = s.FrequencyMin, Max = s.FrequencyMax, MaxStep = s.FrequencyMaxStep, SafeDirection = ActionDirection.Decrease, Unit = "Hz" });
            if (s.AllowPumpStop)
                e.Add(new SafetyConstraint($"{w}.RUN") { Min = 0, Max = 1, Directions = AllowedDirections.DecreaseOnly, SafeDirection = ActionDirection.Decrease });
            e.Add(new SafetyConstraint($"{w}.ESP.AMPS") { Writable = false, Max = s.AmpsLimit, Unit = "A" });
            e.Add(new SafetyConstraint($"{w}.ESP.TEMP") { Writable = false, Max = s.TemperatureLimit, Unit = "degF" });
            e.Add(new SafetyConstraint($"{w}.ESP.PIP") { Writable = false, Min = s.IntakePressureLimit, Unit = "psi" });
            e.Add(new SafetyConstraint($"{w}.WHP") { Writable = false, Max = s.WellheadPressureLimit, Unit = "psi" });
            foreach (var target in new[] { freq, choke })
            {
                e.Add(new Interlock($"{w} ESP current high", target, $"{w}.ESP.AMPS", InterlockComparison.Above, s.AmpsRaiseLimit));
                e.Add(new Interlock($"{w} ESP motor temperature high", target, $"{w}.ESP.TEMP", InterlockComparison.Above, s.TemperatureRaiseLimit));
                e.Add(new Interlock($"{w} ESP vibration high", target, $"{w}.ESP.VIB", InterlockComparison.Above, s.VibrationRaiseLimit));
                e.Add(new Interlock($"{w} ESP intake pressure low", target, $"{w}.ESP.PIP", InterlockComparison.Below, s.IntakePressureRaiseLimit));
            }
        }
        return e;
    }
}
