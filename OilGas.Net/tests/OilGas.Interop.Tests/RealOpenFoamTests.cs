using System.Text;
using OilGas.Interop.Formats.OpenFoam;
using Xunit;
using Xunit.Abstractions;

namespace OilGas.Interop.Tests;

/// <summary>
/// Compares the generated icoFoam cavity case with the official OpenFOAM-10 tutorial
/// (tutorials/incompressible/icoFoam/cavity/cavity, GPL-3.0) — see Fixtures/real/SOURCES.md. The tutorial is GPL-3 and OilGas.Net is
/// MIT, so it is downloaded on demand (pinned commit), cached in %TEMP%/oilgas-real-files and skipped offline or with OILGAS_OFFLINE=1.
/// OpenFOAM is not installed on the test machines, so this is a structural validation: same files, FoamFile headers, keys,
/// dimensions, patch names/types and values.
/// </summary>
[Trait("Category", "Network")]
public class RealOpenFoamTests(ITestOutputHelper output)
{
    private const string Commit = "89f925dc708d068f84f51e8317e3bebcda64f5cb";

    private Task<string?> Tutorial() => RealFileCache.TryGetAsync("of10-cavity-" + Commit[..8],
        TutorialFiles.Select(f => (f, $"https://raw.githubusercontent.com/OpenFOAM/OpenFOAM-10/{Commit}/tutorials/incompressible/icoFoam/cavity/cavity/{f}")),
        output);

    private static string In(string dir, string rel) => Path.Combine([dir, .. rel.Split('/')]);

    private static readonly string[] TutorialFiles =
        ["0/U", "0/p", "constant/physicalProperties", "system/blockMeshDict", "system/controlDict", "system/fvSchemes", "system/fvSolution"];

    // keys the writer adds on purpose: FoamFile version/location (ESI and older Foundation releases), empty edges/mergePatchPairs,
    // viscosityModel (required by OpenFOAM-11+ physicalProperties, ignored by OpenFOAM-10)
    private static readonly HashSet<string> AllowedExtras = ["FoamFile.version", "FoamFile.location", "edges", "mergePatchPairs", "viscosityModel"];

    [Fact]
    public async Task GeneratedCavity_MatchesOpenFoam10TutorialStructureAndValues()
    {
        if (await Tutorial() is not { } tutorial) return;
        // the tutorial's parameters: 20×20 cells, 0.1 m side (convertToMeters 0.1), U = 1 m/s, ν = 0.01, Δt = 0.005 s, 0.5 s
        var setup = new CavityCaseSetup(new OpenFoamMesh2D(20, 20, 1, 1, 0.1, 0.1), 1, 0.01, 0.5, 0.005, 20);
        var dir = Directory.CreateTempSubdirectory("oilgas-foam-of10-");
        try
        {
            var written = OpenFoamCaseWriter.WriteLidDrivenCavity(dir.FullName, setup);
            foreach (var rel in TutorialFiles)
            {
                Assert.Contains(rel, written);
                var expected = Flatten(FoamDictionary.Parse(File.ReadAllText(In(tutorial, rel))));
                var actual = Flatten(FoamDictionary.Parse(File.ReadAllText(Path.Combine(dir.FullName, rel))));
                var missing = expected.Keys.Except(actual.Keys).ToList();
                Assert.True(missing.Count == 0, $"{rel}: keys missing from the generated file: {string.Join(", ", missing)}");
                var extra = actual.Keys.Except(expected.Keys).Where(k => !AllowedExtras.Contains(k)).ToList();
                Assert.True(extra.Count == 0, $"{rel}: unexpected keys: {string.Join(", ", extra)}");
                foreach (var (key, value) in expected)
                    Assert.True(value == actual[key], $"{rel}: '{key}' is '{actual[key]}', tutorial has '{value}'");
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task TutorialPatches_AreTheGeneratedPatches()
    {
        if (await Tutorial() is not { } tutorial) return;
        var bm = FoamDictionary.Parse(File.ReadAllText(In(tutorial, "system/blockMeshDict")));
        var patches = FoamDictionary.Parse(FoamDictionary.Inner((string)bm["boundary"]));
        Assert.Equal(["movingWall", "fixedWalls", "frontAndBack"], patches.Keys);
        Assert.Equal(["wall", "wall", "empty"], patches.Values.Select(p => (string)((Dictionary<string, object>)p)["type"]));
        var u = (Dictionary<string, object>)FoamDictionary.Parse(File.ReadAllText(In(tutorial, "0/U")))["boundaryField"];
        Assert.Equal(patches.Keys, u.Keys);
    }

    /// <summary>Flatten nested dictionaries to "a.b.c" → normalised value; blockMesh boundary lists are expanded per patch.</summary>
    private static Dictionary<string, string> Flatten(Dictionary<string, object> d, string prefix = "")
    {
        var r = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in d)
        {
            string key = prefix + k;
            if (v is Dictionary<string, object> sub) foreach (var kv in Flatten(sub, key + ".")) r[kv.Key] = kv.Value;
            else if (k == "boundary" && prefix == "") foreach (var kv in Flatten(FoamDictionary.Parse(FoamDictionary.Inner((string)v)), "boundary.")) r[kv.Key] = kv.Value;
            else r[key] = (string)v;
        }
        return r;
    }
}

/// <summary>Minimal OpenFOAM dictionary reader for tests: comments, <c>key value;</c> entries, <c>key { ... }</c> sub-dictionaries.</summary>
internal static class FoamDictionary
{
    public static Dictionary<string, object> Parse(string text)
    {
        var tokens = Tokenize(text);
        int i = 0;
        return ParseDict(tokens, ref i, false);
    }

    /// <summary>Inner text of a "( ... )" value.</summary>
    public static string Inner(string list) => list.Trim() is var t && t.StartsWith('(') && t.EndsWith(')') ? t[1..^1] : t;

    private static Dictionary<string, object> ParseDict(List<string> tk, ref int i, bool nested)
    {
        var d = new Dictionary<string, object>(StringComparer.Ordinal);
        while (i < tk.Count)
        {
            if (tk[i] == "}") { if (nested) { i++; return d; } throw new FormatException("unbalanced }"); }
            string key = tk[i++];
            if (i < tk.Count && tk[i] == "{") { i++; d[key] = ParseDict(tk, ref i, true); continue; }
            var value = new List<string>();
            int depth = 0;
            while (i < tk.Count && !(depth == 0 && tk[i] == ";"))
            {
                if (tk[i] is "(" or "[" or "{") depth++;
                if (tk[i] is ")" or "]" or "}") depth--;
                value.Add(tk[i++]);
            }
            i++; // ';'
            d[key] = string.Join(' ', value);
        }
        return d;
    }

    private static List<string> Tokenize(string s)
    {
        var tk = new List<string>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 2; continue; }
            if ("{}()[];".Contains(c)) { tk.Add(c.ToString()); i++; continue; }
            if (c == '"') { int e = s.IndexOf('"', i + 1); tk.Add(s[i..(e + 1)]); i = e + 1; continue; }
            var sb = new StringBuilder();
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && !"{}()[];\"".Contains(s[i])) sb.Append(s[i++]);
            tk.Add(sb.ToString());
        }
        return tk;
    }
}
