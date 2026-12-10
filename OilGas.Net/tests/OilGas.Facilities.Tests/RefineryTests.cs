using OilGas.Refinery;

namespace OilGas.Facilities.Tests;

public class RefineryTests
{
    [Fact]
    public void Simplex_ClassicMaximization_WithShadowPrices()
    {
        var lp = new LinearProgram(2);
        lp.Objective[0] = 3; lp.Objective[1] = 5;
        lp.AddConstraint([1, 0], ConstraintType.LessOrEqual, 4);
        lp.AddConstraint([0, 2], ConstraintType.LessOrEqual, 12);
        lp.AddConstraint([3, 2], ConstraintType.LessOrEqual, 18);
        var s = lp.Solve();
        Assert.Equal(LpStatus.Optimal, s.Status);
        Assert.Equal(36, s.ObjectiveValue, 9);
        Assert.Equal(2, s.X[0], 9); Assert.Equal(6, s.X[1], 9);
        Assert.Equal(0, s.ShadowPrices[0], 9); Assert.Equal(1.5, s.ShadowPrices[1], 9); Assert.Equal(1, s.ShadowPrices[2], 9);
    }

    [Fact]
    public void Simplex_MixedConstraints_InfeasibleAndUnbounded()
    {
        var lp = new LinearProgram(2, maximize: false);
        lp.Objective[0] = 2; lp.Objective[1] = 3;
        lp.AddConstraint([1, 1], ConstraintType.GreaterOrEqual, 4);
        lp.AddConstraint([1, 3], ConstraintType.GreaterOrEqual, 6);
        lp.AddUpperBound(0, 3);
        var s = lp.Solve();
        Assert.Equal(LpStatus.Optimal, s.Status);
        Assert.Equal(9, s.ObjectiveValue, 9);

        var eq = new LinearProgram(2);
        eq.Objective[0] = 1; eq.Objective[1] = 1;
        eq.AddConstraint([1, 2], ConstraintType.Equal, 4);
        eq.AddUpperBound(0, 2);
        var se = eq.Solve();
        Assert.Equal(3, se.ObjectiveValue, 9);
        Assert.Equal(0.5, se.ShadowPrices[1], 9);
        Assert.Equal(0.5, se.ShadowPrices[0], 9);

        var inf = new LinearProgram(1);
        inf.Objective[0] = 1;
        inf.AddConstraint([1], ConstraintType.GreaterOrEqual, 5);
        inf.AddConstraint([1], ConstraintType.LessOrEqual, 3);
        Assert.Equal(LpStatus.Infeasible, inf.Solve().Status);

        var unb = new LinearProgram(2);
        unb.Objective[0] = 1;
        unb.AddConstraint([1, -1], ConstraintType.LessOrEqual, 1);
        Assert.Equal(LpStatus.Unbounded, unb.Solve().Status);
    }

    [Fact]
    public void Assay_CutsCloseMassAndSulfurBalance()
    {
        var a = SampleAssays.ArabLight();
        var cuts = a.Cuts(CrudeAssay.StandardCuts);
        double vol = 0, mass = 0, s = 0;
        foreach (var c in cuts) { vol += c.VolumePercent; mass += c.MassPercent; s += c.MassPercent * c.SulfurWtPct / 100; }
        Assert.Equal(100, vol, 6);
        Assert.Equal(100, mass, 6);
        Assert.Equal(a.SulfurWtPct, s, 6);
        var naphtha = cuts[2]; var vr = cuts[^1];
        Assert.True(naphtha.SpecificGravity < vr.SpecificGravity);
        Assert.True(naphtha.SulfurWtPct < a.SulfurWtPct && vr.SulfurWtPct > a.SulfurWtPct);
        Assert.InRange(a.CutYieldVolumePercent(370, 550), 20, 30);
        // Riazi-Daubert for n-heptane (Tb 98.4 C, SG 0.688) ~ 100
        Assert.InRange(PetroleumCorrelations.RiaziDaubertMolarMass(98.4, 0.688), 95, 106);
        Assert.Equal(0.8581, PetroleumCorrelations.SpecificGravityFromApi(33.4), 4);
    }

    [Fact]
    public void D86_Tbp_RoundTrip()
    {
        double[] d86 = [180, 210, 230, 250, 270, 300, 315];
        var tbp = DistillationConversion.D86ToTbp(d86);
        var back = DistillationConversion.TbpToD86(tbp);
        for (int i = 0; i < 7; i++) Assert.Equal(d86[i], back[i], 8);
        Assert.InRange(tbp[3], 250, 258);    // TBP50 slightly above D86 50
        Assert.True(tbp[0] < d86[0]);         // TBP IBP below D86 IBP (wider TBP curve)
        Assert.True(tbp[6] - tbp[0] > d86[6] - d86[0]);
    }

    [Fact]
    public void Adu_Vdu_MassBalance()
    {
        var a = SampleAssays.Brent();
        var adu = new AtmosphericDistillationUnit(100_000).Run(a, 80_000);
        Assert.Equal(0, adu.MassClosureError, 9);
        double v = 0; foreach (var p in adu.Products) v += p.VolumeBpd;
        Assert.Equal(80_000, v, 3);
        var vdu = new VacuumDistillationUnit(60_000).Run(a, adu.Product("AtmResidue"));
        Assert.Equal(0, vdu.MassClosureError, 9);
        Assert.True(vdu.Product("VGO").WatsonK > 10);
        var limited = new AtmosphericDistillationUnit(50_000).Run(a, 80_000);
        Assert.Equal(50_000, limited.Feed.VolumeBpd, 6);
        Assert.NotNull(limited.Bypass);
    }

    [Fact]
    public void Fcc_YieldsAreTypical_AndRespondToSeverity()
    {
        var vgo = RefineryStream.Liquid("VGO", 20_000, 0.91, 1.5, 0, 460, 0.5);
        var fcc = new FccUnit(30_000);
        var r = fcc.Run(vgo, 6, 520);
        Assert.InRange(r.ConversionWtPct, 65, 82);
        double gaso = r.Unit.Product("FccGasoline").MassTpd / vgo.MassTpd * 100;
        double coke = r.Unit.Product("Coke").MassTpd / vgo.MassTpd * 100;
        Assert.InRange(gaso, 40, 56);
        Assert.InRange(coke, 3, 8);
        Assert.Equal(0, r.Unit.MassClosureError, 9);
        var hot = fcc.Run(vgo, 8, 535);
        Assert.True(hot.ConversionWtPct > r.ConversionWtPct);
        Assert.True(hot.GasolineRon > r.GasolineRon);
    }

    [Fact]
    public void Coker_Hydrocracker_Reformer_Balances()
    {
        var (coke, gas, nap, go) = DelayedCoker.Yields(20);
        Assert.Equal(32, coke, 9); Assert.Equal(10.68, gas, 9); Assert.Equal(18.15, nap, 9); Assert.Equal(39.17, go, 9);
        var vr = RefineryStream.Liquid("VR", 10_000, 1.02, 4.0, 0, 650, 20);
        var ck = new DelayedCoker(20_000).Run(vr);
        Assert.Equal(0, ck.MassClosureError, 9);

        var vgo = RefineryStream.Liquid("VGO", 10_000, 0.92, 2.0, 0, 460);
        var hck = new Hydrocracker(20_000).Run(vgo, 0.8);
        Assert.True(hck.HydrogenTpd < 0);
        Assert.Equal(0, hck.MassClosureError, 9);
        Assert.Equal(700 + 1200 + 400, Hydrocracker.HydrogenScfPerBbl(0.8, 2.0), 9);
        Assert.True(hck.Product("HckDiesel").SulfurWtPct <= 0.001);

        var hn = RefineryStream.Liquid("HN", 15_000, 0.75, 0.05, 0, 135);
        var rf = new CatalyticReformer(20_000);
        var r95 = rf.Run(hn, 95, 55); var r100 = rf.Run(hn, 100, 55);
        Assert.Equal(0, r95.MassClosureError, 9);
        Assert.True(r100.Product("Reformate").VolumeBpd < r95.Product("Reformate").VolumeBpd);
        Assert.True(r100.Product("Hydrogen").MassTpd > r95.Product("Hydrogen").MassTpd);
    }

    [Fact]
    public void Blending_Rules()
    {
        Assert.Equal(55, Blending.Rvp([1, 1], [55, 55]), 9);
        double rvp = Blending.Rvp([0.9, 0.1], [50, 400]);
        Assert.InRange(rvp, 85.0, 100.0); // Chevron index blends above linear (85)
        Assert.Equal(10, Blending.Viscosity([0.3, 0.7], [10, 10]), 9);
        double v = Blending.Viscosity([0.5, 0.5], [3, 380]);
        Assert.InRange(v, 10, 60); // strongly sub-linear
        Assert.Equal(49.9, Blending.CetaneIndexD976(850, 280), 1);
        Assert.Equal(45.2, Blending.CetaneIndexD4737(850, 215, 260, 310), 9);
        var (ron, mon) = Blending.EthylRt70([1, 1], [98, 92], [88, 80], [0, 30], [60, 25]);
        Assert.InRange(ron, 94.5, 97);
        Assert.InRange(mon, 83.5, 86);
        Assert.Equal(95, Blending.LinearByVolume([1, 1], [98, 92]), 9);
        Assert.Equal(1.5, Blending.ByMass([1, 1], [0.5, 1.0], [0, 2.25]), 9);
    }

    [Fact]
    public void SpecCheck_FlagsViolations()
    {
        var props = new Dictionary<string, double> { ["RON"] = 91.2, ["RvpKPa"] = 55, ["SulfurWtPct"] = 0.004, ["AromaticsVolPct"] = 30 };
        var r = ProductSpecs.Check(ProductSpecs.Gasoline92, props);
        Assert.False(r.OnSpec);
        Assert.Single(r.Violations);
        Assert.Equal("RON", r.Violations[0].Property);
        Assert.Contains("OlefinsVolPct", r.Missing);
    }

    [Fact]
    public void RefineryModel_ClosesMass_AndPlannerPicksBestCrude()
    {
        var model = new RefineryModel();
        var res = model.Run(SampleAssays.ArabLight(), 90_000);
        Assert.InRange(res.MassClosurePct, 99.99, 100.01);
        Assert.True(res.Pool("Gasoline").VolumeBpd > 0 && res.Pool("Diesel").VolumeBpd > 0);
        Assert.InRange(res.Pool("Gasoline").Ron, 80, 100);
        Assert.True(double.IsFinite(res.MarginUsdPerBbl));

        var prices = new RefineryPrices();
        var opts = new[]
        {
            model.ToCrudeOption(SampleAssays.Brent(), 82, 80_000),
            model.ToCrudeOption(SampleAssays.Maya(), 62, 60_000),
            model.ToCrudeOption(SampleAssays.Minas(), 79, 40_000),
        };
        var plan = RefineryPlanner.Optimize(opts, RefineryModel.Markets(prices), model.UnitCapacities());
        Assert.Equal(LpStatus.Optimal, plan.Status);
        double total = 0; foreach (var v in plan.CrudeRatesBpd.Values) total += v;
        Assert.True(total <= 100_000 + 1e-6);
        Assert.True(plan.MarginUsdPerDay > 0);
        foreach (var u in plan.UnitUtilization.Values) Assert.True(u <= 1 + 1e-9);
        Assert.NotEmpty(plan.BindingConstraints);
    }
}
