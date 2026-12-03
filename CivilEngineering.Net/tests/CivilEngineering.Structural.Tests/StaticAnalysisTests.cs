using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Tests;

internal static class Models
{
    public const double E = 200e9;
    public static readonly SectionProperties Rect = SectionProperties.Rectangle("R300x500", 0.3, 0.5);

    /// <summary>Beam along X, subdivided into <paramref name="segments"/> elements, nodes B0..Bn.</summary>
    public static StructuralModel Beam(double length, int segments, Restraint start, Restraint end)
    {
        var m = new StructuralModel("beam");
        m.AddMaterial(Material.Elastic("E", E, 0.3, 0));
        m.AddSection(Rect);
        for (int i = 0; i <= segments; i++)
        {
            var r = i == 0 ? start : i == segments ? end : Restraint.Free;
            m.AddNode($"B{i}", length * i / segments, 0, 0, r);
        }
        for (int i = 0; i < segments; i++) m.AddMember($"M{i}", $"B{i}", $"B{i + 1}", "E", Rect.Name);
        return m;
    }
}

public class StaticAnalysisTests
{
    private static readonly double Iz = Models.Rect.Iz;

    [Theory]
    [InlineData(SolverBackend.Managed)]
    [InlineData(SolverBackend.Auto)]
    public void CantileverTipLoad(SolverBackend backend)
    {
        // Tip deflection δ = PL³/3EI, rotation θ = PL²/2EI, fixed-end moment PL (Gere & Goodno, Mechanics of Materials, App. G).
        double l = 4, p = 10e3;
        var m = Models.Beam(l, 1, Restraint.Fixed, Restraint.Free);
        m.AddLoadCase("P");
        m.AddNodalLoad("P", "B1", fz: -p);
        var r = m.Analyze(new AnalysisOptions(backend))["P"];
        Assert.Equal(-p * l * l * l / (3 * Models.E * Iz), r.Displacement("B1").Translation.Z, 1e-12);
        Assert.Equal(p * l * l / (2 * Models.E * Iz), r.Displacement("B1").Rotation.Y, 1e-12); // tip rotates about +Y when it drops
        Assert.Equal(p, r.Reaction("B0").Force.Z, 6);
        Assert.Equal(-p * l, r.Reaction("B0").Moment.Y, 6);
        Assert.True(r.Equilibrium.IsBalanced);
        var d = r.Diagram("M0", 11);
        Assert.Equal(-p * l, d.Mz[0], 6); // hogging at the support
        Assert.Equal(0, d.Mz[^1], 6);
        Assert.Equal(-p * l * l * l / (3 * Models.E * Iz), d.Uy[^1], 9);
        // Midpoint deflection of a cantilever: P x²(3L − x)/6EI at x = L/2.
        Assert.Equal(-p * 4 * 10 / (6 * Models.E * Iz), d.Uy[5], 8);
    }

    [Fact]
    public void FixedFixedBeamUniformLoad()
    {
        // Fixed-end moments wL²/12, midspan moment wL²/24, midspan deflection wL⁴/384EI (AISC Manual Table 3-23, case 15).
        double l = 6, w = 20e3;
        var m = Models.Beam(l, 1, Restraint.Fixed, Restraint.Fixed);
        m.AddLoadCase("W");
        m.AddUniformLoad("W", "M0", -w);
        var r = m.Analyze()["W"];
        var ef = r.EndForces("M0");
        Assert.Equal(w * l * l / 12, ef.I.Mz, 6);
        Assert.Equal(w * l / 2, ef.I.Fy, 6);
        var d = r.Diagram("M0", 21);
        Assert.Equal(-w * l * l / 12, d.Mz[0], 6);
        Assert.Equal(w * l * l / 24, d.Mz[10], 6);
        Assert.Equal(w * l / 2, -d.Vy[0], 6);
        Assert.Equal(-w * Math.Pow(l, 4) / (384 * Models.E * Iz), d.Uy[10], 9);
        Assert.Equal(w * Math.Pow(l, 4) / (384 * Models.E * Iz), d.MaxDeflection().Value, 9);
    }

    [Fact]
    public void SimplySupportedPointLoadWithJump()
    {
        // P at a = L/3: Ra = 2P/3, M under load = Pab/L (AISC Table 3-23 case 8).
        double l = 9, p = 30e3, a = 3;
        var m = Models.Beam(l, 1, new Restraint(true, true, true, true, false, false), new Restraint(false, true, true, false, false, false));
        m.AddLoadCase("P");
        m.AddPointLoad("P", "M0", a, -p);
        var r = m.Analyze()["P"];
        Assert.Equal(2 * p / 3, r.Reaction("B0").Force.Z, 6);
        Assert.Equal(p / 3, r.Reaction("B1").Force.Z, 6);
        var d = r.Diagram("M0", 10);
        int k = Array.IndexOf(d.X, a);
        Assert.True(k >= 0);
        Assert.Equal(p * a * (l - a) / l, d.Mz[k], 6);
        Assert.Equal(-2 * p / 3, d.Vy[k], 6);       // left of the load
        Assert.Equal(p / 3, d.Vy[k + 1], 6);        // right of the load
        // Deflection under the load: P a² b² / (3 E I L).
        double b = l - a;
        Assert.Equal(-p * a * a * b * b / (3 * Models.E * Iz * l), d.Uy[k], 9);
    }

    [Fact]
    public void ProppedCantileverViaReleaseMatchesTwoSupports()
    {
        // Fixed–pinned beam under UDL: fixed-end moment wL²/8, pinned reaction 3wL/8 (AISC Table 3-23 case 12).
        double l = 5, w = 12e3;
        var m = new StructuralModel();
        m.AddMaterial(Material.Elastic("E", Models.E, 0.3, 0));
        m.AddSection(Models.Rect);
        m.AddNode("A", 0, 0, 0, Restraint.Fixed);
        m.AddNode("B", l, 0, 0, Restraint.Fixed);
        m.AddMember("M", "A", "B", "E", Models.Rect.Name, releases: MemberReleases.PinnedEnd);
        m.AddLoadCase("W");
        m.AddUniformLoad("W", "M", -w);
        var r = m.Analyze()["W"];
        Assert.Equal(-w * l * l / 8, r.Reaction("A").Moment.Y, 5);
        Assert.Equal(3 * w * l / 8, r.Reaction("B").Force.Z, 5);
        Assert.Equal(0, r.EndForces("M").J.Mz, 6);
        var d = r.Diagram("M", 41);
        // Rotation at the released end θ = wL³/48EI (recovered from condensation): slope of deflection near B.
        double slope = (d.Uy[^1] - d.Uy[^2]) / (d.X[^1] - d.X[^2]);
        Assert.Equal(w * l * l * l / (48 * Models.E * Iz), slope, 6);
    }

    [Fact]
    public void TrussTriangleAutoRestrainsRotations()
    {
        // Symmetric two-bar truss, apex load P, bar force N = P / (2 sin α) compression (statics).
        var m = new StructuralModel();
        m.AddMaterial(Material.Steel());
        m.AddSection(SectionProperties.Circle("D30", 0.03));
        m.AddNode("A", 0, 0, 0, Restraint.Pinned);
        m.AddNode("B", 4, 0, 0, Restraint.Pinned);
        m.AddNode("C", 2, 0, 3, new Restraint(false, true, false, false, false, false));
        m.AddTruss("AC", "A", "C", "BJ 41", "D30");
        m.AddTruss("BC", "B", "C", "BJ 41", "D30");
        m.AddLoadCase("P");
        m.AddNodalLoad("P", "C", fz: -50e3);
        var res = m.Analyze();
        var r = res["P"];
        double sin = 3 / Math.Sqrt(13);
        Assert.Equal(-50e3 / (2 * sin), r.EndForces("AC").Axial, 4);
        Assert.Contains("C:Rx", res.AutoRestrainedDofs);
        Assert.True(r.Equilibrium.IsBalanced);
    }

    [Fact]
    public void MechanismNamesTheNodeAndDof()
    {
        var m = Models.Beam(4, 2, Restraint.Pinned, Restraint.Free);
        m.AddLoadCase("P");
        m.AddNodalLoad("P", "B2", fz: -1);
        var ex = Assert.Throws<StructuralInstabilityException>(() => m.Analyze());
        Assert.NotNull(ex.Node);
        Assert.Contains("unrestrained", ex.Message);
    }

    [Fact]
    public void PortalFrameSwayMatchesSlopeDeflection()
    {
        // Fixed-base portal, rigid joints, lateral load H at beam level. With equal I and h = L, slope-deflection
        // (Hibbeler, Structural Analysis, §11.5) gives the column base moments M_base = H·h·(6k+1)/(4(6k+... ));
        // here we check the classical result for infinitely stiff beam instead: Δ = H h³ / (24 E I_c), M = H h / 4.
        double h = 3.5, l = 6, hLoad = 40e3;
        var m = new StructuralModel();
        m.AddMaterial(Material.Elastic("E", Models.E, 0.3, 0));
        var col = m.AddSection(SectionProperties.Rectangle("C", 0.4, 0.4));
        var beam = m.AddSection(SectionProperties.Rectangle("Brigid", 1.0, 3.0));
        m.AddNode("A", 0, 0, 0, Restraint.Fixed);
        m.AddNode("B", 0, 0, h);
        m.AddNode("C", l, 0, h);
        m.AddNode("D", l, 0, 0, Restraint.Fixed);
        foreach (var n in new[] { "B", "C" }) m.SetRestraint(n, new Restraint(false, true, false, true, false, true));
        m.AddMember("C1", "A", "B", "E", "C");
        m.AddMember("B1", "B", "C", "E", "Brigid");
        m.AddMember("C2", "D", "C", "E", "C");
        m.AddLoadCase("H");
        m.AddNodalLoad("H", "B", fx: hLoad);
        var r = m.Analyze()["H"];
        double expected = hLoad * h * h * h / (24 * Models.E * col.Iz);
        Assert.Equal(expected, r.Displacement("B").Translation.X, expected * 0.02); // beam is 2000× stiffer, not rigid
        Assert.Equal(hLoad / 2, -r.Reaction("A").Force.X, hLoad * 0.01);
        Assert.Equal(hLoad * h / 4, Math.Abs(r.Diagram("C1").Mz[0]), hLoad * h / 4 * 0.02);
    }

    [Fact]
    public void CombinationsSuperposeAndEnvelope()
    {
        var m = Models.Beam(6, 3, Restraint.Pinned, new Restraint(false, true, true, true, false, false));
        m.AddLoadCase("D", LoadType.Dead);
        m.AddLoadCase("L", LoadType.Live);
        foreach (var mem in m.Members) { m.AddUniformLoad("D", mem.Name, -5e3); m.AddUniformLoad("L", mem.Name, -3e3); }
        m.AddCodeCombinations();
        var res = m.Analyze();
        Assert.Contains("1.4D", res.Combinations.Keys);
        Assert.Contains("1.2D + 1.6L", res.Combinations.Keys);
        double uD = res["D"].Displacement("B1").Translation.Z, uL = res["L"].Displacement("B1").Translation.Z;
        Assert.Equal(1.2 * uD + 1.6 * uL, res["1.2D + 1.6L"].Displacement("B1").Translation.Z, 12);
        var env = res.Envelope();
        var me = env.Member("M1");
        // Max sagging moment at midspan from 1.2D+1.6L: (1.2·5 + 1.6·3) kN/m · L²/8.
        double wu = 1.2 * 5e3 + 1.6 * 3e3;
        Assert.Equal(wu * 36 / 8, me.Max(ForceComponent.Mz)[10], 3);
        Assert.True(res["1.2D + 1.6L"].Equilibrium.IsBalanced);
    }

    [Fact]
    public void SelfWeightAndGlobalLoadOnInclinedMember()
    {
        // Inclined simply supported rafter, self-weight: total vertical reaction = ρ g A L.
        var m = new StructuralModel();
        m.AddMaterial(Material.Steel());
        m.AddNode("A", 0, 0, 0, Restraint.Pinned);
        m.AddNode("B", 4, 0, 3, new Restraint(false, true, true, true, false, true));
        m.AddMember("R", "A", "B", "BJ 41", "WF 300x150");
        m.AddLoadCase("D", LoadType.Dead, selfWeight: 1);
        var r = m.Analyze()["D"];
        double w = SteelShapes.Get("WF 300x150").A * 7850 * Material.Gravity * 5;
        Assert.Equal(w, r.Reaction("A").Force.Z + r.Reaction("B").Force.Z, 6);
        Assert.True(r.Equilibrium.IsBalanced);
        Assert.True(r.Equilibrium.MomentResidual < 1e-6 * w);
    }
}
