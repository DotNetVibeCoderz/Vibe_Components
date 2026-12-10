namespace OilGas.Physics;

/// <summary>
/// Dimensionless groups used in fluid flow and heat transfer. Methods without a unit suffix expect any
/// consistent unit system (typically SI); <c>*Field</c> overloads take oilfield units.
/// </summary>
public static class Dimensionless
{
    /// <summary>Reynolds number Re = ρ·v·L/μ (consistent units, e.g. kg/m³, m/s, m, Pa·s).</summary>
    public static double Reynolds(double density, double velocity, double length, double viscosity) =>
        density * velocity * length / viscosity;

    /// <summary>Reynolds number in oilfield units: Re = 1488·ρ·v·D/μ with D in ft, i.e. 124·ρ·v·d/μ with d in inches.</summary>
    /// <param name="densityLbmFt3">Fluid density, lbm/ft³.</param>
    /// <param name="velocityFtS">Velocity, ft/s.</param>
    /// <param name="diameterIn">Pipe inner diameter, in.</param>
    /// <param name="viscosityCp">Dynamic viscosity, cP.</param>
    public static double ReynoldsField(double densityLbmFt3, double velocityFtS, double diameterIn, double viscosityCp) =>
        124.0 * densityLbmFt3 * velocityFtS * diameterIn / viscosityCp;

    /// <summary>Froude number Fr = v/√(g·L).</summary>
    public static double Froude(double velocity, double length, double gravity = 9.80665) =>
        velocity / Math.Sqrt(gravity * length);

    /// <summary>Prandtl number Pr = cp·μ/k (consistent units).</summary>
    public static double Prandtl(double heatCapacity, double viscosity, double thermalConductivity) =>
        heatCapacity * viscosity / thermalConductivity;

    /// <summary>Prandtl number in field units: cp in Btu/(lbm·°F), μ in cP, k in Btu/(hr·ft·°F). Uses 1 cP = 2.4191 lbm/(ft·hr).</summary>
    public static double PrandtlField(double heatCapacityBtuLbmF, double viscosityCp, double conductivityBtuHrFtF) =>
        heatCapacityBtuLbmF * viscosityCp * 2.4191 / conductivityBtuHrFtF;

    /// <summary>Nusselt number Nu = h·L/k.</summary>
    public static double Nusselt(double heatTransferCoefficient, double length, double thermalConductivity) =>
        heatTransferCoefficient * length / thermalConductivity;

    /// <summary>Grashof number Gr = g·β·ΔT·L³/ν².</summary>
    public static double Grashof(double thermalExpansion, double deltaT, double length, double kinematicViscosity, double gravity = 9.80665) =>
        gravity * thermalExpansion * Math.Abs(deltaT) * length * length * length / (kinematicViscosity * kinematicViscosity);

    /// <summary>Rayleigh number Ra = Gr·Pr.</summary>
    public static double Rayleigh(double grashof, double prandtl) => grashof * prandtl;

    /// <summary>Weber number We = ρ·v²·L/σ.</summary>
    public static double Weber(double density, double velocity, double length, double surfaceTension) =>
        density * velocity * velocity * length / surfaceTension;

    /// <summary>Péclet number Pe = Re·Pr.</summary>
    public static double Peclet(double reynolds, double prandtl) => reynolds * prandtl;
}
