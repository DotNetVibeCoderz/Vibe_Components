using OilGas.Reservoir.Simulation;

namespace OilGas.Simulation;

/// <summary>
/// Adapts the IMPES <see cref="BlackOilSimulator"/> (OilGas.Reservoir) to <see cref="ICoupledReservoirModel"/>, so
/// <see cref="WellboreCoupling"/> can couple tubing VLP to either simulator.
/// </summary>
public sealed class ImpesCoupledModel(BlackOilSimulator simulator) : ICoupledReservoirModel
{
    /// <summary>The wrapped simulator.</summary>
    public BlackOilSimulator Simulator { get; } = simulator ?? throw new ArgumentNullException(nameof(simulator));

    /// <inheritdoc />
    public double TimeDays => Simulator.TimeDays;

    /// <inheritdoc />
    public WellInflowState GetWellInflow(string wellName)
    {
        var w = Simulator.GetWellInflow(wellName);
        return new WellInflowState(w.WellName, w.ProductivityIndex, w.AverageBlockPressurePsia, w.WaterCut, w.BhpPsia, w.OilRateStbPerDay, w.WaterRateStbPerDay);
    }

    /// <inheritdoc />
    public void SetWellControl(string wellName, SimWellControl control, double target) => Simulator.SetWellControl(wellName, control, target);

    /// <inheritdoc />
    public TimeStepReport Step(double maxDtDays = double.MaxValue) => Simulator.Step(maxDtDays);
}
