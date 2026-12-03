using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CivilEngineering.Cluster;

/// <summary>
/// Dot-separated paths into JSON trees, e.g. <c>rainfall.meanPeakMmPerHour</c> or <c>model.nodalLoads.0.fx</c>
/// (numeric segments index arrays).
/// </summary>
public static class JsonPaths
{
    /// <summary>Node at a path, or null.</summary>
    public static JsonNode? Get(JsonNode? root, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var node = root;
        foreach (var seg in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node switch
            {
                JsonObject o => o.TryGetPropertyValue(seg, out var v) ? v : null,
                JsonArray a when int.TryParse(seg, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i < a.Count => a[i],
                _ => null,
            };
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>Sets the value at a path, creating missing objects. <paramref name="value"/> must have no parent.</summary>
    /// <exception cref="ArgumentException">The path crosses a value that is not an object or array, or an index is out of range.</exception>
    public static void Set(JsonNode root, string path, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(path);
        var segs = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0) throw new ArgumentException("Empty path.", nameof(path));
        JsonNode node = root;
        for (int k = 0; k < segs.Length; k++)
        {
            string seg = segs[k];
            bool last = k == segs.Length - 1;
            switch (node)
            {
                case JsonObject o:
                    if (last) { o[seg] = value; return; }
                    if (!o.TryGetPropertyValue(seg, out var child) || child is null) { child = new JsonObject(); o[seg] = child; }
                    node = child;
                    break;
                case JsonArray a when int.TryParse(seg, NumberStyles.None, CultureInfo.InvariantCulture, out int i):
                    if (i >= a.Count) throw new ArgumentException($"Path '{path}': index {i} is outside an array of {a.Count}.", nameof(path));
                    if (last) { a[i] = value; return; }
                    node = a[i] ?? throw new ArgumentException($"Path '{path}': element {i} is null.", nameof(path));
                    break;
                default:
                    throw new ArgumentException($"Path '{path}': segment '{seg}' does not address an object or array.", nameof(path));
            }
        }
    }

    /// <summary>Reads a number at a path (JSON numbers, booleans as 1/0, or strings holding numbers), or null.</summary>
    public static double? GetNumber(JsonNode? root, string path) => AsNumber(Get(root, path));

    /// <summary>Converts a scalar node to a number, or null.</summary>
    public static double? AsNumber(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        switch (v.GetValueKind())
        {
            case JsonValueKind.Number:
                return v.TryGetValue(out double d) ? d : double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture);
            case JsonValueKind.True: return 1;
            case JsonValueKind.False: return 0;
            case JsonValueKind.String:
                return double.TryParse(v.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : null;
            default: return null;
        }
    }

    internal static double Number(JsonNode? root, string path, double fallback) => GetNumber(root, path) ?? fallback;

    internal static int Integer(JsonNode? root, string path, int fallback)
    {
        var d = GetNumber(root, path);
        return d is null ? fallback : checked((int)Math.Round(d.Value));
    }

    internal static string? String(JsonNode? root, string path) =>
        Get(root, path) is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    internal static JsonArray NumberArray(IEnumerable<double> values)
    {
        var a = new JsonArray();
        foreach (var d in values) a.Add((JsonNode)JsonValue.Create(d));
        return a;
    }

    internal static double[] ReadNumbers(JsonNode? node, string what)
    {
        if (node is not JsonArray a) throw new ArgumentException($"'{what}' must be an array of numbers.");
        var r = new double[a.Count];
        for (int i = 0; i < a.Count; i++) r[i] = AsNumber(a[i]) ?? throw new ArgumentException($"'{what}[{i}]' is not a number.");
        return r;
    }
}
