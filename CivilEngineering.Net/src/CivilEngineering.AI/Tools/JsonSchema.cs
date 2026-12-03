using System.Text.Json;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Tools;

/// <summary>
/// Small fluent builder for the JSON Schema subset all providers accept for tool parameters
/// (JSON Schema 2020-12 <c>type</c>, <c>properties</c>, <c>required</c>, <c>enum</c>, <c>items</c>, numeric bounds).
/// No reflection, so it is AOT and trimming safe.
/// </summary>
/// <example>
/// <code>
/// var schema = JsonSchema.Object()
///     .Number("span_m", "Simply supported span in metres", minimum: 0)
///     .Number("load_kn_per_m", "Uniform load in kN/m")
///     .String("material", "Beam material", enumValues: ["steel", "concrete", "timber"], required: false)
///     .Build();
/// </code>
/// </example>
public static class JsonSchema
{
    /// <summary>Starts an object schema.</summary>
    public static ObjectSchemaBuilder Object(string? description = null) => new(description);

    /// <summary>Parses a hand-written schema.</summary>
    public static JsonElement Parse(string json) => JsonText.Parse(json);

    /// <summary>An object schema with no parameters.</summary>
    public static JsonElement Empty() => Object().Build();
}

/// <summary>Fluent builder for an object schema. See <see cref="JsonSchema"/>.</summary>
public sealed class ObjectSchemaBuilder
{
    private readonly string? _description;
    private readonly List<(string Name, Action<Utf8JsonWriter> Write, bool Required)> _properties = [];
    private bool _additionalProperties;

    internal ObjectSchemaBuilder(string? description) => _description = description;

    /// <summary>Adds a string property.</summary>
    public ObjectSchemaBuilder String(string name, string? description = null, bool required = true, IReadOnlyList<string>? enumValues = null, string? format = null) =>
        Add(name, required, w =>
        {
            w.WriteString("type", "string");
            WriteDescription(w, description);
            if (format is not null) w.WriteString("format", format);
            if (enumValues is { Count: > 0 })
            {
                w.WriteStartArray("enum");
                foreach (var v in enumValues) w.WriteStringValue(v);
                w.WriteEndArray();
            }
        });

    /// <summary>Adds a number property with optional inclusive bounds.</summary>
    public ObjectSchemaBuilder Number(string name, string? description = null, bool required = true, double? minimum = null, double? maximum = null) =>
        Add(name, required, w =>
        {
            w.WriteString("type", "number");
            WriteDescription(w, description);
            if (minimum is { } min) w.WriteNumber("minimum", min);
            if (maximum is { } max) w.WriteNumber("maximum", max);
        });

    /// <summary>Adds an integer property with optional inclusive bounds.</summary>
    public ObjectSchemaBuilder Integer(string name, string? description = null, bool required = true, long? minimum = null, long? maximum = null) =>
        Add(name, required, w =>
        {
            w.WriteString("type", "integer");
            WriteDescription(w, description);
            if (minimum is { } min) w.WriteNumber("minimum", min);
            if (maximum is { } max) w.WriteNumber("maximum", max);
        });

    /// <summary>Adds a boolean property.</summary>
    public ObjectSchemaBuilder Boolean(string name, string? description = null, bool required = true) =>
        Add(name, required, w =>
        {
            w.WriteString("type", "boolean");
            WriteDescription(w, description);
        });

    /// <summary>Adds an array property whose items are of a primitive JSON type (<c>string</c>, <c>number</c>, <c>integer</c>, <c>boolean</c>).</summary>
    public ObjectSchemaBuilder Array(string name, string itemType, string? description = null, bool required = true, int? minItems = null, int? maxItems = null) =>
        Add(name, required, w =>
        {
            w.WriteString("type", "array");
            WriteDescription(w, description);
            w.WriteStartObject("items");
            w.WriteString("type", itemType);
            w.WriteEndObject();
            if (minItems is { } mi) w.WriteNumber("minItems", mi);
            if (maxItems is { } ma) w.WriteNumber("maxItems", ma);
        });

    /// <summary>Adds an array property whose items are objects described by <paramref name="items"/>.</summary>
    public ObjectSchemaBuilder ArrayOfObjects(string name, ObjectSchemaBuilder items, string? description = null, bool required = true) =>
        Add(name, required, w =>
        {
            w.WriteString("type", "array");
            WriteDescription(w, description);
            w.WritePropertyName("items");
            items.WriteTo(w);
        });

    /// <summary>Adds a nested object property.</summary>
    public ObjectSchemaBuilder Object(string name, ObjectSchemaBuilder nested, bool required = true) =>
        Add(name, required, null, nested);

    /// <summary>Adds a property from a raw schema element.</summary>
    public ObjectSchemaBuilder Property(string name, JsonElement schema, bool required = true) =>
        Add(name, required, null, null, schema);

    /// <summary>Allows properties not listed (default false, which strict tool modes require).</summary>
    public ObjectSchemaBuilder AllowAdditionalProperties(bool allow = true)
    {
        _additionalProperties = allow;
        return this;
    }

    /// <summary>Builds the schema as a detached <see cref="JsonElement"/>.</summary>
    public JsonElement Build() => JsonText.Build(WriteTo);

    /// <summary>Builds the schema as JSON text.</summary>
    public string ToJson() => JsonText.BuildString(WriteTo);

    /// <summary>Writes the schema object to <paramref name="w"/>.</summary>
    public void WriteTo(Utf8JsonWriter w)
    {
        ArgumentNullException.ThrowIfNull(w);
        w.WriteStartObject();
        w.WriteString("type", "object");
        WriteDescription(w, _description);
        w.WriteStartObject("properties");
        foreach (var p in _properties)
        {
            w.WritePropertyName(p.Name);
            p.Write(w);
        }
        w.WriteEndObject();
        w.WriteStartArray("required");
        foreach (var p in _properties)
            if (p.Required) w.WriteStringValue(p.Name);
        w.WriteEndArray();
        w.WriteBoolean("additionalProperties", _additionalProperties);
        w.WriteEndObject();
    }

    private ObjectSchemaBuilder Add(string name, bool required, Action<Utf8JsonWriter>? body, ObjectSchemaBuilder? nested = null, JsonElement? raw = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        foreach (var p in _properties)
            if (p.Name == name) throw new ArgumentException($"Property '{name}' is already defined.", nameof(name));
        Action<Utf8JsonWriter> write = nested is not null
            ? nested.WriteTo
            : raw is { } r
                ? r.WriteTo
                : w => { w.WriteStartObject(); body!(w); w.WriteEndObject(); };
        _properties.Add((name, write, required));
        return this;
    }

    private static void WriteDescription(Utf8JsonWriter w, string? description)
    {
        if (!string.IsNullOrEmpty(description)) w.WriteString("description", description);
    }
}
