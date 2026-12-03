using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Seismic;

/// <summary>Structure type for the approximate period Ta = Ct·hnˣ (SNI 1726:2019 Table 18).</summary>
public enum PeriodSystem
{
    /// <summary>Steel moment-resisting frame: Ct = 0.0724, x = 0.8.</summary>
    SteelMomentFrame,
    /// <summary>Reinforced-concrete moment-resisting frame: Ct = 0.0466, x = 0.9.</summary>
    ConcreteMomentFrame,
    /// <summary>Steel eccentrically braced frame: Ct = 0.0731, x = 0.75.</summary>
    SteelEccentricallyBraced,
    /// <summary>Steel buckling-restrained braced frame: Ct = 0.0731, x = 0.75.</summary>
    SteelBucklingRestrainedBraced,
    /// <summary>All other structural systems: Ct = 0.0488, x = 0.75.</summary>
    Other,
}

/// <summary>Seismic force-resisting system coefficients (SNI 1726:2019 Table 12) and the risk category.</summary>
/// <param name="R">Response modification coefficient R.</param>
/// <param name="Cd">Deflection amplification factor Cd.</param>
/// <param name="Omega0">Overstrength factor Ω₀.</param>
/// <param name="RiskCategory">Risk category (Table 3), which sets Ie (Table 4).</param>
/// <param name="System">Structure type for Ta.</param>
public sealed record SeismicDesignParameters(double R, double Cd, double Omega0, RiskCategory RiskCategory = RiskCategory.II,
    PeriodSystem System = PeriodSystem.Other)
{
    /// <summary>Importance factor Ie.</summary>
    public double Ie => Sni1726Spectrum.ImportanceFactor(RiskCategory);

    /// <summary>Special RC moment frame (SRPMK): R = 8, Cd = 5.5, Ω₀ = 3.</summary>
    public static SeismicDesignParameters SpecialConcreteMomentFrame(RiskCategory rc = RiskCategory.II) => new(8, 5.5, 3, rc, PeriodSystem.ConcreteMomentFrame);

    /// <summary>Special steel moment frame (SRPMK baja): R = 8, Cd = 5.5, Ω₀ = 3.</summary>
    public static SeismicDesignParameters SpecialSteelMomentFrame(RiskCategory rc = RiskCategory.II) => new(8, 5.5, 3, rc, PeriodSystem.SteelMomentFrame);

    /// <summary>Intermediate RC moment frame (SRPMM): R = 5, Cd = 4.5, Ω₀ = 3.</summary>
    public static SeismicDesignParameters IntermediateConcreteMomentFrame(RiskCategory rc = RiskCategory.II) => new(5, 4.5, 3, rc, PeriodSystem.ConcreteMomentFrame);
}

/// <summary>Seismic weight lumped at one storey level.</summary>
/// <param name="Name">Level name.</param>
/// <param name="Elevation">Height above the base hx (m).</param>
/// <param name="Weight">Effective seismic weight wx (N).</param>
public sealed record Storey(string Name, double Elevation, double Weight);

/// <summary>ELF forces at one level.</summary>
public sealed record ElfStoreyForce(string Name, double Elevation, double Weight, double Cvx, double Force, double Shear, double OverturningMoment);

/// <summary>Result of the equivalent lateral force procedure.</summary>
/// <param name="Ta">Approximate period Ct·hnˣ (s).</param>
/// <param name="PeriodLimit">Upper limit Cu·Ta (s).</param>
/// <param name="Period">Period used (s).</param>
/// <param name="Cs">Seismic response coefficient after all limits.</param>
/// <param name="CsBase">S_DS / (R/Ie), eq. 31.</param>
/// <param name="CsMax">Upper limit, eq. 32/33.</param>
/// <param name="CsMin">Lower limit, eq. 34/35.</param>
/// <param name="K">Distribution exponent k (§7.8.3).</param>
/// <param name="TotalWeight">Effective seismic weight W (N).</param>
/// <param name="BaseShear">V = Cs·W (N).</param>
/// <param name="Storeys">Forces per level, bottom to top.</param>
public sealed record ElfResult(double Ta, double PeriodLimit, double Period, double Cs, double CsBase, double CsMax, double CsMin, double K,
    double TotalWeight, double BaseShear, IReadOnlyList<ElfStoreyForce> Storeys);

/// <summary>
/// Equivalent lateral force procedure of SNI 1726:2019 §7.8: period (§7.8.2, Tables 17–18), seismic response
/// coefficient Cs with its limits (§7.8.1.1, eq. 31–35), base shear V = Cs·W (eq. 30) and vertical
/// distribution Fx = Cvx·V with Cvx = wx·hxᵏ / Σwi·hiᵏ (§7.8.3, eq. 36–37).
/// </summary>
public static class EquivalentLateralForce
{
    /// <summary>Approximate fundamental period Ta = Ct·hnˣ (s) for height hn (m) (eq. 36, Table 18).</summary>
    public static double ApproximatePeriod(PeriodSystem system, double hn)
    {
        var (ct, x) = system switch
        {
            PeriodSystem.SteelMomentFrame => (0.0724, 0.8),
            PeriodSystem.ConcreteMomentFrame => (0.0466, 0.9),
            PeriodSystem.SteelEccentricallyBraced or PeriodSystem.SteelBucklingRestrainedBraced => (0.0731, 0.75),
            _ => (0.0488, 0.75),
        };
        return ct * Math.Pow(hn, x);
    }

    /// <summary>Coefficient for the upper limit on the period, Cu (Table 17), interpolated in S_D1.</summary>
    public static double Cu(double sd1)
    {
        double[] s = [0.1, 0.15, 0.2, 0.3, 0.4];
        double[] c = [1.7, 1.6, 1.5, 1.4, 1.4];
        if (sd1 <= s[0]) return c[0];
        if (sd1 >= s[^1]) return c[^1];
        for (int i = 1; i < s.Length; i++)
            if (sd1 <= s[i]) return c[i - 1] + (c[i] - c[i - 1]) * (sd1 - s[i - 1]) / (s[i] - s[i - 1]);
        return 1.4;
    }

    /// <summary>Distribution exponent k: 1 for T ≤ 0.5 s, 2 for T ≥ 2.5 s, linear in between (§7.8.3).</summary>
    public static double DistributionExponent(double period) => period <= 0.5 ? 1 : period >= 2.5 ? 2 : 1 + (period - 0.5) / 2;

    /// <summary>Runs the ELF procedure.</summary>
    /// <param name="spectrum">Design spectrum.</param>
    /// <param name="parameters">R, Cd, Ω₀, risk category and structure type.</param>
    /// <param name="storeys">Levels above the base with their seismic weights.</param>
    /// <param name="computedPeriod">Period from a modal analysis; limited to Cu·Ta. Null uses Ta.</param>
    public static ElfResult Compute(Sni1726Spectrum spectrum, SeismicDesignParameters parameters, IReadOnlyList<Storey> storeys, double? computedPeriod = null)
    {
        ArgumentNullException.ThrowIfNull(storeys);
        if (storeys.Count == 0) throw new ArgumentException("At least one storey is required.", nameof(storeys));
        var levels = storeys.OrderBy(s => s.Elevation).ToList();
        double hn = levels[^1].Elevation;
        if (!(hn > 0)) throw new ArgumentException("Storey elevations must be above the base.", nameof(storeys));
        double ta = ApproximatePeriod(parameters.System, hn);
        double limit = Cu(spectrum.Sd1) * ta;
        double t = computedPeriod is { } tc && tc > 0 ? Math.Min(tc, limit) : ta;
        double rie = parameters.R / parameters.Ie;
        double csBase = spectrum.Sds / rie;
        double csMax = t <= spectrum.TL ? spectrum.Sd1 / (t * rie) : spectrum.Sd1 * spectrum.TL / (t * t * rie);
        double csMin = Math.Max(0.044 * spectrum.Sds * parameters.Ie, 0.01);
        if (spectrum.S1 >= 0.6) csMin = Math.Max(csMin, 0.5 * spectrum.S1 / rie);
        double cs = Math.Max(Math.Min(csBase, csMax), csMin);
        double w = levels.Sum(s => s.Weight);
        double v = cs * w;
        double k = DistributionExponent(t);
        double denom = levels.Sum(s => s.Weight * Math.Pow(s.Elevation, k));
        var forces = new double[levels.Count];
        for (int i = 0; i < levels.Count; i++) forces[i] = v * levels[i].Weight * Math.Pow(levels[i].Elevation, k) / denom;
        var result = new List<ElfStoreyForce>(levels.Count);
        for (int i = 0; i < levels.Count; i++)
        {
            double shear = 0, ot = 0;
            for (int j = i; j < levels.Count; j++)
            {
                shear += forces[j];
                ot += forces[j] * (levels[j].Elevation - (i == 0 ? 0 : levels[i - 1].Elevation));
            }
            result.Add(new ElfStoreyForce(levels[i].Name, levels[i].Elevation, levels[i].Weight, forces[i] / v, forces[i], shear, ot));
        }
        return new ElfResult(ta, limit, t, cs, csBase, csMax, csMin, k, w, v, result);
    }

    /// <summary>
    /// Groups the model mass into storeys by node elevation (tolerance 1 mm). Nodes at the lowest elevation
    /// are the base and are excluded. Mass sources follow <paramref name="massOptions"/> (self mass, nodal
    /// masses and mass load cases); weights are mass × g. Elevations are measured from the base.
    /// </summary>
    public static IReadOnlyList<Storey> StoreysFromModel(StructuralModel model, ModalOptions? massOptions = null)
    {
        var cm = CompiledModel.Compile(model);
        var mass = ModalAnalysis.AssembleMass(cm, massOptions ?? new ModalOptions());
        double baseZ = cm.Positions.Min(p => p.Z);
        var levels = new SortedDictionary<long, double>();
        for (int i = 0; i < cm.NodeCount; i++)
        {
            double z = cm.Positions[i].Z;
            if (z - baseZ < 1e-3) continue;
            long key = (long)Math.Round((z - baseZ) * 1000);
            levels[key] = levels.GetValueOrDefault(key) + mass[6 * i] * Material.Gravity;
        }
        int n = 0;
        return levels.Where(kv => kv.Value > 0).Select(kv => new Storey($"Level {++n}", kv.Key / 1000.0, kv.Value)).ToList();
    }

    /// <summary>
    /// Adds the storey forces of an ELF result to a new load case of type <see cref="LoadType.Earthquake"/>,
    /// distributing each level force over the nodes at that elevation in proportion to their lumped mass.
    /// </summary>
    /// <param name="model">Target model.</param>
    /// <param name="elf">ELF result (elevations measured from the lowest node).</param>
    /// <param name="loadCase">New load case name, e.g. "EX".</param>
    /// <param name="direction">Horizontal direction (unit vector, e.g. <see cref="Vec3.UnitX"/>).</param>
    /// <param name="massOptions">Mass sources used to weight the distribution.</param>
    public static LoadCase ApplyToModel(StructuralModel model, ElfResult elf, string loadCase, Vec3 direction, ModalOptions? massOptions = null)
    {
        var cm = CompiledModel.Compile(model);
        var mass = ModalAnalysis.AssembleMass(cm, massOptions ?? new ModalOptions());
        double baseZ = cm.Positions.Min(p => p.Z);
        var lc = model.AddLoadCase(loadCase, LoadType.Earthquake);
        var dir = direction.Normalized();
        foreach (var level in elf.Storeys)
        {
            var nodes = new List<int>();
            double mt = 0;
            for (int i = 0; i < cm.NodeCount; i++)
                if (Math.Abs(cm.Positions[i].Z - baseZ - level.Elevation) < 1e-3) { nodes.Add(i); mt += mass[6 * i]; }
            if (nodes.Count == 0) throw new InvalidOperationException($"No nodes found at elevation {level.Elevation:0.###} m for level '{level.Name}'.");
            foreach (int i in nodes)
            {
                double share = mt > 0 ? mass[6 * i] / mt : 1.0 / nodes.Count;
                var f = dir * (level.Force * share);
                if (f.LengthSquared > 0) model.AddNodalLoad(loadCase, cm.NodeNames[i], f.X, f.Y, f.Z);
            }
        }
        return lc;
    }
}
