using System.Globalization;
using System.Text;

namespace CivilEngineering.Structural.Loads;

/// <summary>Limit state a combination is meant for.</summary>
public enum CombinationKind
{
    /// <summary>Ultimate / strength design (LRFD).</summary>
    Strength,
    /// <summary>Serviceability (deflection, drift, vibration).</summary>
    Service,
}

/// <summary>A linear combination Σ factorᵢ · caseᵢ of load cases.</summary>
/// <param name="Name">Unique name, e.g. "1.2D + 1.6L".</param>
/// <param name="Factors">Load factor per load case name.</param>
/// <param name="Kind">Strength or service.</param>
public sealed record LoadCombination(string Name, IReadOnlyDictionary<string, double> Factors, CombinationKind Kind = CombinationKind.Strength)
{
    /// <summary>Creates a combination from (case, factor) pairs.</summary>
    public static LoadCombination Create(string name, params (string Case, double Factor)[] factors)
    {
        var d = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (c, f) in factors) d[c] = d.GetValueOrDefault(c) + f;
        return new LoadCombination(name, d);
    }

    /// <summary>Readable expression such as <c>1.2·D + 1.6·L</c>.</summary>
    public string Expression
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var (c, f) in Factors)
            {
                if (f == 0) continue;
                if (sb.Length > 0) sb.Append(f < 0 ? " − " : " + ");
                else if (f < 0) sb.Append('−');
                sb.Append(Math.Abs(f).ToString("0.###", CultureInfo.InvariantCulture)).Append('·').Append(c);
            }
            return sb.ToString();
        }
    }
}

/// <summary>Options of the automatic code combinations.</summary>
/// <param name="Sds">Design spectral acceleration S_DS (g) for the vertical seismic effect Ev = 0.2·S_DS·D (SNI 1726:2019 §7.4.2.2).</param>
/// <param name="Redundancy">Redundancy factor ρ (1.0 or 1.3, SNI 1726:2019 §7.3.4) multiplying Eh.</param>
/// <param name="ReducedLiveLoadFactor">
/// Use 0.5·L instead of 1.0·L in combinations 3, 4 and 6 (allowed when L ≤ 4.79 kPa except garages and
/// public assembly areas, SNI 1727:2020 §2.3.1 exception 1).
/// </param>
/// <param name="OrthogonalSeismic">Add the 100 % + 30 % orthogonal earthquake combinations (SNI 1726:2019 §7.5.3).</param>
/// <param name="IncludeService">Also add serviceability combinations D, D + L, D + 0.6W, D + 0.7E.</param>
public sealed record CombinationOptions(double Sds = 0, double Redundancy = 1.0, bool ReducedLiveLoadFactor = false,
    bool OrthogonalSeismic = true, bool IncludeService = false);

/// <summary>
/// Generates LRFD load combinations of SNI 1727:2020 §2.3.1 (identical to ASCE 7-16 §2.3.1) with the
/// seismic combinations of SNI 1726:2019 §4.2.2.1 / ASCE 7-16 §2.3.6:
/// <list type="number">
/// <item>1.4D</item>
/// <item>1.2D + 1.6L + 0.5(Lr or S or R)</item>
/// <item>1.2D + 1.6(Lr or S or R) + (L or 0.5W)</item>
/// <item>1.2D + 1.0W + L + 0.5(Lr or S or R)</item>
/// <item>0.9D + 1.0W</item>
/// <item>(1.2 + 0.2S_DS)D + ρQE + L + 0.2S</item>
/// <item>(0.9 − 0.2S_DS)D + ρQE</item>
/// </list>
/// Only load types present in the model generate combinations; wind and earthquake cases are taken
/// with both signs.
/// </summary>
public static class LoadCombinations
{
    /// <summary>Builds the strength combinations for the given load cases.</summary>
    public static IReadOnlyList<LoadCombination> Sni1727(IEnumerable<LoadCase> cases, CombinationOptions? options = null)
    {
        options ??= new CombinationOptions();
        var all = cases.ToList();
        string[] Of(params LoadType[] types) => all.Where(c => types.Contains(c.Type)).Select(c => c.Name).ToArray();
        var dead = Of(LoadType.Dead, LoadType.SuperDead);
        var live = Of(LoadType.Live);
        var roofLike = new List<(string Symbol, string[] Cases)>();
        foreach (var (t, sym) in new[] { (LoadType.RoofLive, "Lr"), (LoadType.Snow, "S"), (LoadType.Rain, "R") })
        {
            var cs = Of(t);
            if (cs.Length > 0) roofLike.Add((sym, cs));
        }
        var snow = Of(LoadType.Snow);
        var wind = Of(LoadType.Wind);
        var quake = Of(LoadType.Earthquake);
        double lf = options.ReducedLiveLoadFactor ? 0.5 : 1.0;

        var result = new List<LoadCombination>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Add(CombinationKind kind, params (string[] Cases, double Factor, string Symbol)[] terms)
        {
            var factors = new Dictionary<string, double>(StringComparer.Ordinal);
            var name = new StringBuilder();
            foreach (var (cs, f, sym) in terms)
            {
                if (cs.Length == 0 || f == 0) continue;
                foreach (var c in cs) factors[c] = factors.GetValueOrDefault(c) + f;
                if (name.Length > 0) name.Append(f < 0 ? " - " : " + ");
                else if (f < 0) name.Append('-');
                double af = Math.Abs(f);
                if (af != 1) name.Append(af.ToString("0.###", CultureInfo.InvariantCulture));
                name.Append(sym);
            }
            if (factors.Count == 0) return;
            string n = name.ToString();
            if (names.Add(n)) result.Add(new LoadCombination(n, factors, kind));
        }

        if (dead.Length == 0 && live.Length == 0 && wind.Length == 0 && quake.Length == 0 && roofLike.Count == 0) return result;

        // 1
        Add(CombinationKind.Strength, (dead, 1.4, "D"));
        // 2
        if (roofLike.Count == 0) Add(CombinationKind.Strength, (dead, 1.2, "D"), (live, 1.6, "L"));
        foreach (var (sym, cs) in roofLike) Add(CombinationKind.Strength, (dead, 1.2, "D"), (live, 1.6, "L"), (cs, 0.5, sym));
        // 3
        foreach (var (sym, cs) in roofLike)
        {
            Add(CombinationKind.Strength, (dead, 1.2, "D"), (cs, 1.6, sym), (live, lf, "L"));
            foreach (var w in wind)
            {
                Add(CombinationKind.Strength, (dead, 1.2, "D"), (cs, 1.6, sym), ([w], 0.5, w));
                Add(CombinationKind.Strength, (dead, 1.2, "D"), (cs, 1.6, sym), ([w], -0.5, w));
            }
        }
        // 4 and 5
        foreach (var w in wind)
        {
            foreach (double s in new[] { 1.0, -1.0 })
            {
                if (roofLike.Count == 0) Add(CombinationKind.Strength, (dead, 1.2, "D"), ([w], s, w), (live, lf, "L"));
                foreach (var (sym, cs) in roofLike)
                    Add(CombinationKind.Strength, (dead, 1.2, "D"), ([w], s, w), (live, lf, "L"), (cs, 0.5, sym));
                Add(CombinationKind.Strength, (dead, 0.9, "D"), ([w], s, w));
            }
        }
        // 6 and 7, with optional 100 % / 30 % orthogonal pairs
        var eTerms = new List<(string Case, double Factor, string? Other, double OtherFactor)>();
        foreach (var e in quake)
            foreach (double s in new[] { 1.0, -1.0 })
            {
                eTerms.Add((e, s, null, 0));
                if (options.OrthogonalSeismic)
                    foreach (var o in quake)
                        if (o != e)
                            foreach (double so in new[] { 0.3, -0.3 }) eTerms.Add((e, s, o, so));
            }
        double rho = options.Redundancy;
        double up = 1.2 + 0.2 * options.Sds, down = 0.9 - 0.2 * options.Sds;
        foreach (var (e, f, o, fo) in eTerms)
        {
            (string[], double, string) eTerm = (new[] { e }, rho * f, e);
            (string[], double, string) oTerm = o is null ? (Array.Empty<string>(), 0.0, "") : (new[] { o }, rho * fo, o);
            Add(CombinationKind.Strength, (dead, up, "D"), eTerm, oTerm, (live, lf, "L"), (snow, 0.2, "S"));
            Add(CombinationKind.Strength, (dead, down, "D"), eTerm, oTerm);
        }

        if (options.IncludeService)
        {
            Add(CombinationKind.Service, (dead, 1.0, "D"));
            Add(CombinationKind.Service, (dead, 1.0, "D"), (live, 1.0, "L"));
            foreach (var w in wind) Add(CombinationKind.Service, (dead, 1.0, "D"), ([w], 0.6, w));
            foreach (var e in quake) Add(CombinationKind.Service, (dead, 1.0, "D"), ([e], 0.7, e));
        }
        return result;
    }
}
