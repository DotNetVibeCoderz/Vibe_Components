using CivilEngineering.Rust.Native;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Tests;

public class LoadAndSupportTests
{
    [Fact]
    public void SpringSupportDeflection()
    {
        // Rigid-ish short beam on two vertical springs: settlement = R/k at each spring.
        var m = Models.Beam(2, 1, Restraint.Free, Restraint.Free);
        double k = 5e6;
        m.ReplaceNode(m.GetNode("B0") with { Restraint = new Restraint(true, true, false, true, false, true), Springs = new NodeSprings(Kz: k) });
        m.ReplaceNode(m.GetNode("B1") with { Restraint = new Restraint(false, true, false, true, false, false), Springs = new NodeSprings(Kz: k) });
        m.AddLoadCase("P");
        m.AddPointLoad("P", "M0", 1, -100e3);
        var r = m.Analyze()["P"];
        Assert.Equal(-50e3 / k, r.Displacement("B0").Translation.Z, 12);
        Assert.Equal(50e3, r.Reaction("B1").Force.Z, 6);
        Assert.True(r.Equilibrium.IsBalanced);
    }

    [Fact]
    public void TriangularLoadAndPointMoment()
    {
        // Simply supported beam, load rising linearly 0 → w: RA = wL/6, RB = wL/3 (AISC Table 3-23 case 2).
        double l = 6, w = 12e3;
        var pinned = new Restraint(true, true, true, true, false, false);
        var roller = new Restraint(false, true, true, false, false, false);
        var m = Models.Beam(l, 1, pinned, roller);
        m.AddLoadCase("T");
        m.AddTrapezoidalLoad("T", "M0", 0, -w);
        // Midspan couple M0 about local z: reactions ±M0/L, no net vertical load.
        m.AddLoadCase("M");
        m.AddLoad(new MemberPointLoad("M", "M0", 0.5, 30e3, LoadDirection.LocalZ, IsMoment: true, Relative: true));
        var res = m.Analyze();
        Assert.Equal(w * l / 6, res["T"].Reaction("B0").Force.Z, 5);
        Assert.Equal(w * l / 3, res["T"].Reaction("B1").Force.Z, 5);
        // Max moment wL²/(9√3) at x = L/√3.
        var d = res["T"].Diagram("M0", 301);
        Assert.Equal(w * l * l / (9 * Math.Sqrt(3)), d.Extremes(ForceComponent.Mz).Max, 0.5); // sampled at 301 stations
        Assert.Equal(30e3 / l, Math.Abs(res["M"].Reaction("B0").Force.Z), 6);
        Assert.Equal(0, res["M"].Reaction("B0").Force.Z + res["M"].Reaction("B1").Force.Z, 6);
        var dm = res["M"].Diagram("M0", 11);
        int k = Array.IndexOf(dm.X, 3.0);
        Assert.Equal(30e3, Math.Abs(dm.Mz[k + 1] - dm.Mz[k]), 6); // jump equal to the couple
    }
}

public class LargerModelTests
{
    /// <summary>nx × ny bays, nz storeys, 3D moment frame with gravity and lateral loads.</summary>
    private static StructuralModel Building(int nx, int ny, int nz)
    {
        var m = new StructuralModel($"Building {nx}x{ny}x{nz}");
        m.AddMaterial(Material.Concrete("C30", 30e6));
        m.AddSection(SectionProperties.Rectangle("K50", 0.5, 0.5));
        m.AddSection(SectionProperties.Rectangle("B30x60", 0.3, 0.6));
        string N(int i, int j, int k) => $"N{i}_{j}_{k}";
        for (int k = 0; k <= nz; k++)
            for (int j = 0; j <= ny; j++)
                for (int i = 0; i <= nx; i++)
                    m.AddNode(N(i, j, k), 6 * i, 5 * j, 3.5 * k, k == 0 ? Restraint.Fixed : Restraint.Free);
        m.AddLoadCase("D", LoadType.Dead, 1);
        m.AddLoadCase("EX", LoadType.Earthquake);
        for (int k = 1; k <= nz; k++)
            for (int j = 0; j <= ny; j++)
                for (int i = 0; i <= nx; i++)
                {
                    m.AddMember($"C{i}_{j}_{k}", N(i, j, k - 1), N(i, j, k), "C30", "K50");
                    if (i < nx) { m.AddMember($"BX{i}_{j}_{k}", N(i, j, k), N(i + 1, j, k), "C30", "B30x60"); m.AddUniformLoad("D", $"BX{i}_{j}_{k}", -20e3); }
                    if (j < ny) m.AddMember($"BY{i}_{j}_{k}", N(i, j, k), N(i, j + 1, k), "C30", "B30x60");
                    m.AddNodalLoad("EX", N(i, j, k), fx: 5e3 * k);
                }
        m.AddCodeCombinations(new CombinationOptions(Sds: 0.6));
        return m;
    }

    [Fact]
    public void ManagedAndNativeSolversAgreeOnBuilding()
    {
        var m = Building(4, 3, 6);
        var managed = m.Analyze(new AnalysisOptions(SolverBackend.Managed));
        Assert.Equal("managed", managed.Solver);
        Assert.True(managed["D"].Equilibrium.IsBalanced);
        Assert.True(managed["EX"].Equilibrium.MomentResidual < 1e-6 * 1e7);
        if (!NativeKernels.IsAvailable) return;
        var native = m.Analyze(new AnalysisOptions(SolverBackend.Native));
        Assert.StartsWith("native", native.Solver);
        var a = managed["EX"].DisplacementVector();
        var b = native["EX"].DisplacementVector();
        for (int i = 0; i < a.Length; i++) Assert.Equal(a[i], b[i], 1e-12);
    }

    [Fact]
    public void DenseAndSubspaceModesAgree()
    {
        var m = Building(2, 2, 4);
        var dense = ModalAnalysis.Run(m, new ModalOptions(Modes: 6, Method: ModalMethod.Dense, DenseLimit: 10_000));
        var sub = ModalAnalysis.Run(m, new ModalOptions(Modes: 6, Method: ModalMethod.SubspaceIteration));
        for (int k = 0; k < 6; k++) Assert.Equal(dense.Modes[k].Omega, sub.Modes[k].Omega, dense.Modes[k].Omega * 1e-6);
        Assert.InRange(dense.CumulativeMassRatio(6).X, 0.8, 1.0);
    }
}
