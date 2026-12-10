using OilGas.Production;
using OilGas.Thermo;

namespace OilGas.Fluids.Tests;

public class ProductionTests
{
    [Fact]
    public void Vogel_BrownExample()
    {
        // Brown (1984): Pr = 2400 psia, test 100 STB/d at 1800 psia → qmax = 250 STB/d
        var ipr = VogelIpr.FromTest(2400, 100, 1800);
        Assert.Equal(250, ipr.MaxRate, 6);
        Assert.Equal(1800, ipr.FlowingPressure(100), 6);
        // at pwf = 800: q = 250(1 − 0.2/3 − 0.8/9) = 211.1
        Assert.Equal(211.11, ipr.Rate(800), 2);
    }

    [Fact]
    public void CompositeIpr_ContinuousAtBubblePoint()
    {
        var ipr = CompositeVogelIpr.FromTest(3000, 2000, 500, 2500); // J = 1
        Assert.Equal(1.0, ipr.ProductivityIndex, 9);
        Assert.Equal(1000, ipr.Rate(2000), 6);
        Assert.Equal(1000 + 2000 / 1.8, ipr.AbsoluteOpenFlow, 6);
        Assert.Equal(1500, ipr.FlowingPressure(ipr.Rate(1500)), 6);
        Assert.Equal(800, ipr.FlowingPressure(ipr.Rate(800)), 6);
    }

    [Fact]
    public void Backpressure_And_Jones_FitRecoverParameters()
    {
        double pr = 2000;
        double[] pwf = [1800, 1500, 1200, 800];
        var q = new double[4];
        for (int i = 0; i < 4; i++) q[i] = 0.05 * Math.Pow(pr * pr - pwf[i] * pwf[i], 0.75);
        var bp = GasBackpressureIpr.FromTests(pr, q, pwf);
        Assert.Equal(0.75, bp.N, 6);
        Assert.Equal(0.05, bp.C, 6);

        var j = new JonesIpr(pr, 50, 0.02);
        for (int i = 0; i < 4; i++) q[i] = j.Rate(pwf[i]);
        var fit = JonesIpr.FromTests(pr, q, pwf);
        Assert.Equal(50, fit.A, 4);
        Assert.Equal(0.02, fit.B, 6);
        Assert.Equal(1200, j.FlowingPressure(j.Rate(1200)), 6);
    }

    private static BlackOilFluid Fluid() => new(35, 0.75, 400, 180);

    [Fact]
    public void Traverse_SinglePhaseWater_IsHydrostaticPlusFriction()
    {
        var fluid = new BlackOilFluid(35, 0.75, 0.0001, 150);
        var tubing = new TubingString(5000, 2.441);
        var trav = new PressureTraverse(fluid, tubing, new BeggsBrill());
        var rates = FlowRates.FromLiquid(100, 1.0, 0);
        double pwf = trav.BottomholePressure(rates, 100, 150, 150);
        // water at 150 °F: ρ ≈ 62.37/Bw(≈1.016) ≈ 61.4 lbm/ft³ → 0.426 psi/ft
        double rhoW = WaterPvt.StandardDensityLbmFt3(0) / WaterPvt.Fvf(1200, 150);
        double expected = 100 + rhoW / 144 * 5000;
        Assert.InRange(pwf, expected - 5, expected + 15); // friction is small at 100 bbl/d
    }

    [Fact]
    public void Traverse_BeggsBrill_And_HagedornBrown_AreConsistent()
    {
        var tubing = new TubingString(8000, 2.441);
        var rates = FlowRates.FromLiquid(1000, 0.3, 400);
        double pBB = new PressureTraverse(Fluid(), tubing, new BeggsBrill()).BottomholePressure(rates, 200, 100, 180);
        double pHB = new PressureTraverse(Fluid(), tubing, new HagedornBrown()).BottomholePressure(rates, 200, 100, 180);
        Assert.InRange(pBB, 1500, 3400);
        Assert.InRange(pHB, 1500, 3400);
        Assert.InRange(pBB / pHB, 0.8, 1.25);
        // gas makes the column lighter than dead liquid
        double deadLiquid = 200 + 0.433 * 0.9 * 8000;
        Assert.True(pBB < deadLiquid + 300);
    }

    [Fact]
    public void BeggsBrill_FlowPatternMap()
    {
        Assert.Equal(FlowPattern.Segregated, BeggsBrill.Pattern(0.05, 0.01));
        Assert.Equal(FlowPattern.Distributed, BeggsBrill.Pattern(0.5, 1000));
        Assert.Equal(FlowPattern.Intermittent, BeggsBrill.Pattern(0.2, 10));
    }

    [Fact]
    public void Nodal_OperatingPointSatisfiesBothCurves()
    {
        var ipr = new CompositeVogelIpr(3500, 1800, 2.0);
        var well = new WellSystem(ipr, Fluid(), new TubingString(7000, 2.441), new BeggsBrill(), 150, 100, 180, waterCut: 0.2);
        var op = well.Solve();
        Assert.True(op.Found);
        Assert.InRange(op.Rate, 200, ipr.AbsoluteOpenFlow);
        Assert.InRange(Math.Abs(op.FlowingPressurePsia - well.OutflowPwf(op.Rate)), 0, 2.0);
        // lower wellhead pressure → more production
        var sens = well.WellheadPressureSensitivity(100, 300);
        Assert.True(sens[0].Point.Rate > sens[1].Point.Rate);
        var curves = well.Curves(10);
        Assert.Equal(10, curves.Rates.Length);
    }

    [Fact]
    public void Arps_AnalyticalRelations()
    {
        var h = ArpsDecline.Hyperbolic(1000, 0.002, 0.5);
        double t = 1000;
        double q = h.Rate(t);
        Assert.Equal(1000 / Math.Pow(1 + 0.5 * 0.002 * t, 2), q, 9);
        double np = Math.Pow(1000, 0.5) / (0.5 * 0.002) * (Math.Pow(1000, 0.5) - Math.Pow(q, 0.5));
        Assert.Equal(np, h.Cumulative(t), 6);
        Assert.Equal(t, h.TimeToRate(q), 6);
        var e = ArpsDecline.Exponential(500, 0.001);
        Assert.Equal((500 - 10) / 0.001, e.Eur(10), 6);
        Assert.Equal(0.1053605, Decline.NominalFromEffective(0.1, 0), 5);
    }

    [Fact]
    public void Arps_FitRecoversSyntheticHyperbolic()
    {
        var truth = ArpsDecline.Hyperbolic(1200, 0.003, 0.6);
        int n = 36;
        var t = new double[n]; var q = new double[n];
        for (int i = 0; i < n; i++) { t[i] = 30.4375 * i; q[i] = truth.Rate(t[i]) * (1 + 0.01 * Math.Sin(i)); }
        var fit = DeclineFit.FitArps(t, q);
        Assert.InRange(fit.Model.Qi, 1150, 1250);
        Assert.InRange(fit.Model.B, 0.45, 0.75);
        Assert.InRange(fit.Model.Di, 0.0025, 0.0036);
        Assert.True(fit.RSquared > 0.99);
    }

    [Fact]
    public void Duong_FitAndModifiedHyperbolic()
    {
        var truth = new DuongDecline(800, 1.2, 1.15);
        var t = new double[40]; var q = new double[40];
        for (int i = 0; i < 40; i++) { t[i] = 1 + 15 * i; q[i] = truth.Rate(t[i]); }
        var fit = DeclineFit.FitDuong(t, q);
        Assert.True(fit.RSquared > 0.99);
        Assert.InRange(fit.Model.M, 1.05, 1.25);

        var mh = new ModifiedHyperbolicDecline(1000, 0.003, 1.2, 0.0002);
        double ts = mh.SwitchTimeDays;
        Assert.Equal((0.003 / 0.0002 - 1) / (1.2 * 0.003), ts, 6);
        Assert.Equal(mh.Rate(ts) * Math.Exp(-0.0002 * 100), mh.Rate(ts + 100), 6);
        Assert.True(mh.Cumulative(ts + 1000) > mh.Cumulative(ts));
    }

    [Fact]
    public void Forecast_WithDowntimeProducesLessPerPeriod()
    {
        var model = ArpsDecline.Exponential(1000, 0.001);
        var full = ProductionForecast.Generate(model, 12);
        var down = ProductionForecast.Generate(model, 12, uptimeFraction: 0.9);
        Assert.Equal(model.Cumulative(12 * ProductionForecast.DaysPerMonth), full[^1].CumulativeVolume, 6);
        Assert.True(down[0].Volume < full[0].Volume);
        Assert.Equal(model.Cumulative(12 * ProductionForecast.DaysPerMonth * 0.9), down[^1].CumulativeVolume, 6);
        var limited = ProductionForecast.Generate(model, 1000, economicLimitRate: 100);
        Assert.Equal(model.Eur(100), limited[^1].CumulativeVolume, 3);
    }

    [Fact]
    public void Esp_DesignMatchesHandCalculation()
    {
        var pump = new EspPumpCurve(BepRateBblD: 2000, BepHeadPerStageFt: 45, ShutoffHeadPerStageFt: 60, MaxRateBblD: 3200, BepEfficiency: 0.68);
        Assert.Equal(60, pump.HeadPerStageFt(0), 9);
        Assert.Equal(45, pump.HeadPerStageFt(2000), 9);
        Assert.Equal(0, pump.HeadPerStageFt(3200), 9);
        var input = new EspDesignInput(2000, 6000, 514.696, 114.696, 1.0, 2.441, pump);
        var r = EspDesign.Design(input);
        Assert.Equal(6000 - 500 / 0.433, r.NetVerticalLiftFt, 6);
        Assert.Equal(100 / 0.433, r.TubingHeadFt, 6);
        Assert.InRange(r.FrictionLossFt / 6, 30, 40); // ~35 ft/1000 ft for 2000 bbl/d in 2.441" tubing
        Assert.Equal((int)Math.Ceiling(r.TotalDynamicHeadFt / 45), r.Stages);
        Assert.True(r.BrakeHp > r.HydraulicHp && r.MotorHp > r.BrakeHp);
        var p50 = pump.AtFrequency(50);
        Assert.Equal(45 * 25.0 / 36, p50.HeadPerStageFt(2000 * 50.0 / 60), 6);
    }

    [Fact]
    public void RodPump_MillsLoads()
    {
        var r = RodPump.Analyze(new RodPumpInput(5000, 1.5, 100, 10, 0.75, 1.0));
        double wr = RodPump.RodWeightLbPerFt(0.75) * 5000; // ≈ 1.634 lb/ft (API 11B)
        double alpha = 100 * 100 / 70500.0;
        Assert.Equal(wr, r.RodWeightAirLbf, 0);
        Assert.Equal(alpha, r.AccelerationFactor, 9);
        Assert.Equal(wr * (1 - alpha - 0.127), r.MinimumPolishedRodLoadLbf, 0);
        Assert.True(r.PeakPolishedRodLoadLbf > r.FluidLoadLbf + wr);
        Assert.InRange(r.PlungerStrokeIn, 85, 105);
        Assert.Equal(0.1166 * r.PlungerStrokeIn * 10 * 2.25, r.PumpDisplacementBblD, 6);
    }

    [Fact]
    public void Pcp_RateAndTorque()
    {
        var pcp = new ProgressingCavityPump(1.0, 2000, 0.2, 0);
        Assert.Equal(300 * 0.9, pcp.Rate(300, 1000), 9);
        Assert.Equal(0.08936 * 1500, pcp.HydraulicTorqueFtLbf(1500), 9);
        Assert.Equal(300, pcp.RequiredRpm(pcp.Rate(300, 1000), 1000), 6);
        // shaft power ≈ hydraulic power / volumetric efficiency for frictionless pump
        Assert.InRange(pcp.HydraulicHp(300, 1000) / pcp.ShaftHp(300, 1000), 0.85, 0.95);
    }

    [Fact]
    public void GasLift_DesignFindsInjectionDepthAndRate()
    {
        var fluid = new BlackOilFluid(30, 0.7, 150, 190);
        var ipr = new ProductivityIndexIpr(2600, 1.5);
        var well = new WellSystem(ipr, fluid, new TubingString(8000, 2.441), new BeggsBrill(), 150, 100, 190, waterCut: 0.5) { Segments = 30 };
        var gl = GasLift.Design(well, 1200, 1200);
        Assert.True(gl.Feasible, gl.Message);
        Assert.InRange(gl.InjectionDepthFt, 1000, 8000);
        Assert.True(gl.InjectionDepthFt <= gl.BalancePointDepthFt + 1e-6);
        Assert.True(gl.RequiredTotalGlrScfStb > gl.FormationGlrScfStb);
        Assert.True(gl.InjectionGasRateMscfD > 0);
        Assert.InRange(gl.CasingPressureAtInjectionPsia - gl.TubingPressureAtInjectionPsia, 99, 101);
    }
}
