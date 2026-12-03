using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Seismic;

namespace CivilEngineering.Structural.Tests;

public class DynamicsSeismicTests
{
    /// <summary>
    /// Two-storey shear building: each storey is a fixed-fixed column (k = 12EI/h³) with a massless column and
    /// lumped floor mass m (rotations and vertical DOFs restrained at the floors).
    /// </summary>
    private static (StructuralModel Model, double K, double M) ShearBuilding()
    {
        double h = 3, mass = 20_000;
        var model = new StructuralModel("shear building");
        model.AddMaterial(Material.Elastic("E", 30e9, 0.2, 0));
        var sec = model.AddSection(SectionProperties.Rectangle("C", 0.4, 0.4));
        var floor = new Restraint(false, true, true, true, true, true);
        model.AddNode("F0", 0, 0, 0, Restraint.Fixed);
        model.AddNode("F1", 0, 0, h, floor);
        model.AddNode("F2", 0, 0, 2 * h, floor);
        model.AddMember("C1", "F0", "F1", "E", "C");
        model.AddMember("C2", "F1", "F2", "E", "C");
        model.AddNodalMass("F1", mass);
        model.AddNodalMass("F2", mass);
        double k = 12 * 30e9 * sec.Iz / (h * h * h);
        return (model, k, mass);
    }

    [Theory]
    [InlineData(ModalMethod.Dense)]
    [InlineData(ModalMethod.SubspaceIteration)]
    public void TwoStoreyShearBuildingFrequencies(ModalMethod method)
    {
        // m₁ = m₂ = m, k₁ = k₂ = k: ω² = (3 ∓ √5)/2 · k/m (Chopra, Dynamics of Structures, Example 10.1 form).
        var (model, k, m) = ShearBuilding();
        var r = ModalAnalysis.Run(model, new ModalOptions(Modes: 2, Method: method));
        Assert.Equal(Math.Sqrt((3 - Math.Sqrt(5)) / 2 * k / m), r.Modes[0].Omega, 6);
        Assert.Equal(Math.Sqrt((3 + Math.Sqrt(5)) / 2 * k / m), r.Modes[1].Omega, 6);
        // Mode 1 shape ratio φ₂/φ₁ = (1+√5)/2 (golden ratio).
        double ratio = r.Modes[0].Shape[2 * 6] / r.Modes[0].Shape[1 * 6];
        Assert.Equal((1 + Math.Sqrt(5)) / 2, ratio, 6);
        // Effective masses sum to the total mass in X (Chopra §13.2.5).
        Assert.Equal(1.0, r.CumulativeMassRatio(2).X, 9);
        Assert.Equal(0.9472, r.Modes[0].EffectiveMassRatios.X, 3);
    }

    [Fact]
    public void CantileverFirstFrequencyConvergesToEulerBernoulli()
    {
        // ω₁ = 1.8751²·√(EI / (m̄ L⁴)) (Blevins, Formulas for Natural Frequency, Table 8-1).
        double l = 5;
        var m = Models.Beam(l, 20, Restraint.Fixed, Restraint.Free);
        m.AddMaterial(Material.Elastic("E", Models.E, 0.3, 7850) with { Name = "E" });
        var r = ModalAnalysis.Run(m, new ModalOptions(Modes: 3));
        var sec = Models.Rect;
        double exact = 1.8751 * 1.8751 * Math.Sqrt(Models.E * sec.Iz / (7850 * sec.A * Math.Pow(l, 4)));
        // Mode 1 is weak-axis bending (Iy < Iz); find the strong-axis (Z) mode.
        var zMode = r.Modes.First(md => md.EffectiveMassRatios.Z > 0.3);
        Assert.Equal(exact, zMode.Omega, exact * 0.01);
    }

    [Fact]
    public void SniSpectrumParameters()
    {
        // Site SD, Ss = 0.8 g, S1 = 0.35 g: Fa = 1.2 − 0.1·(0.05/0.25) = 1.18, Fv = 2.0 − 0.1·0.5 = 1.95 (Tables 6, 7, interpolated);
        // S_DS = ⅔·1.18·0.8 = 0.62933, S_D1 = ⅔·1.95·0.35 = 0.455, T₀ = 0.1446 s, T_s = 0.7230 s (SNI 1726:2019 §6.2–6.4).
        var sp = new Sni1726Spectrum(0.8, 0.35, SiteClass.SD);
        Assert.Equal(1.18, sp.Fa, 9);
        Assert.Equal(1.95, sp.Fv, 9);
        Assert.Equal(0.629333, sp.Sds, 5);
        Assert.Equal(0.455, sp.Sd1, 9);
        Assert.Equal(0.14460, sp.T0, 4);
        Assert.Equal(0.72299, sp.Ts, 4);
        Assert.Equal(0.4 * sp.Sds, sp.Sa(0), 9);
        Assert.Equal(sp.Sds, sp.Sa(0.5), 9);
        Assert.Equal(0.455 / 1.5, sp.Sa(1.5), 9);
        Assert.Equal(0.455 * 20 / 625, sp.Sa(25), 9);
        Assert.Equal(SeismicDesignCategory.D, sp.DesignCategory(RiskCategory.II));
        var (t, sa) = sp.Curve(4, 0.05);
        Assert.Contains(sp.Ts, t);
        Assert.Equal(t.Length, sa.Length);
        Assert.Throws<NotSupportedException>(() => new Sni1726Spectrum(1, 0.5, SiteClass.SF));
    }

    [Fact]
    public void EquivalentLateralForceThreeStoreyConcreteFrame()
    {
        // Hand calculation: SRPMK (R = 8, Ie = 1), hn = 10.5 m, Ta = 0.0466·10.5^0.9 = 0.3874 s, k = 1,
        // Cs = S_DS/R = 0.078667 (eq. 31; limits 0.1468 and 0.0277 do not govern), V = Cs·W, Fx ∝ wx·hx.
        var sp = new Sni1726Spectrum(0.8, 0.35, SiteClass.SD);
        var p = SeismicDesignParameters.SpecialConcreteMomentFrame();
        var storeys = new[] { new Storey("1", 3.5, 1000e3), new Storey("2", 7, 1000e3), new Storey("3", 10.5, 1000e3) };
        var r = EquivalentLateralForce.Compute(sp, p, storeys);
        Assert.Equal(0.0466 * Math.Pow(10.5, 0.9), r.Ta, 9);
        Assert.Equal(1.0, r.K);
        Assert.Equal(sp.Sds / 8, r.Cs, 9);
        Assert.Equal(3000e3 * sp.Sds / 8, r.BaseShear, 3);
        Assert.Equal(r.BaseShear / 6, r.Storeys[0].Force, 3);
        Assert.Equal(r.BaseShear / 2, r.Storeys[2].Force, 3);
        Assert.Equal(r.BaseShear, r.Storeys[0].Shear, 3);
        Assert.Equal(r.BaseShear * (3.5 / 6 + 7 * 2 / 6.0 + 10.5 * 3 / 6), r.Storeys[0].OverturningMoment, 2);
    }

    [Fact]
    public void ResponseSpectrumOnSdofMatchesHandCalculation()
    {
        // Single storey: base shear = m·Sa(T)·g·Ie/R exactly (one mode, effective mass = m).
        var (model, k, m) = ShearBuilding();
        var single = new StructuralModel();
        single.AddMaterial(Material.Elastic("E", 30e9, 0.2, 0));
        single.AddSection(SectionProperties.Rectangle("C", 0.4, 0.4));
        single.AddNode("F0", 0, 0, 0, Restraint.Fixed);
        single.AddNode("F1", 0, 0, 3, new Restraint(false, true, true, true, true, true));
        single.AddMember("C1", "F0", "F1", "E", "C");
        single.AddNodalMass("F1", m);
        var modal = ModalAnalysis.Run(single, new ModalOptions(Modes: 1));
        var sp = new Sni1726Spectrum(0.8, 0.35, SiteClass.SD);
        var pars = SeismicDesignParameters.SpecialConcreteMomentFrame();
        var rsa = ResponseSpectrumAnalysis.Run(modal, sp, pars);
        double t = 2 * Math.PI * Math.Sqrt(m / k);
        double v = m * sp.Sa(t) * Material.Gravity / 8;
        Assert.Equal(v, rsa.BaseShear, v * 1e-9);
        Assert.Equal(v, rsa.Reaction("F0").Force.X, v * 1e-6);
        Assert.Equal(v / k, rsa.Displacement("F1").Translation.X, 1e-12);
        var scaled = rsa.ScaleTo(2 * v);
        Assert.Equal(2 * v, scaled.BaseShear, 1e-6);
        // Two-mode building: CQC ≥ SRSS-like positivity and drift check runs.
        var modal2 = ModalAnalysis.Run(model, new ModalOptions(Modes: 2));
        var rsa2 = ResponseSpectrumAnalysis.Run(modal2, sp, pars);
        var drifts = StoreyDriftCheck.Check(rsa2, pars);
        Assert.Equal(2, drifts.Count);
        Assert.All(drifts, d => Assert.True(d.Drift > 0));
        Assert.Equal(0.020 * 3, drifts[0].Allowable, 12);
    }

    [Fact]
    public void ElfAppliedToModelAndDriftCheck()
    {
        var (model, _, _) = ShearBuilding();
        var storeys = EquivalentLateralForce.StoreysFromModel(model);
        Assert.Equal(2, storeys.Count);
        Assert.Equal(20_000 * Material.Gravity, storeys[0].Weight, 6);
        var sp = new Sni1726Spectrum(0.8, 0.35, SiteClass.SD);
        var p = SeismicDesignParameters.SpecialConcreteMomentFrame();
        var elf = EquivalentLateralForce.Compute(sp, p, storeys);
        EquivalentLateralForce.ApplyToModel(model, elf, "EX", Vec3.UnitX);
        var r = model.Analyze()["EX"];
        Assert.Equal(-elf.BaseShear, r.Reaction("F0").Force.X, 3);
        var drift = StoreyDriftCheck.Check(r, 0, p);
        // Storey 1 drift (elastic) = V/k, amplified by Cd/Ie = 5.5.
        double k = 12 * 30e9 * SectionProperties.Rectangle("C", 0.4, 0.4).Iz / 27;
        Assert.Equal(5.5 * elf.Storeys[0].Shear / k, drift[0].Drift, 9);
    }

    [Fact]
    public void NewmarkStepResponseMatchesClosedForm()
    {
        // Undamped SDOF under constant ground acceleration A: u(t) = −(A/ω²)(1 − cos ωt), peak 2A/ω² (Chopra §4.3).
        double m = 1000, k = 4e5, a = 2.0;
        double w = Math.Sqrt(k / m);
        var gm = GroundMotionGenerator.Step(a, 3, 0.001);
        var r = Newmark.Sdof(m, k, 0, gm);
        for (int i = 0; i < gm.Count; i += 250)
            Assert.Equal(-(a / (w * w)) * (1 - Math.Cos(w * r.Time[i])), r.Displacement[i], 1e-5);
        Assert.Equal(2 * a / (w * w), r.PeakDisplacement, 1e-5);
    }

    [Fact]
    public void ResponseSpectrumOfRecordAtLongPeriodApproachesPgd()
    {
        // Very stiff oscillator: PSA → PGA (Chopra §6.8).
        var gm = GroundMotionGenerator.Synthetic(0.3 * Material.Gravity, 15, 0.01, seed: 7);
        Assert.Equal(0.3 * Material.Gravity, gm.Pga, 9);
        var gm2 = GroundMotionGenerator.Synthetic(0.3 * Material.Gravity, 15, 0.01, seed: 7);
        Assert.Equal(gm.Acceleration, gm2.Acceleration); // deterministic
        var sp = Newmark.ResponseSpectrum(gm, [0.02, 0.5, 1.0], 0.05);
        Assert.Equal(gm.Pga, sp.Psa[0], gm.Pga * 0.05);
        Assert.True(sp.Psa[1] > gm.Pga);
    }

    [Fact]
    public void MdofTimeHistoryMatchesModalSuperpositionPeakBound()
    {
        // Shear building under a harmonic record: base shear equals Σ restoring forces; check against
        // the SDOF solution of mode 1 (undamped, mode 2 negligible at the forcing period ≈ T₁ × 3).
        var (model, k, m) = ShearBuilding();
        var modal = ModalAnalysis.Run(model, new ModalOptions(Modes: 2));
        var gm = GroundMotionGenerator.Harmonic(1.0, 3 * modal.Modes[0].Period, 6, 0.002);
        var th = TimeHistoryAnalysis.Run(model, gm, new TimeHistoryOptions(DampingRatio: 0));
        // Modal superposition of the same record with Newmark SDOFs.
        var u2 = new double[gm.Count];
        foreach (var mode in modal.Modes)
        {
            var s = Newmark.Sdof(1, mode.Omega * mode.Omega, 0, gm);
            double factor = mode.ParticipationFactors.X * mode.Shape[2 * 6];
            for (int i = 0; i < gm.Count; i++) u2[i] += factor * s.Displacement[i];
        }
        var h = th.NodeHistory("F2");
        for (int i = 0; i < gm.Count; i += 100) Assert.Equal(u2[i], h[i], 1e-9);
        Assert.True(th.PeakBaseShear > 0);
    }

    [Fact]
    public void PDeltaCantileverColumnAmplification()
    {
        // Cantilever column with axial P and tip shear H: exact δ = (H/(kP))(tan kL − kL), k = √(P/EI)
        // (Timoshenko & Gere, Theory of Elastic Stability, §1.11). With P = 0.4·Pcr the amplification is ≈ 1/(1−P/Pcr).
        double l = 4;
        var m = new StructuralModel();
        m.AddMaterial(Material.Elastic("E", Models.E, 0.3, 0));
        var sec = m.AddSection(SectionProperties.Rectangle("C", 0.2, 0.2));
        int seg = 8;
        for (int i = 0; i <= seg; i++) m.AddNode($"N{i}", 0, 0, l * i / seg, i == 0 ? Restraint.Fixed : Restraint.Free);
        for (int i = 0; i < seg; i++) m.AddMember($"M{i}", $"N{i}", $"N{i + 1}", "E", "C");
        double ei = Models.E * sec.Iz;
        double pcr = Math.PI * Math.PI * ei / (4 * l * l);
        double p = 0.4 * pcr, hl = 1e3;
        m.AddLoadCase("G");
        m.AddNodalLoad("G", $"N{seg}", fx: hl, fz: -p);
        var r = PDeltaAnalysis.Run(m, "G");
        Assert.True(r.Converged, $"iterations {r.Iterations}, amp {r.AmplificationFactor}");
        double kk = Math.Sqrt(p / ei);
        double exact = hl / (kk * p) * (Math.Tan(kk * l) - kk * l);
        Assert.Equal(exact, r.Result.Displacement($"N{seg}").Translation.X, exact * 0.005);
        Assert.InRange(r.Result.Displacement($"N{seg}").Translation.X / r.FirstOrder.Displacement($"N{seg}").Translation.X, 1.6, 1.75);
        // Above the buckling load the stiffness is no longer positive definite.
        m.AddLoadCase("B");
        m.AddNodalLoad("B", $"N{seg}", fx: hl, fz: -1.2 * pcr);
        Assert.Throws<StructuralInstabilityException>(() => PDeltaAnalysis.Run(m, "B"));
    }

    [Fact]
    public void Frame2DAndContinuousBeam()
    {
        // Two equal spans with UDL: middle support reaction 1.25 wL, end reactions 0.375 wL, support moment −wL²/8
        // (AISC Manual Table 3-23, case 29).
        double l = 5, w = 10e3;
        var beam = ContinuousBeam.Create([l, l], Material.Elastic("E", Models.E, 0.3, 0), Models.Rect);
        beam.AddLoadCase("W");
        beam.AddUniformLoadAllSpans("W", -w);
        var r = beam.Analyze()["W"];
        Assert.Equal(1.25 * w * l, Frame2D.Reaction(r, "S1").Ry, 4);
        Assert.Equal(0.375 * w * l, Frame2D.Reaction(r, "S0").Ry, 4);
        Assert.Equal(-w * l * l / 8, r.Diagram("Span1").Mz[^1], 3);
        // End rotation at the outer support θ = wL³/48EI (counter-clockwise at the right end).
        Assert.Equal(w * l * l * l / (48 * Models.E * Models.Rect.Iz), Frame2D.Displacement(r, "S2").Theta, 12);
    }
}
