using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CivilEngineering.DigitalTwin.Dtdl;

/// <summary>
/// A DTDL v3 Interface (<see href="https://github.com/Azure/opendigitaltwins-dtdl/blob/master/DTDL/v3/DTDL.v3.md#interface"/>).
/// Compatible with Azure Digital Twins model upload (<c>POST /models</c>).
/// </summary>
/// <param name="Id">The interface DTMI, e.g. <c>dtmi:cenet:Bridge;1</c>.</param>
public sealed record DtdlInterface(string Id)
{
    /// <summary>Display name.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Description.</summary>
    public string? Description { get; init; }

    /// <summary>DTMIs of the interfaces this one extends (max 2 levels deep per DTDL v3 limits; not enforced here).</summary>
    public IReadOnlyList<string> Extends { get; init; } = [];

    /// <summary>Properties, telemetry, relationships, components and commands.</summary>
    public IReadOnlyList<DtdlContent> Contents { get; init; } = [];

    /// <summary>Finds a content element by name.</summary>
    public DtdlContent? Find(string name)
    {
        foreach (var c in Contents) if (c.Name == name) return c;
        return null;
    }
}

/// <summary>Base type of interface contents. <see cref="SemanticType"/> / <see cref="Unit"/> map to the DTDL v3
/// QuantitativeTypes extension (<c>dtmi:dtdl:extension:quantitativeTypes;1</c>).</summary>
/// <param name="Name">Content name (letters, digits, underscore; starts with a letter).</param>
public abstract record DtdlContent(string Name)
{
    /// <summary>Display name.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Description.</summary>
    public string? Description { get; init; }

    /// <summary>Optional semantic type co-type, e.g. <c>Acceleration</c>, <c>Temperature</c>, <c>Length</c>.</summary>
    public string? SemanticType { get; init; }

    /// <summary>Optional unit name from the QuantitativeTypes extension, e.g. <c>metrePerSecondSquared</c>.</summary>
    public string? Unit { get; init; }

    /// <summary>The DTDL <c>@type</c> of this content (Property, Telemetry, ...).</summary>
    public abstract string DtdlType { get; }
}

/// <summary>A DTDL Property. <paramref name="Schema"/> is a primitive schema name (double, string, ...) or a DTMI;
/// complex inline schemas are kept verbatim in <see cref="SchemaObject"/>.</summary>
public sealed record DtdlProperty(string Name, string Schema = "double") : DtdlContent(Name)
{
    /// <summary>Whether the property is writable.</summary>
    public bool Writable { get; init; }

    /// <summary>Inline complex schema (Object, Enum, Map, Array) when <see cref="DtdlContent.Name"/>'s schema is not a string.</summary>
    public JsonNode? SchemaObject { get; init; }

    /// <inheritdoc />
    public override string DtdlType => "Property";
}

/// <summary>A DTDL Telemetry element.</summary>
public sealed record DtdlTelemetry(string Name, string Schema = "double") : DtdlContent(Name)
{
    /// <summary>Inline complex schema, when any.</summary>
    public JsonNode? SchemaObject { get; init; }

    /// <inheritdoc />
    public override string DtdlType => "Telemetry";
}

/// <summary>A DTDL Relationship.</summary>
public sealed record DtdlRelationship(string Name) : DtdlContent(Name)
{
    /// <summary>Target interface DTMI (null = any).</summary>
    public string? Target { get; init; }

    /// <summary>Maximum number of instances (null = unbounded).</summary>
    public int? MaxMultiplicity { get; init; }

    /// <summary>Relationship properties.</summary>
    public IReadOnlyList<DtdlProperty> Properties { get; init; } = [];

    /// <inheritdoc />
    public override string DtdlType => "Relationship";
}

/// <summary>A DTDL Component whose schema is another interface DTMI.</summary>
public sealed record DtdlComponent(string Name, string Schema) : DtdlContent(Name)
{
    /// <inheritdoc />
    public override string DtdlType => "Component";
}

/// <summary>A DTDL Command (request / response schemas kept verbatim).</summary>
public sealed record DtdlCommand(string Name) : DtdlContent(Name)
{
    /// <summary>Request payload definition.</summary>
    public JsonNode? Request { get; init; }

    /// <summary>Response payload definition.</summary>
    public JsonNode? Response { get; init; }

    /// <inheritdoc />
    public override string DtdlType => "Command";
}

/// <summary>Digital Twin Model Identifier helpers (DTDL v3 §"Digital Twin Model Identifier").</summary>
public static partial class Dtmi
{
    /// <summary>Returns true when <paramref name="value"/> is a syntactically valid DTMI.</summary>
    public static bool IsValid(string? value) => value is not null && value.Length <= 4096 && Pattern().IsMatch(value);

    /// <summary>Builds <c>dtmi:{segments...};{version}</c>.</summary>
    public static string Create(int version, params string[] segments)
    {
        var id = $"dtmi:{string.Join(':', segments)};{version}";
        if (!IsValid(id)) throw new ArgumentException($"'{id}' is not a valid DTMI.");
        return id;
    }

    [GeneratedRegex(@"^dtmi:[A-Za-z](?:[A-Za-z0-9_]*[A-Za-z0-9])?(?::[A-Za-z](?:[A-Za-z0-9_]*[A-Za-z0-9])?)*(?:;[1-9][0-9]{0,8}(?:\.[1-9][0-9]{0,5})?)?$")]
    private static partial Regex Pattern();
}
