using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Tests;

public class TimoshenkoTests
{
    private static readonly SectionProperties Rect = Models.Rect;
    private static readonly double G = Models.E / (2 * 1.3);

    [Fact]
    public void CantileverTipDeflectionIncludesShear()
    {
        // Timoshenko cantilever: δ = PL³/3EI + PL/(G·As) (Timoshenko & Gere, Mechanics of Materials, §9.10; As = 5/6·b·h).
        double l = 2, p = 50e3;
        var m = Models.Beam(l, 1, Restraint.Fixed, Restraint.Free);
        m.AddLoadCase("P");
        m.AddNodalLoad("P", "B1", fz: -p);
        double bending = p * l * l * l / (3 * Models.E * Rect.Iz), shear = p * l / (G * Rect.Avy);
        var eb = m.Analyze()["P"].Displacement("B1").Translation.Z;
        var tim = m.Analyze(new AnalysisOptions { ShearDeformation = true })["P"].Displacement("B1").Translation.Z;
        Assert.Equal(-bending, eb, 12);              // default stays Euler–Bernoulli
        Assert.Equal(-(bending + shear), tim, 12);
        Assert.True(shear / bending > 0.04);          // a deep beam: shear matters
    }

    [Fact]
    public void FixedFixedBeamUniformLoadMidspan()
    {
        // δ = wL⁴/384EI + wL²/(8·G·As) (Roark's Formulas, 8th ed., Table 8.1 case 2e with the shear term of §8.10).
        double l = 3, w = 40e3;
        var m = Models.Beam(l, 2, Restraint.Fixed, Restraint.Fixed);
        m.AddLoadCase("W");
        m.AddUniformLoad("W", "M0", -w);
        m.AddUniformLoad("W", "M1", -w);
        var r = m.Analyze(new AnalysisOptions { ShearDeformation = true })["W"];
        double expected = w * Math.Pow(l, 4) / (384 * Models.E * Rect.Iz) + w * l * l / (8 * G * Rect.Avy);
        Assert.Equal(-expected, r.Displacement("B1").Translation.Z, 12);
        Assert.Equal(w * l * l / 12, Math.Abs(r.EndForces("M0").I.Mz), 6);   // fixed-end moment wL²/12 unchanged
    }
}

public class DiaphragmTests
{
    private const double H = 3.5, A = 4, B = 3, E = 30e9, Mass = 25_000;

    /// <summary>Four cantilever columns at (±a, ±b) with a rigid diaphragm over their tops.</summary>
    private static (StructuralModel Model, double Kx, double Ky, double Kt) Building()
    {
        var m = new StructuralModel("4 columns");
        m.AddMaterial(Material.Elastic("C", E, 0.2, 0));
        var sec = m.AddSection(SectionProperties.Rectangle("C", 0.3, 0.5));
        int k = 0;
        foreach (var (x, y) in new[] { (-A, -B), (A, -B), (A, B), (-A, B) })
        {
            k++;
            m.AddNode($"F{k}", x, y, 0, Restraint.Fixed);
            m.AddNode($"T{k}", x, y, H);
            m.AddMember($"C{k}", $"F{k}", $"T{k}", "C", "C");
            m.AddNodalMass($"T{k}", Mass);
        }
        m.AddRigidDiaphragm("Roof", ["T1", "T2", "T3", "T4"]);
        var mat = m.Materials["C"];
        // Vertical columns: local y = global X, so X-bending uses Iz and Y-bending uses Iy; tops free to rotate (cantilevers).
        double kx = 3 * E * sec.Iz / (H * H * H), ky = 3 * E * sec.Iy / (H * H * H);
        double kt = 4 * (kx * B * B + ky * A * A) + 4 * mat.G * sec.J / H;
        return (m, kx, ky, kt);
    }

    [Fact]
    public void EccentricLoadTranslatesAndTwistsRigidly()
    {
        // Rigid-floor statics (Chopra, Dynamics of Structures, §9.5): δx = F/Σkx, θ = F·e/Kθ with Kθ = Σ(kx·y² + ky·x²) + ΣGJ/h.
        var (m, kx, _, kt) = Building();
        double f = 100e3;
        m.AddLoadCase("EX");
        m.AddNodalLoad("EX", "T3", fx: f);             // applied at y = +B: torque −F·B about Z
        var r = m.Analyze()["EX"];
        double theta = -f * B / kt;
        Assert.Equal(theta, r.Displacement("T1").Rotation.Z, 12);
        Assert.Equal(theta, r.Displacement("T3").Rotation.Z, 12);
        // u = δ − y·θ at each column top.
        Assert.Equal(f / (4 * kx) - (-B) * theta, r.Displacement("T1").Translation.X, 12);
        Assert.Equal(f / (4 * kx) - B * theta, r.Displacement("T3").Translation.X, 12);
        Assert.Equal(A * theta, r.Displacement("T2").Translation.Y, 12);
        Assert.True(r.Equilibrium.IsBalanced);
        Assert.Equal(-f, r.Reactions.Sum(x => x.Force.X), 6);
    }

    [Fact]
    public void ModalFrequenciesOfRigidFloor()
    {
        // ωx² = Σkx/M, ωy² = Σky/M, ωθ² = Kθ / Σm·r² (Chopra §9.5, one-storey system with a rigid diaphragm).
        var (m, kx, ky, kt) = Building();
        var modal = Dynamics.ModalAnalysis.Run(m, new Dynamics.ModalOptions(Modes: 3));
        double[] expected = [Math.Sqrt(4 * kx / (4 * Mass)), Math.Sqrt(4 * ky / (4 * Mass)), Math.Sqrt(kt / (4 * Mass * (A * A + B * B)))];
        Array.Sort(expected);
        for (int i = 0; i < 3; i++) Assert.Equal(expected[i], modal.Modes[i].Omega, 6);
        // Mass participation of the translational modes is complete.
        Assert.Equal(1.0, modal.CumulativeMassRatio(3).X, 6);
        Assert.Equal(1.0, modal.CumulativeMassRatio(3).Y, 6);
    }

    [Fact]
    public void ElfAndRsaRunWithDiaphragms()
    {
        var (m, kx, _, _) = Building();
        var spectrum = new Seismic.Sni1726Spectrum(0.8, 0.4, Seismic.SiteClass.SD);
        var p = Seismic.SeismicDesignParameters.SpecialConcreteMomentFrame();
        var elf = Seismic.EquivalentLateralForce.Compute(spectrum, p, Seismic.EquivalentLateralForce.StoreysFromModel(m));
        Seismic.EquivalentLateralForce.ApplyToModel(m, elf, "EX", Core.Mathematics.Vec3.UnitX);
        var r = m.Analyze()["EX"];
        Assert.Equal(elf.BaseShear / (4 * kx), r.Displacement("T2").Translation.X, 9);
        Assert.Equal(r.Displacement("T1").Translation.X, r.Displacement("T4").Translation.X, 12);

        var modal = Dynamics.ModalAnalysis.Run(m, new Dynamics.ModalOptions(Modes: 3));
        var rsa = Seismic.ResponseSpectrumAnalysis.Run(modal, spectrum, p);
        Assert.True(rsa.BaseShear > 0);
        Assert.Equal(rsa.Displacement("T1").Translation.X, rsa.Displacement("T2").Translation.X, 9);
    }
}
