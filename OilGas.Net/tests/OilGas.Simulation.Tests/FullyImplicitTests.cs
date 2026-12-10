using System.Diagnostics;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using OilGas.Simulation;
using Xunit.Abstractions;

namespace OilGas.Simulation.Tests;

public class FullyImplicitTests(ITestOutputHelper output)
{
    internal static (CartesianGrid Grid, RockProperties Rock, BlackOilPvt Pvt, CoreyRelPerm Kr, SimWell[] Wells) FiveSpot(int n = 15, int nz = 1)
    {
        var grid = CartesianGrid.Uniform(n, n, nz, 50, 50, 30, 6000);
        var rock = RockProperties.Uniform(grid, 0.22, 150, 0.1);
        var pvt = BlackOilPvt.SlightlyCompressible(muOCp: 2);
        var kr = new CoreyRelPerm();
        SimWell[] wells =
        [
            new("INJ", SimWellType.WaterInjector, 0, 0, 0, nz - 1, SimWellControl.Rate, 600, 6000),
            new("PROD", SimWellType.Producer, n - 1, n - 1, 0, nz - 1, SimWellControl.Rate, 600, 1500),
        ];
        return (grid, rock, pvt, kr, wells);
    }

    [Fact]
    public void FiveSpot_FullyImplicitMatchesImpes()
    {
        var c = FiveSpot();
        var impes = new BlackOilSimulator(c.Grid, c.Rock, c.Pvt, c.Kr, c.Wells, 3000, 0.2, options: new SimulationOptions(1, 30));
        var fi = new FullyImplicitSimulator(c.Grid, c.Rock, c.Pvt, c.Kr, c.Wells, 3000, 0.2, options: new FullyImplicitOptions(MaxDtDays: 10));
        double ooip = impes.OilInPlaceStb;
        Assert.Equal(ooip, fi.OilInPlaceStb, ooip * 1e-12);
        var sw = Stopwatch.StartNew();
        var ri = impes.Run(1500, 100);
        double tImpes = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var rf = fi.Run(1500, 100);
        double tFi = sw.Elapsed.TotalMilliseconds;
        output.WriteLine($"IMPES: {impes.StepCount} steps {tImpes:F0} ms; FI: {fi.StepCount} steps, {fi.TotalNewtonIterations} Newton, {fi.TotalChops} chops, {tFi:F0} ms");
        for (int i = 0; i < ri.Count; i++)
            output.WriteLine($"t={ri[i].TimeDays,6:F0} Np {ri[i].FieldCumulativeOilStb,10:F0} {rf[i].FieldCumulativeOilStb,10:F0}  WC {ri[i].FieldWaterCut:F3} {rf[i].FieldWaterCut:F3}  P {ri[i].AveragePressurePsi:F0} {rf[i].AveragePressurePsi:F0}");
        Assert.Equal(ri.Count, rf.Count);
        var a = ri[^1]; var b = rf[^1];
        Assert.Equal(a.FieldCumulativeOilStb, b.FieldCumulativeOilStb, a.FieldCumulativeOilStb * 0.03);
        Assert.Equal(a.FieldWaterCut, b.FieldWaterCut, 0.05);
        Assert.Equal(a.AveragePressurePsi, b.AveragePressurePsi, a.AveragePressurePsi * 0.03);
        // fully implicit material balance is exact to the Newton tolerance
        Assert.Equal(ooip - fi.OilInPlaceStb, b.FieldCumulativeOilStb, ooip * 1e-5);
    }

    [Fact]
    public void FiveSpot_FullyImplicitStableWithStepsFarAboveImpesCfl()
    {
        var c = FiveSpot();
        var impes = new BlackOilSimulator(c.Grid, c.Rock, c.Pvt, c.Kr, c.Wells, 3000, 0.2, options: new SimulationOptions(1, 30));
        var sw = Stopwatch.StartNew();
        var ri = impes.Run(1500, 100);
        double tImpes = sw.Elapsed.TotalMilliseconds;
        double impesMaxDt = ri.Max(r => r.DtDays);
        var fi = new FullyImplicitSimulator(c.Grid, c.Rock, c.Pvt, c.Kr, c.Wells, 3000, 0.2,
            options: new FullyImplicitOptions(InitialDtDays: 5, MaxDtDays: 300, TargetSaturationChange: 0.6));
        double ooip = fi.OilInPlaceStb;
        sw.Restart();
        var rf = fi.Run(1500, 300);
        double tFi = sw.Elapsed.TotalMilliseconds;
        double fiMaxDt = fi.Statistics.Max(s => s.DtDays);
        output.WriteLine($"IMPES {impes.StepCount} steps (max dt {impesMaxDt:F1} d) {tImpes:F0} ms | FI {fi.StepCount} steps (max dt {fiMaxDt:F1} d), " +
                         $"{fi.TotalNewtonIterations} Newton, {fi.TotalLinearIterations} linear, {fi.TotalChops} chops, {tFi:F0} ms");
        Assert.True(fiMaxDt >= 5 * impesMaxDt, $"FI max dt {fiMaxDt}");
        Assert.True(fi.StepCount * 3 < impes.StepCount, $"FI steps {fi.StepCount} vs IMPES {impes.StepCount}");
        Assert.All(fi.Statistics, s => Assert.True(s.Converged));
        Assert.All(rf[^1].WaterSaturation, s => Assert.InRange(s, 0.0, 1.0));
        Assert.Equal(ri[^1].FieldCumulativeOilStb, rf[^1].FieldCumulativeOilStb, ri[^1].FieldCumulativeOilStb * 0.05);
        Assert.Equal(ooip - fi.OilInPlaceStb, rf[^1].FieldCumulativeOilStb, ooip * 1e-5);
    }

    [Fact]
    public void ThreeD_GravityAndBhpWells_ConserveMassAndAgreeWithImpes()
    {
        var grid = CartesianGrid.Uniform(8, 8, 3, 100, 100, 20, 6000);
        var rock = RockProperties.Uniform(grid, 0.22, 150, 0.1);
        var pvt = BlackOilPvt.SlightlyCompressible();
        SimWell[] wells =
        [
            new("I1", SimWellType.WaterInjector, 0, 0, 0, 2, SimWellControl.Bhp, 0, 4500),
            new("P1", SimWellType.Producer, 7, 7, 0, 2, SimWellControl.Bhp, 0, 1500),
        ];
        var impes = new BlackOilSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, 3000, 0.2);
        var fi = new FullyImplicitSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, 3000, 0.2, options: new FullyImplicitOptions(MaxDtDays: 15));
        double oil0 = fi.OilInPlaceStb, wat0 = fi.WaterInPlaceStb;
        var ri = impes.Run(600, 600); var rf = fi.Run(600, 600);
        var w = rf[^1].Wells;
        Assert.Equal(oil0 - fi.OilInPlaceStb, w[1].CumulativeOilStb, oil0 * 1e-5);
        Assert.Equal(fi.WaterInPlaceStb - wat0, w[0].CumulativeInjectionStb - w[1].CumulativeWaterStb, wat0 * 1e-5);
        Assert.Equal(ri[^1].FieldCumulativeOilStb, rf[^1].FieldCumulativeOilStb, ri[^1].FieldCumulativeOilStb * 0.04);
        Assert.Equal(ri[^1].Wells[0].CumulativeInjectionStb, w[0].CumulativeInjectionStb, ri[^1].Wells[0].CumulativeInjectionStb * 0.04);
    }

    [Fact]
    public void BiCgStab_SolvesNonSymmetricSystem()
    {
        var a = CsrMatrix.SevenPoint(6, 5, 4);
        for (int i = 0; i < a.N; i++)
            for (int p = a.RowPtr[i]; p < a.RowPtr[i + 1]; p++)
                a.Values[p] = a.ColIdx[p] == i ? 6.3 + 0.01 * i : (a.ColIdx[p] > i ? -1.3 : -0.6);
        var b = new double[a.N];
        for (int i = 0; i < b.Length; i++) b[i] = Math.Sin(i) + 0.5;
        foreach (var pre in new[] { KrylovPreconditioner.None, KrylovPreconditioner.Jacobi, KrylovPreconditioner.Ilu0 })
        {
            var x = new double[a.N];
            var res = new BiCgStabSolver(pre).Solve(a, b, x, 1e-12, 500);
            Assert.True(res.Converged, pre.ToString());
            var ax = new double[a.N];
            a.Multiply(x, ax);
            for (int i = 0; i < ax.Length; i++) Assert.Equal(b[i], ax[i], 8);
        }
    }
}
