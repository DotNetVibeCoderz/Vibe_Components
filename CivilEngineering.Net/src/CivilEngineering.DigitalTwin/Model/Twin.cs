using System.Text.Json.Nodes;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.DigitalTwin.Model;

/// <summary>The kind of physical asset (or asset part) a twin represents.</summary>
public enum TwinKind
{
    /// <summary>A generic twin with no specific asset semantics.</summary>
    Generic,
    /// <summary>A building asset.</summary>
    Building,
    /// <summary>A bridge asset.</summary>
    Bridge,
    /// <summary>A road asset (corridor, pavement sections, drainage).</summary>
    Road,
    /// <summary>A tunnel asset (lining rings, portals, ventilation).</summary>
    Tunnel,
    /// <summary>A structural or functional part of a larger asset (span, pier, storey, segment ...).</summary>
    Element,
}

/// <summary>
/// A named component of a twin. Mirrors a DTDL v3 <c>Component</c>: a nested set of property values
/// whose schema is another interface (<see href="https://github.com/Azure/opendigitaltwins-dtdl/blob/master/DTDL/v3/DTDL.v3.md#component"/>).
/// </summary>
public sealed class TwinComponent
{
    /// <summary>Creates a component.</summary>
    /// <param name="name">Component name, unique within its twin (DTDL name rules: letters, digits, underscore).</param>
    /// <param name="modelId">The DTMI of the interface describing the component.</param>
    public TwinComponent(string name, string modelId)
    {
        TwinGraph.ValidateName(name);
        Name = name;
        ModelId = modelId;
    }

    /// <summary>Component name.</summary>
    public string Name { get; }

    /// <summary>DTMI of the component schema.</summary>
    public string ModelId { get; }

    /// <summary>Property values (JSON so they round-trip through DTDL / Azure Digital Twins unchanged).</summary>
    public Dictionary<string, JsonNode?> Properties { get; } = new(StringComparer.Ordinal);

    /// <summary>Sets a numeric property.</summary>
    public TwinComponent Set(string name, double value) { Properties[name] = JsonValue.Create(value); return this; }

    /// <summary>Sets a string property.</summary>
    public TwinComponent Set(string name, string value) { Properties[name] = JsonValue.Create(value); return this; }

    /// <summary>Reads a numeric property, or <c>null</c> when absent or not numeric.</summary>
    public double? GetDouble(string name) => Twin.ReadDouble(Properties, name);
}

/// <summary>
/// A digital twin instance: identity, model (DTMI), properties, components and position.
/// The instance shape follows the Azure Digital Twins twin JSON (<c>$dtId</c>, <c>$metadata.$model</c>).
/// Relationships live in the owning <see cref="TwinGraph"/>.
/// </summary>
public sealed class Twin
{
    /// <summary>Creates a twin.</summary>
    /// <param name="id">Unique twin id (<c>$dtId</c>).</param>
    /// <param name="modelId">DTMI of the interface that describes the twin, e.g. <c>dtmi:cenet:Bridge;1</c>.</param>
    /// <param name="kind">Asset kind.</param>
    /// <param name="name">Optional display name (defaults to the id).</param>
    public Twin(string id, string modelId, TwinKind kind = TwinKind.Generic, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        Id = id;
        ModelId = modelId;
        Kind = kind;
        DisplayName = name ?? id;
    }

    /// <summary>Unique id of the twin.</summary>
    public string Id { get; }

    /// <summary>DTMI of the model the twin conforms to.</summary>
    public string ModelId { get; }

    /// <summary>Kind of asset.</summary>
    public TwinKind Kind { get; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; set; }

    /// <summary>Reference position of the twin in the project coordinate system (metres).</summary>
    public Vec3 Location { get; set; }

    /// <summary>Writable property values.</summary>
    public Dictionary<string, JsonNode?> Properties { get; } = new(StringComparer.Ordinal);

    /// <summary>Components by name.</summary>
    public Dictionary<string, TwinComponent> Components { get; } = new(StringComparer.Ordinal);

    /// <summary>Latest telemetry value per sensor id, maintained by the runtime (not persisted by DTDL).</summary>
    public Dictionary<string, TelemetryValue> LatestTelemetry { get; } = new(StringComparer.Ordinal);

    /// <summary>Sets a numeric property and returns the twin for chaining.</summary>
    public Twin Set(string name, double value) { Properties[name] = JsonValue.Create(value); return this; }

    /// <summary>Sets a string property and returns the twin for chaining.</summary>
    public Twin Set(string name, string value) { Properties[name] = JsonValue.Create(value); return this; }

    /// <summary>Sets a boolean property and returns the twin for chaining.</summary>
    public Twin Set(string name, bool value) { Properties[name] = JsonValue.Create(value); return this; }

    /// <summary>Reads a numeric property, or <c>null</c>.</summary>
    public double? GetDouble(string name) => ReadDouble(Properties, name);

    /// <summary>Reads a string property, or <c>null</c>.</summary>
    public string? GetString(string name) =>
        Properties.TryGetValue(name, out var n) && n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Adds (or replaces) a component and returns it.</summary>
    public TwinComponent AddComponent(string name, string modelId)
    {
        var c = new TwinComponent(name, modelId);
        Components[name] = c;
        return c;
    }

    /// <inheritdoc />
    public override string ToString() => $"{Id} ({ModelId})";

    internal static double? ReadDouble(Dictionary<string, JsonNode?> props, string name)
    {
        if (!props.TryGetValue(name, out var n) || n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l)) return l;
        return null;
    }
}

/// <summary>A timestamped telemetry value as cached on a twin.</summary>
/// <param name="Timestamp">Sample time (UTC).</param>
/// <param name="Value">Value in the sensor's unit.</param>
public readonly record struct TelemetryValue(DateTimeOffset Timestamp, double Value);

/// <summary>
/// A directed, named relationship between two twins (DTDL v3 <c>Relationship</c>, Azure Digital Twins
/// relationship JSON: <c>$relationshipId</c>, <c>$sourceId</c>, <c>$targetId</c>, <c>$relationshipName</c>).
/// </summary>
/// <param name="Id">Unique relationship id.</param>
/// <param name="SourceId">Source twin id.</param>
/// <param name="TargetId">Target twin id.</param>
/// <param name="Name">Relationship name, e.g. <c>hasPart</c>, <c>supports</c>, <c>monitors</c>.</param>
public sealed record TwinRelationship(string Id, string SourceId, string TargetId, string Name)
{
    /// <summary>Optional relationship properties.</summary>
    public Dictionary<string, JsonNode?> Properties { get; init; } = new(StringComparer.Ordinal);
}
