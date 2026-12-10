namespace OilGas.Core.Units;

/// <summary>Physical and oilfield engineering constants.</summary>
public static class Constants
{
    public const double R = 8.314462618;              // J/(mol K)
    public const double RField = 10.7316;             // psia ft3 / (lbmol °R)
    public const double Gravity = 9.80665;            // m/s2
    public const double GcField = 32.174;             // lbm ft / (lbf s2)
    public const double StandardPressurePsia = 14.696;
    public const double StandardTemperatureR = 519.67;   // 60 °F
    public const double StandardPressurePa = 101325;
    public const double StandardTemperatureK = 288.7056; // 60 °F
    public const double AirMolarMass = 28.9647;       // g/mol
    public const double WaterDensityLbmFt3 = 62.4;    // at standard conditions
    public const double WaterDensityKgM3 = 999.0;
    public const double FreshWaterGradientPsiFt = 0.433;
    public const double DarcyConstantField = 0.001127; // bbl/(d ft2 psi/ft) per mD/cP
    public const double RadialFlowConstant = 141.2;   // radial Darcy field units
    public const double CubicFeetPerBarrel = 5.614583;
}
