using System.Globalization;

namespace OilGas.Autonomy.Safety;

/// <summary>A set-point change proposed by an agent, controller or operator tool.</summary>
/// <param name="Tag">Set-point tag, e.g. <c>WELL-01.CHOKE_SP</c>.</param>
/// <param name="Value">Requested absolute value (engineering units).</param>
/// <param name="Source">Who proposed it (e.g. <c>rl-policy</c>, <c>operations-agent</c>).</param>
/// <param name="Reason">Optional rationale.</param>
public sealed record ProposedAction(string Tag, double Value, string Source, string? Reason = null);

/// <summary>Outcome of an action evaluation.</summary>
public enum GuardVerdict : byte
{
    /// <summary>Within the envelope as proposed.</summary>
    Accepted,
    /// <summary>Allowed after clamping to limits / rate limit (only in clamp mode).</summary>
    Clamped,
    /// <summary>Rejected (fail-safe).</summary>
    Rejected,
}

/// <summary>How the guard was invoked.</summary>
public enum GuardMode : byte
{
    /// <summary>Strict validation: anything outside the envelope is rejected, nothing is modified.</summary>
    Check,
    /// <summary>Clamp to limits and rate limit; hard conditions (interlocks, lockout, override, bad data) still reject.</summary>
    Clamp,
}

/// <summary>Result of evaluating a <see cref="ProposedAction"/>.</summary>
/// <param name="Proposed">The proposal.</param>
/// <param name="Verdict">Verdict.</param>
/// <param name="Value">Value that may be applied (NaN when rejected).</param>
/// <param name="Current">Reference (current) set-point value (NaN when unreadable).</param>
/// <param name="Reasons">Why the action was clamped or rejected (empty when accepted as is).</param>
/// <param name="Timestamp">Process time of the evaluation.</param>
public sealed record GuardDecision(ProposedAction Proposed, GuardVerdict Verdict, double Value, double Current, IReadOnlyList<string> Reasons, DateTime Timestamp)
{
    /// <summary>True when the action may be applied.</summary>
    public bool Allowed => Verdict != GuardVerdict.Rejected;

    /// <summary>True when the allowed value differs from the current value (a write is needed).</summary>
    public bool ChangesValue => Allowed && !(System.Math.Abs(Value - Current) <= 1e-9);

    /// <summary>Reasons joined for display.</summary>
    public string ReasonText => Reasons.Count == 0 ? "within envelope" : string.Join("; ", Reasons);

    /// <inheritdoc />
    public override string ToString() => Verdict == GuardVerdict.Rejected
        ? $"{Proposed.Tag}: REJECTED {Proposed.Value:G5} ({ReasonText})"
        : $"{Proposed.Tag}: {Verdict} {Proposed.Value:G5} → {Value:G5} ({ReasonText})";
}

/// <summary>One audit-log entry: proposed vs applied value and the reasons.</summary>
/// <param name="Sequence">Monotonic sequence number.</param>
/// <param name="Timestamp">Process time.</param>
/// <param name="Mode">Guard mode used.</param>
/// <param name="Source">Proposer.</param>
/// <param name="Tag">Tag.</param>
/// <param name="Current">Set-point before the action.</param>
/// <param name="Proposed">Proposed value.</param>
/// <param name="Allowed">Value allowed by the guard (NaN if rejected).</param>
/// <param name="Verdict">Verdict.</param>
/// <param name="Written">True if the value was written to the process.</param>
/// <param name="Reasons">Reasons text.</param>
public sealed record AuditEntry(long Sequence, DateTime Timestamp, GuardMode Mode, string Source, string Tag, double Current, double Proposed,
    double Allowed, GuardVerdict Verdict, bool Written, string Reasons)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"#{Sequence} {Timestamp:u} [{Source}] {Tag} {Current:G5} → proposed {Proposed:G5}, {Verdict}{(Verdict == GuardVerdict.Rejected ? "" : $" {Allowed:G5}")}{(Written ? " WRITTEN" : "")} — {Reasons}");
}

/// <summary>Bounded, thread-safe audit log of every guarded action.</summary>
public sealed class ActionAuditLog
{
    private readonly LinkedList<AuditEntry> _entries = new();
    private long _seq;

    /// <summary>Maximum entries kept in memory (oldest dropped first).</summary>
    public int Capacity { get; init; } = 20_000;

    /// <summary>Raised for each new entry.</summary>
    public event Action<AuditEntry>? EntryAdded;

    /// <summary>Entries, oldest first.</summary>
    public IReadOnlyList<AuditEntry> Entries { get { lock (_entries) return [.. _entries]; } }

    /// <summary>Number of entries currently kept.</summary>
    public int Count { get { lock (_entries) return _entries.Count; } }

    internal AuditEntry Add(GuardMode mode, GuardDecision d, bool written)
    {
        var e = new AuditEntry(Interlocked.Increment(ref _seq), d.Timestamp, mode, d.Proposed.Source, d.Proposed.Tag, d.Current, d.Proposed.Value,
            d.Allowed ? d.Value : double.NaN, d.Verdict, written, d.ReasonText);
        lock (_entries)
        {
            _entries.AddLast(e);
            while (_entries.Count > Capacity) _entries.RemoveFirst();
        }
        EntryAdded?.Invoke(e);
        return e;
    }

    /// <summary>Clear the log.</summary>
    public void Clear() { lock (_entries) _entries.Clear(); }
}

/// <summary>
/// Evaluates every automated action against a <see cref="SafetyEnvelope"/> before it can reach the process.
/// Evaluation order: constraint exists and is writable → permissive → manual override → finite value → readable current
/// set-point → clamp/rate-limit (clamp mode) or strict limits (check mode) → allowed directions → alarm lockout →
/// interlocks → minimum write interval. Every evaluation is recorded in <see cref="Audit"/>.
/// </summary>
public sealed class ActionGuard
{
    private readonly Dictionary<string, (double Value, DateTime Time)> _lastApplied = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    /// <summary>Create a guard.</summary>
    public ActionGuard(SafetyEnvelope envelope, ActionAuditLog? audit = null)
    {
        Envelope = envelope ?? throw new ArgumentNullException(nameof(envelope));
        Audit = audit ?? new ActionAuditLog();
    }

    /// <summary>The envelope enforced.</summary>
    public SafetyEnvelope Envelope { get; }

    /// <summary>Audit log of proposed vs applied actions.</summary>
    public ActionAuditLog Audit { get; }

    /// <summary>Strictly validate an action (nothing is modified; any limit or rate breach rejects). Recorded in the audit log.</summary>
    public GuardDecision Check(ProposedAction action, IProcessView view) => Record(GuardMode.Check, Evaluate(action, view, GuardMode.Check), false);

    /// <summary>Clamp an action into the envelope (limits and rate limit); hard conditions still reject. Recorded in the audit log.</summary>
    public GuardDecision Clamp(ProposedAction action, IProcessView view) => Record(GuardMode.Clamp, Evaluate(action, view, GuardMode.Clamp), false);

    /// <summary>Evaluate without recording (for previews and what-if analysis).</summary>
    public GuardDecision Preview(ProposedAction action, IProcessView view, GuardMode mode = GuardMode.Clamp) => Evaluate(action, view, mode);

    /// <summary>
    /// Evaluate and, if allowed and different from the current value, write through <paramref name="write"/>.
    /// A write exception is recorded and converts the decision into a rejection.
    /// </summary>
    public GuardDecision Apply(ProposedAction action, IProcessView view, Action<string, double> write, GuardMode mode = GuardMode.Clamp)
    {
        ArgumentNullException.ThrowIfNull(write);
        var d = Evaluate(action, view, mode);
        if (!d.ChangesValue) return Record(mode, d, false);
        try
        {
            write(action.Tag, d.Value);
        }
        catch (Exception ex)
        {
            var failed = d with { Verdict = GuardVerdict.Rejected, Value = double.NaN, Reasons = [.. d.Reasons, "write failed: " + ex.Message] };
            return Record(mode, failed, false);
        }
        lock (_gate) _lastApplied[action.Tag] = (d.Value, d.Timestamp);
        return Record(mode, d, true);
    }

    /// <summary>Last value written by this guard for a tag, if any.</summary>
    public bool TryGetLastApplied(string tag, out double value, out DateTime time)
    {
        lock (_gate)
        {
            if (_lastApplied.TryGetValue(tag, out var v)) { value = v.Value; time = v.Time; return true; }
        }
        value = double.NaN; time = default;
        return false;
    }

    /// <summary>Forget write history (e.g. after an environment reset).</summary>
    public void ResetHistory() { lock (_gate) _lastApplied.Clear(); }

    private GuardDecision Record(GuardMode mode, GuardDecision d, bool written)
    {
        Audit.Add(mode, d, written);
        return d;
    }

    private static ActionDirection DirectionOf(double from, double to) =>
        to > from + 1e-9 ? ActionDirection.Increase : to < from - 1e-9 ? ActionDirection.Decrease : ActionDirection.None;

    private GuardDecision Evaluate(ProposedAction a, IProcessView view, GuardMode mode)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(view);
        var now = view.Now;
        GuardDecision Reject(double current, params string[] reasons) => new(a, GuardVerdict.Rejected, double.NaN, current, reasons, now);

        var c = Envelope.Find(a.Tag);
        if (c is null) return Reject(double.NaN, "no safety constraint defined for tag (fail-safe default: reject)");
        if (!c.Writable) return Reject(double.NaN, "tag is a monitored process limit, not a writable set-point");
        if (!Envelope.Permissive) return Reject(double.NaN, "automation permissive not granted");
        if (Envelope.OverrideReason(a.Tag) is { } ov) return Reject(double.NaN, "manual override active: " + ov);
        if (!double.IsFinite(a.Value)) return Reject(double.NaN, "proposed value is not a finite number");

        // reference value: the scanned set-point, or the guard's own last write if the scan has not caught up yet
        bool haveView = view.TryRead(a.Tag, out double current);
        bool haveLast;
        double last; DateTime lastTime;
        lock (_gate)
        {
            haveLast = _lastApplied.TryGetValue(a.Tag, out var la);
            last = la.Value; lastTime = la.Time;
        }
        if (haveLast && lastTime >= now) current = last;
        else if (!haveView) return Reject(double.NaN, "current set-point unavailable or stale (fail-safe)");

        var reasons = new List<string>();
        double v = a.Value;
        bool modified = false;
        if (v < c.Min || v > c.Max)
        {
            if (mode == GuardMode.Check) return Reject(current, string.Create(CultureInfo.InvariantCulture, $"outside limits [{c.Min:G5}, {c.Max:G5}]"));
            v = System.Math.Clamp(v, c.Min, c.Max);
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"clamped to limits [{c.Min:G5}, {c.Max:G5}]"));
            modified = true;
        }
        if (System.Math.Abs(v - current) > c.MaxStep + 1e-9)
        {
            if (mode == GuardMode.Check) return Reject(current, string.Create(CultureInfo.InvariantCulture, $"change {v - current:+0.###;-0.###} exceeds max step {c.MaxStep:G5}"));
            v = current + System.Math.Sign(v - current) * c.MaxStep;
            // a current value outside the limits may be rate-limited to a point still outside: keep inside where possible
            if (current >= c.Min && current <= c.Max) v = System.Math.Clamp(v, c.Min, c.Max);
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"rate-limited to ±{c.MaxStep:G5} per action"));
            modified = true;
        }

        var dir = DirectionOf(current, v);
        if (dir == ActionDirection.None)
            return new GuardDecision(a, modified ? GuardVerdict.Clamped : GuardVerdict.Accepted, current, current, reasons, now);

        if ((c.Directions == AllowedDirections.DecreaseOnly && dir == ActionDirection.Increase) ||
            (c.Directions == AllowedDirections.IncreaseOnly && dir == ActionDirection.Decrease))
            return Reject(current, $"{dir.ToString().ToLowerInvariant()} not permitted for automation ({c.Directions})");

        // alarm lockout on the asset
        var asset = Envelope.AssetResolver(a.Tag);
        foreach (var al in view.ActiveAlarms)
        {
            if (al.Priority < Envelope.LockoutPriority) continue;
            if (!string.Equals(Envelope.AssetResolver(al.Tag), asset, StringComparison.OrdinalIgnoreCase)) continue;
            bool safeMove = Envelope.AllowSafeDirectionUnderAlarm && c.SafeDirection != ActionDirection.None && dir == c.SafeDirection;
            if (!safeMove) return Reject(current, $"alarm lockout: {al.Priority} alarm active on {asset} ({al.Message})");
            reasons.Add($"safe-direction move allowed under {al.Priority} alarm on {asset}");
            break;
        }

        // interlocks (unreadable monitored data trips the interlock)
        foreach (var il in Envelope.InterlocksFor(a.Tag))
        {
            if (!il.AppliesTo(dir)) continue;
            double m = view.TryRead(il.MonitoredTag, out var mv) ? mv : double.NaN;
            if (il.IsTripped(m))
                return Reject(current, double.IsNaN(m)
                    ? $"interlock '{il.Name}': {il.MonitoredTag} unreadable (fail-safe)"
                    : string.Create(CultureInfo.InvariantCulture, $"interlock '{il.Name}': {il.MonitoredTag} = {m:G5} {(il.Comparison == InterlockComparison.Above ? ">" : "<")} {il.Limit:G5}"));
        }

        if (c.MinWriteInterval > TimeSpan.Zero && haveLast && now - lastTime < c.MinWriteInterval)
            return Reject(current, $"minimum write interval {c.MinWriteInterval} not elapsed");

        return new GuardDecision(a, modified ? GuardVerdict.Clamped : GuardVerdict.Accepted, v, current, reasons, now);
    }
}
