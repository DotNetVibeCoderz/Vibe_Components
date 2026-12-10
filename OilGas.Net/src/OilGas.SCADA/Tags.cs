using System.Collections.Concurrent;
using OilGas.Core.Data;

namespace OilGas.SCADA;

/// <summary>Native data type of a field value as stored in the device.</summary>
public enum TagDataType : byte { Bool, Int16, UInt16, Int32, UInt32, Float32, Float64, String }

/// <summary>A value read from (or written to) a driver address or a tag.</summary>
/// <param name="Tag">Tag name (or raw driver address when produced by a driver).</param>
/// <param name="Value">Numeric value (booleans are 0/1).</param>
/// <param name="Timestamp">Source timestamp (UTC).</param>
/// <param name="Quality">OPC-style quality.</param>
public readonly record struct TagValue(string Tag, double Value, DateTime Timestamp, Quality Quality = Quality.Good);

/// <summary>Linear raw → engineering-unit scaling (e.g. 4-20 mA counts 0..32000 → 0..3000 psi).</summary>
public sealed record LinearScaling(double RawLow, double RawHigh, double EuLow, double EuHigh, bool Clamp = false)
{
    /// <summary>Convert a raw device value to engineering units.</summary>
    public double ToEu(double raw)
    {
        double eu = EuLow + (raw - RawLow) * (EuHigh - EuLow) / (RawHigh - RawLow);
        return Clamp ? Math.Clamp(eu, Math.Min(EuLow, EuHigh), Math.Max(EuLow, EuHigh)) : eu;
    }

    /// <summary>Convert an engineering value back to the raw device value.</summary>
    public double ToRaw(double eu) => RawLow + (eu - EuLow) * (RawHigh - RawLow) / (EuHigh - EuLow);
}

/// <summary>Analog alarm limits (null = limit disabled) with hysteresis deadband.</summary>
public sealed record AlarmLimits
{
    public double? LoLo { get; init; }
    public double? Lo { get; init; }
    public double? Hi { get; init; }
    public double? HiHi { get; init; }
    /// <summary>Alarm hysteresis in EU: an alarm returns to normal only once the value is this far inside the limit.</summary>
    public double Deadband { get; init; }
    public AlarmPriority LoLoPriority { get; init; } = AlarmPriority.High;
    public AlarmPriority LoPriority { get; init; } = AlarmPriority.Medium;
    public AlarmPriority HiPriority { get; init; } = AlarmPriority.Medium;
    public AlarmPriority HiHiPriority { get; init; } = AlarmPriority.High;
}

/// <summary>Definition and live state of a SCADA point.</summary>
public sealed class Tag
{
    private readonly object _gate = new();
    private TagValue _current;
    private double _lastReported = double.NaN;

    /// <param name="name">Unique tag name, e.g. <c>WELL-01.WHP</c>.</param>
    /// <param name="address">Driver-specific address, e.g. <c>hr:100:f32</c> or an OPC UA NodeId.</param>
    /// <param name="driver">Name of the driver that serves this tag.</param>
    public Tag(string name, string address, string driver = "", TagDataType dataType = TagDataType.Float64, string unit = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Address = address;
        DriverName = driver;
        DataType = dataType;
        Unit = unit;
        _current = new TagValue(name, double.NaN, default, Quality.Bad);
    }

    public string Name { get; }
    public string Address { get; }
    public string DriverName { get; init; }
    public TagDataType DataType { get; init; }
    public string Unit { get; init; }
    public string Description { get; init; } = "";
    /// <summary>Optional raw→EU scaling applied by the scanner.</summary>
    public LinearScaling? Scaling { get; init; }
    /// <summary>Reporting (exception) deadband in EU; changes smaller than this are not propagated to subscribers.</summary>
    public double Deadband { get; init; }
    public AlarmLimits? Limits { get; init; }
    /// <summary>Scan period for this tag (scanner groups tags with the same driver and rate).</summary>
    public TimeSpan ScanRate { get; init; } = TimeSpan.FromSeconds(1);
    public bool Writable { get; init; }
    /// <summary>Optional engineering range used by HMIs (gauges/trends).</summary>
    public double? RangeLow { get; init; }
    public double? RangeHigh { get; init; }

    /// <summary>Latest value (always updated regardless of deadband).</summary>
    public TagValue Current { get { lock (_gate) return _current; } }

    /// <summary>Update the live value. Returns true when the change exceeds the deadband (or quality changed) and should be reported.</summary>
    public bool Update(double euValue, DateTime timestamp, Quality quality = Quality.Good)
    {
        lock (_gate)
        {
            var prevQuality = _current.Quality;
            _current = new TagValue(Name, euValue, timestamp, quality);
            bool report = double.IsNaN(_lastReported) || quality != prevQuality || Math.Abs(euValue - _lastReported) > Deadband
                          || (Deadband == 0 && euValue != _lastReported);
            if (report) _lastReported = euValue;
            return report;
        }
    }

    public override string ToString() => $"{Name} = {Current.Value} {Unit}";
}

/// <summary>Thread-safe registry of tags with change notification.</summary>
public sealed class TagDatabase
{
    private readonly ConcurrentDictionary<string, Tag> _tags = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised when a tag value passes its reporting deadband.</summary>
    public event Action<Tag, TagValue>? ValueChanged;

    public int Count => _tags.Count;

    public Tag Add(Tag tag)
    {
        if (!_tags.TryAdd(tag.Name, tag)) throw new ArgumentException($"Tag '{tag.Name}' already exists.", nameof(tag));
        return tag;
    }

    public void AddRange(IEnumerable<Tag> tags)
    {
        foreach (var t in tags) Add(t);
    }

    public bool Remove(string name) => _tags.TryRemove(name, out _);

    public Tag Get(string name) => _tags.TryGetValue(name, out var t) ? t : throw new KeyNotFoundException($"Tag '{name}' not found.");

    public bool TryGet(string name, out Tag tag) => _tags.TryGetValue(name, out tag!);

    public bool Contains(string name) => _tags.ContainsKey(name);

    /// <summary>All tags ordered by name.</summary>
    public IReadOnlyList<Tag> All
    {
        get
        {
            var list = new List<Tag>(_tags.Values);
            list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return list;
        }
    }

    /// <summary>Update a tag value; returns true and raises <see cref="ValueChanged"/> if the change passes the deadband.</summary>
    public bool UpdateValue(string name, double value, DateTime timestamp, Quality quality = Quality.Good)
    {
        var tag = Get(name);
        if (!tag.Update(value, timestamp, quality)) return false;
        ValueChanged?.Invoke(tag, tag.Current);
        return true;
    }

    /// <summary>Snapshot of all current values keyed by tag name.</summary>
    public Dictionary<string, TagValue> Snapshot()
    {
        var d = new Dictionary<string, TagValue>(_tags.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _tags) d[kv.Key] = kv.Value.Current;
        return d;
    }
}
