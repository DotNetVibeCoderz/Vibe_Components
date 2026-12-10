using OilGas.Process;

namespace OilGas.Facilities.Tests;

public class ProcessTests
{
    private static Component[] Slate => ComponentLibrary.NaturalGasSlate();

    [Fact]
    public void RachfordRice_TwoPhase_SatisfiesMaterialBalance()
    {
        var comps = new[] { ComponentLibrary.Methane, ComponentLibrary.Propane, ComponentLibrary.NHexane };
        double[] z = [0.5, 0.3, 0.2];
        var r = SimpleThermo.FlashPT(comps, z, 300, 2000);
        Assert.InRange(r.VaporFraction, 0.01, 0.99);
        for (int i = 0; i < 3; i++)
            Assert.Equal(z[i], r.VaporFraction * r.Y[i] + (1 - r.VaporFraction) * r.X[i], 6);
        // bubble/dew consistency
        double tb = SimpleThermo.BubblePointK(comps, z, 2000), td = SimpleThermo.DewPointK(comps, z, 2000);
        Assert.True(tb < 300 && td > 300);
    }

    [Fact]
    public void Valve_IsIsenthalpic_AndCools()
    {
        var feed = new MaterialStream("in", Slate).SetComposition(SampleFlowsheets.WetGasComposition(), 100, 320, 8000);
        var outS = new MaterialStream("out", Slate);
        var v = new Valve("V", feed, outS, 2000);
        v.Calculate();
        Assert.Equal(feed.MolarEnthalpy, outS.MolarEnthalpy, 3);
        Assert.True(outS.TemperatureK <= feed.TemperatureK + 1e-6);
        Assert.Equal(2000, outS.PressureKPa);
    }

    [Fact]
    public void Compressor_IdealGasAir_MatchesTextbook()
    {
        // Air-like gas, k = 1.4, r = 4, T1 = 300 K, eta = 0.8 -> T2s = 445.8 K, T2 = 482.2 K
        var r = CompressorCalc.Compress(1.0, 28.97, 300, 100, 400, 1.4, 1.0, 0.8);
        Assert.Equal(300 * System.Math.Pow(4, 0.4 / 1.4), 300 + (r.DischargeTemperatureK - 300) * 0.8, 6);
        Assert.InRange(r.DischargeTemperatureK, 480, 484);
        // head = cp*(T2s-T1) with cp = k/(k-1) R/M = 1.0045 kJ/kgK
        Assert.InRange(r.HeadKJPerKg, 145, 148);
        var poly = CompressorCalc.Compress(1.0, 28.97, 300, 100, 400, 1.4, 1.0, 0.8, CompressionModel.Polytropic);
        Assert.True(poly.PolytropicExponent > 1.4);
        // Two stages with perfect intercooling need less power than one stage.
        var ms = CompressorCalc.Multistage(1.0, 28.97, 300, 100, 1600, 1.4, 2, 300, 1.0045, 1.0, 0.8);
        var single = CompressorCalc.Compress(1.0, 28.97, 300, 100, 1600, 1.4, 1.0, 0.8);
        Assert.Equal(4.0, ms.StageRatio, 6);
        Assert.True(ms.TotalPowerKW < single.PowerKW);
        Assert.Single(ms.IntercoolerDutiesKW);
    }

    [Fact]
    public void HeatExchanger_FCorrection_AndEffectiveness()
    {
        // Classic example: Th 150->100, Tc 30->90 (1-2 shell): R = 0.833, P = 0.5 -> F ~ 0.90
        double f = HeatExchangerDesign.FCorrection12(150, 100, 30, 90);
        Assert.InRange(f, 0.85, 0.95);
        Assert.Equal(64.9, HeatExchangerDesign.Lmtd(150, 100, 30, 90), 1);
        Assert.Equal(1 - System.Math.Exp(-2), HeatExchangerDesign.EffectivenessCounterflow(2, 0), 9);
        double eps = HeatExchangerDesign.EffectivenessCounterflow(1.5, 0.6);
        Assert.Equal(1.5, HeatExchangerDesign.NtuCounterflow(eps, 0.6), 9);
        Assert.True(HeatExchangerDesign.EffectivenessShell12(1.5, 0.6) < eps);
    }

    [Fact]
    public void HeatExchanger_Unit_EnergyBalanceCloses()
    {
        var comps = new[] { ComponentLibrary.NHeptane, ComponentLibrary.Water };
        var hot = new MaterialStream("hot", comps).SetComposition([1, 0], 50, 420, 500);
        var cold = new MaterialStream("cold", comps).SetComposition([0, 1], 200, 300, 500);
        var ho = new MaterialStream("ho", comps); var co = new MaterialStream("co", comps);
        var hx = new HeatExchanger("E-1", hot, ho, cold, co, ExchangerSpec.ColdOutletTemperature, 320, 400);
        hx.Calculate();
        Assert.Equal(hot.EnthalpyFlowKW + cold.EnthalpyFlowKW, ho.EnthalpyFlowKW + co.EnthalpyFlowKW, 3);
        Assert.True(hx.AreaM2 > 0 && hx.FFactor is > 0.75 and <= 1);
        var hx2 = new HeatExchanger("E-2", hot, ho, cold, co, ExchangerSpec.UA, 20000, 400, ExchangerType.CounterCurrent);
        hx2.Calculate();
        Assert.InRange(hx2.Effectiveness, 0.01, 1.0);
        Assert.Equal(50, hx2.AreaM2, 6);
    }

    [Fact]
    public void GasProcessing_RecycleConverges_AndMassBalances()
    {
        var fs = SampleFlowsheets.GasProcessing();
        var res = fs.Solve();
        Assert.True(res.Converged, $"err={res.FinalError}");
        Assert.Contains("RECYCLE", res.TearStreams);
        Assert.Equal("MIX-100", res.CalculationOrder[0]);
        var (mi, mo) = fs.MassBalance();
        Assert.Equal(mi, mo, 0);
        Assert.True(fs.Stream("RECYCLE").TotalMolarFlow > 0);
        Assert.True(fs.Unit("K-100").PowerKW > 0);
        Assert.True(fs.Stream("SALES GAS").VaporFraction == 1);

        var fs2 = SampleFlowsheets.GasProcessing();
        fs2.TearMethod = TearMethod.SuccessiveSubstitution;
        var res2 = fs2.Solve();
        Assert.True(res2.Converged);
        Assert.Equal(fs.Stream("SALES GAS").TotalMolarFlow, fs2.Stream("SALES GAS").TotalMolarFlow, 2);
    }

    [Fact]
    public void ShortcutColumn_Depropanizer_IsReasonable()
    {
        var comps = new[] { ComponentLibrary.Ethane, ComponentLibrary.Propane, ComponentLibrary.IsoButane, ComponentLibrary.NButane, ComponentLibrary.NPentane };
        var feed = new MaterialStream("F", comps);
        feed.SetComposition([0.05, 0.40, 0.15, 0.25, 0.15], 100, 330, 1700);
        feed.TemperatureK = SimpleThermo.BubblePointK(comps, feed.MoleFractions(), 1700); feed.FlashPT();
        var d = new MaterialStream("D", comps); var b = new MaterialStream("B", comps);
        var col = new ShortcutColumn("T-100", feed, d, b, 1, 2, 0.98, 0.98, 1.3);
        col.Calculate();
        var r = col.Result!;
        Assert.InRange(r.MinimumStages, 5, 30);
        Assert.True(r.TheoreticalStages > r.MinimumStages);
        Assert.InRange(r.FeedStageFromTop, 1, r.TheoreticalStages);
        Assert.True(r.CondenserDutyKW < 0 && r.ReboilerDutyKW > 0);
        Assert.Equal(feed.TotalMolarFlow, d.TotalMolarFlow + b.TotalMolarFlow, 6);
        Assert.True(d[0] > 0.99 * feed[0]); // ethane all overhead
    }

    [Fact]
    public void McCabeThiele_BenzeneToluene()
    {
        // alpha 2.5, xF 0.5, xD 0.95, xB 0.05, saturated liquid: Rmin = 0.6 * ... known ~ 0.89? compute: y*=0.714 -> Rmin=(0.95-0.714)/(0.714-0.5)=1.10
        var r = McCabeThiele.Solve(2.5, 0.5, 0.95, 0.05, 1.5 * 1.1);
        Assert.Equal(1.1, r.MinimumReflux, 2);
        Assert.Equal(System.Math.Log(19 * 19) / System.Math.Log(2.5), r.MinimumStages, 9);
        Assert.InRange(r.Stages, r.MinimumStages, 25);
        Assert.InRange(r.FeedStage, 2, (int)System.Math.Ceiling(r.Stages));
    }

    [Fact]
    public void Reactors_ConversionAndFirstOrderKinetics()
    {
        Assert.Equal(0.5, KineticReactor.FirstOrderConversion(ReactorType.Cstr, 1, 1), 12);
        Assert.Equal(1 - System.Math.Exp(-1), KineticReactor.FirstOrderConversion(ReactorType.Pfr, 1, 1), 12);
        var comps = new[] { ComponentLibrary.Methane, ComponentLibrary.Oxygen, ComponentLibrary.CarbonDioxide, ComponentLibrary.Water, ComponentLibrary.Nitrogen };
        var rx = new Reaction("Combustion", [-1, -2, 1, 2, 0], 0);
        Assert.Equal(-802.3e3, rx.HeatOfReaction298(comps), 1e-6 * 802.3e3);
        var feed = new MaterialStream("F", comps).SetComposition([1, 2.5, 0, 0, 9.4], 100, 298.15, 101.325);
        var o = new MaterialStream("P", comps);
        var r = new ConversionReactor("R", feed, o, rx, 1.0, 298.15);
        r.Calculate();
        Assert.True(r.DutyKW < 0); // exothermic, heat removed
        Assert.Equal(0, o[0], 9);
        var adi = new ConversionReactor("R2", feed, o, rx, 1.0);
        adi.Calculate();
        Assert.True(o.TemperatureK > 1500); // adiabatic flame with 25% excess air
    }

    [Fact]
    public void Sizing_ReliefValve_ControlValve_Npsh_Separator()
    {
        // API 520 Example (SI): W=24270 kg/h, P1=670 kPa, T=348 K, Z=0.9, M=51, k=1.11 -> ~3600-3700 mm2, orifice P
        var rv = EquipmentSizing.ReliefValveGas(24270, 670, 101.3, 348, 51, 1.11, 0.9);
        Assert.True(rv.CriticalFlow);
        Assert.InRange(rv.AreaMm2, 3400, 3900);
        Assert.Equal("P", rv.Orifice);
        var liq = EquipmentSizing.ReliefValveLiquid(6814, 0.9, 1724, 345);
        Assert.InRange(liq.AreaMm2, 2700, 3200);
        var cv = EquipmentSizing.ControlValveLiquid(100, 1000, 800, 1.0);
        Assert.Equal(100 / 0.0865 * System.Math.Sqrt(1.0 / 200), cv.Cv, 6);
        Assert.False(cv.Choked);
        Assert.Equal(100, EquipmentSizing.LiquidCvUs(100, 1, 1), 9);
        double npsh = EquipmentSizing.NpshAvailable(101.325, 3.17, 997, 2.0, 0.5);
        Assert.InRange(npsh, 11.5, 11.6);
        var vs = SeparatorSizing.Vertical(1.0, 0.01, 50, 700);
        Assert.True(vs.DiameterM > 0.5 && vs.LengthM > vs.DiameterM);
        var hs = SeparatorSizing.Horizontal(1.0, 0.02, 50, 700, 5);
        Assert.InRange(hs.SlendernessRatio, 3 - 1e-9, 5 + 1e-9);
    }
}
