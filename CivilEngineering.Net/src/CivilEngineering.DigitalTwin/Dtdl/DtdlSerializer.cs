using System.Text.Json;
using System.Text.Json.Nodes;

namespace CivilEngineering.DigitalTwin.Dtdl;

/// <summary>
/// Reads and writes DTDL v3 interface JSON (<c>"@context": "dtmi:dtdl:context;3"</c>), the format accepted by
/// Azure Digital Twins <c>POST /models</c> and the DTDL parser. Uses <see cref="JsonNode"/> only (AOT/trim safe).
/// </summary>
public static class DtdlSerializer
{
    /// <summary>DTDL v3 context DTMI.</summary>
    public const string ContextV3 = "dtmi:dtdl:context;3";

    /// <summary>DTDL v2 context DTMI (accepted on import).</summary>
    public const string ContextV2 = "dtmi:dtdl:context;2";

    /// <summary>QuantitativeTypes extension context used for semantic types and units in DTDL v3.</summary>
    public const string QuantitativeTypesContext = "dtmi:dtdl:extension:quantitativeTypes;1";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Serialises interfaces as a JSON array (Azure Digital Twins model-upload body).</summary>
    public static string Serialize(IEnumerable<DtdlInterface> interfaces, bool indented = true)
    {
        var array = new JsonArray();
        foreach (var i in interfaces) array.Add((JsonNode)ToJson(i));
        return indented ? array.ToJsonString(Indented) : array.ToJsonString();
    }

    /// <summary>Serialises a single interface as a JSON object.</summary>
    public static string Serialize(DtdlInterface @interface, bool indented = true)
    {
        var node = ToJson(@interface);
        return indented ? node.ToJsonString(Indented) : node.ToJsonString();
    }

    /// <summary>Converts an interface to its DTDL JSON object.</summary>
    public static JsonObject ToJson(DtdlInterface i)
    {
        ArgumentNullException.ThrowIfNull(i);
        if (!Dtmi.IsValid(i.Id)) throw new FormatException($"Interface id '{i.Id}' is not a valid DTMI.");
        bool quantitative = false;
        foreach (var c in i.Contents) if (c.SemanticType is not null || c.Unit is not null) quantitative = true;

        var obj = new JsonObject
        {
            ["@context"] = quantitative ? new JsonArray(ContextV3, QuantitativeTypesContext) : ContextV3,
            ["@id"] = i.Id,
            ["@type"] = "Interface",
        };
        if (i.DisplayName is not null) obj["displayName"] = i.DisplayName;
        if (i.Description is not null) obj["description"] = i.Description;
        if (i.Extends.Count == 1) obj["extends"] = i.Extends[0];
        else if (i.Extends.Count > 1) obj["extends"] = ToArray(i.Extends);
        if (i.Contents.Count > 0)
        {
            var contents = new JsonArray();
            foreach (var c in i.Contents) contents.Add((JsonNode)ContentToJson(c));
            obj["contents"] = contents;
        }
        return obj;
    }

    private static JsonObject ContentToJson(DtdlContent c)
    {
        var o = new JsonObject
        {
            ["@type"] = c.SemanticType is null ? c.DtdlType : new JsonArray(c.DtdlType, c.SemanticType),
            ["name"] = c.Name,
        };
        switch (c)
        {
            case DtdlProperty p:
                o["schema"] = p.SchemaObject?.DeepClone() ?? p.Schema;
                if (p.Writable) o["writable"] = true;
                break;
            case DtdlTelemetry t:
                o["schema"] = t.SchemaObject?.DeepClone() ?? t.Schema;
                break;
            case DtdlComponent comp:
                o["schema"] = comp.Schema;
                break;
            case DtdlRelationship r:
                if (r.Target is not null) o["target"] = r.Target;
                if (r.MaxMultiplicity is { } m) o["maxMultiplicity"] = m;
                if (r.Properties.Count > 0)
                {
                    var props = new JsonArray();
                    foreach (var p in r.Properties) props.Add((JsonNode)ContentToJson(p));
                    o["properties"] = props;
                }
                break;
            case DtdlCommand cmd:
                if (cmd.Request is not null) o["request"] = cmd.Request.DeepClone();
                if (cmd.Response is not null) o["response"] = cmd.Response.DeepClone();
                break;
        }
        if (c.Unit is not null) o["unit"] = c.Unit;
        if (c.DisplayName is not null) o["displayName"] = c.DisplayName;
        if (c.Description is not null) o["description"] = c.Description;
        return o;
    }

    /// <summary>
    /// Parses DTDL JSON: either a single interface object or an array of interfaces. Accepts DTDL v2 and v3
    /// contexts. Localised <c>displayName</c>/<c>description</c> maps take the <c>en</c> entry (or the first).
    /// </summary>
    /// <exception cref="FormatException">The JSON is not a DTDL interface document.</exception>
    public static IReadOnlyList<DtdlInterface> Parse(string json)
    {
        var root = JsonNode.Parse(json) ?? throw new FormatException("Empty DTDL document.");
        var result = new List<DtdlInterface>();
        if (root is JsonArray arr)
            foreach (var n in arr) result.Add(ParseInterface(n as JsonObject ?? throw new FormatException("Array element is not an object.")));
        else if (root is JsonObject o)
            result.Add(ParseInterface(o));
        else
            throw new FormatException("DTDL document must be an object or an array.");
        return result;
    }

    private static DtdlInterface ParseInterface(JsonObject o)
    {
        CheckContext(o["@context"]);
        var types = Types(o["@type"]);
        if (!types.Contains("Interface")) throw new FormatException("Top-level element must have @type Interface.");
        var id = o["@id"]?.GetValue<string>() ?? throw new FormatException("Interface is missing @id.");
        if (!Dtmi.IsValid(id)) throw new FormatException($"'{id}' is not a valid DTMI.");

        var extends = new List<string>();
        switch (o["extends"])
        {
            case JsonValue v: extends.Add(v.GetValue<string>()); break;
            case JsonArray a: foreach (var e in a) if (e is JsonValue ev) extends.Add(ev.GetValue<string>()); break;
        }

        var contents = new List<DtdlContent>();
        if (o["contents"] is JsonArray ca)
            foreach (var c in ca)
                if (c is JsonObject co) contents.Add(ParseContent(co));

        return new DtdlInterface(id)
        {
            DisplayName = LocalisedString(o["displayName"]),
            Description = LocalisedString(o["description"]),
            Extends = extends,
            Contents = contents,
        };
    }

    private static DtdlContent ParseContent(JsonObject o)
    {
        var types = Types(o["@type"]);
        var name = o["name"]?.GetValue<string>() ?? throw new FormatException("Content element is missing name.");
        string? semantic = null;
        foreach (var t in types)
            if (t is not ("Property" or "Telemetry" or "Relationship" or "Component" or "Command")) { semantic = t; break; }
        var unit = o["unit"] is JsonValue uv ? uv.GetValue<string>() : null;
        var display = LocalisedString(o["displayName"]);
        var description = LocalisedString(o["description"]);
        var (schema, schemaObject) = Schema(o["schema"]);

        DtdlContent content;
        if (types.Contains("Property"))
            content = new DtdlProperty(name, schema) { Writable = o["writable"] is JsonValue w && w.GetValue<bool>(), SchemaObject = schemaObject };
        else if (types.Contains("Telemetry"))
            content = new DtdlTelemetry(name, schema) { SchemaObject = schemaObject };
        else if (types.Contains("Component"))
            content = new DtdlComponent(name, schema);
        else if (types.Contains("Relationship"))
        {
            var props = new List<DtdlProperty>();
            if (o["properties"] is JsonArray pa)
                foreach (var p in pa)
                    if (p is JsonObject po && ParseContent(po) is DtdlProperty dp) props.Add(dp);
            content = new DtdlRelationship(name)
            {
                Target = o["target"] is JsonValue tv ? tv.GetValue<string>() : null,
                MaxMultiplicity = o["maxMultiplicity"] is JsonValue mv ? mv.GetValue<int>() : null,
                Properties = props,
            };
        }
        else if (types.Contains("Command"))
            content = new DtdlCommand(name) { Request = o["request"]?.DeepClone(), Response = o["response"]?.DeepClone() };
        else
            throw new FormatException($"Content '{name}' has unsupported @type.");

        return content with { SemanticType = semantic, Unit = unit, DisplayName = display, Description = description };
    }

    private static (string Schema, JsonNode? SchemaObject) Schema(JsonNode? node) => node switch
    {
        null => ("double", null),
        JsonValue v => (v.GetValue<string>(), null),
        _ => (node["@type"] is JsonValue t ? t.GetValue<string>() : "Object", node.DeepClone()),
    };

    private static void CheckContext(JsonNode? ctx)
    {
        switch (ctx)
        {
            case JsonValue v when v.GetValue<string>() is ContextV3 or ContextV2: return;
            case JsonArray a:
                foreach (var e in a)
                    if (e is JsonValue ev && ev.GetValue<string>() is ContextV3 or ContextV2) return;
                break;
        }
        throw new FormatException("Missing or unsupported DTDL @context (expected dtmi:dtdl:context;3 or ;2).");
    }

    private static List<string> Types(JsonNode? node)
    {
        var list = new List<string>();
        if (node is JsonValue v) list.Add(v.GetValue<string>());
        else if (node is JsonArray a) foreach (var e in a) if (e is JsonValue ev) list.Add(ev.GetValue<string>());
        return list;
    }

    private static string? LocalisedString(JsonNode? node)
    {
        switch (node)
        {
            case JsonValue v: return v.GetValue<string>();
            case JsonObject o:
                if (o["en"] is JsonValue en) return en.GetValue<string>();
                foreach (var kv in o) if (kv.Value is JsonValue first) return first.GetValue<string>();
                return null;
            default: return null;
        }
    }

    private static JsonArray ToArray(IReadOnlyList<string> values)
    {
        var a = new JsonArray();
        foreach (var v in values) a.Add((JsonNode?)JsonValue.Create(v));
        return a;
    }
}
