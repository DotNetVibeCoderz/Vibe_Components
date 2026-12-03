using System.Globalization;
using System.Text.Json;
using CivilEngineering.AI.Tools;

namespace CivilEngineering.Agents.Tools;

/// <summary>An invalid tool argument. The message is written for the model (or person) that made the call.</summary>
public sealed class ToolInputException(string message) : ArgumentException(message);

/// <summary>
/// Creates <see cref="Tool"/>s whose arguments are validated against their own JSON Schema before the handler runs,
/// so every engineering tool reports all missing, misspelled, mistyped or out-of-range arguments in one clear message.
/// </summary>
public static class EngineeringTool
{
    /// <summary>Creates a validated tool.</summary>
    /// <param name="name">Tool name.</param>
    /// <param name="description">Description read by the model.</param>
    /// <param name="parameters">Parameter schema.</param>
    /// <param name="handler">Implementation; returns compact JSON or Markdown.</param>
    public static Tool Create(string name, string description, ObjectSchemaBuilder parameters, Func<JsonElement, string> handler)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(handler);
        var schema = parameters.Build();
        return Tool.Create(name, description, schema, (args, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var problems = Validate(schema, args);
            if (problems.Count > 0) throw new ToolInputException($"Invalid arguments for {name}: {string.Join(" ", problems)}");
            return ValueTask.FromResult(handler(args));
        });
    }

    /// <summary>Validates an argument object against the JSON Schema subset produced by <see cref="JsonSchema"/>. Returns one sentence per problem.</summary>
    public static IReadOnlyList<string> Validate(JsonElement schema, JsonElement args)
    {
        var problems = new List<string>();
        CheckValue(schema, args, "arguments", problems);
        return problems;
    }

    private static void CheckValue(JsonElement schema, JsonElement value, string path, List<string> problems)
    {
        var type = schema.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        switch (type)
        {
            case "object":
                if (value.ValueKind != JsonValueKind.Object) { problems.Add($"'{path}' must be an object."); return; }
                CheckObject(schema, value, path == "arguments" ? "" : path + ".", problems);
                break;
            case "array":
                if (value.ValueKind != JsonValueKind.Array) { problems.Add($"'{path}' must be an array."); return; }
                int n = value.GetArrayLength();
                if (schema.TryGetProperty("minItems", out var mi) && n < mi.GetInt32()) problems.Add($"'{path}' needs at least {mi.GetInt32()} items (got {n}).");
                if (schema.TryGetProperty("maxItems", out var ma) && n > ma.GetInt32()) problems.Add($"'{path}' allows at most {ma.GetInt32()} items (got {n}).");
                if (schema.TryGetProperty("items", out var items))
                {
                    int i = 0;
                    foreach (var item in value.EnumerateArray()) CheckValue(items, item, $"{path}[{i++}]", problems);
                }
                break;
            case "number" or "integer":
                double number;
                if (value.ValueKind == JsonValueKind.Number) number = value.GetDouble();
                // Some models send numbers as strings; arrays are read strictly, so only scalars may do that.
                else if (value.ValueKind != JsonValueKind.String || path.EndsWith(']')
                    || !double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                {
                    problems.Add($"'{path}' must be a {type} (got {Describe(value)}).");
                    return;
                }
                if (!double.IsFinite(number)) { problems.Add($"'{path}' must be finite."); return; }
                if (type == "integer" && number != Math.Floor(number)) problems.Add($"'{path}' must be a whole number.");
                if (schema.TryGetProperty("minimum", out var min) && number < min.GetDouble()) problems.Add($"'{path}' must be at least {Text(min.GetDouble())} (got {Text(number)}).");
                if (schema.TryGetProperty("maximum", out var max) && number > max.GetDouble()) problems.Add($"'{path}' must be at most {Text(max.GetDouble())} (got {Text(number)}).");
                break;
            case "boolean":
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) problems.Add($"'{path}' must be true or false.");
                break;
            case "string":
                if (value.ValueKind != JsonValueKind.String) { problems.Add($"'{path}' must be a string (got {Describe(value)})."); return; }
                if (schema.TryGetProperty("enum", out var en))
                {
                    var allowed = en.EnumerateArray().Select(e => e.GetString()!).ToArray();
                    if (!allowed.Contains(value.GetString(), StringComparer.Ordinal))
                        problems.Add($"'{path}' must be one of {string.Join(", ", allowed)} (got '{value.GetString()}').");
                }
                break;
        }
    }

    private static void CheckObject(JsonElement schema, JsonElement value, string prefix, List<string> problems)
    {
        var properties = schema.TryGetProperty("properties", out var p) ? p : default;
        if (schema.TryGetProperty("required", out var required))
            foreach (var r in required.EnumerateArray())
                if (!value.TryGetProperty(r.GetString()!, out _))
                {
                    var unit = properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(r.GetString()!, out var ps) && ps.TryGetProperty("description", out var d) ? $" ({d.GetString()})" : "";
                    problems.Add($"Missing required '{prefix}{r.GetString()}'{unit}.");
                }
        if (properties.ValueKind != JsonValueKind.Object) return;
        bool open = schema.TryGetProperty("additionalProperties", out var ap) && ap.ValueKind == JsonValueKind.True;
        foreach (var kv in value.EnumerateObject())
        {
            if (properties.TryGetProperty(kv.Name, out var ps)) CheckValue(ps, kv.Value, prefix + kv.Name, problems);
            else if (!open) problems.Add($"Unknown argument '{prefix}{kv.Name}'. Known: {string.Join(", ", properties.EnumerateObject().Select(x => x.Name))}.");
        }
    }

    private static string Describe(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => $"'{v.GetString()}'",
        JsonValueKind.Null => "null",
        JsonValueKind.Array => "an array",
        JsonValueKind.Object => "an object",
        _ => v.GetRawText(),
    };

    private static string Text(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
}

/// <summary>Argument readers on top of <see cref="ToolArguments"/> for strictly positive and optional values.</summary>
internal static class ToolInput
{
    public static double Positive(this JsonElement args, string name)
    {
        double v = args.GetRequiredDouble(name);
        return v > 0 ? v : throw new ToolInputException($"'{name}' must be greater than 0.");
    }

    public static double Positive(this JsonElement args, string name, double fallback)
    {
        double v = args.GetDouble(name, fallback);
        return v > 0 ? v : throw new ToolInputException($"'{name}' must be greater than 0.");
    }

    public static bool Has(this JsonElement args, string name) => args.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    public static double? Optional(this JsonElement args, string name) => args.Has(name) ? args.GetRequiredDouble(name) : null;
}
