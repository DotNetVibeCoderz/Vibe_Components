using OilGas.Core.Data;
using OilGas.DigitalTwin;
using OilGas.SCADA;

namespace OilGas.Autonomy.Safety;

/// <summary>An alarm whose process condition is currently active (used for alarm lockout).</summary>
/// <param name="Tag">Alarmed tag name, e.g. <c>WELL-01.ESP.TEMP</c>.</param>
/// <param name="Priority">ISA-18.2 priority.</param>
/// <param name="Message">Human-readable alarm text.</param>
public sealed record ActiveAlarmInfo(string Tag, AlarmPriority Priority, string Message);

/// <summary>
/// Read-only view of the live process that the <see cref="ActionGuard"/> evaluates actions against.
/// Implementations must report unavailable data (missing tag, bad quality, NaN, stale sample) as <c>false</c>
/// from <see cref="TryRead"/>, which the guard treats fail-safe (reject).
/// </summary>
public interface IProcessView
{
    /// <summary>Current process time (simulation time for the demo oilfield).</summary>
    DateTime Now { get; }

    /// <summary>Read the current engineering value of a tag; false when missing, bad quality, NaN or stale.</summary>
    bool TryRead(string tag, out double value);

    /// <summary>Alarms whose process condition is active right now (acknowledged or not, shelved included).</summary>
    IReadOnlyList<ActiveAlarmInfo> ActiveAlarms { get; }
}

/// <summary>
/// Process view over a SCADA <see cref="TagDatabase"/> and <see cref="AlarmEngine"/> (the standard OilGas.Net chain).
/// Samples older than <see cref="MaxDataAge"/> relative to <see cref="Now"/> are treated as stale.
/// </summary>
public sealed class TagDatabaseProcessView : IProcessView
{
    private readonly Func<DateTime> _clock;

    /// <summary>Create a view.</summary>
    /// <param name="tags">Tag database holding the latest scanned values.</param>
    /// <param name="alarms">Alarm engine (null = no alarm lockout information; treated as no active alarms).</param>
    /// <param name="clock">Process clock (e.g. simulation time); defaults to <see cref="DateTime.UtcNow"/>.</param>
    /// <param name="maxDataAge">Maximum sample age before a value is considered stale (default 15 min).</param>
    public TagDatabaseProcessView(TagDatabase tags, AlarmEngine? alarms, Func<DateTime>? clock = null, TimeSpan? maxDataAge = null)
    {
        Tags = tags;
        Alarms = alarms;
        _clock = clock ?? (() => DateTime.UtcNow);
        MaxDataAge = maxDataAge ?? TimeSpan.FromMinutes(15);
    }

    /// <summary>Create a view over a <see cref="DemoOilfield"/> (simulation clock).</summary>
    public static TagDatabaseProcessView For(DemoOilfield field, TimeSpan? maxDataAge = null) =>
        new(field.Tags, field.Alarms, () => field.SimulationTime, maxDataAge);

    /// <summary>Underlying tag database.</summary>
    public TagDatabase Tags { get; }

    /// <summary>Underlying alarm engine.</summary>
    public AlarmEngine? Alarms { get; }

    /// <summary>Maximum sample age before a value is stale.</summary>
    public TimeSpan MaxDataAge { get; }

    /// <inheritdoc />
    public DateTime Now => _clock();

    /// <inheritdoc />
    public bool TryRead(string tag, out double value)
    {
        value = double.NaN;
        if (!Tags.TryGet(tag, out var t)) return false;
        var cur = t.Current;
        if (cur.Quality == Quality.Bad || !double.IsFinite(cur.Value) || cur.Timestamp == default) return false;
        if (Now - cur.Timestamp > MaxDataAge) return false;
        value = cur.Value;
        return true;
    }

    /// <inheritdoc />
    public IReadOnlyList<ActiveAlarmInfo> ActiveAlarms
    {
        get
        {
            if (Alarms is null) return [];
            var list = new List<ActiveAlarmInfo>();
            foreach (var a in Alarms.All) if (a.ConditionActive) list.Add(new ActiveAlarmInfo(a.TagName, a.Priority, a.Message));
            return list;
        }
    }
}

/// <summary>In-memory process view for tests and offline what-if evaluation.</summary>
public sealed class DictionaryProcessView : IProcessView
{
    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ActiveAlarmInfo> _alarms = [];

    /// <inheritdoc />
    public DateTime Now { get; set; } = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Set (or overwrite) a tag value; NaN marks it unavailable.</summary>
    public DictionaryProcessView Set(string tag, double value)
    {
        _values[tag] = value;
        return this;
    }

    /// <summary>Remove a tag (it becomes unavailable).</summary>
    public DictionaryProcessView Remove(string tag)
    {
        _values.Remove(tag);
        return this;
    }

    /// <summary>Add an active alarm.</summary>
    public DictionaryProcessView RaiseAlarm(string tag, AlarmPriority priority, string? message = null)
    {
        _alarms.Add(new ActiveAlarmInfo(tag, priority, message ?? $"{tag} alarm"));
        return this;
    }

    /// <summary>Clear all alarms.</summary>
    public DictionaryProcessView ClearAlarms()
    {
        _alarms.Clear();
        return this;
    }

    /// <inheritdoc />
    public bool TryRead(string tag, out double value) =>
        _values.TryGetValue(tag, out value) && double.IsFinite(value);

    /// <inheritdoc />
    public IReadOnlyList<ActiveAlarmInfo> ActiveAlarms => [.. _alarms];
}
