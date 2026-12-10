using OilGas.Production;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using OilGas.Simulation;
using OilGas.Thermo;

namespace OilGas.Simulation.Tests;

public class ImpesCouplingTests
{
    private static BlackOilSimulator Field()
    {
        var grid = CartesianGrid.Uniform(7, 7, 1, 200, 200, 40, 8000);
        var pvt = BlackOilPvt.SlightlyCompressible(1.2, 1e-5, 1.5, 3500);
        SimWell[] wells =
        [
            new("INJ", SimWellType.WaterInjector, 0, 0, 0, 0, SimWellControl.Rate, 1500, 6000),
            new("P1", SimWellType.Producer, 6, 6, 0, 0, SimWellControl.Bhp, 0, 2500),
        ];
        return new BlackOilSimulator(grid, RockProperties.Uniform(grid, 0.2, 150, 0.1), pvt, new CoreyRelPerm(), wells, 3500, 0.2);
    }

    [Fact]
    public void Impes_inflow_and_control_switching()
    {
        var sim = Field();
        sim.Run(10);
        var inflow = sim.GetWellInflow("P1");
        Assert.True(inflow.ProductivityIndex > 0);
        Assert.InRange(inflow.AverageBlockPressurePsia, 2500, 4000);
        // the linear IPR reproduces the simulated rate at the current BHP
        Assert.Equal(inflow.OilRateStbPerDay + inflow.WaterRateStbPerDay, inflow.LiquidRateAt(inflow.BhpPsia), (inflow.OilRateStbPerDay + 1) * 0.1);
        sim.SetWellControl("P1", SimWellControl.Rate, 300);
        var r = sim.Step(1);
        var p1 = r.Wells.Single(w => w.Name == "P1");
        Assert.Equal(300, p1.OilRateStbPerDay + p1.WaterRateStbPerDay, 5.0);
        Assert.Throws<KeyNotFoundException>(() => sim.GetWellInflow("NOPE"));
    }

    [Fact]
    public void Impes_couples_to_tubing_through_the_adapter()
    {
        var fluid = new BlackOilFluid(35, 0.7, 300, 180);
        var coupling = new WellboreCoupling(new ImpesCoupledModel(Field()), "P1", fluid, new TubingString(8000, 2.441), new BeggsBrill(), 250, 100, 180);
        var hist = coupling.Run(30, 5);
        Assert.Equal(6, hist.Count);
        Assert.All(hist, h => Assert.True(h.Flowing && h.LiquidRateStbPerDay > 0 && h.BhpPsia < h.AverageBlockPressurePsia));
        var last = hist[^1];
        Assert.Equal(250, coupling.WellheadPressureFor(last.LiquidRateStbPerDay, last.BhpPsia, last.WaterCut), 10.0);
    }
}
