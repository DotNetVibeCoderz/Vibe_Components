using System.Diagnostics;
using OilGas.Production;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using OilGas.Simulation;
using OilGas.Thermo;
using Xunit.Abstractions;

namespace OilGas.Simulation.Tests;

public class CompositionalTests(ITestOutputHelper output)
{
    private static readonly Component[] Slate = [Components.CO2, Components.C1, Components.NC4, Components.C10];
    private static readonly double[] Oil = [0.01, 0.30, 0.19, 0.50];

    private static CompositionalSimulator Build(int nx, int ny, double rateMscfD)
    {
        var grid = CartesianGrid.Uniform(nx, ny, 1, ny == 1 ? 20 : 40, ny == 1 ? 50 : 40, 20, 5000);
        var rock = RockProperties.Uniform(grid, 0.2, 100, 1.0, 4e-6, 2500);
        CompositionalWell[] wells =
        [
            new("INJ", CompositionalWellType.GasInjector, 0, 0, 0, 0, SimWellControl.Rate, rateMscfD, 4000, [1, 0, 0, 0]),
            new("PROD", CompositionalWellType.Producer, nx - 1, ny - 1, 0, 0, SimWellControl.Bhp, 0, 2000),
        ];
        return new CompositionalSimulator(grid, rock, new CubicEos(Slate), 160, new GasOilRelPerm(), wells, 2500, Oil);
    }

    [Fact]
    public void OneD_Co2Injection_ConservesMassAndAdvancesFront()
    {
        var sim = Build(50, 1, 50);
        var sw = Stopwatch.StartNew();
        var reps = sim.Run(400, 100);
        output.WriteLine($"1D: {sim.StepCount} steps, {sim.RejectedSteps} rejected, {sim.FlashIterations} SS iterations, {sim.StabilityTests} stability tests, {sw.ElapsedMilliseconds} ms");
        // component mass balance: in place + produced − injected = initial (machine precision for the explicit update)
        var now = sim.TotalMoles(); var inj = sim.CumulativeInjectedMoles; var prod = sim.CumulativeProducedMoles;
        double total = sim.InitialMoles.Sum();
        for (int i = 0; i < Slate.Length; i++)
            Assert.True(Math.Abs(now[i] - sim.InitialMoles[i] - inj[i] + prod[i]) < 1e-9 * total, $"{Slate[i].Name} imbalance");
        Assert.True(inj[0] > 0 && inj[1] == 0);
        // CO2 front: monotone advance, CO2-rich behind, original oil ahead
        double Front(CompositionalStepReport r) { var z = r.ComponentProfile(0); int k = 0; while (k < z.Length && z[k] > 0.3) k++; return k; }
        for (int i = 1; i < reps.Count; i++) Assert.True(Front(reps[i]) >= Front(reps[i - 1]));
        var last = reps[^1];
        var co2 = last.ComponentProfile(0);
        output.WriteLine("CO2 z: " + string.Join(" ", co2.Select(v => v.ToString("F2"))));
        output.WriteLine("Sg:    " + string.Join(" ", last.GasSaturation.Select(v => v.ToString("F2"))));
        Assert.True(co2[0] > 0.95);
        Assert.Equal(Oil[0], co2[^1], 3);
        Assert.InRange(Front(last), 4, 45);
        // phase appearance: a two-phase zone forms where CO2 mixes with the oil (initially all single phase)
        Assert.True(last.TwoPhaseCells > 0);
        Assert.True(last.GasSaturation[^1] == 0);
        Assert.InRange(last.OilRecoveryFactor, 0.1, 0.9);
        Assert.True(last.Wells[1].CumulativeOilStb > 0);
        output.WriteLine($"RF {last.OilRecoveryFactor:F3}, two-phase cells {last.TwoPhaseCells}, avg p {last.AveragePressurePsia:F0}");
    }

    [Fact]
    public void TwoD_15x15_GasInjectionRunsAndConserves()
    {
        var sim = Build(15, 15, 60);
        var sw = Stopwatch.StartNew();
        var reps = sim.Run(150, 50);
        output.WriteLine($"2D 15x15: {sim.StepCount} steps, {sim.RejectedSteps} rejected, {sw.ElapsedMilliseconds} ms, RF {reps[^1].OilRecoveryFactor:F3}");
        var now = sim.TotalMoles(); var inj = sim.CumulativeInjectedMoles; var prod = sim.CumulativeProducedMoles;
        double total = sim.InitialMoles.Sum();
        for (int i = 0; i < Slate.Length; i++) Assert.True(Math.Abs(now[i] - sim.InitialMoles[i] - inj[i] + prod[i]) < 1e-9 * total);
        var z = reps[^1].ComponentProfile(0);
        Assert.True(z[0] > z[^1]);
        Assert.True(reps[^1].TwoPhaseCells > 0);
    }

    [Fact]
    public void LbcViscosity_IsPhysical()
    {
        var lbc = new LbcViscosity([Components.C1]);
        // methane at low density ≈ 0.011-0.013 cP at 100-200 °F
        double mu = lbc.Viscosity([1.0], 1e-4, 160 + 459.67);
        Assert.InRange(mu, 0.009, 0.015);
        var heavy = new LbcViscosity([Components.C10]);
        Assert.True(heavy.Viscosity([1.0], 0.3, 620) > 0.2);
    }
}

public class CouplingTests(ITestOutputHelper output)
{
    private static FullyImplicitSimulator Aquifer(double bhp)
    {
        int n = 5;
        var grid = CartesianGrid.Uniform(n, n, 1, 300, 300, 40, 8000);
        var rock = RockProperties.Uniform(grid, 0.2, 100, 0.1);
        var mult = new double[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++) mult[grid.Index(i, j, 0)] = i == 0 || j == 0 || i == n - 1 || j == n - 1 ? 1e5 : 1;
        var pvt = BlackOilPvt.SlightlyCompressible(1.2, 1e-5, 1.5, 3500);
        SimWell[] wells = [new("P1", SimWellType.Producer, 2, 2, 0, 0, SimWellControl.Bhp, 0, bhp)];
        return new FullyImplicitSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, 3500, 0.2, options: new FullyImplicitOptions(0.1, 5), poreVolumeMultipliers: mult);
    }

    [Fact]
    public void CoupledWell_MatchesStandaloneNodalOperatingPoint()
    {
        var fluid = new BlackOilFluid(35, 0.7, 300, 180);
        var tubing = new TubingString(8000, 2.441);
        // 1) reservoir deliverability from an independent BHP-controlled run (aquifer holds pressure: linear steady IPR)
        var probe = Aquifer(2000);
        var rp = probe.Run(60, 60);
        double pAquifer = probe.Pressure[0];
        double jSys = rp[^1].Wells[0].OilRateStbPerDay / (pAquifer - 2000);
        // 2) standalone nodal analysis with that IPR
        var standalone = new WellSystem(new ProductivityIndexIpr(pAquifer, jSys), fluid, tubing, new BeggsBrill(), 250, 100, 180) { Segments = 30 }.Solve();
        Assert.True(standalone.Found);
        // 3) coupled reservoir + tubing
        var sim = Aquifer(2500);
        var coupling = new WellboreCoupling(sim, "P1", fluid, tubing, new BeggsBrill(), 250, 100, 180);
        var hist = coupling.Run(60, 5);
        var last = hist[^1];
        output.WriteLine($"standalone q={standalone.Rate:F1} pwf={standalone.FlowingPressurePsia:F0}; coupled q={last.LiquidRateStbPerDay:F1} " +
                         $"pwf={last.BhpPsia:F0} sim q={last.SimulatedOilRateStbPerDay:F1}");
        Assert.Equal(standalone.Rate, last.LiquidRateStbPerDay, standalone.Rate * 0.02);
        Assert.Equal(standalone.FlowingPressurePsia, last.BhpPsia, 15.0);
        Assert.Equal(last.LiquidRateStbPerDay, last.SimulatedOilRateStbPerDay, last.LiquidRateStbPerDay * 0.01);
        // the tubing lifts the simulated rate from the imposed BHP to the set wellhead pressure
        Assert.Equal(250, coupling.WellheadPressureFor(last.SimulatedOilRateStbPerDay, last.BhpPsia, 0), 5.0);
        Assert.True(hist.All(h => h.Flowing));
    }

    [Fact]
    public void CoupledWell_HagedornBrownWithRisingWellheadPressureDeclines()
    {
        var fluid = new BlackOilFluid(35, 0.7, 300, 180);
        var sim = Aquifer(2500);
        var coupling = new WellboreCoupling(sim, "P1", fluid, new TubingString(8000, 2.441), new HagedornBrown(), 250, 100, 180)
        { WellheadPressureSchedule = t => 200 + 10 * t };
        var hist = coupling.Run(40, 10);
        Assert.Equal(4, hist.Count);
        for (int i = 1; i < hist.Count; i++)
        {
            Assert.True(hist[i].WhpPsia > hist[i - 1].WhpPsia);
            Assert.True(hist[i].LiquidRateStbPerDay < hist[i - 1].LiquidRateStbPerDay + 1);
        }
    }
}
