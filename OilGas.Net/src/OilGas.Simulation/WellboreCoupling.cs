using OilGas.Production;
using OilGas.Reservoir.Simulation;
using OilGas.Thermo;

namespace OilGas.Simulation;

/// <summary>One coupling interval of a <see cref="WellboreCoupling"/>.</summary>
/// <param name="TimeDays">Time at the start of the interval, days.</param>
/// <param name="LiquidRateStbPerDay">Operating-point liquid rate from IPR ∩ VLP, STB/d.</param>
/// <param name="BhpPsia">Operating-point flowing bottom-hole pressure imposed on the reservoir model, psia.</param>
/// <param name="WhpPsia">Wellhead pressure set point, psia.</param>
/// <param name="AverageBlockPressurePsia">Mobility-weighted completion-block pressure, psia.</param>
/// <param name="ProductivityIndex">Simulator well productivity J (Peaceman WI × mobilities), STB/d/psi.</param>
/// <param name="WaterCut">Water cut used for the VLP, fraction.</param>
/// <param name="Flowing">False if IPR and VLP do not intersect (well dies / is shut in).</param>
/// <param name="SimulatedOilRateStbPerDay">Oil rate the reservoir model delivered at the end of the interval, STB/d.</param>
/// <param name="SimulatedWaterRateStbPerDay">Water rate the reservoir model delivered at the end of the interval, STB/d.</param>
/// <param name="CumulativeOilStb">Cumulative oil of the well at the end of the interval, STB.</param>
public readonly record struct CouplingPoint(double TimeDays, double LiquidRateStbPerDay, double BhpPsia, double WhpPsia, double AverageBlockPressurePsia,
    double ProductivityIndex, double WaterCut, bool Flowing, double SimulatedOilRateStbPerDay, double SimulatedWaterRateStbPerDay, double CumulativeOilStb);

/// <summary>
/// Explicit (time-lagged) coupling of a reservoir simulator well with tubing vertical-lift performance (nodal analysis). At every
/// coupling interval the well's linearized inflow q = J·(p̄ − pwf) is taken from the simulator (Peaceman well index × current
/// block mobilities and pressures), intersected with the OilGas.Production VLP (<see cref="PressureTraverse"/> with
/// Beggs-Brill, Hagedorn-Brown or any <see cref="IMultiphaseCorrelation"/>) at the wellhead pressure, and the resulting flowing
/// BHP is imposed on the simulator for the next interval. Works with any <see cref="ICoupledReservoirModel"/>, e.g. the
/// <see cref="FullyImplicitSimulator"/>.
/// </summary>
public sealed class WellboreCoupling
{
    /// <summary>Create a coupling for producer <paramref name="wellName"/>.</summary>
    /// <param name="reservoir">Reservoir model.</param>
    /// <param name="wellName">Producer name in the reservoir model.</param>
    /// <param name="fluid">Black-oil fluid for the tubing traverse.</param>
    /// <param name="tubing">Tubing string.</param>
    /// <param name="correlation">Multiphase correlation (e.g. <see cref="BeggsBrill"/>, <see cref="HagedornBrown"/>).</param>
    /// <param name="wellheadPressurePsia">Flowing wellhead pressure, psia (see <see cref="WellheadPressureSchedule"/>).</param>
    /// <param name="wellheadTemperatureF">Wellhead temperature, °F.</param>
    /// <param name="bottomholeTemperatureF">Bottom-hole temperature, °F.</param>
    /// <param name="producingGorScfStb">Producing GOR (defaults to the fluid's solution GOR).</param>
    public WellboreCoupling(ICoupledReservoirModel reservoir, string wellName, BlackOilFluid fluid, TubingString tubing, IMultiphaseCorrelation correlation,
        double wellheadPressurePsia, double wellheadTemperatureF, double bottomholeTemperatureF, double? producingGorScfStb = null)
    {
        Reservoir = reservoir; WellName = wellName; Fluid = fluid; Tubing = tubing; Correlation = correlation;
        WellheadPressurePsia = wellheadPressurePsia; WellheadTemperatureF = wellheadTemperatureF; BottomholeTemperatureF = bottomholeTemperatureF;
        ProducingGorScfStb = producingGorScfStb ?? fluid.SolutionGorScfStb;
    }

    /// <summary>Reservoir model.</summary>
    public ICoupledReservoirModel Reservoir { get; }
    /// <summary>Coupled producer.</summary>
    public string WellName { get; }
    /// <summary>Tubing fluid.</summary>
    public BlackOilFluid Fluid { get; }
    /// <summary>Tubing.</summary>
    public TubingString Tubing { get; }
    /// <summary>Multiphase correlation.</summary>
    public IMultiphaseCorrelation Correlation { get; }
    /// <summary>Constant wellhead pressure, psia.</summary>
    public double WellheadPressurePsia { get; }
    /// <summary>Optional wellhead pressure schedule WHP(t days) overriding <see cref="WellheadPressurePsia"/>.</summary>
    public Func<double, double>? WellheadPressureSchedule { get; init; }
    /// <summary>Wellhead temperature, °F.</summary>
    public double WellheadTemperatureF { get; }
    /// <summary>Bottom-hole temperature, °F.</summary>
    public double BottomholeTemperatureF { get; }
    /// <summary>Producing GOR, scf/STB.</summary>
    public double ProducingGorScfStb { get; }
    /// <summary>Traverse segments (default 30).</summary>
    public int TraverseSegments { get; init; } = 30;
    /// <summary>Coupling history.</summary>
    public List<CouplingPoint> History { get; } = [];

    /// <summary>Nodal well system built from the simulator's current inflow (PI IPR at the block pressure) and the tubing VLP.</summary>
    public WellSystem CurrentWellSystem(out WellInflowState inflow)
    {
        inflow = Reservoir.GetWellInflow(WellName);
        double whp = WellheadPressureSchedule?.Invoke(Reservoir.TimeDays) ?? WellheadPressurePsia;
        var ipr = new ProductivityIndexIpr(inflow.AverageBlockPressurePsia, Math.Max(inflow.ProductivityIndex, 1e-9));
        return new WellSystem(ipr, Fluid, Tubing, Correlation, whp, WellheadTemperatureF, BottomholeTemperatureF,
            Math.Clamp(inflow.WaterCut, 0, 1), ProducingGorScfStb) { Segments = TraverseSegments };
    }

    /// <summary>Solve the current operating point and impose its BHP on the reservoir model (shut in if the well cannot flow).</summary>
    public OperatingPoint Couple()
    {
        var ws = CurrentWellSystem(out var inflow);
        var op = ws.Solve();
        if (op.Found) Reservoir.SetWellControl(WellName, SimWellControl.Bhp, op.FlowingPressurePsia);
        else Reservoir.SetWellControl(WellName, SimWellControl.Bhp, inflow.AverageBlockPressurePsia + 1000); // shut in (no cross-flow into producers)
        History.Add(new CouplingPoint(Reservoir.TimeDays, op.Found ? op.Rate : 0, op.FlowingPressurePsia, ws.WellheadPressurePsia,
            inflow.AverageBlockPressurePsia, inflow.ProductivityIndex, ws.WaterCut, op.Found, double.NaN, double.NaN, double.NaN));
        return op;
    }

    /// <summary>
    /// Run the coupled model to <paramref name="endTimeDays"/>, re-solving the operating point every
    /// <paramref name="couplingIntervalDays"/>. Returns the coupling history (one point per interval).
    /// </summary>
    public IReadOnlyList<CouplingPoint> Run(double endTimeDays, double couplingIntervalDays)
    {
        while (Reservoir.TimeDays < endTimeDays - 1e-9)
        {
            Couple();
            double tEnd = Math.Min(endTimeDays, Reservoir.TimeDays + couplingIntervalDays);
            TimeStepReport? last = null;
            while (Reservoir.TimeDays < tEnd - 1e-9) last = Reservoir.Step(tEnd - Reservoir.TimeDays);
            if (last is not null)
            {
                foreach (var w in last.Wells)
                {
                    if (!string.Equals(w.Name, WellName, StringComparison.OrdinalIgnoreCase)) continue;
                    History[^1] = History[^1] with
                    {
                        SimulatedOilRateStbPerDay = w.OilRateStbPerDay, SimulatedWaterRateStbPerDay = w.WaterRateStbPerDay, CumulativeOilStb = w.CumulativeOilStb,
                    };
                }
            }
        }
        return History;
    }

    /// <summary>Wellhead pressure implied by the tubing for a liquid rate and BHP (consistency check), psia.</summary>
    public double WellheadPressureFor(double liquidRateStbPerDay, double bhpPsia, double waterCut) =>
        new PressureTraverse(Fluid, Tubing, Correlation, TraverseSegments)
            .WellheadPressure(FlowRates.FromLiquid(Math.Max(liquidRateStbPerDay, 1e-3), waterCut, ProducingGorScfStb), bhpPsia, WellheadTemperatureF, BottomholeTemperatureF);
}
