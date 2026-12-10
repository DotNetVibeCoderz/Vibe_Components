namespace OilGas.Physics;

/// <summary>Hydrostatic pressure helpers in oilfield units.</summary>
public static class Hydrostatics
{
    /// <summary>Fresh water gradient at 60 °F, psi/ft.</summary>
    public const double FreshWaterGradientPsiFt = 0.433;

    /// <summary>Pressure gradient of a liquid column from density: dp/dz = ρ/144 (psi/ft, ρ in lbm/ft³).</summary>
    public static double GradientFromDensityPsiFt(double densityLbmFt3) => densityLbmFt3 / 144.0;

    /// <summary>Pressure gradient of a liquid column from specific gravity: 0.433·SG psi/ft.</summary>
    public static double GradientFromSpecificGravityPsiFt(double specificGravity) => FreshWaterGradientPsiFt * specificGravity;

    /// <summary>Pressure gradient of drilling mud: 0.052·MW psi/ft (MW in ppg).</summary>
    public static double GradientFromMudWeightPsiFt(double mudWeightPpg) => 0.052 * mudWeightPpg;

    /// <summary>Pressure at depth for a constant-gradient column: p = p_surface + gradient·TVD.</summary>
    public static double PressureAtDepthPsia(double surfacePressurePsia, double gradientPsiFt, double trueVerticalDepthFt) =>
        surfacePressurePsia + gradientPsiFt * trueVerticalDepthFt;

    /// <summary>Equivalent mud weight (ppg) for a pressure at depth.</summary>
    public static double EquivalentMudWeightPpg(double pressurePsi, double trueVerticalDepthFt) => pressurePsi / (0.052 * trueVerticalDepthFt);

    /// <summary>
    /// Static gas column pressure (average temperature and Z method): p_bottom = p_top·exp(0.01875·γg·H/(Z̄·T̄)), T̄ in °R.
    /// </summary>
    public static double GasColumnPressurePsia(double topPressurePsia, double gasSpecificGravity, double verticalHeightFt,
        double averageTemperatureF, double averageZ = 1.0) =>
        topPressurePsia * Math.Exp(0.01875 * gasSpecificGravity * verticalHeightFt / (averageZ * (averageTemperatureF + 459.67)));
}

/// <summary>Ideal (and real, via Z) gas helpers in oilfield units.</summary>
public static class IdealGas
{
    /// <summary>Universal gas constant, psia·ft³/(lbmol·°R).</summary>
    public const double R = 10.7316;

    /// <summary>Molar mass of air, lbm/lbmol.</summary>
    public const double AirMolarMass = 28.9647;

    /// <summary>Standard cubic feet per lbmol at 14.696 psia and 60 °F.</summary>
    public const double ScfPerLbmol = 379.49;

    /// <summary>Gas density ρ = p·M/(Z·R·T), lbm/ft³.</summary>
    public static double DensityLbmFt3(double pressurePsia, double temperatureF, double molarMass, double z = 1.0) =>
        pressurePsia * molarMass / (z * R * (temperatureF + 459.67));

    /// <summary>Molar volume V = Z·R·T/p, ft³/lbmol.</summary>
    public static double MolarVolumeFt3PerLbmol(double pressurePsia, double temperatureF, double z = 1.0) =>
        z * R * (temperatureF + 459.67) / pressurePsia;

    /// <summary>Molar mass from gas specific gravity (air = 1): M = 28.9647·γg.</summary>
    public static double MolarMassFromSpecificGravity(double gasSpecificGravity) => AirMolarMass * gasSpecificGravity;

    /// <summary>Gas specific gravity from molar mass.</summary>
    public static double SpecificGravityFromMolarMass(double molarMass) => molarMass / AirMolarMass;

    /// <summary>Converts a standard gas volume (scf) to in-situ volume (ft³) at p, T and Z.</summary>
    public static double InSituVolumeFt3(double standardVolumeScf, double pressurePsia, double temperatureF, double z = 1.0) =>
        standardVolumeScf * 14.696 / pressurePsia * (temperatureF + 459.67) / 519.67 * z;
}
