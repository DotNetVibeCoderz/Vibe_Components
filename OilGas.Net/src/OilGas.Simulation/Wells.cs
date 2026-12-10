using OilGas.Reservoir.Simulation;

namespace OilGas.Simulation;

/// <summary>
/// Linearized inflow of a well at the current reservoir state (lagged mobilities): liquid rate
/// q = J·(p̄ − pwf) with J = Σ WI·(λo/Bo + λw/Bw) over the open completions, and p̄ the WI·mobility-weighted block pressure
/// referred to the well's reference depth.
/// </summary>
/// <param name="WellName">Well name.</param>
/// <param name="ProductivityIndex">Surface liquid productivity (producers) or water injectivity (injectors), STB/d/psi.</param>
/// <param name="AverageBlockPressurePsia">Mobility-weighted completion-block pressure at the well reference depth, psia.</param>
/// <param name="WaterCut">Surface water cut implied by the completion mobilities (producers), fraction.</param>
/// <param name="BhpPsia">Current bottom-hole pressure, psia.</param>
/// <param name="OilRateStbPerDay">Current oil rate (production positive), STB/d.</param>
/// <param name="WaterRateStbPerDay">Current water rate (production positive; injection for injectors), STB/d.</param>
public readonly record struct WellInflowState(string WellName, double ProductivityIndex, double AverageBlockPressurePsia, double WaterCut,
    double BhpPsia, double OilRateStbPerDay, double WaterRateStbPerDay)
{
    /// <summary>Liquid rate at a flowing bottom-hole pressure (linear IPR), STB/d.</summary>
    public double LiquidRateAt(double pwfPsia) => Math.Max(0, ProductivityIndex * (AverageBlockPressurePsia - pwfPsia));
}

/// <summary>
/// A reservoir model whose wells can be re-targeted between time steps — the seam used by <see cref="WellboreCoupling"/> to couple
/// the reservoir with tubing vertical-lift performance (nodal analysis).
/// </summary>
public interface ICoupledReservoirModel
{
    /// <summary>Current simulation time, days.</summary>
    double TimeDays { get; }

    /// <summary>Linearized inflow of a well at the current state.</summary>
    WellInflowState GetWellInflow(string wellName);

    /// <summary>Change a well's control mode and target (rate in STB/d or BHP in psia) for the next steps.</summary>
    void SetWellControl(string wellName, SimWellControl control, double target);

    /// <summary>Advance one adaptive time step not exceeding <paramref name="maxDtDays"/>.</summary>
    TimeStepReport Step(double maxDtDays = double.MaxValue);
}
