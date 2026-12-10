using System.Diagnostics;
using OilGas.Reservoir.Simulation;
using OilGas.Simulation;
using OilGas.Thermo;
using Xunit.Abstractions;

namespace OilGas.Simulation.Tests;

public class ThreePhaseTests(ITestOutputHelper output)
{
    internal static (CartesianGrid Grid, RockProperties Rock, LiveOilPvt Pvt, ThreePhaseRelPerm Kr, double Pb) DepletionCase(int n = 9, int nz = 2)
    {
        var grid = CartesianGrid.Uniform(n, n, nz, 200, 200, 25, 7000);
        var rock = RockProperties.Uniform(grid, 0.2, 80, 0.2, 4e-6, 3000);
        var fluid = new BlackOilFluid(35, 0.75, 550, 200);
        var pvt = LiveOilPvt.FromFluid(fluid, 6000, 40);
        var kr = new ThreePhaseRelPerm(Swc: 0.2, Sorw: 0.2, Sorg: 0.1, Sgc: 0.05, KrgMax: 0.7, KroMax: 0.9, Ng: 2, Nog: 2);
        return (grid, rock, pvt, kr, fluid.BubblePointPsia);
    }

    [Fact]
    public void LiveOilPvt_is_consistent_with_the_fluid_and_invertible()
    {
        var fluid = new BlackOilFluid(35, 0.75, 550, 200);
        var pvt = LiveOilPvt.FromFluid(fluid, 6000, 40);
        double pb = fluid.BubblePointPsia;
        Assert.Equal(550, pvt.SaturatedRs(pb), 1.0);
        Assert.Equal(pb, pvt.BubblePoint(550), 1.0);
        Assert.Equal(fluid.At(1500).SolutionGorScfStb, pvt.SaturatedRs(1500), 5.0);
        Assert.Equal(fluid.At(1500).OilFvfRbStb, pvt.OilFvf(1500, pvt.SaturatedRs(1500)), 0.01);
        // undersaturated: Bo falls with pressure at constant Rs; the saturated curve continues above pb (variable bubble point)
        Assert.True(pvt.OilFvf(pb + 1000, 550) < pvt.OilFvf(pb, 550));
        Assert.True(pvt.SaturatedRs(pb + 1000) > 600);
        Assert.Equal(fluid.At(pb + 1000).OilFvfRbStb, pvt.OilFvf(pb + 1000, 550), 0.005);
        var spe1 = LiveOilPvt.Spe1();
        Assert.Equal(1270, spe1.SaturatedRs(4014.7), 1e-9);
        Assert.Equal(1.579, spe1.OilFvf(9014.7, 1270), 1e-3);
    }

    [Fact]
    public void Stone2_and_Baker_reduce_to_the_two_phase_curves()
    {
        foreach (var model in new[] { ThreePhaseOilModel.StoneII, ThreePhaseOilModel.Baker })
        {
            var kr = new ThreePhaseRelPerm(Model: model);
            for (double sw = 0.2; sw <= 0.8; sw += 0.1) Assert.Equal(kr.Krow(sw), kr.Kro(sw, 0), 1e-12);
            for (double sg = 0; sg <= 0.7; sg += 0.1) Assert.Equal(kr.Krog(sg), kr.Kro(kr.Swc, sg), 1e-12);
            Assert.InRange(kr.Kro(0.35, 0.2), 0, kr.KroMax);
            Assert.True(kr.Kro(0.35, 0.2) < kr.Krow(0.35) && kr.Kro(0.35, 0.2) < kr.Krog(0.2) * 1.2);
        }
    }

    /// <summary>Schilthuis tank pressure for given cumulative production (solution-gas drive with rock/water expansion).</summary>
    private static double TankPressure(LiveOilPvt pvt, double n, double swi, double pi, double rsi, double cf, double np, double gpMscf, double wp)
    {
        double boi = pvt.OilFvf(pi, rsi);
        double F(double p)
        {
            double rs = Math.Min(rsi, pvt.SaturatedRs(p));
            double bo = pvt.OilFvf(p, rs), bg = pvt.GasFvf(p) / 1000; // rb/scf
            double rp = np > 0 ? gpMscf * 1000 / np : 0;
            double withdrawal = np * (bo + (rp - rs) * bg) + wp * pvt.WaterFvf(p);
            double expansion = n * ((bo - boi) + (rsi - rs) * bg) + n * boi * (pvt.Cw * swi + cf) / (1 - swi) * (pi - p);
            return expansion - withdrawal;
        }
        double lo = 14.7, hi = pi;
        for (int i = 0; i < 200; i++) { double mid = 0.5 * (lo + hi); if (F(mid) > 0) lo = mid; else hi = mid; }
        return 0.5 * (lo + hi);
    }

    [Fact]
    public void Depletion_below_bubble_point_liberates_gas_and_matches_tank_material_balance()
    {
        var c = DepletionCase();
        double pi = c.Pb + 400;
        BlackOilWell[] wells = [new("P1", BlackOilWellType.Producer, 4, 4, 0, 1, BlackOilWellControl.OilRate, 300, 500)];
        var sim = new ThreePhaseBlackOilSimulator(c.Grid, c.Rock, c.Pvt, c.Kr, wells, pi, 0.2, 550, datumDepthFt: 7025);
        double n0 = sim.OilInPlaceStb, g0 = sim.GasInPlaceMscf, w0 = sim.WaterInPlaceStb;
        double pAvg0 = sim.AveragePressurePsia;
        Assert.Equal(0, sim.FreeGasInPlaceMscf, 1e-9);
        var sw = Stopwatch.StartNew();
        var reps = sim.Run(3000, 250);
        output.WriteLine($"{sim.StepCount} steps, {sim.TotalNewtonIterations} Newton, {sim.TotalChops} chops, {sim.TotalVariableSwitches} switches, {sw.ElapsedMilliseconds} ms");
        double maxErr = 0;
        foreach (var r in reps)
        {
            var w = r.Wells[0];
            double pTank = TankPressure(c.Pvt, n0, 0.2, pAvg0, 550, c.Rock.CompressibilityPerPsi, r.FieldCumulativeOilStb, r.FieldCumulativeGasMscf, r.FieldCumulativeWaterStb);
            if (r.TimeDays > 500) maxErr = Math.Max(maxErr, Math.Abs(pTank - r.AveragePressurePsia) / r.AveragePressurePsia);
            output.WriteLine($"t={r.TimeDays,6:F0} qo={w.OilRateStbPerDay,6:F1} GOR={w.GasOilRatioScfPerStb,7:F0} p={r.AveragePressurePsia,7:F1} tank={pTank,7:F1} BHP={w.BhpPsia,6:F0} sat={r.SaturatedCells} Sgmax={r.GasSaturation.Max():F3} {w.ActiveControl}");
        }
        var last = reps[^1];
        // gas came out of solution and the producing GOR rose well above the initial Rs
        Assert.True(last.AveragePressurePsia < c.Pb - 300, "pressure must fall below the bubble point");
        Assert.True(sim.FreeGasInPlaceMscf > 0);
        Assert.True(last.SaturatedCells == c.Grid.CellCount);
        Assert.True(reps.Max(r => r.FieldGasOilRatioScfPerStb) > 2 * 550, "producing GOR rises above Rsi");
        // below the critical gas saturation the liberated gas is immobile, so the GOR first dips below Rsi
        Assert.True(reps.Min(r => r.FieldGasOilRatioScfPerStb) < 550);
        // pressure decline matches the tank material balance (pore-volume-average pressure vs Schilthuis)
        Assert.True(maxErr < 0.03, $"tank-model mismatch {maxErr:P2}");
        // per-component mass conservation
        Assert.Equal(n0 - sim.OilInPlaceStb, last.FieldCumulativeOilStb, n0 * 1e-6);
        Assert.Equal(g0 - sim.GasInPlaceMscf, last.FieldCumulativeGasMscf, g0 * 1e-6);
        Assert.Equal(w0 - sim.WaterInPlaceStb, last.FieldCumulativeWaterStb, w0 * 1e-6);
    }

    internal static ThreePhaseBlackOilSimulator Spe1Like(ILinearSolver? solver = null, int nx = 10, double[]? permMultiplier = null)
    {
        // SPE1 (Odeh 1981): 10×10×3, 1000 ft cells, layers 20/30/50 ft with kh 500/50/200 mD, gas injection 100 MMscf/d top corner,
        // producer 20 000 STB/d bottom opposite corner (BHP ≥ 1000 psia), pi = 4800 psia at 8400 ft, undersaturated oil (pb 4014.7).
        var grid = new CartesianGrid(Enumerable.Repeat(1000.0 * 10 / nx, nx).ToArray(), Enumerable.Repeat(1000.0 * 10 / nx, nx).ToArray(), [20, 30, 50], 8325);
        int n = grid.CellCount;
        double[] kh = new double[n], kv = new double[n];
        double[] layerK = [500, 50, 200], layerKv = [500, 50, 200];
        for (int c = 0; c < n; c++)
        {
            int k = grid.Ijk(c).K;
            double m = permMultiplier?[c] ?? 1;
            kh[c] = layerK[k] * m; kv[c] = layerKv[k] * m;
        }
        var rock = new RockProperties(Enumerable.Repeat(0.3, n).ToArray(), kh, (double[])kh.Clone(), kv, 3e-6, 14.7);
        var kr = new ThreePhaseRelPerm(Swc: 0.12, Sorw: 0.12, Sorg: 0.12, Sgc: 0.02, KrwMax: 0.1, KrgMax: 0.94, KroMax: 1.0, Nw: 3, Now: 3, Ng: 2, Nog: 3);
        BlackOilWell[] wells =
        [
            new("INJ", BlackOilWellType.GasInjector, 0, 0, 0, 0, BlackOilWellControl.GasRate, 100_000, 9014),
            new("PROD", BlackOilWellType.Producer, nx - 1, nx - 1, 2, 2, BlackOilWellControl.OilRate, 20_000, 1000),
        ];
        return new ThreePhaseBlackOilSimulator(grid, rock, LiveOilPvt.Spe1(), kr, wells, 4800, 0.12, 1270, datumDepthFt: 8400,
            options: new FullyImplicitOptions(InitialDtDays: 1, MaxDtDays: 60, MaxSaturationUpdate: 0.15, TargetSaturationChange: 0.2,
                TargetPressureChangePsi: 400), solver: solver);
    }

    [Fact]
    public void Spe1_like_gas_injection_grows_a_gas_cap_and_gas_breaks_through()
    {
        var sim = Spe1Like();
        double n0 = sim.OilInPlaceStb, g0 = sim.GasInPlaceMscf;
        var sw = Stopwatch.StartNew();
        var reps = sim.Run(3650, 365);
        output.WriteLine($"{sim.StepCount} steps, {sim.TotalNewtonIterations} Newton, {sim.TotalLinearIterations} linear, {sim.TotalChops} chops, {sim.TotalVariableSwitches} switches, {sw.ElapsedMilliseconds} ms");
        int nxy = 100;
        foreach (var r in reps)
        {
            var p = r.Wells[1];
            double sgTop = r.GasSaturation.Take(nxy).Average();
            output.WriteLine($"t={r.TimeDays,5:F0} qo={p.OilRateStbPerDay,7:F0} GOR={p.GasOilRatioScfPerStb,7:F0} p={r.AveragePressurePsia,6:F0} BHPp={p.BhpPsia,6:F0} BHPi={r.Wells[0].BhpPsia,6:F0} Sg(top)={sgTop:F3} sat={r.SaturatedCells} {p.ActiveControl}");
        }
        var first = reps[0]; var last = reps[^1];
        // pressure maintenance: gas injection dissolves into the undersaturated oil (Rs rises above 1270)
        Assert.True(reps.Max(r => r.SolutionGorScfStb.Max()) > 1300);
        // gas cap grows in the top layer
        double sgTop0 = first.GasSaturation.Take(nxy).Average(), sgTop1 = last.GasSaturation.Take(nxy).Average();
        Assert.True(sgTop1 > sgTop0 + 0.1 && sgTop1 > last.GasSaturation.Skip(2 * nxy).Average(), $"gas cap Sg top {sgTop0:F3} → {sgTop1:F3}");
        // gas breakthrough at the producer: GOR well above the initial Rs, oil rate eventually falls off target
        Assert.InRange(first.Wells[1].GasOilRatioScfPerStb, 1260, 1300);
        Assert.True(last.Wells[1].GasOilRatioScfPerStb > 3 * 1270, "GOR breakthrough");
        Assert.True(last.Wells[1].OilRateStbPerDay < 20_000 * 0.9);
        // component conservation (injection included)
        Assert.Equal(n0 - sim.OilInPlaceStb, last.FieldCumulativeOilStb, n0 * 1e-6);
        Assert.Equal(g0 + last.FieldCumulativeGasInjectionMscf - sim.GasInPlaceMscf, last.FieldCumulativeGasMscf, g0 * 1e-6);
    }
}
