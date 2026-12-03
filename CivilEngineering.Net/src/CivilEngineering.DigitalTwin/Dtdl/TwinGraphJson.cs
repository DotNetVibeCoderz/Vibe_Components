using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Model;

namespace CivilEngineering.DigitalTwin.Dtdl;

/// <summary>
/// Serialises twin graphs in the Azure Digital Twins instance JSON shape: twins carry <c>$dtId</c> and
/// <c>$metadata.$model</c> with properties inline and components as nested objects carrying an (empty)
/// <c>$metadata</c>; relationships carry <c>$relationshipId</c>, <c>$sourceId</c>, <c>$targetId</c> and
/// <c>$relationshipName</c>. Document layout: <c>{ "digitalTwins": [...], "relationships": [...] }</c>.
/// </summary>
public static class TwinGraphJson
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Serialises the graph.</summary>
    public static string Serialize(TwinGraph graph, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var twins = new JsonArray();
        foreach (var t in graph.Twins) twins.Add((JsonNode)TwinToJson(t));
        var rels = new JsonArray();
        foreach (var r in graph.Relationships)
        {
            var o = new JsonObject
            {
                ["$relationshipId"] = r.Id,
                ["$sourceId"] = r.SourceId,
                ["$targetId"] = r.TargetId,
                ["$relationshipName"] = r.Name,
            };
            foreach (var (k, v) in r.Properties) o[k] = v?.DeepClone();
            rels.Add((JsonNode)o);
        }
        var doc = new JsonObject { ["digitalTwins"] = twins, ["relationships"] = rels };
        return indented ? doc.ToJsonString(Indented) : doc.ToJsonString();
    }

    /// <summary>Converts one twin to Azure Digital Twins instance JSON.</summary>
    public static JsonObject TwinToJson(Twin t)
    {
        var o = new JsonObject
        {
            ["$dtId"] = t.Id,
            ["$metadata"] = new JsonObject { ["$model"] = t.ModelId },
        };
        foreach (var (k, v) in t.Properties) o[k] = v?.DeepClone();
        if (!t.Properties.ContainsKey("name") && t.DisplayName != t.Id) o["name"] = t.DisplayName;
        foreach (var (name, c) in t.Components)
        {
            var co = new JsonObject { ["$metadata"] = new JsonObject() };
            foreach (var (k, v) in c.Properties) co[k] = v?.DeepClone();
            o[name] = co;
        }
        return o;
    }

    /// <summary>
    /// Parses a graph document. Component schemas are not present in instance JSON, so component model ids
    /// are resolved through <paramref name="models"/> when supplied (falls back to <see cref="CenetModels.All"/>).
    /// </summary>
    public static TwinGraph Deserialize(string json, IReadOnlyList<DtdlInterface>? models = null)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("Twin graph JSON must be an object.");
        var lookup = new Dictionary<string, DtdlInterface>(StringComparer.Ordinal);
        foreach (var m in models ?? CenetModels.All) lookup[m.Id] = m;
        if (models is not null) foreach (var m in CenetModels.All) lookup.TryAdd(m.Id, m);

        var graph = new TwinGraph();
        if (root["digitalTwins"] is JsonArray twins)
            foreach (var n in twins)
                if (n is JsonObject o) graph.Add(TwinFromJson(o, lookup));
        if (root["relationships"] is JsonArray rels)
            foreach (var n in rels)
            {
                if (n is not JsonObject o) continue;
                var rel = new TwinRelationship(
                    Str(o, "$relationshipId"), Str(o, "$sourceId"), Str(o, "$targetId"), Str(o, "$relationshipName"));
                foreach (var (k, v) in o)
                    if (!k.StartsWith('$')) rel.Properties[k] = v?.DeepClone();
                graph.Add(rel);
            }
        return graph;
    }

    private static Twin TwinFromJson(JsonObject o, Dictionary<string, DtdlInterface> lookup)
    {
        var id = Str(o, "$dtId");
        var model = o["$metadata"]?["$model"]?.GetValue<string>() ?? throw new FormatException($"Twin '{id}' has no $metadata.$model.");
        var componentSchemas = ComponentSchemas(model, lookup);
        var twin = new Twin(id, model, KindOf(model));
        foreach (var (k, v) in o)
        {
            if (k.StartsWith('$')) continue;
            if (v is JsonObject co && co.ContainsKey("$metadata"))
            {
                var c = twin.AddComponent(k, componentSchemas.TryGetValue(k, out var schema) ? schema : CenetModels.Asset);
                foreach (var (ck, cv) in co)
                    if (!ck.StartsWith('$')) c.Properties[ck] = cv?.DeepClone();
            }
            else twin.Properties[k] = v?.DeepClone();
        }
        if (twin.GetString("name") is { } name) twin.DisplayName = name;
        twin.Location = new Vec3(twin.GetDouble("x") ?? 0, twin.GetDouble("y") ?? 0, twin.GetDouble("z") ?? 0);
        return twin;
    }

    private static Dictionary<string, string> ComponentSchemas(string model, Dictionary<string, DtdlInterface> lookup)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(model);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!seen.Add(id) || !lookup.TryGetValue(id, out var i)) continue;
            foreach (var c in i.Contents) if (c is DtdlComponent comp) result.TryAdd(comp.Name, comp.Schema);
            foreach (var e in i.Extends) stack.Push(e);
        }
        return result;
    }

    /// <summary>Infers a <see cref="TwinKind"/> from a CivilEngineering.Net model id.</summary>
    public static TwinKind KindOf(string modelId) => modelId switch
    {
        CenetModels.Bridge => TwinKind.Bridge,
        CenetModels.Building => TwinKind.Building,
        CenetModels.Road => TwinKind.Road,
        CenetModels.Tunnel => TwinKind.Tunnel,
        _ when modelId.StartsWith("dtmi:cenet:", StringComparison.Ordinal) && modelId.Count(c => c == ':') >= 3 => TwinKind.Element,
        _ => TwinKind.Generic,
    };

    private static string Str(JsonObject o, string key) =>
        o[key]?.GetValue<string>() ?? throw new FormatException($"Missing '{key}'.");
}
