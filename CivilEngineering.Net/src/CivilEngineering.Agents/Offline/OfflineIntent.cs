using System.Globalization;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Tools;

namespace CivilEngineering.Agents.Offline;

/// <summary>Tool arguments read from a question, with everything that was assumed or is still missing.</summary>
internal sealed class OfflineArguments(QuestionText question)
{
    private readonly HashSet<int> _used = [];

    public QuestionText Question { get; } = question;
    public JsonObject Json { get; } = [];
    public List<string> Assumptions { get; } = [];
    public List<string> Missing { get; } = [];
    public bool Indonesian => Question.IsIndonesian;

    /// <summary>Reads a named number into the arguments; returns whether it was found.</summary>
    public bool Read(string json, string[] names, IReadOnlyDictionary<string, double> units)
    {
        if (Question.Named(names, units, _used) is not { } hit) return false;
        Set(json, hit.Value, hit.Token);
        return true;
    }

    /// <summary>Reads the first unused number that carries one of the units.</summary>
    public bool ReadUnit(string json, IReadOnlyDictionary<string, double> units)
    {
        if (Json.ContainsKey(json) || Question.ByUnit(units, _used) is not { } hit) return false;
        Set(json, hit.Value, hit.Token);
        return true;
    }

    /// <summary>Uses a stated default when the question did not give the value.</summary>
    public void Assume(string json, JsonNode value, string english, string indonesian)
    {
        if (Json.ContainsKey(json)) return;
        Json[json] = value;
        Assumptions.Add(T(english, indonesian));
    }

    /// <summary>Records a missing input.</summary>
    public void Need(string json, string english, string indonesian)
    {
        if (!Json.ContainsKey(json)) Missing.Add(T(english, indonesian));
    }

    public string T(string english, string indonesian) => Indonesian ? indonesian : english;

    private void Set(string json, double value, NumberToken token)
    {
        Json[json] = ToolJson.Round(value, 12);
        _used.Add(token.Start);
    }
}

/// <summary>One thing the offline assistant can do: how to recognise it, how to read its inputs and how to phrase the result.</summary>
/// <param name="Tool">Tool to run.</param>
/// <param name="Keywords">Phrases (lower case, English and Indonesian) and their weights.</param>
/// <param name="Read">Fills the tool arguments from the question.</param>
/// <param name="Headline">One-sentence answer from the tool result; the flag selects Indonesian.</param>
/// <param name="ExampleEnglish">Example question.</param>
/// <param name="ExampleIndonesian">Example question in Indonesian.</param>
internal sealed record OfflineIntent(
    string Tool,
    (string Phrase, int Weight)[] Keywords,
    Action<OfflineArguments> Read,
    Func<JsonObject, bool, string> Headline,
    string ExampleEnglish,
    string ExampleIndonesian)
{
    /// <summary>Extra score from patterns that keywords cannot express.</summary>
    public Func<QuestionText, int>? Pattern { get; init; }

    /// <summary>Lowest score at which an intent is considered understood.</summary>
    public const int Threshold = 4;

    public int Score(QuestionText q) => Keywords.Sum(k => q.Has(k.Phrase) ? k.Weight : 0) + (Pattern?.Invoke(q) ?? 0);

    /// <summary>Formats a result value for a sentence.</summary>
    public static string V(JsonObject o, string key)
    {
        var node = o[key];
        if (node is not JsonValue v) return "-";
        if (!v.TryGetValue(out double d)) return v.ToString();
        return Math.Abs(d) >= 10000 ? d.ToString("#,0", CultureInfo.InvariantCulture) : d.ToString("G6", CultureInfo.InvariantCulture);
    }

    public static bool B(JsonObject o, string key) => o[key]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
}

/// <summary>Unit tables (lower-case unit to factor) for values that tools expect in a fixed unit.</summary>
internal static class UnitTables
{
    public static readonly IReadOnlyDictionary<string, double> None = new Dictionary<string, double>();
    public static readonly IReadOnlyDictionary<string, double> Slope = Map(("%", 0.01), ("persen", 0.01), ("percent", 0.01));
    public static readonly IReadOnlyDictionary<string, double> Intensity = Map(("mm/jam", 1), ("mm/h", 1), ("mm/hr", 1), ("mm/hour", 1));
    public static readonly IReadOnlyDictionary<string, double> Hectares = Map(("ha", 1), ("hektar", 1), ("hektare", 1), ("hectare", 1), ("hectares", 1), ("km2", 100), ("km²", 100), ("km^2", 100), ("m2", 1e-4), ("m²", 1e-4), ("m^2", 1e-4));
    public static readonly IReadOnlyDictionary<string, double> SquareMetres = Map(("m2", 1), ("m²", 1), ("m^2", 1));
    public static readonly IReadOnlyDictionary<string, double> Millimetres = Map(("mm", 1), ("cm", 10));
    public static readonly IReadOnlyDictionary<string, double> Metres = Map(("m", 1), ("meter", 1), ("metre", 1), ("meters", 1), ("metres", 1), ("cm", 0.01), ("mm", 0.001), ("km", 1000));
    public static readonly IReadOnlyDictionary<string, double> Minutes = Map(("menit", 1), ("min", 1), ("minute", 1), ("minutes", 1), ("jam", 60), ("h", 60), ("hour", 60), ("hours", 60));
    public static readonly IReadOnlyDictionary<string, double> Seconds = Map(("s", 1), ("detik", 1), ("sec", 1), ("seconds", 1));
    public static readonly IReadOnlyDictionary<string, double> Discharge = Map(("m3/s", 1), ("m³/s", 1), ("m^3/s", 1), ("m3/detik", 1), ("m³/detik", 1), ("m3/dt", 1), ("m³/dt", 1), ("l/s", 1e-3), ("lps", 1e-3), ("l/detik", 1e-3), ("liter/detik", 1e-3));
    public static readonly IReadOnlyDictionary<string, double> Kilonewtons = Map(("kn", 1), ("ton", 9.80665), ("tf", 9.80665), ("kgf", 9.80665e-3), ("kg", 9.80665e-3), ("n", 1e-3));
    public static readonly IReadOnlyDictionary<string, double> KilonewtonMetres = Map(("knm", 1), ("kn.m", 1), ("kn·m", 1), ("kn-m", 1), ("kn m", 1), ("tm", 9.80665), ("ton.m", 9.80665), ("nm", 1e-3));
    public static readonly IReadOnlyDictionary<string, double> Megapascals = Map(("mpa", 1), ("kg/cm2", 0.0980665), ("kgf/cm2", 0.0980665), ("psi", 0.006894757), ("ksi", 6.894757));
    public static readonly IReadOnlyDictionary<string, double> Gravity = Map(("g", 1));
    public static readonly IReadOnlyDictionary<string, double> Percent = Map(("%", 1), ("persen", 1), ("percent", 1));
    public static readonly IReadOnlyDictionary<string, double> Flow = Map(("pcu/h", 1), ("pcu/jam", 1), ("skr/jam", 1), ("smp/jam", 1), ("veh/h", 1), ("kend/jam", 1), ("vph", 1));
    public static readonly IReadOnlyDictionary<string, double> Large = Map(("juta", 1e6), ("jt", 1e6), ("million", 1e6), ("ribu", 1e3), ("thousand", 1e3));
    public static readonly IReadOnlyDictionary<string, double> Degrees = Map(("°", 1), ("deg", 1), ("derajat", 1));

    private static Dictionary<string, double> Map(params (string Unit, double Factor)[] units) => units.ToDictionary(u => u.Unit, u => u.Factor, StringComparer.Ordinal);
}
