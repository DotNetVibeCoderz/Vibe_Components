namespace CivilEngineering.DigitalTwin.Rules;

/// <summary>Lifecycle state of an alert: Raised → (Acknowledged) → Cleared.</summary>
public enum AlertState
{
    /// <summary>Condition active, nobody has acknowledged it.</summary>
    Raised,
    /// <summary>Condition still active, an operator has acknowledged it.</summary>
    Acknowledged,
    /// <summary>Condition no longer active (terminal).</summary>
    Cleared,
}

/// <summary>An alert instance (immutable snapshot; transitions produce new snapshots).</summary>
/// <param name="Id">Unique alert id.</param>
/// <param name="RuleId">Rule that raised it.</param>
/// <param name="Severity">Severity.</param>
/// <param name="State">Lifecycle state.</param>
/// <param name="Message">Explanation at raise time.</param>
/// <param name="Value">Driving value at raise time.</param>
/// <param name="RaisedAt">Raise time.</param>
public sealed record Alert(string Id, string RuleId, AlertSeverity Severity, AlertState State, string Message, double? Value, DateTimeOffset RaisedAt)
{
    /// <summary>Acknowledgement time.</summary>
    public DateTimeOffset? AcknowledgedAt { get; init; }

    /// <summary>Who acknowledged.</summary>
    public string? AcknowledgedBy { get; init; }

    /// <summary>Clear time.</summary>
    public DateTimeOffset? ClearedAt { get; init; }

    /// <summary>Largest |value| seen while open (peak exceedance).</summary>
    public double? PeakValue { get; init; }

    /// <summary>True while not cleared.</summary>
    public bool IsOpen => State != AlertState.Cleared;
}

/// <summary>An alert state transition.</summary>
/// <param name="Alert">Alert snapshot after the transition.</param>
/// <param name="Transition">New state.</param>
public readonly record struct AlertEvent(Alert Alert, AlertState Transition);

/// <summary>
/// Evaluates rules and manages the alert lifecycle. Rules are indexed by sensor so that a new reading only
/// evaluates the rules that depend on it. Thread-safe.
/// </summary>
public sealed class RuleEngine
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Rule> _rules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Rule>> _bySensor = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Alert> _open = new(StringComparer.Ordinal); // by rule id
    private readonly Queue<Alert> _history = new();
    private long _sequence;

    /// <summary>Maximum number of cleared alerts kept in <see cref="History"/>.</summary>
    public int HistoryCapacity { get; init; } = 1000;

    /// <summary>Raised for every alert transition (invoked outside the engine lock).</summary>
    public event Action<AlertEvent>? AlertChanged;

    /// <summary>Snapshot of the registered rules.</summary>
    public IReadOnlyList<Rule> Rules { get { lock (_gate) return [.. _rules.Values]; } }

    /// <summary>Snapshot of open (raised or acknowledged) alerts.</summary>
    public IReadOnlyList<Alert> ActiveAlerts { get { lock (_gate) return [.. _open.Values]; } }

    /// <summary>Snapshot of recently cleared alerts, oldest first.</summary>
    public IReadOnlyList<Alert> History { get { lock (_gate) return [.. _history]; } }

    /// <summary>Adds a rule (replacing one with the same id).</summary>
    public RuleEngine Add(Rule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        lock (_gate)
        {
            RemoveLocked(rule.Id);
            _rules[rule.Id] = rule;
            foreach (var s in rule.SensorIds)
            {
                if (!_bySensor.TryGetValue(s, out var list)) _bySensor[s] = list = [];
                list.Add(rule);
            }
        }
        return this;
    }

    /// <summary>Adds an expression rule: <c>engine.Add("hot-strain", "strain_01 &gt; 800 &amp;&amp; temp_01 &lt; 40")</c>.</summary>
    public RuleEngine Add(string id, string expression, AlertSeverity severity = AlertSeverity.Warning) =>
        Add(new ExpressionRule(id, expression, severity));

    /// <summary>Removes a rule; its open alert (if any) is discarded without a Cleared event.</summary>
    public bool Remove(string ruleId) { lock (_gate) return RemoveLocked(ruleId); }

    private bool RemoveLocked(string ruleId)
    {
        if (!_rules.Remove(ruleId, out var old)) return false;
        foreach (var s in old.SensorIds)
            if (_bySensor.TryGetValue(s, out var list)) list.Remove(old);
        _open.Remove(ruleId);
        return true;
    }

    /// <summary>Evaluates the rules that depend on <paramref name="sensorId"/>.</summary>
    public IReadOnlyList<AlertEvent> EvaluateFor(string sensorId, IRuleContext context)
    {
        Rule[] rules;
        lock (_gate) rules = _bySensor.TryGetValue(sensorId, out var list) ? [.. list] : [];
        return EvaluateRules(rules, context);
    }

    /// <summary>Evaluates every rule (use on a timer for <see cref="Rule.IsTimeDriven"/> rules, or <paramref name="timeDrivenOnly"/>).</summary>
    public IReadOnlyList<AlertEvent> EvaluateAll(IRuleContext context, bool timeDrivenOnly = false)
    {
        var rules = new List<Rule>();
        lock (_gate)
            foreach (var r in _rules.Values)
                if (!timeDrivenOnly || r.IsTimeDriven) rules.Add(r);
        return EvaluateRules(rules, context);
    }

    private List<AlertEvent> EvaluateRules(IReadOnlyList<Rule> rules, IRuleContext context)
    {
        var events = new List<AlertEvent>();
        foreach (var rule in rules)
        {
            bool open;
            lock (_gate) open = _open.ContainsKey(rule.Id);
            var result = rule.Evaluate(context, open);
            lock (_gate)
            {
                if (!_rules.ContainsKey(rule.Id)) continue; // removed concurrently
                _open.TryGetValue(rule.Id, out var current);
                if (result.Active && current is null)
                {
                    var alert = new Alert($"ALT-{Interlocked.Increment(ref _sequence):D6}", rule.Id, rule.Severity, AlertState.Raised,
                        rule.Description is null ? result.Message : $"{rule.Description}: {result.Message}", result.Value, context.Now)
                    { PeakValue = result.Value };
                    _open[rule.Id] = alert;
                    events.Add(new AlertEvent(alert, AlertState.Raised));
                }
                else if (result.Active && current is not null && result.Value is { } v && (current.PeakValue is null || Math.Abs(v) > Math.Abs(current.PeakValue.Value)))
                {
                    _open[rule.Id] = current with { PeakValue = v };
                }
                else if (!result.Active && current is not null)
                {
                    var cleared = current with { State = AlertState.Cleared, ClearedAt = context.Now, Message = $"Cleared: {current.Message}" };
                    _open.Remove(rule.Id);
                    AddHistory(cleared);
                    events.Add(new AlertEvent(cleared, AlertState.Cleared));
                }
            }
        }
        Publish(events);
        return events;
    }

    /// <summary>Acknowledges an open alert by alert id. Returns the event, or null when not found / already acknowledged.</summary>
    public AlertEvent? Acknowledge(string alertId, string by, DateTimeOffset? at = null)
    {
        AlertEvent? ev = null;
        lock (_gate)
        {
            foreach (var (ruleId, a) in _open)
            {
                if (a.Id != alertId || a.State != AlertState.Raised) continue;
                var acked = a with { State = AlertState.Acknowledged, AcknowledgedAt = at ?? DateTimeOffset.UtcNow, AcknowledgedBy = by };
                _open[ruleId] = acked;
                ev = new AlertEvent(acked, AlertState.Acknowledged);
                break;
            }
        }
        if (ev is { } e) Publish([e]);
        return ev;
    }

    private void AddHistory(Alert a)
    {
        _history.Enqueue(a);
        while (_history.Count > HistoryCapacity) _history.Dequeue();
    }

    private void Publish(List<AlertEvent> events)
    {
        var handler = AlertChanged;
        if (handler is null) return;
        foreach (var e in events) handler(e);
    }
}
