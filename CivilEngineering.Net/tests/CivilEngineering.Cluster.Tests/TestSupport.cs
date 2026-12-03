using System.Text.Json.Nodes;

namespace CivilEngineering.Cluster.Tests;

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal static class Payloads
{
    /// <summary>Steel portal frame with three load cases and SNI 1727 automatic combinations.</summary>
    public const string PortalModel = """
    {
      "name": "Steel portal",
      "materials": [ { "name": "BJ41", "type": "steel", "grade": "BJ 41" } ],
      "sections": [ { "name": "Col", "catalog": "H 300x300" }, { "name": "Beam", "catalog": "WF 400x200" } ],
      "nodes": [
        { "name": "A", "x": 0, "y": 0, "z": 0, "restraint": "fixed" },
        { "name": "B", "x": 0, "y": 0, "z": 4, "restraint": "010101" },
        { "name": "C", "x": 6, "y": 0, "z": 4, "restraint": "010101" },
        { "name": "D", "x": 6, "y": 0, "z": 0, "restraint": "fixed" }
      ],
      "members": [
        { "name": "C1", "i": "A", "j": "B", "material": "BJ41", "section": "Col" },
        { "name": "B1", "i": "B", "j": "C", "material": "BJ41", "section": "Beam" },
        { "name": "C2", "i": "D", "j": "C", "material": "BJ41", "section": "Col" }
      ],
      "loadCases": [ { "name": "D", "type": "dead", "selfWeight": 1 }, { "name": "L", "type": "live" }, { "name": "EX", "type": "earthquake" } ],
      "nodalLoads": [ { "case": "EX", "node": "B", "fx": 40000 } ],
      "memberLoads": [
        { "case": "D", "member": "B1", "kind": "uniform", "w": -15000 },
        { "case": "L", "member": "B1", "kind": "point", "value": -30000, "position": 0.5, "relative": true }
      ],
      "autoCombinations": { "code": "SNI1727", "sds": 0.6 }
    }
    """;

    public static JsonObject Structural() => new() { ["model"] = PortalModel, ["include"] = "all" };

    public static JsonObject Flood(int realisations = 4) => new()
    {
        ["realisations"] = realisations,
        ["seed"] = 7,
        ["grid"] = new JsonObject { ["columns"] = 10, ["rows"] = 10, ["cellSize"] = 10 },
        ["durationSeconds"] = 600,
        ["rainfall"] = new JsonObject { ["meanPeakMmPerHour"] = 80, ["stormDurationSeconds"] = 400 },
        ["thresholds"] = new JsonArray(0.01, 0.05),
    };

    public static JsonObject Sweep() => new()
    {
        ["jobType"] = "flood-monte-carlo",
        ["basePayload"] = Flood(2),
        ["axes"] = new JsonArray(
            new JsonObject { ["path"] = "rainfall.meanPeakMmPerHour", ["values"] = new JsonArray(40, 120) },
            new JsonObject { ["path"] = "manningN", ["values"] = new JsonArray(0.03, 0.08) }),
    };

    /// <summary>Sum of squares; each task squares one value.</summary>
    public static DelegateJobType Squares(Func<double, double>? hook = null) => new("squares",
        payload => [.. payload["values"]!.AsArray().Select(v => (JsonNode)JsonValue.Create(v!.GetValue<double>()))],
        (input, ct) => { double x = input.GetValue<double>(); return JsonValue.Create(hook?.Invoke(x) ?? x * x); },
        (payload, results) => JsonValue.Create(results.Sum(r => r.GetValue<double>())));
}
