using System.Collections.Concurrent;
using OilGas.Core.Data;
using OilGas.Core.Events;

namespace OilGas.SCADA;

/// <summary>ISA-18.2 alarm states.</summary>
public enum AlarmState : byte
{
    /// <summary>Process normal, alarm acknowledged.</summary>
    Normal,
    /// <summary>Alarm condition active, not yet acknowledged.</summary>
    ActiveUnacked,
    /// <summary>Alarm condition active and acknowledged.</summary>
    ActiveAcked,
    /// <summary>Returned to normal before being acknowledged (RTN-Unack).</summary>
    ReturnedUnacked,
    /// <summary>Temporarily suppressed by an operator (shelved).</summary>
    Shelved,
}

public enum AlarmPriority : byte { Low = 1, Medium = 2, High = 3, Critical = 4 }

public enum AlarmType : byte { LoLo, Lo, Hi, HiHi, BadQuality, Discrete }

/// <summary>An alarm instance (one per tag + alarm type).</summary>
public sealed class Alarm
{
    internal Alarm(string id, string tagName, AlarmType type, AlarmPriority priority, double limit)
    {
        Id = id; TagName = tagName; Type = type; Priority = priority; Limit = limit;
    }

    public string Id { get; }
    public string TagName { get; }
    public AlarmType Type { get; }
    public AlarmPriority Priority { get; internal set; }
    public double Limit { get; internal set; }
    public AlarmState State { get; internal set; }
    /// <summary>True while the process condition is in alarm (independent of shelving/ack).</summary>
    public bool ConditionActive { get; internal set; }
    public double Value { get; internal set; }
    public DateTime? ActivatedAt { get; internal set; }
    public DateTime? AcknowledgedAt { get; internal set; }
    public string? AcknowledgedBy { get; internal set; }
    public DateTime? ClearedAt { get; internal set; }
    public DateTime? ShelvedUntil { get; internal set; }
    public string? ShelveReason { get; internal set; }
    public string Message => $"{TagName} {Type} ({Value:G5} vs limit {Limit:G5})";

    /// <summary>Alarm is visible on the alarm summary (not Normal and not shelved).</summary>
    public bool IsAnnunciated => State is AlarmState.ActiveUnacked or AlarmState.ActiveAcked or AlarmState.ReturnedUnacked;

    public override string ToString() => $"[{State}] {Priority} {Message}";
}

/// <summary>Immutable copy of an alarm used in events and history.</summary>
public sealed record AlarmSnapshot(string Id, string TagName, AlarmType Type, AlarmPriority Priority, AlarmState State, double Value, double Limit, DateTime Timestamp, string Message);

public sealed record AlarmRaisedEvent(AlarmSnapshot Alarm) : DomainEvent;
public sealed record AlarmClearedEvent(AlarmSnapshot Alarm) : DomainEvent;
public sealed record AlarmAcknowledgedEvent(AlarmSnapshot Alarm, string User) : DomainEvent;
public sealed record AlarmShelvedEvent(AlarmSnapshot Alarm, DateTime Until, string Reason) : DomainEvent;
public sealed record AlarmStateChangedEvent(AlarmSnapshot Alarm, AlarmState Previous) : DomainEvent;

/// <summary>
/// ISA-18.2 style alarm engine: evaluates analog limits with hysteresis, manages the alarm state machine
/// (Normal → Active-Unacked → Active-Acked / RTN-Unacked → Normal), priorities, shelving, history and
/// publishes events on an <see cref="EventBus"/>. Thread-safe.
/// </summary>
public sealed class AlarmEngine
{
    private readonly ConcurrentDictionary<string, Alarm> _alarms = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly LinkedList<AlarmSnapshot> _history = new();

    public AlarmEngine(EventBus? bus = null) => Bus = bus;

    public EventBus? Bus { get; }
    /// <summary>Maximum number of journal entries kept in memory.</summary>
    public int HistoryCapacity { get; init; } = 10_000;
    /// <summary>Raise an alarm on bad quality for tags that have limits.</summary>
    public bool AlarmOnBadQuality { get; init; } = true;

    /// <summary>Raised on every state change (after the event bus publish).</summary>
    public event Action<AlarmSnapshot>? AlarmChanged;

    /// <summary>All known alarm instances.</summary>
    public IReadOnlyList<Alarm> All => [.. _alarms.Values];

    /// <summary>Annunciated alarms sorted by priority (desc) then activation time.</summary>
    public IReadOnlyList<Alarm> ActiveAlarms
    {
        get
        {
            var list = new List<Alarm>();
            foreach (var a in _alarms.Values) if (a.IsAnnunciated) list.Add(a);
            list.Sort((x, y) => y.Priority != x.Priority ? y.Priority.CompareTo(x.Priority) : Nullable.Compare(x.ActivatedAt, y.ActivatedAt));
            return list;
        }
    }

    public IReadOnlyList<Alarm> ShelvedAlarms
    {
        get
        {
            var list = new List<Alarm>();
            foreach (var a in _alarms.Values) if (a.State == AlarmState.Shelved) list.Add(a);
            return list;
        }
    }

    /// <summary>Alarm journal (most recent last).</summary>
    public IReadOnlyList<AlarmSnapshot> History { get { lock (_gate) return [.. _history]; } }

    public Alarm? Find(string tagName, AlarmType type) => _alarms.TryGetValue(Key(tagName, type), out var a) ? a : null;

    private static string Key(string tag, AlarmType type) => tag + "#" + type;

    /// <summary>Evaluate a tag's current value against its limits.</summary>
    public void Evaluate(Tag tag) => Evaluate(tag.Name, tag.Current.Value, tag.Current.Timestamp, tag.Current.Quality, tag.Limits);

    /// <summary>Evaluate a value against limits for a tag.</summary>
    public void Evaluate(string tagName, double value, DateTime timestamp, Quality quality, AlarmLimits? limits)
    {
        if (limits is null) return;
        if (quality == Quality.Bad || double.IsNaN(value))
        {
            if (AlarmOnBadQuality) Apply(tagName, AlarmType.BadQuality, AlarmPriority.Low, double.NaN, value, true, timestamp);
            return;
        }
        if (AlarmOnBadQuality && _alarms.ContainsKey(Key(tagName, AlarmType.BadQuality)))
            Apply(tagName, AlarmType.BadQuality, AlarmPriority.Low, double.NaN, value, false, timestamp);

        double db = limits.Deadband;
        if (limits.HiHi is { } hh) Apply(tagName, AlarmType.HiHi, limits.HiHiPriority, hh, value, HighActive(tagName, AlarmType.HiHi, value, hh, db), timestamp);
        if (limits.Hi is { } h) Apply(tagName, AlarmType.Hi, limits.HiPriority, h, value, HighActive(tagName, AlarmType.Hi, value, h, db), timestamp);
        if (limits.Lo is { } l) Apply(tagName, AlarmType.Lo, limits.LoPriority, l, value, LowActive(tagName, AlarmType.Lo, value, l, db), timestamp);
        if (limits.LoLo is { } ll) Apply(tagName, AlarmType.LoLo, limits.LoLoPriority, ll, value, LowActive(tagName, AlarmType.LoLo, value, ll, db), timestamp);
    }

    /// <summary>Evaluate a discrete (boolean) alarm condition, e.g. a trip or a fire &amp; gas detector.</summary>
    public void EvaluateDiscrete(string tagName, bool inAlarm, DateTime timestamp, AlarmPriority priority = AlarmPriority.High) =>
        Apply(tagName, AlarmType.Discrete, priority, 1, inAlarm ? 1 : 0, inAlarm, timestamp);

    private bool WasActive(string tag, AlarmType type) => _alarms.TryGetValue(Key(tag, type), out var a) && a.ConditionActive;

    private bool HighActive(string tag, AlarmType t, double v, double limit, double db) => WasActive(tag, t) ? v > limit - db : v > limit;
    private bool LowActive(string tag, AlarmType t, double v, double limit, double db) => WasActive(tag, t) ? v < limit + db : v < limit;

    private void Apply(string tagName, AlarmType type, AlarmPriority priority, double limit, double value, bool active, DateTime ts)
    {
        string key = Key(tagName, type);
        if (!active && !_alarms.ContainsKey(key)) return;
        var alarm = _alarms.GetOrAdd(key, k => new Alarm(k, tagName, type, priority, limit));
        AlarmSnapshot? snap = null; AlarmState prev; bool raised = false, cleared = false;
        lock (alarm)
        {
            alarm.Priority = priority;
            alarm.Limit = limit;
            alarm.Value = value;
            prev = alarm.State;
            if (alarm.State == AlarmState.Shelved && alarm.ShelvedUntil is { } until && ts >= until)
            {
                alarm.ShelvedUntil = null;
                alarm.State = alarm.ConditionActive ? AlarmState.ActiveUnacked : AlarmState.Normal;
            }
            bool wasActive = alarm.ConditionActive;
            alarm.ConditionActive = active;
            if (alarm.State != AlarmState.Shelved)
            {
                if (active && !wasActive)
                {
                    alarm.ActivatedAt = ts; alarm.AcknowledgedAt = null; alarm.AcknowledgedBy = null; alarm.ClearedAt = null;
                    alarm.State = AlarmState.ActiveUnacked; raised = true;
                }
                else if (!active && wasActive)
                {
                    alarm.ClearedAt = ts; cleared = true;
                    alarm.State = alarm.State == AlarmState.ActiveAcked ? AlarmState.Normal : AlarmState.ReturnedUnacked;
                }
                else if (active && alarm.State == AlarmState.Normal)
                {
                    alarm.State = AlarmState.ActiveUnacked; alarm.ActivatedAt = ts; raised = true;
                }
            }
            if (alarm.State != prev) snap = Snap(alarm, ts);
        }
        if (snap is null) return;
        Record(snap);
        if (raised) Bus?.Publish(new AlarmRaisedEvent(snap));
        if (cleared) Bus?.Publish(new AlarmClearedEvent(snap));
        Bus?.Publish(new AlarmStateChangedEvent(snap, prev));
        AlarmChanged?.Invoke(snap);
    }

    /// <summary>Operator acknowledgement. Returns false if the alarm does not need acknowledgement.</summary>
    public bool Acknowledge(string alarmId, string user = "operator", DateTime? at = null)
    {
        if (!_alarms.TryGetValue(alarmId, out var alarm)) return false;
        var ts = at ?? DateTime.UtcNow;
        AlarmSnapshot snap; AlarmState prev;
        lock (alarm)
        {
            prev = alarm.State;
            if (prev == AlarmState.ActiveUnacked) alarm.State = AlarmState.ActiveAcked;
            else if (prev == AlarmState.ReturnedUnacked) alarm.State = AlarmState.Normal;
            else return false;
            alarm.AcknowledgedAt = ts; alarm.AcknowledgedBy = user;
            snap = Snap(alarm, ts);
        }
        Record(snap);
        Bus?.Publish(new AlarmAcknowledgedEvent(snap, user));
        Bus?.Publish(new AlarmStateChangedEvent(snap, prev));
        AlarmChanged?.Invoke(snap);
        return true;
    }

    public bool Acknowledge(string tagName, AlarmType type, string user = "operator", DateTime? at = null) => Acknowledge(Key(tagName, type), user, at);

    /// <summary>Acknowledge every unacknowledged alarm; returns the count.</summary>
    public int AcknowledgeAll(string user = "operator", DateTime? at = null)
    {
        int n = 0;
        foreach (var a in _alarms.Values) if (Acknowledge(a.Id, user, at)) n++;
        return n;
    }

    /// <summary>Shelve an alarm for a duration (it is removed from the annunciated list until unshelved or expired).</summary>
    public bool Shelve(string alarmId, TimeSpan duration, string reason = "", DateTime? at = null)
    {
        if (!_alarms.TryGetValue(alarmId, out var alarm)) return false;
        var ts = at ?? DateTime.UtcNow;
        AlarmSnapshot snap; AlarmState prev;
        lock (alarm)
        {
            prev = alarm.State;
            alarm.State = AlarmState.Shelved;
            alarm.ShelvedUntil = ts + duration;
            alarm.ShelveReason = reason;
            snap = Snap(alarm, ts);
        }
        Record(snap);
        Bus?.Publish(new AlarmShelvedEvent(snap, ts + duration, reason));
        Bus?.Publish(new AlarmStateChangedEvent(snap, prev));
        AlarmChanged?.Invoke(snap);
        return true;
    }

    /// <summary>Unshelve an alarm; it returns to Active-Unacked if the condition is still active.</summary>
    public bool Unshelve(string alarmId, DateTime? at = null)
    {
        if (!_alarms.TryGetValue(alarmId, out var alarm)) return false;
        var ts = at ?? DateTime.UtcNow;
        AlarmSnapshot snap;
        lock (alarm)
        {
            if (alarm.State != AlarmState.Shelved) return false;
            alarm.ShelvedUntil = null;
            alarm.State = alarm.ConditionActive ? AlarmState.ActiveUnacked : AlarmState.Normal;
            if (alarm.ConditionActive) alarm.ActivatedAt = ts;
            snap = Snap(alarm, ts);
        }
        Record(snap);
        Bus?.Publish(new AlarmStateChangedEvent(snap, AlarmState.Shelved));
        AlarmChanged?.Invoke(snap);
        return true;
    }

    /// <summary>Expire shelves whose duration elapsed (call periodically).</summary>
    public void ProcessShelving(DateTime now)
    {
        foreach (var a in _alarms.Values)
            if (a.State == AlarmState.Shelved && a.ShelvedUntil is { } u && now >= u) Unshelve(a.Id, now);
    }

    private static AlarmSnapshot Snap(Alarm a, DateTime ts) => new(a.Id, a.TagName, a.Type, a.Priority, a.State, a.Value, a.Limit, ts, a.Message);

    private void Record(AlarmSnapshot s)
    {
        lock (_gate)
        {
            _history.AddLast(s);
            while (_history.Count > HistoryCapacity) _history.RemoveFirst();
        }
    }
}
