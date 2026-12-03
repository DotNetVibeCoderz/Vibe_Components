using System.Collections;
using System.Globalization;
using System.Text.Json;

namespace CivilEngineering.Visualization.Scenes;

/// <summary>Writes scene metadata values (primitives, dictionaries, sequences) as JSON.</summary>
internal static class MetadataJson
{
    public static void WriteObject(Utf8JsonWriter w, IReadOnlyDictionary<string, object?> map)
    {
        w.WriteStartObject();
        foreach (var (k, v) in map)
        {
            w.WritePropertyName(k);
            WriteValue(w, v, 0);
        }
        w.WriteEndObject();
    }

    public static void WriteValue(Utf8JsonWriter w, object? value, int depth)
    {
        if (depth > 32) throw new InvalidOperationException("Metadata nesting is too deep (possible cycle).");
        switch (value)
        {
            case null: w.WriteNullValue(); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case double d: WriteDouble(w, d); break;
            case float f: WriteDouble(w, f); break;
            case int i: w.WriteNumberValue(i); break;
            case long l: w.WriteNumberValue(l); break;
            case short sh: w.WriteNumberValue(sh); break;
            case byte by: w.WriteNumberValue(by); break;
            case uint ui: w.WriteNumberValue(ui); break;
            case ulong ul: w.WriteNumberValue(ul); break;
            case decimal m: w.WriteNumberValue(m); break;
            case Enum e: w.WriteStringValue(e.ToString()); break;
            case Guid g: w.WriteStringValue(g.ToString()); break;
            case DateTime dt: w.WriteStringValue(dt.ToString("O", CultureInfo.InvariantCulture)); break;
            case DateTimeOffset dto: w.WriteStringValue(dto.ToString("O", CultureInfo.InvariantCulture)); break;
            case JsonElement je: je.WriteTo(w); break;
            case IDictionary<string, object?> dict:
                w.WriteStartObject();
                foreach (var (k, v) in dict) { w.WritePropertyName(k); WriteValue(w, v, depth + 1); }
                w.WriteEndObject();
                break;
            case IReadOnlyDictionary<string, object?> rdict:
                w.WriteStartObject();
                foreach (var (k, v) in rdict) { w.WritePropertyName(k); WriteValue(w, v, depth + 1); }
                w.WriteEndObject();
                break;
            case IDictionary<string, string> sdict:
                w.WriteStartObject();
                foreach (var (k, v) in sdict) w.WriteString(k, v);
                w.WriteEndObject();
                break;
            case IEnumerable seq:
                w.WriteStartArray();
                foreach (var item in seq) WriteValue(w, item, depth + 1);
                w.WriteEndArray();
                break;
            case IFormattable fmt: w.WriteStringValue(fmt.ToString(null, CultureInfo.InvariantCulture)); break;
            default: w.WriteStringValue(value.ToString()); break;
        }
    }

    private static void WriteDouble(Utf8JsonWriter w, double d)
    {
        if (double.IsFinite(d)) w.WriteNumberValue(d);
        else w.WriteNullValue(); // JSON has no NaN/Infinity
    }

    /// <summary>Converts a JSON element back to plain CLR values (string, double, bool, null, dictionaries, lists).</summary>
    public static object? ToClr(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetInt64(out long l) ? (object)l : e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Object => e.EnumerateObject().ToDictionary(p => p.Name, p => ToClr(p.Value), StringComparer.Ordinal),
        JsonValueKind.Array => e.EnumerateArray().Select(ToClr).ToList(),
        _ => null,
    };
}
