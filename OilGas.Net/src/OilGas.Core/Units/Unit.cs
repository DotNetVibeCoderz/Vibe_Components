namespace OilGas.Core.Units;

/// <summary>Physical dimension of a quantity. Conversion is only allowed within the same dimension.</summary>
public enum Dimension
{
    Dimensionless,
    Length,
    Area,
    Volume,
    Mass,
    Time,
    Temperature,
    Pressure,
    Density,
    Viscosity,
    Permeability,
    VolumeRate,
    MassRate,
    Energy,
    Power,
    Velocity,
    Force,
    Torque,
    GasOilRatio,
    PressureGradient,
    Angle,
    Compressibility
}

/// <summary>
/// A unit of measure defined by an affine mapping to the SI base unit of its dimension:
/// <c>si = value * Factor + Offset</c>.
/// </summary>
public sealed record Unit(string Symbol, string Name, Dimension Dimension, double Factor, double Offset = 0)
{
    public double ToSI(double value) => value * Factor + Offset;
    public double FromSI(double si) => (si - Offset) / Factor;
    public override string ToString() => Symbol;
}
