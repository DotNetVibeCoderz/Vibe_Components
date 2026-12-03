using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Design.Steel;

/// <summary>Options of the automatic member design.</summary>
/// <param name="EffectiveLengthFactorMajor">K for major-axis buckling (Lcx = K·L).</param>
/// <param name="EffectiveLengthFactorMinor">K for minor-axis buckling.</param>
/// <param name="UnbracedLengthFactor">Lb = factor × L.</param>
/// <param name="Stations">Diagram stations used to extract demands.</param>
/// <param name="Combinations">Names of results to check; null = all strength combinations (or all cases when there are none).</param>
public sealed record SteelFrameDesignOptions(double EffectiveLengthFactorMajor = 1.0, double EffectiveLengthFactorMinor = 1.0,
    double UnbracedLengthFactor = 1.0, int Stations = 21, IReadOnlyList<string>? Combinations = null);

/// <summary>Governing design result of one member.</summary>
/// <param name="Member">Member name.</param>
/// <param name="Section">Section name.</param>
/// <param name="Combination">Governing combination.</param>
/// <param name="Demand">Demands of the governing combination.</param>
/// <param name="Result">Checks for the governing combination.</param>
public sealed record MemberDesignResult(string Member, string Section, string Combination, SteelMemberDemand Demand, SteelMemberCheck Result)
{
    /// <summary>Governing utilisation ratio (for colour-coding a model view).</summary>
    public double Ratio => Result.Ratio;
}

/// <summary>Checks every steel member of an analysed model against SNI 1729:2020 / AISC 360-16 for each combination.</summary>
public static class SteelFrameDesign
{
    /// <summary>
    /// Extracts Pu (max compression, else max tension), |Mz|max, |My|max, |Vy|max and Cb from each result's
    /// member diagram, runs <see cref="SteelDesign.Check"/> and keeps the combination with the highest ratio.
    /// Members whose material is not steel are skipped.
    /// </summary>
    public static IReadOnlyList<MemberDesignResult> CheckAll(AnalysisResults results, SteelFrameDesignOptions? options = null)
    {
        options ??= new SteelFrameDesignOptions();
        var model = results.Model;
        IEnumerable<StaticResult> set = options.Combinations is { } names
            ? names.Select(n => results[n])
            : results.Combinations.Count > 0
                ? results.Combinations.Values.Where(r => model.Combinations.First(c => c.Name == r.Name).Kind == CombinationKind.Strength)
                : results.LoadCases.Values;
        var list = set.ToList();
        var output = new List<MemberDesignResult>();
        foreach (var member in model.Members)
        {
            var mat = model.Materials[member.Material];
            if (mat.Kind != MaterialKind.Steel) continue;
            var sec = model.Sections[member.Section];
            double l = model.MemberLength(member);
            MemberDesignResult? best = null;
            foreach (var r in list)
            {
                var d = r.Diagram(member.Name, options.Stations, includeLoadPoints: false);
                double nMin = d.N.Min(), nMax = d.N.Max();
                double pu = nMin < 0 ? -nMin : -nMax;
                var demand = new SteelMemberDemand(pu, d.MaxAbs(ForceComponent.Mz), d.MaxAbs(ForceComponent.My), d.MaxAbs(ForceComponent.Vy),
                    options.EffectiveLengthFactorMajor * l, options.EffectiveLengthFactorMinor * l, options.UnbracedLengthFactor * l,
                    member.Type == MemberType.Truss ? 1.0 : SteelDesign.Cb(d));
                var check = SteelDesign.Check(sec, mat, demand);
                if (best is null || check.Ratio > best.Ratio) best = new MemberDesignResult(member.Name, sec.Name, r.Name, demand, check);
            }
            if (best is not null) output.Add(best);
        }
        return output;
    }
}
