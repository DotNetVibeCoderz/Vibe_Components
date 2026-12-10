using OilGas.Numerics;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

namespace OilGas.Engineering.Tests;

public class ReservoirTests
{
    [Fact]
    public void Volumetrics_DeterministicAndMonteCarlo()
    {
        Assert.Equal(7758.0 * 1000 * 50 * 0.2 * 0.75 / 1.2, Volumetrics.Ooip(1000, 50, 0.2, 0.25, 1.2), 3);
        var cst = Volumetrics.MonteCarlo(new VolumetricDistributions(new Constant(1000), new Constant(50), new Constant(0.2), new Constant(0.25),
            new Constant(1.2), new Constant(0.3)), iterations: 100);
        Assert.Equal(Volumetrics.Ooip(1000, 50, 0.2, 0.25, 1.2), cst.InPlace.P50, 3);
        var mc = Volumetrics.MonteCarlo(new VolumetricDistributions(new TriangularDist(800, 1000, 1500), LogNormalDist.FromP90P10(30, 80),
            new NormalDist(0.2, 0.02), new UniformDist(0.2, 0.35), new Constant(1.25), new TriangularDist(0.2, 0.3, 0.45)));
        Assert.True(mc.InPlace.P90 < mc.InPlace.P50 && mc.InPlace.P50 < mc.InPlace.P10);
        var cat = Volumetrics.Categorize(mc);
        Assert.Equal(mc.Recoverable!.P90, cat.Proved1P);
        Assert.True(cat.Probable > 0 && cat.Possible > 0);
        Assert.Equal(3, cat.Rows.Count);
        double g = Volumetrics.Ogip(640, 40, 0.18, 0.3, Volumetrics.GasFvf(0.9, 200, 3000));
        Assert.True(g > 1e10);
    }

    private static (MbalPoint[] pts, MbalInitial ini) SyntheticOil(double n, double m, double cw, double cf)
    {
        var ini = new MbalInitial(3000, 1.35, 600, 0.00095, 0.2, cw, cf);
        double[] p = [2800, 2600, 2400, 2200, 2000, 1800];
        var pts = new MbalPoint[p.Length];
        for (int i = 0; i < p.Length; i++)
        {
            double f = (3000 - p[i]) / 1000.0;
            double bo = 1.35 - 0.12 * f, rs = 600 - 180 * f, bg = 0.00095 * 3000 / p[i] * (1 + 0.02 * f);
            double np = 0.02 * n * (i + 1);
            var tmp = new MbalPoint(p[i], np, 0, 0, bo, rs, bg);
            var (_, eo, eg, efw) = HavlenaOdeh.Terms([tmp], ini, m);
            double et = eo[0] + m * eg[0] + efw[0];
            double gp = (n * et - np * (bo - rs * bg)) / bg;
            pts[i] = tmp with { GpScf = gp };
        }
        return (pts, ini);
    }

    [Fact]
    public void HavlenaOdeh_RecoversOoipAndGasCap()
    {
        var (pts, ini) = SyntheticOil(10e6, 0, 3e-6, 4e-6);
        var r = HavlenaOdeh.SolveKnownGasCap(pts, ini);
        Assert.Equal(10e6, r.OoipStb, 10e6 * 1e-6);
        Assert.True(r.RSquared > 0.9999);

        var (pts2, ini2) = SyntheticOil(20e6, 0.4, 0, 0);
        var r2 = HavlenaOdeh.SolveUnknownGasCap(pts2, ini2);
        Assert.Equal(20e6, r2.OoipStb, 20e6 * 1e-6);
        Assert.Equal(0.4, r2.GasCapRatio, 6);
    }

    [Fact]
    public void HavlenaOdeh_WaterInfluxWithAquifer()
    {
        var aq = new CarterTracyAquifer(3000, 0.25, 8e-6, 60, 3000, 200);
        var (pts0, ini) = SyntheticOil(15e6, 0, 3e-6, 4e-6);
        double[] t = new double[pts0.Length + 1]; double[] pr = new double[pts0.Length + 1];
        t[0] = 0; pr[0] = 3000;
        for (int i = 0; i < pts0.Length; i++) { t[i + 1] = 180 * (i + 1); pr[i + 1] = pts0[i].PressurePsia; }
        var we = aq.CumulativeInflux(t, pr);
        Assert.True(we[^1] > we[1] && we[1] > 0);
        // add influx into withdrawal: extra production of water equals We is equivalent to F = N·Et + We
        var pts = new MbalPoint[pts0.Length];
        var weAt = new double[pts0.Length];
        for (int i = 0; i < pts.Length; i++)
        {
            weAt[i] = we[i + 1];
            pts[i] = pts0[i] with { WpStb = weAt[i] / pts0[i].Bw };
        }
        var r = HavlenaOdeh.SolveWithWaterInflux(pts, ini, weAt);
        Assert.Equal(15e6, r.OoipStb, 15e6 * 1e-4);
        Assert.Equal(1.0, r.AquiferConstant, 4);
    }

    [Fact]
    public void Aquifers_FetkovichBoundedAndEdwardsContinuous()
    {
        var fk = new FetkovichAquifer(3000, 5e8, 7e-6, 20);
        double[] t = [0, 100, 200, 400, 800, 1600, 3200, 6400];
        double[] p = [3000, 2900, 2800, 2700, 2600, 2600, 2600, 2600];
        var we = fk.CumulativeInflux(t, p);
        for (int i = 1; i < we.Length; i++) Assert.True(we[i] >= we[i - 1]);
        Assert.True(we[^1] <= fk.MaxInfluxBbl * 400 / 3000 + 1);
        var a = CarterTracyAquifer.Edwards(499.999); var b = CarterTracyAquifer.Edwards(500.001);
        Assert.Equal(a.pD, b.pD, 2);
    }

    [Fact]
    public void GasPz_RecoversOgip()
    {
        double G = 50e9;
        double[] gp = [0, 5e9, 10e9, 15e9, 20e9];
        var p = new double[gp.Length]; var z = new double[gp.Length];
        for (int i = 0; i < gp.Length; i++) { z[i] = 0.85 + 0.02 * i; p[i] = 4000 * (1 - gp[i] / G) * z[i]; }
        var r = GasMaterialBalance.PzPlot(p, z, gp);
        Assert.Equal(G, r.OgipScf, G * 1e-9);
        Assert.Equal(0.75, r.RecoveryFactorAt(1000), 9);
    }

    private static readonly WellTestProperties Wt = new(500, 1.2, 1.5, 30, 0.2, 1.5e-5, 0.3);

    [Fact]
    public void WellTest_ExponentialIntegralAndLineSource()
    {
        Assert.Equal(0.219383934395520, WellTest.E1(1), 10);
        Assert.Equal(4.037929576538, WellTest.E1(0.01), 9);
        Assert.Equal(4.156968929685324e-6, WellTest.E1(10), 12);
        // Line source at the wellbore for late time ≈ semilog approximation
        double k = 50;
        double pLs = WellTest.LineSourcePressure(4000, Wt, k, Wt.WellboreRadiusFt, 100);
        double m = 162.6 * 500 * 1.2 * 1.5 / (k * 30);
        double pSemi = 4000 - m * (Math.Log10(100) + Math.Log10(k / (0.2 * 1.5 * 1.5e-5 * 0.09)) - 3.23);
        Assert.Equal(pSemi, pLs, 0);
    }

    [Fact]
    public void WellTest_DrawdownAndHornerRecoverKAndSkin()
    {
        double k = 50, s = 3, pi = 4000;
        double m = 162.6 * Wt.RateStbPerDay * Wt.Bo * Wt.ViscosityCp / (k * Wt.ThicknessFt);
        double logTerm = Math.Log10(k / (Wt.Porosity * Wt.ViscosityCp * Wt.TotalCompressibilityPerPsi * Wt.WellboreRadiusFt * Wt.WellboreRadiusFt)) - 3.23 + 0.87 * s;
        var t = Interp.Linspace(0, 3, 40).Select(x => Math.Pow(10, x)).ToArray();
        var pwf = t.Select(x => pi - m * (Math.Log10(x) + logTerm)).ToArray();
        var dd = WellTest.Drawdown(t, pwf, pi, Wt);
        Assert.Equal(k, dd.PermeabilityMd, 6);
        Assert.Equal(s * 1.151 * 0.87, dd.Skin, 6); // 1.151·0.87 ≠ 1 exactly in the textbook constants

        double tp = 1000;
        double pwfShut = pi - m * (Math.Log10(tp) + logTerm);
        var dt = Interp.Linspace(-1, 2, 40).Select(x => Math.Pow(10, x)).ToArray();
        var pws = dt.Select(x => pi - m * Math.Log10((tp + x) / x)).ToArray();
        var h = WellTest.Horner(dt, pws, tp, pwfShut, Wt);
        Assert.Equal(k, h.PermeabilityMd, 6);
        Assert.Equal(pi, h.ExtrapolatedPressurePsi, 6);
        Assert.Equal(s * 1.151 * 0.87, h.Skin, 2);

        var deriv = WellTest.BourdetDerivative(t, pwf.Select(p => pi - p).ToArray(), 0.2);
        Assert.All(deriv, d => Assert.Equal(m / Math.Log(10), d, 6));
        Assert.Equal(k, WellTest.PermeabilityFromDerivativePlateau(deriv[20], Wt), 0.05);
    }

    [Fact]
    public void BuckleyLeverett_WelgeTangent()
    {
        var ff = new FractionalFlow(new CoreyRelPerm(0.2, 0.2, 0.3, 0.8, 2, 2), 0.5, 5);
        var w = ff.Welge(maxPvInjected: 10);
        Assert.InRange(w.FrontSaturation, 0.2, 0.8);
        // tangency: fw(Swf)/(Swf − Swi) = fw'(Swf)
        Assert.Equal(ff.Fw(w.FrontSaturation) / (w.FrontSaturation - 0.2), ff.DFw(w.FrontSaturation), 3);
        Assert.Equal(1 / ff.DFw(w.FrontSaturation), w.PvInjectedAtBreakthrough, 3);
        for (int i = 1; i < w.Recovery.Length; i++) Assert.True(w.Recovery[i] >= w.Recovery[i - 1] - 1e-12);
        Assert.True(w.Recovery[^1] <= 0.75 + 1e-9); // max movable = (1 − Sor − Swc)/(1 − Swc)
        var prof = ff.SaturationProfile(0.3);
        Assert.Equal(0.2, prof.Sw[^1], 9);
    }

    [Fact]
    public void PcgSolver_MatchesDenseSolve()
    {
        var a = CsrMatrix.SevenPoint(6, 5, 4);
        for (int i = 0; i < a.N; i++)
            for (int p = a.RowPtr[i]; p < a.RowPtr[i + 1]; p++) a.Values[p] = a.ColIdx[p] == i ? 6.3 + 0.01 * i : -1.0;
        var b = new double[a.N];
        for (int i = 0; i < b.Length; i++) b[i] = Math.Sin(i);
        var dense = new Matrix(a.N, a.N);
        for (int i = 0; i < a.N; i++) for (int p = a.RowPtr[i]; p < a.RowPtr[i + 1]; p++) dense[i, a.ColIdx[p]] = a.Values[p];
        var exact = Solvers.Solve(dense, b);
        foreach (var pre in new[] { PreconditionerType.None, PreconditionerType.Jacobi, PreconditionerType.IncompleteCholesky })
        {
            var x = new double[a.N];
            var solver = new PcgSolver(pre);
            int it = solver.Solve(a, b, x, 1e-12, 1000);
            Assert.True(it < 1000);
            for (int i = 0; i < x.Length; i++) Assert.Equal(exact[i], x[i], 8);
        }
    }

    private static BlackOilSimulator Waterflood1D(IPressureSolver? solver = null)
    {
        var grid = CartesianGrid.Uniform(20, 1, 1, 50, 500, 50, 5000);
        var rock = RockProperties.Uniform(grid, 0.2, 200, 1.0, 4e-6, 3000);
        var pvt = BlackOilPvt.SlightlyCompressible(1.2, 1e-5, 2.0, 3000, 0.5);
        var kr = new CoreyRelPerm(0.2, 0.2, 0.4, 0.9, 2, 2);
        var wells = new[]
        {
            new SimWell("INJ", SimWellType.WaterInjector, 0, 0, 0, 0, SimWellControl.Rate, 360, 6000),
            new SimWell("PROD", SimWellType.Producer, 19, 0, 0, 0, SimWellControl.Rate, 300, 1000),
        };
        return new BlackOilSimulator(grid, rock, pvt, kr, wells, 3000, 0.2, options: new SimulationOptions(1, 20), solver: solver);
    }

    [Fact]
    public void Simulator_1DWaterfloodConservesOilAndBreaksThrough()
    {
        var sim = Waterflood1D();
        double oip0 = sim.OilInPlaceStb;
        var reps = sim.Run(1500, 100);
        var last = reps[^1];
        Assert.Equal(1500, last.TimeDays, 6);
        Assert.Equal(15, reps.Count);
        Assert.True(last.FieldWaterCut > 0.2, $"water cut {last.FieldWaterCut}");
        Assert.True(last.Wells[0].CumulativeInjectionStb > 0);
        double produced = oip0 - sim.OilInPlaceStb;
        Assert.Equal(produced, last.FieldCumulativeOilStb, produced * 0.03);
        Assert.True(reps[0].FieldOilRateStbPerDay > 290 && reps[0].FieldOilRateStbPerDay < 310);
        Assert.All(last.WaterSaturation, s => Assert.InRange(s, 0.0, 1.0));
    }

    [Fact]
    public void Simulator_3DFiveSpotSolversAgree()
    {
        BlackOilSimulator Build(IPressureSolver s)
        {
            var grid = CartesianGrid.Uniform(10, 10, 3, 100, 100, 20, 6000);
            var rock = RockProperties.Uniform(grid, 0.22, 150, 0.1);
            var pvt = BlackOilPvt.SlightlyCompressible();
            var wells = new[]
            {
                new SimWell("I1", SimWellType.WaterInjector, 0, 0, 0, 2, SimWellControl.Bhp, 0, 4500),
                new SimWell("P1", SimWellType.Producer, 9, 9, 0, 2, SimWellControl.Bhp, 0, 1500),
            };
            return new BlackOilSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, 3000, 0.2, solver: s);
        }
        var a = Build(new PcgSolver(PreconditionerType.IncompleteCholesky));
        var b = Build(new PcgSolver(PreconditionerType.Jacobi));
        var ra = a.Run(300); var rb = b.Run(300);
        Assert.Equal(ra.Count, rb.Count);
        for (int i = 0; i < ra[^1].PressurePsi.Length; i++) Assert.Equal(ra[^1].PressurePsi[i], rb[^1].PressurePsi[i], 2);
        Assert.True(ra[^1].Wells[1].CumulativeOilStb > 0);
        Assert.True(ra[^1].Wells[0].InjectionRateStbPerDay > 0);
    }

    [Fact]
    public void Eor_TaberScreening()
    {
        var light = EorScreening.Screen(new EorReservoirProperties(38, 1.2, 0.5, Lithology.Sandstone, 40, 150, 7000, 180));
        Assert.Contains(light, c => c.Method == "CO2 miscible" && c.IsCandidate);
        Assert.DoesNotContain(light, c => c.Method == "Steam flooding" && c.IsCandidate);
        var heavy = EorScreening.Screen(new EorReservoirProperties(12, 3000, 0.7, Lithology.Sandstone, 60, 2000, 1500, 100));
        Assert.True(heavy.First(c => c.Method == "Steam flooding").IsCandidate);
        Assert.False(heavy.First(c => c.Method == "CO2 miscible").IsCandidate);
    }

    [Fact]
    public void Thermal_MarxLangenheim()
    {
        var input = new MarxLangenheimInput(5e6, 30, 35, 1.4, 0.04, 300, 0.3, 0.4);
        var r = MarxLangenheim.Compute(input, [0.01, 1, 30, 365, 1825]);
        // early time: A ≈ Q·t/(M·h·ΔT)
        double aEarly = 5e6 * 0.01 * 24 / (35 * 30 * 300) / 43560;
        Assert.Equal(aEarly, r.HeatedAreaAcres[0], aEarly * 0.01);
        for (int i = 1; i < r.TimeDays.Length; i++)
        {
            Assert.True(r.HeatedAreaAcres[i] > r.HeatedAreaAcres[i - 1]);
            Assert.True(r.ThermalEfficiency[i] < r.ThermalEfficiency[i - 1]);
        }
        Assert.Equal(1.0, MarxLangenheim.Erfc(0), 6);
        Assert.Equal(MarxLangenheim.G(19.999), MarxLangenheim.G(20.001), 0.001);
        Assert.InRange(Steam.SaturationTemperatureF(500), 460, 475);
    }

    [Fact]
    public void HistoryMatch_AnalyticalDecline()
    {
        var t = Interp.Linspace(0, 1000, 21);
        var obs = t.Select(x => 1000 * Math.Exp(-0.002 * x)).ToArray();
        var res = HistoryMatcher.Match(p => t.Select(x => p[0] * Math.Exp(-p[1] * x)).ToArray(), obs,
            [new HistoryMatchParameter("qi", 800, 500, 2000), new HistoryMatchParameter("D", 0.004, 0.0005, 0.01)], maxIterations: 500, tolerance: 1e-12);
        Assert.Equal(1000, res.BestParameters[0], 0);
        Assert.Equal(0.002, res.BestParameters[1], 5);
        Assert.True(res.BestMisfit < res.InitialMisfit);
        Assert.Equal(res.History.Count, res.Evaluations);
        Assert.True(res.History[^1].BestMisfit <= res.History[0].BestMisfit);
    }

    [Fact]
    public void HistoryMatch_SimulatorPermeabilityMultiplier()
    {
        BlackOilSimulator Build(double[] x)
        {
            var grid = CartesianGrid.Uniform(5, 1, 1, 100, 100, 30, 5000);
            var rock = RockProperties.Uniform(grid, 0.2, 40, 1.0).WithPermeabilityMultiplier(x[0]);
            var wells = new[] { new SimWell("P", SimWellType.Producer, 4, 0, 0, 0, SimWellControl.Bhp, 0, 1500) };
            return new BlackOilSimulator(grid, rock, BlackOilPvt.SlightlyCompressible(), new CoreyRelPerm(), wells, 3000, 0.2,
                options: new SimulationOptions(0.5, 10));
        }
        double[] times = [5, 10, 20, 40, 60];
        var observed = HistoryMatcher.SimulatorResponse(Build([2.0]), times, SimObservable.FieldOilRate);
        var res = HistoryMatcher.MatchSimulator(Build, times, observed, SimObservable.FieldOilRate,
            [new HistoryMatchParameter("kMult", 1.0, 0.2, 5.0)], maxIterations: 40);
        Assert.Equal(2.0, res.BestParameters[0], 1);
    }
}
