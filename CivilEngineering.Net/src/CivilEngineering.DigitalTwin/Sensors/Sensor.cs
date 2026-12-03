using CivilEngineering.Core.Mathematics;
using CivilEngineering.Core.Units;

namespace CivilEngineering.DigitalTwin.Sensors;

/// <summary>Measurand of a structural / environmental monitoring sensor.</summary>
public enum SensorType
{
    /// <summary>Strain gauge (vibrating-wire, foil or FBG); default unit microstrain.</summary>
    Strain,
    /// <summary>Accelerometer; default unit m/s².</summary>
    Accelerometer,
    /// <summary>Displacement transducer (LVDT, laser, GNSS); default unit m.</summary>
    Displacement,
    /// <summary>Tilt meter / inclinometer; default unit rad.</summary>
    Tilt,
    /// <summary>Temperature sensor; default unit °C.</summary>
    Temperature,
    /// <summary>Crack meter; default unit m.</summary>
    CrackWidth,
    /// <summary>Water level (piezometer, radar gauge); default unit m.</summary>
    WaterLevel,
    /// <summary>Vibration velocity (geophone, PPV monitor); default unit m/s.</summary>
    Vibration,
}

/// <summary>Where a sensor is attached in the twin graph.</summary>
/// <param name="TwinId">The twin the sensor monitors.</param>
/// <param name="Component">Optional component name on that twin.</param>
public readonly record struct SensorAttachment(string TwinId, string? Component = null);

/// <summary>
/// Sensor metadata. Values are stored in <see cref="Unit"/>; <see cref="ToSi"/> converts to SI using the
/// CivilEngineering.Core unit system where the symbol is known (microstrain is treated as 1e-6 strain).
/// </summary>
/// <param name="Id">Unique sensor id; also used as the variable name in expression rules (e.g. <c>strain_01</c>).</param>
/// <param name="Type">Measurand.</param>
/// <param name="Unit">Unit symbol of reported values.</param>
/// <param name="SamplingRateHz">Nominal sampling rate in Hz.</param>
/// <param name="Location">Position in project coordinates (m).</param>
/// <param name="Attachment">Twin / component the sensor is attached to.</param>
public sealed record Sensor(string Id, SensorType Type, string Unit, double SamplingRateHz, Vec3 Location, SensorAttachment Attachment)
{
    /// <summary>Optional free-text description.</summary>
    public string? Description { get; init; }

    /// <summary>Optional measurement axis (unit vector) for directional sensors.</summary>
    public Vec3? Axis { get; init; }

    /// <summary>Creates a sensor with the default unit for its type.</summary>
    public static Sensor Create(string id, SensorType type, string twinId, Vec3 location, double samplingRateHz = 1.0, string? component = null) =>
        new(id, type, DefaultUnit(type), samplingRateHz, location, new SensorAttachment(twinId, component));

    /// <summary>Default unit symbol for a sensor type.</summary>
    public static string DefaultUnit(SensorType type) => type switch
    {
        SensorType.Strain => "µε",
        SensorType.Accelerometer => "m/s2",
        SensorType.Displacement => "m",
        SensorType.Tilt => "rad",
        SensorType.Temperature => "degC",
        SensorType.CrackWidth => "m",
        SensorType.WaterLevel => "m",
        SensorType.Vibration => "m/s",
        _ => "",
    };

    /// <summary>MQTT topic convention used by the runtime: <c>cenet/{twinId}/{sensorId}</c>.</summary>
    public string Topic => $"cenet/{Attachment.TwinId}/{Id}";

    /// <summary>Converts a reported value to SI (strain: dimensionless; others via <see cref="Core.Units.Unit"/>).</summary>
    public double ToSi(double value)
    {
        if (Unit is "µε" or "ue" or "microstrain") return value * 1e-6;
        return Core.Units.Unit.TryParse(Unit, out var u) && u is not null ? u.ToSi(value) : value;
    }
}

/// <summary>A single sensor sample.</summary>
/// <param name="SensorId">Sensor id.</param>
/// <param name="Timestamp">Sample time (UTC recommended).</param>
/// <param name="Value">Value in the sensor's unit.</param>
public readonly record struct SensorReading(string SensorId, DateTimeOffset Timestamp, double Value);

/// <summary>A thread-safe registry of sensors indexed by id and by attached twin.</summary>
public sealed class SensorRegistry
{
    private readonly Dictionary<string, Sensor> _sensors = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>Number of registered sensors.</summary>
    public int Count { get { lock (_gate) return _sensors.Count; } }

    /// <summary>Registers (or replaces) a sensor.</summary>
    public Sensor Register(Sensor sensor)
    {
        ArgumentNullException.ThrowIfNull(sensor);
        lock (_gate) _sensors[sensor.Id] = sensor;
        return sensor;
    }

    /// <summary>Removes a sensor.</summary>
    public bool Remove(string id) { lock (_gate) return _sensors.Remove(id); }

    /// <summary>Tries to find a sensor.</summary>
    public bool TryGet(string id, out Sensor sensor) { lock (_gate) return _sensors.TryGetValue(id, out sensor!); }

    /// <summary>Snapshot of all sensors.</summary>
    public IReadOnlyList<Sensor> All() { lock (_gate) return [.. _sensors.Values]; }

    /// <summary>Sensors attached to a twin (any component).</summary>
    public IReadOnlyList<Sensor> ForTwin(string twinId)
    {
        var result = new List<Sensor>();
        lock (_gate)
            foreach (var s in _sensors.Values)
                if (s.Attachment.TwinId == twinId) result.Add(s);
        return result;
    }

    /// <summary>Sensors of a type.</summary>
    public IReadOnlyList<Sensor> OfType(SensorType type)
    {
        var result = new List<Sensor>();
        lock (_gate)
            foreach (var s in _sensors.Values)
                if (s.Type == type) result.Add(s);
        return result;
    }

    /// <summary>The <paramref name="k"/> sensors nearest to a point (uses a k-d tree from CivilEngineering.Geometry).</summary>
    public IReadOnlyList<Sensor> Nearest(Vec3 point, int k)
    {
        Sensor[] all;
        lock (_gate) all = [.. _sensors.Values];
        if (all.Length == 0 || k <= 0) return [];
        var pts = new Vec3[all.Length];
        for (int i = 0; i < all.Length; i++) pts[i] = all[i].Location;
        var tree = new Geometry.Spatial.KdTree3(pts);
        var hits = tree.KNearest(point, Math.Min(k, all.Length));
        var result = new List<Sensor>(hits.Count);
        foreach (var (index, _) in hits) result.Add(all[index]);
        return result;
    }
}
