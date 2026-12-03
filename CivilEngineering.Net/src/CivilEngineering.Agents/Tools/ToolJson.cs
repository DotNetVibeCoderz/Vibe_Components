using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CivilEngineering.Agents.Tools;

/// <summary>Builds compact tool results: rounded numbers, readable unit symbols, no reflection.</summary>
public static class ToolJson
{
    /// <summary>Rounds to <paramref name="digits"/> significant digits; non-finite values become strings ("infinite", "n/a"), which JSON cannot hold as numbers.</summary>
    public static JsonNode Num(double value, int digits = 5)
    {
        if (double.IsNaN(value)) return JsonValue.Create("n/a")!;
        if (double.IsInfinity(value)) return JsonValue.Create(value > 0 ? "infinite" : "-infinite")!;
        return JsonValue.Create(Round(value, digits));
    }

    /// <summary>Rounds to significant digits.</summary>
    public static double Round(double value, int digits = 5)
    {
        if (value == 0 || !double.IsFinite(value)) return value;
        return double.Parse(value.ToString("G" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    /// <summary>Builds an array from items.</summary>
    public static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> map)
    {
        var a = new JsonArray();
        foreach (var i in items) a.Add(map(i));
        return a;
    }

    /// <summary>Serialises a node without escaping non-ASCII unit symbols.</summary>
    public static string Write(JsonNode node, bool indented = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            node.WriteTo(w);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
