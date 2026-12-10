using OilGas.Pipeline;

namespace OilGas.Facilities.Tests;

public class PipelineTests
{
    [Fact]
    public void Friction_ColebrookAndSwameeJain()
    {
        double re = 1e5, rr = 1e-4;
        double f = Friction.Colebrook(re, rr);
        double rhs = -2 * System.Math.Log10(rr / 3.7 + 2.51 / (re * System.Math.Sqrt(f)));
        Assert.Equal(1 / System.Math.Sqrt(f), rhs, 9);
        Assert.Equal(f, Friction.SwameeJain(re, rr), 0.02 * f);
        Assert.Equal(64.0 / 1000, Friction.Darcy(1000, rr), 12);
        Assert.InRange(f, 0.018, 0.020); // Moody chart
    }

    [Fact]
    public void LiquidPipeline_ProfileAndPumpStations()
    {
        var line = new LiquidPipeline([0, 50, 100, 150, 200], [0, 100, 50, 300, 20], 0.5, 45e-6);
        double q = 1000, rho = 850, mu = 10;
        var h = line.Hydraulics(q, rho, mu);
        Assert.True(h.Reynolds > 4000);
        double expected = h.FrictionFactor / 0.5 * rho * h.VelocityMps * h.VelocityMps / 2; // Pa/m
        Assert.Equal(expected, h.FrictionGradientKPaPerKm, 9);
        double pin = line.RequiredInletPressureKPa(q, rho, mu, 500);
        var prof = line.Profile(q, rho, mu, pin);
        Assert.Equal(500, prof.PressureKPa[^1], 6);
        Assert.Equal(prof.PressureKPa[0] / (rho * 9.80665 / 1000) + 0, prof.HydraulicGradeLineM[0], 6);
        var plan = line.PumpStations(q, rho, mu, 9000, 300, 300);
        Assert.True(plan.Count >= 1);
        Assert.True(plan.DeliveryPressureKPa >= 300);
        Assert.True(plan.TotalPowerKW > 0);
        for (int i = 1; i < plan.Count; i++) Assert.True(plan.LocationsKm[i] > plan.LocationsKm[i - 1]);
    }

    [Fact]
    public void GasZFactor_DakAndPapay()
    {
        // Standing-Katz chart: Tpr = 1.5, Ppr = 2.0 -> Z ~ 0.82; Ppr = 3 -> ~0.77
        Assert.InRange(GasCorrelations.ZDakReduced(1.5, 2.0), 0.80, 0.84);
        Assert.InRange(GasCorrelations.ZDakReduced(1.5, 3.0), 0.75, 0.80);
        Assert.Equal(1.0, GasCorrelations.ZDakReduced(1.5, 0), 9);
        double zd = GasCorrelations.ZDak(7000, 300, 0.65), zp = GasCorrelations.ZPapay(7000, 300, 0.65);
        Assert.Equal(zd, zp, 0.03);
        Assert.Equal(2.0 / 3 * (10 + 5 - 50.0 / 15), GasCorrelations.AveragePressure(10, 5), 12);
    }

    [Fact]
    public void GasPipeline_EquationsAreConsistent()
    {
        var pipe = new GasPipeline(100, 590, 0.02, 0.95);
        var gas = new GasProperties(0.6);
        double q = pipe.FlowRate(8000, 6000, gas, 288.15, GasFlowEquation.General);
        Assert.InRange(q, 5e6, 3e7);
        double p2 = pipe.OutletPressure(8000, q, gas, 288.15, GasFlowEquation.General);
        Assert.Equal(6000, p2, 0.5);
        double p1 = pipe.InletPressure(6000, q, gas, 288.15, GasFlowEquation.General);
        Assert.Equal(8000, p1, 0.5);
        foreach (var eq in new[] { GasFlowEquation.AgaFullyTurbulent, GasFlowEquation.Weymouth, GasFlowEquation.PanhandleA, GasFlowEquation.PanhandleB })
        {
            double qe = pipe.FlowRate(8000, 6000, gas, 288.15, eq);
            Assert.InRange(qe / q, 0.6, 1.5);
        }
        // Weymouth is the most conservative of the empirical equations for large lines
        Assert.True(pipe.FlowRate(8000, 6000, gas, 288.15, GasFlowEquation.Weymouth) < pipe.FlowRate(8000, 6000, gas, 288.15, GasFlowEquation.PanhandleB));
        // Uphill line carries less gas
        var uphill = new GasPipeline(100, 590, 0.02, 0.95, 0, 500);
        Assert.True(uphill.FlowRate(8000, 6000, gas, 288.15) < q);
    }

    [Fact]
    public void GasFlow_FieldAndSiFormsAgree()
    {
        double z = 0.9, f = 0.01, g = 0.6;
        // 100 mi, 24 in, 1000 -> 800 psia, 520 R base / 14.73 psia
        double qField = GasFlowEquations.FlowField(GasFlowEquation.General, 1000, 800, g, 520, 100, 24, z, f);
        double qSi = GasFlowEquations.FlowSi(GasFlowEquation.General, PipelineUnits.PsiToKPa(1000), PipelineUnits.PsiToKPa(800), g, PipelineUnits.RankineToK(520),
            PipelineUnits.MileToKm(100), PipelineUnits.InchToMm(24), z, f, 1, 0, PipelineUnits.RankineToK(520), PipelineUnits.PsiToKPa(14.73));
        Assert.Equal(qField * 0.0283168466, qSi, 0.01 * qSi);
        double wf = GasFlowEquations.FlowField(GasFlowEquation.Weymouth, 1000, 800, g, 520, 100, 24, z, f, 0.95);
        double ws = GasFlowEquations.FlowSi(GasFlowEquation.Weymouth, PipelineUnits.PsiToKPa(1000), PipelineUnits.PsiToKPa(800), g, PipelineUnits.RankineToK(520),
            PipelineUnits.MileToKm(100), PipelineUnits.InchToMm(24), z, f, 0.95, 0, PipelineUnits.RankineToK(520), PipelineUnits.PsiToKPa(14.73));
        Assert.Equal(wf * 0.0283168466, ws, 0.01 * ws);
    }

    [Fact]
    public void GasPipeline_TemperatureProfileAndLinePack()
    {
        var pipe = new GasPipeline(150, 590);
        var gas = new GasProperties(0.6);
        double q = 1e7;
        double t0 = pipe.Temperature(0, 330, 288, 2, q, gas), tEnd = pipe.Temperature(150, 330, 288, 2, q, gas);
        Assert.Equal(330, t0, 9);
        Assert.True(tEnd < 330 && tEnd > 288);
        var prof = pipe.Profile(8000, q, gas, 330, 288, 2, 30);
        for (int i = 1; i < prof.PressureKPa.Length; i++) Assert.True(prof.PressureKPa[i] < prof.PressureKPa[i - 1]);
        Assert.True(prof.VelocityMps[^1] > prof.VelocityMps[0]);
        Assert.True(pipe.LinePack(9000, 7000, gas, 288) > pipe.LinePack(6000, 4000, gas, 288));
        Assert.Equal(prof.LinePackSm3, pipe.LinePack(8000, prof.PressureKPa[^1], gas, 310), 0.05 * prof.LinePackSm3);
    }

    [Fact]
    public void Network_LiquidLoop_BalancesFlow()
    {
        var net = new PipelineNetwork(NetworkFluid.Liquid) { LiquidDensity = 998, LiquidViscosityCP = 1 };
        int s = net.AddNode("Source", 0, 600);
        int a = net.AddNode("A", 0, null, 100);
        int b = net.AddNode("B", 5, null, 150);
        int c = net.AddNode("C", 0, null, 80);
        net.AddPipe("S-A", s, a, 2, 300);
        net.AddPipe("A-B", a, b, 1.5, 250);
        net.AddPipe("A-C", a, c, 1.0, 200);
        net.AddPipe("C-B", c, b, 1.2, 200);
        var sol = net.Solve();
        Assert.True(sol.Converged);
        Assert.Equal(330, sol.PipeFlows[0], 1e-4);
        Assert.Equal(330, sol.NodeInjections[s], 1e-4);
        Assert.Equal(-150, sol.NodeInjections[b], 1e-4);
        Assert.True(sol.NodePressuresKPa[b] < sol.NodePressuresKPa[a]);
    }

    [Fact]
    public void Network_GasTwoSources()
    {
        var net = new PipelineNetwork(NetworkFluid.Gas) { Gas = new GasProperties(0.6) };
        int s1 = net.AddNode("S1", 0, 7000);
        int s2 = net.AddNode("S2", 0, 6800);
        int d1 = net.AddNode("D1", 0, null, 3e6);
        int d2 = net.AddNode("D2", 0, null, 2e6);
        net.AddPipe("S1-D1", s1, d1, 40, 400, 0.02);
        net.AddPipe("S2-D2", s2, d2, 30, 350, 0.02);
        net.AddPipe("D1-D2", d1, d2, 20, 300, 0.02);
        var sol = net.Solve();
        Assert.True(sol.Converged);
        Assert.Equal(5e6, sol.NodeInjections[s1] + sol.NodeInjections[s2], 1);
        Assert.True(sol.NodePressuresKPa[d1] < 7000 && sol.NodePressuresKPa[d2] < 6800);
    }

    [Fact]
    public void WaterHammer_InstantClosure_MatchesJoukowsky()
    {
        double a = WaterHammerMoc.WaveSpeed(2.19e9, 998, 0.5, 0.01, 2.07e11);
        Assert.InRange(a, 1000, 1300);
        var moc = new WaterHammerMoc(1000, 0.5, 1000, 0.0001, 20);
        double q0 = 0.2; // v = 1.02 m/s
        var r = moc.SimulateValveClosure(100, q0, 0, 4.0);
        double v0 = q0 / (System.Math.PI * 0.25 / 4);
        Assert.Equal(WaterHammerMoc.Joukowsky(1000, v0), r.JoukowskyRiseM, 9);
        Assert.Equal(100 + r.JoukowskyRiseM, r.MaxHeadM, 0.03 * r.JoukowskyRiseM);
        Assert.Equal(r.Records * r.Nodes, r.HeadHistoryM.Length);
        // slow closure (>> 2L/a) gives a much smaller surge
        var slow = moc.SimulateValveClosure(100, q0, 20, 30);
        Assert.True(slow.MaxHeadM - 100 < 0.2 * r.JoukowskyRiseM);
        // pump trip gives a downsurge at the pump end
        var trip = moc.SimulatePumpTrip(50, q0, 0, 4);
        Assert.Equal(0, trip.UpstreamFlowM3PerS[^1], 12);
        Assert.True(trip.MinHeadEnvelopeM[0] < 50 - 0.9 * r.JoukowskyRiseM);
    }

    [Fact]
    public void GasTransient_SteadyThenPacking()
    {
        var gt = new GasTransientPipeline(100, 500, 0.01, 40, 0.6, 288.15, 0.9);
        var steady = gt.Simulate(7000, _ => 50, 3600, 60);
        Assert.Equal(50, steady.InletFlowKgPerS[^1], 0.5);
        Assert.Equal(steady.LinePackKg[0], steady.LinePackKg[^1], 1e-3 * steady.LinePackKg[0]);
        var pack = gt.Simulate(7000, t => t < 600 ? 50 : 25, 6 * 3600, 60, 5);
        Assert.True(pack.LinePackKg[^1] > pack.LinePackKg[0]);
        Assert.True(pack.OutletPressureKPa[^1] > pack.OutletPressureKPa[0]);
        Assert.InRange(pack.InletFlowKgPerS[^1], 24, 30);
        // inlet flow drops later than the outlet (line pack absorbs the difference)
        int k = System.Array.FindIndex(pack.TimeS, t => t >= 900);
        Assert.True(pack.InletFlowKgPerS[k] > 25.5);
    }

    [Fact]
    public void LeakDetection_CusumNpwAndGradient()
    {
        int n = 600; double dt = 1;
        var qin = new double[n]; var qout = new double[n]; var lp = new double[n];
        var rnd = new System.Random(3);
        for (int i = 0; i < n; i++)
        {
            double noise = (rnd.NextDouble() - 0.5) * 0.02;
            qin[i] = 1.0 + noise;
            qout[i] = i < 300 ? 1.0 : 0.95; // 5 % leak from t = 300 s
            lp[i] = 1000;
        }
        var r = LeakDetection.VolumeBalance(qin, qout, lp, dt, 0.01, 0.5);
        Assert.InRange(r.AlarmIndex, 300, 340);
        Assert.Equal(0.05, r.EstimatedLeakRate, 0.02);

        double x = LeakDetection.NegativePressureWaveLocation(50_000, 1000, 15, 35);
        Assert.Equal(15_000, x, 6);
        var p = new double[200];
        for (int i = 0; i < 200; i++) p[i] = i < 120 ? 5000 : 4900;
        Assert.InRange(LeakDetection.DetectPressureDrop(p, 0.1, 50), 11.8, 12.0);
        // gradients: upstream 2 kPa/km over 0..L, downstream 1 kPa/km; leak at 40 km on a 100 km line
        double pin = 6000, pl = pin - 2 * 40, pout = pl - 1 * 60;
        Assert.Equal(40, LeakDetection.PressureGradientIntersection(0, pin, 10, pin - 20, 90, pout + 10, 100, pout), 9);
        Assert.Equal(40, LeakDetection.LeakLocationFromGradients(100, pin, pout, 2, 1), 9);
    }

    [Fact]
    public void Integrity_MaopWallAndCorrosion()
    {
        double p = PipeIntegrity.MaopB318(323.9, 6.35, 359, LocationClass.Class1Division2);
        Assert.Equal(2 * 359 * 6.35 * 0.72 / 323.9, p, 9);
        Assert.Equal(6.35, PipeIntegrity.WallThicknessB318(p, 323.9, 359, LocationClass.Class1Division2), 9);
        Assert.Equal(0.967, PipeIntegrity.TemperatureDerating(149), 9);
        Assert.Equal(PipeIntegrity.MaopB314(323.9, 6.35, 359), p, 9);
        double d = 610, t = 9.5, smys = 414;
        var b = PipeIntegrity.B31G(d, t, smys, 4, 150, 6.0);
        var m = PipeIntegrity.ModifiedB31G(d, t, smys, 4, 150, 6.0);
        Assert.True(m.FailurePressureMPa > b.FailurePressureMPa);
        Assert.True(m.FailurePressureMPa < 2 * m.FlowStressMPa * t / d);
        var deeper = PipeIntegrity.ModifiedB31G(d, t, smys, 7, 150);
        Assert.True(deeper.FailurePressureMPa < m.FailurePressureMPa);
        // RSTRENG: rectangular profile is more severe than 0.85dL; a tapered profile is less severe than the rectangle
        double[] xs = [0, 25, 50, 75, 100, 125, 150];
        var rect = PipeIntegrity.Rstreng(d, t, smys, xs, [4, 4, 4, 4, 4, 4, 4]);
        var taper = PipeIntegrity.Rstreng(d, t, smys, xs, [0, 1.5, 3, 4, 3, 1.5, 0]);
        Assert.True(rect.FailurePressureMPa <= m.FailurePressureMPa + 1e-9);
        Assert.True(taper.FailurePressureMPa > rect.FailurePressureMPa);
        Assert.False(PipeIntegrity.ModifiedB31G(d, t, smys, 8, 150).Acceptable); // d/t > 0.8
    }
}
