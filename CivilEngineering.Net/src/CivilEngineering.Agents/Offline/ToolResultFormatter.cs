using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CivilEngineering.Agents.Offline;

/// <summary>Turns the JSON results of the engineering tools into readable labels, values and Markdown.</summary>
public static class ToolResultFormatter
{
    // Key suffixes that carry a unit, longest first.
    private static readonly (string Suffix, string Unit)[] Units = new (string, string)[]
    {
        ("_m3_s", "m³/s"), ("_mm_h", "mm/h"), ("_m_s", "m/s"), ("_W_m2", "W/m²"), ("_kg_per_m", "kg/m"), ("_pcu_h", "pcu/h"), ("_kNm", "kN·m"), ("_kN", "kN"), ("_MPa", "MPa"), ("_psi", "psi"),
        ("_mm2", "mm²"), ("_mm", "mm"), ("_cm2", "cm²"), ("_cm3", "cm³"), ("_cm4", "cm⁴"), ("_cm6", "cm⁶"), ("_cm", "cm"), ("_km2", "km²"), ("_m2", "m²"), ("_m3", "m³"), ("_m", "m"),
        ("_ha", "ha"), ("_g", "g"), ("_deg", "°"), ("_percent", "%"), ("_min", "min"), ("_s", "s"), ("_h", "h"), ("_years", "years"), ("_hours", "h"), ("_millions", "million"),
    }.OrderByDescending(u => u.Item1.Length).ToArray();

    // Symbols and abbreviations that keep their own capitalisation.
    private static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
    {
        ["sds"] = "SDS", ["sd1"] = "SD1", ["sms"] = "SMS", ["sm1"] = "SM1", ["ss"] = "Ss", ["s1"] = "S1", ["fa"] = "Fa", ["fv"] = "Fv", ["sa"] = "Sa", ["t0"] = "T0", ["ts"] = "Ts", ["tl"] = "TL", ["sn"] = "SN",
        ["esal"] = "ESAL", ["cbr"] = "CBR", ["w18"] = "W18", ["psi"] = "PSI", ["r24"] = "R24", ["tc"] = "tc", ["ks"] = "KS", ["id"] = "ID", ["ok"] = "OK", ["utc"] = "UTC", ["wwr"] = "WWR", ["ottv"] = "OTTV", ["ifc"] = "IFC", ["bim"] = "BIM",
        ["idf"] = "IDF", ["pkji"] = "PKJI", ["aashto93"] = "AASHTO 93", ["ix"] = "Ix", ["iy"] = "Iy", ["zx"] = "Zx", ["zy"] = "Zy", ["sx"] = "Sx", ["sy"] = "Sy", ["rx"] = "rx", ["ry"] = "ry", ["u"] = "U", ["as"] = "As", ["fc"] = "f'c", ["fy"] = "fy",
        ["vc"] = "Vc", ["vu"] = "Vu", ["mu"] = "Mu", ["b"] = "b", ["h"] = "h", ["d"] = "d", ["bf"] = "bf", ["tw"] = "tw", ["tf"] = "tf", ["r"] = "r",
    };

    /// <summary>Human label of a result key, e.g. <c>peak_discharge_m3_s</c> gives <c>Peak discharge (m³/s)</c>.</summary>
    public static string Label(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        string unit = "";
        foreach (var (suffix, symbol) in Units)
            if (key.Length > suffix.Length && key.EndsWith(suffix, StringComparison.Ordinal)) { unit = $" ({symbol})"; key = key[..^suffix.Length]; break; }
        var words = key.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
            if (Symbols.TryGetValue(words[i], out var symbol)) words[i] = symbol;
            else if (i == 0) words[i] = char.ToUpperInvariant(words[i][0]) + words[i][1..];
        return string.Join(' ', words) + unit;
    }

    /// <summary>Display text of a scalar result value.</summary>
    public static string Value(JsonNode? node, bool indonesian = false)
    {
        switch (node?.GetValueKind())
        {
            case null or JsonValueKind.Null: return "-";
            case JsonValueKind.True: return indonesian ? "ya" : "yes";
            case JsonValueKind.False: return indonesian ? "tidak" : "no";
            case JsonValueKind.Number:
                double d = double.Parse(node.ToJsonString(), CultureInfo.InvariantCulture);
                return Math.Abs(d) >= 10000 ? d.ToString("#,0.##", CultureInfo.InvariantCulture) : d.ToString("0.########", CultureInfo.InvariantCulture);
            case JsonValueKind.String: return node.GetValue<string>();
            case JsonValueKind.Array: return string.Join(", ", node.AsArray().Select(x => Value(x, indonesian)));
            default: return string.Join("; ", node.AsObject().Select(p => $"{Label(p.Key)}: {Value(p.Value, indonesian)}"));
        }
    }

    /// <summary>True when a node is a non-empty array of objects, which is shown as a table.</summary>
    public static bool IsTable(JsonNode? node) => node is JsonArray { Count: > 0 } a && a.All(x => x is JsonObject);

    /// <summary>Column keys of a table in order of first appearance.</summary>
    public static IReadOnlyList<string> Columns(JsonArray table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var keys = new List<string>();
        foreach (var row in table.OfType<JsonObject>())
            foreach (var p in row)
                if (!keys.Contains(p.Key)) keys.Add(p.Key);
        return keys;
    }

    /// <summary>Markdown of a tool result: bullets for values and a table for every list of objects. Text that is not a JSON object is returned unchanged.</summary>
    public static string ToMarkdown(string result, bool indonesian = false)
    {
        ArgumentNullException.ThrowIfNull(result);
        JsonNode? node;
        try { node = JsonNode.Parse(result); }
        catch (JsonException) { return result; }
        if (node is not JsonObject o) return result;
        var sb = new StringBuilder();
        foreach (var p in o.Where(p => !IsTable(p.Value)))
            sb.Append("- **").Append(Label(p.Key)).Append("**: ").AppendLine(Value(p.Value, indonesian));
        foreach (var p in o.Where(p => IsTable(p.Value)))
        {
            var table = p.Value!.AsArray();
            var columns = Columns(table);
            sb.AppendLine().Append("**").Append(Label(p.Key)).AppendLine("**").AppendLine();
            sb.Append("| ").AppendJoin(" | ", columns.Select(Label)).AppendLine(" |");
            sb.Append('|').AppendJoin("|", columns.Select(_ => "---")).AppendLine("|");
            foreach (var row in table.OfType<JsonObject>())
                sb.Append("| ").AppendJoin(" | ", columns.Select(c => Value(row[c], indonesian).Replace("|", "\\|", StringComparison.Ordinal))).AppendLine(" |");
        }
        return sb.ToString().TrimEnd().ReplaceLineEndings("\n");
    }
}
