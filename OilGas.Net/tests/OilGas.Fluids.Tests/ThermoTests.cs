using OilGas.Thermo;

namespace OilGas.Fluids.Tests;

public class ThermoTests
{
    [Fact]
    public void PengRobinson_PropaneVaporPressureAt100F()
    {
        // NIST: propane Psat(100 °F) = 188.6 psia
        var eos = new CubicEos([Components.C3]);
        var sat = Flash.BubblePoint(eos, [1.0], 100);
        Assert.True(sat.Converged);
        Assert.InRange(sat.PressurePsia, 183, 194);
    }

    [Fact]
    public void Srk_MethaneGasZFactor_NearIdealAtLowPressure()
    {
        var eos = new CubicEos([Components.C1], EosModel.SoaveRedlichKwong);
        var ph = eos.Evaluate(14.696, 60, [1.0]);
        Assert.Equal(PhaseLabel.Vapor, ph.Phase);
        Assert.InRange(ph.Z, 0.995, 1.0);
        // Methane at 2000 psia, 100 °F: PR gives ≈ 0.833 (hand-solved cubic), a few % below NIST
        var eosPr = new CubicEos([Components.C1]);
        Assert.InRange(eosPr.Evaluate(2000, 100, [1.0]).Z, 0.82, 0.89);
    }

    [Fact]
    public void PTFlash_SatisfiesMaterialBalanceAndIsofugacity()
    {
        Component[] comps = [Components.C1, Components.C3, Components.C10];
        double[] z = [0.5, 0.3, 0.2];
        var eos = new CubicEos(comps);
        var r = Flash.PT(eos, z, 1000, 100);
        Assert.Equal(PhaseState.TwoPhase, r.State);
        Assert.True(r.Converged);
        Assert.InRange(r.VaporFraction, 0.05, 0.95);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(z[i], r.VaporFraction * r.VaporComposition[i] + (1 - r.VaporFraction) * r.LiquidComposition[i], 6);
            double fl = r.Liquid!.FugacityPsia(i, 1000), fv = r.Vapor!.FugacityPsia(i, 1000);
            Assert.InRange(fl / fv, 1 - 1e-5, 1 + 1e-5);
        }
        Assert.True(r.Liquid!.DensityLbmFt3 > r.Vapor!.DensityLbmFt3);
    }

    [Fact]
    public void BubblePoint_IsConsistentWithFlash()
    {
        Component[] comps = [Components.C1, Components.C3, Components.C10];
        double[] z = [0.3, 0.3, 0.4];
        var eos = new CubicEos(comps);
        var bp = Flash.BubblePoint(eos, z, 160);
        Assert.True(bp.Converged);
        Assert.InRange(bp.PressurePsia, 500, 3000);
        var above = Flash.PT(eos, z, bp.PressurePsia * 1.05, 160);
        Assert.Equal(PhaseState.Liquid, above.State);
        var below = Flash.PT(eos, z, bp.PressurePsia * 0.9, 160);
        Assert.Equal(PhaseState.TwoPhase, below.State);
        Assert.InRange(below.VaporFraction, 1e-4, 0.2);
    }

    [Fact]
    public void DewPoint_IsConsistentWithFlash()
    {
        Component[] comps = [Components.C1, Components.C2, Components.C3, Components.NC5];
        double[] z = [0.85, 0.07, 0.05, 0.03];
        var eos = new CubicEos(comps);
        var dp = Flash.DewPoint(eos, z, 40, 300);
        Assert.True(dp.Converged);
        var below = Flash.PT(eos, z, dp.PressurePsia * 0.98, 40);
        var above = Flash.PT(eos, z, dp.PressurePsia * 1.03, 40);
        // lower dew point: slightly below is vapor, slightly above has a liquid drop-out
        Assert.Equal(PhaseState.Vapor, below.State);
        Assert.Equal(PhaseState.TwoPhase, above.State);
    }

    [Fact]
    public void RachfordRice_KnownSolution()
    {
        // Symmetric binary: z = 0.5/0.5, K = 2 and 0.5 → V = 0.5
        double v = RachfordRice.Solve([0.5, 0.5], [2.0, 0.5]);
        Assert.Equal(0.5, v, 10);
        Assert.Equal(0.0, RachfordRice.Solve([0.5, 0.5], [0.9, 0.5]));
        Assert.Equal(1.0, RachfordRice.Solve([0.5, 0.5], [3.0, 1.2]));
    }

    [Fact]
    public void PseudoComponent_C7Plus_HasPhysicalCriticals()
    {
        var c7p = PseudoComponent.Create("C7+", 150, 0.78);
        Assert.InRange(c7p.NormalBoilingPointR, 800, 860);        // ≈ C11 boiling point
        Assert.InRange(c7p.CriticalTemperatureR, 1120, 1190);
        Assert.InRange(c7p.CriticalPressurePsia, 260, 340);
        Assert.InRange(c7p.AcentricFactor, 0.45, 0.60);
        var rd = PseudoComponent.Create("C7+", 150, 0.78, PseudoCriticalMethod.RiaziDaubert);
        Assert.InRange(rd.CriticalTemperatureR / c7p.CriticalTemperatureR, 0.97, 1.03);
    }

    [Fact]
    public void Standing_AhmedExample()
    {
        // Ahmed (Reservoir Engineering Handbook) oil #1: T = 250 °F, Rs = 751 scf/STB, γg = 0.851, API = 47.1
        double pb = OilPvt.StandingBubblePoint(751, 0.851, 47.1, 250);
        Assert.InRange(pb, 2170, 2195); // Standing estimate ≈ 2181 psia (measured 2377)
        double bo = OilPvt.StandingOilFvf(751, 0.851, OilPvt.SpecificGravityFromApi(47.1), 250);
        Assert.InRange(bo, 1.500, 1.512); // ≈ 1.506 (measured 1.528)
        // Rs(Pb) inverts Pb(Rs)
        Assert.InRange(OilPvt.StandingSolutionGor(pb, 0.851, 47.1, 250), 750, 752);
    }

    [Fact]
    public void VasquezBeggs_And_Glaso_AreReasonable()
    {
        double gs = OilPvt.VasquezBeggsCorrectedGasGravity(0.851, 47.1);
        double pbVb = OilPvt.VasquezBeggsBubblePoint(751, gs, 47.1, 250);
        Assert.Equal(751, OilPvt.VasquezBeggsSolutionGor(pbVb, gs, 47.1, 250), 6);
        Assert.InRange(pbVb, 1900, 2700);
        Assert.InRange(OilPvt.GlasoBubblePoint(751, 0.851, 47.1, 250), 1900, 2700);
        Assert.InRange(OilPvt.VasquezBeggsOilFvf(751, gs, 47.1, 250), 1.40, 1.60);
    }

    [Fact]
    public void BeggsRobinson_Viscosity()
    {
        // API 35 at 200 °F → μod = 10^X − 1 with X = 10^(3.0324−0.70805)·200^−1.163 ≈ 1.79 cP
        double muod = OilPvt.BeggsRobinsonDeadOilViscosity(35, 200);
        Assert.InRange(muod, 1.76, 1.82);
        double muob = OilPvt.BeggsRobinsonLiveOilViscosity(muod, 500);
        Assert.True(muob < muod && muob > 0.3);
        Assert.True(OilPvt.VasquezBeggsUndersaturatedViscosity(muob, 4000, 2500) > muob);
    }

    [Theory]
    [InlineData(1.5, 2.0, 0.82)]   // Standing-Katz chart
    [InlineData(2.0, 3.0, 0.95)]
    [InlineData(1.2, 1.0, 0.77)]
    public void ZFactor_MatchesStandingKatz(double tpr, double ppr, double expected)
    {
        Assert.InRange(GasPvt.HallYarborough(tpr, ppr), expected - 0.02, expected + 0.02);
        Assert.InRange(GasPvt.DranchukAbouKassem(tpr, ppr), expected - 0.02, expected + 0.02);
    }

    [Fact]
    public void SourGasCorrection_And_GasProperties()
    {
        var pc = GasPvt.SuttonPseudoCritical(0.7);
        Assert.Equal(169.2 + 349.5 * 0.7 - 74 * 0.49, pc.TemperatureR, 9);
        var corr = GasPvt.WichertAziz(pc, 0.10, 0.20);
        Assert.True(corr.TemperatureR < pc.TemperatureR && corr.PressurePsia < pc.PressurePsia);

        // Lee-Gonzalez-Eakin hand calculation: M = 20, T = 200 °F, ρ = 0.1 g/cc → 0.01668 cP
        double mu = GasPvt.LeeGonzalezEakinViscosity(200, 0.1 * 62.428, 20);
        Assert.InRange(mu, 0.0165, 0.0169);

        double z = GasPvt.ZFactor(2000, 180, 0.7);
        double bg = GasPvt.FvfFt3PerScf(z, 2000, 180);
        Assert.Equal(0.0282793 * z * 639.67 / 2000, bg, 12);
        double cg = GasPvt.Compressibility(2000, 180, 0.7);
        Assert.InRange(cg, 1.0 / 2000 * 0.8, 1.0 / 2000 * 1.6);
    }

    [Fact]
    public void WaterPvt_McCain()
    {
        double bw = WaterPvt.Fvf(5000, 200);
        Assert.InRange(bw, 1.01, 1.04);
        Assert.InRange(WaterPvt.SolutionGas(5000, 200), 15, 25);
        Assert.True(WaterPvt.SolutionGas(5000, 200, 10) < WaterPvt.SolutionGas(5000, 200));
        Assert.InRange(WaterPvt.Viscosity(3000, 200, 0), 0.28, 0.34);
    }

    [Fact]
    public void BlackOilFluid_TableIsPhysicallyConsistent()
    {
        var fluid = new BlackOilFluid(35, 0.75, 600, 200, waterSalinityWtPct: 5);
        double pb = fluid.BubblePointPsia;
        var table = fluid.Table(200, 5000, 30);
        Assert.Contains(table, r => Math.Abs(r.PressurePsia - pb) < 1e-9);
        for (int i = 1; i < table.Length; i++)
        {
            var a = table[i - 1]; var b = table[i];
            Assert.True(b.SolutionGorScfStb >= a.SolutionGorScfStb - 1e-9);
            if (b.PressurePsia <= pb) Assert.True(b.OilFvfRbStb > a.OilFvfRbStb);
            else Assert.True(b.OilFvfRbStb < a.OilFvfRbStb);
            Assert.True(b.GasFvfFt3PerScf < a.GasFvfFt3PerScf);
        }
        var atPb = fluid.At(pb);
        Assert.Equal(600, atPb.SolutionGorScfStb, 6);
        Assert.InRange(atPb.OilDensityLbmFt3, 40, 52);
        Assert.InRange(atPb.OilViscosityCp, 0.3, 1.5);
    }
}
