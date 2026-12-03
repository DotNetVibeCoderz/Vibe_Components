using CivilEngineering.Structural.Analysis;

namespace CivilEngineering.Structural.Seismic;

/// <summary>Structure category of SNI 1726:2019 Table 20 (allowable storey drift).</summary>
public enum DriftLimitCategory
{
    /// <summary>All other structures: 0.020 / 0.015 / 0.010·hsx for risk categories I–II / III / IV.</summary>
    Other,
    /// <summary>Structures of 4 storeys or fewer (not masonry) with drift-tolerant interior walls: 0.025 / 0.020 / 0.015·hsx.</summary>
    LowRise,
    /// <summary>Masonry cantilever shear-wall structures: 0.010·hsx.</summary>
    MasonryCantileverWall,
    /// <summary>Other masonry shear-wall structures: 0.007·hsx.</summary>
    OtherMasonryWall,
}

/// <summary>Drift of one storey.</summary>
/// <param name="Level">Level name (top of the storey).</param>
/// <param name="Elevation">Level elevation above the base (m).</param>
/// <param name="StoreyHeight">hsx (m).</param>
/// <param name="ElasticDisplacement">δxe from the elastic analysis (m).</param>
/// <param name="AmplifiedDisplacement">δx = Cd·δxe/Ie (eq. 43) (m).</param>
/// <param name="Drift">Design storey drift Δ (m).</param>
/// <param name="Allowable">Allowable drift Δa (m).</param>
public sealed record StoreyDrift(string Level, double Elevation, double StoreyHeight, double ElasticDisplacement, double AmplifiedDisplacement,
    double Drift, double Allowable)
{
    /// <summary>Drift ratio Δ/hsx.</summary>
    public double DriftRatio => Drift / StoreyHeight;

    /// <summary>Utilisation Δ/Δa.</summary>
    public double Ratio => Drift / Allowable;

    /// <summary>True when Δ ≤ Δa.</summary>
    public bool Passes => Drift <= Allowable;
}

/// <summary>
/// Storey drift check of SNI 1726:2019 §7.8.6 and §7.12.1: δx = Cd·δxe / Ie, Δ = δx − δx−1, compared with
/// the allowable Δa of Table 20 (divided by the redundancy factor ρ for moment frames in SDC D–F, §7.12.1.1).
/// </summary>
public static class StoreyDriftCheck
{
    /// <summary>Allowable drift ratio Δa/hsx from Table 20.</summary>
    public static double AllowableRatio(RiskCategory rc, DriftLimitCategory category = DriftLimitCategory.Other) => category switch
    {
        DriftLimitCategory.MasonryCantileverWall => 0.010,
        DriftLimitCategory.OtherMasonryWall => 0.007,
        DriftLimitCategory.LowRise => rc == RiskCategory.IV ? 0.015 : rc == RiskCategory.III ? 0.020 : 0.025,
        _ => rc == RiskCategory.IV ? 0.010 : rc == RiskCategory.III ? 0.015 : 0.020,
    };

    /// <summary>
    /// Checks drifts from elastic displacements δxe per level (bottom to top; elevations above the base, m).
    /// </summary>
    public static IReadOnlyList<StoreyDrift> Check(IReadOnlyList<(string Level, double Elevation, double ElasticDisplacement)> levels,
        SeismicDesignParameters parameters, DriftLimitCategory category = DriftLimitCategory.Other, double redundancy = 1.0)
    {
        var ordered = levels.OrderBy(l => l.Elevation).ToList();
        double ratio = AllowableRatio(parameters.RiskCategory, category) / redundancy;
        var list = new List<StoreyDrift>(ordered.Count);
        double prevZ = 0, prevDx = 0;
        foreach (var (name, z, dxe) in ordered)
        {
            double dx = parameters.Cd * dxe / parameters.Ie;
            double h = z - prevZ;
            if (!(h > 0)) throw new ArgumentException("Level elevations must be increasing and above the base.", nameof(levels));
            list.Add(new StoreyDrift(name, z, h, dxe, dx, Math.Abs(dx - prevDx), ratio * h));
            prevZ = z; prevDx = dx;
        }
        return list;
    }

    /// <summary>
    /// Checks drifts of a static (e.g. ELF) result along global axis <paramref name="axis"/> (0 = X, 1 = Y):
    /// nodes are grouped into levels by elevation and the largest displacement of each level is used.
    /// </summary>
    public static IReadOnlyList<StoreyDrift> Check(StaticResult result, int axis, SeismicDesignParameters parameters,
        DriftLimitCategory category = DriftLimitCategory.Other, double redundancy = 1.0)
    {
        var levels = Levels(result.Model.Nodes.Select(n => n.Position.Z).ToList());
        var list = new List<(string, double, double)>();
        foreach (var (name, z, nodes) in levels)
        {
            double max = 0;
            foreach (int i in nodes) max = Math.Max(max, Math.Abs(result.Displacement(i).Translation[axis]));
            list.Add((name, z, max));
        }
        return Check(list, parameters, category, redundancy);
    }

    /// <summary>
    /// Checks drifts of a response spectrum result: modal drifts between consecutive levels (mean of the
    /// level's nodes) are combined with CQC/SRSS, then amplified by Cd/Ie.
    /// </summary>
    public static IReadOnlyList<StoreyDrift> Check(ResponseSpectrumResult result, SeismicDesignParameters parameters,
        DriftLimitCategory category = DriftLimitCategory.Other, double redundancy = 1.0)
    {
        var levels = Levels(result.Modal.Model.Nodes.Select(n => n.Position.Z).ToList(), includeBase: true);
        double ratio = AllowableRatio(parameters.RiskCategory, category) / redundancy;
        var list = new List<StoreyDrift>();
        double baseZ = levels[0].Elevation;
        double cumulative = 0;
        for (int i = 1; i < levels.Count; i++)
        {
            double drift = result.CombinedDrift(levels[i].Nodes, levels[i - 1].Nodes);
            double h = levels[i].Elevation - levels[i - 1].Elevation;
            cumulative += drift;
            double amplified = parameters.Cd * drift / parameters.Ie;
            list.Add(new StoreyDrift(levels[i].Name, levels[i].Elevation - baseZ, h, drift, parameters.Cd * cumulative / parameters.Ie,
                amplified, ratio * h));
        }
        return list;
    }

    private static List<(string Name, double Elevation, List<int> Nodes)> Levels(IReadOnlyList<double> z, bool includeBase = false)
    {
        double baseZ = z.Min();
        var groups = new SortedDictionary<long, List<int>>();
        for (int i = 0; i < z.Count; i++)
        {
            long key = (long)Math.Round((z[i] - baseZ) * 1000);
            if (key == 0 && !includeBase) continue;
            if (!groups.TryGetValue(key, out var l)) groups[key] = l = [];
            l.Add(i);
        }
        int n = includeBase ? -1 : 0;
        return groups.Select(g => { n++; return (n == 0 ? "Base" : $"Level {n}", g.Key / 1000.0 + (includeBase ? baseZ : 0), g.Value); }).ToList();
    }
}
