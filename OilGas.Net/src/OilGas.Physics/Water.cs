namespace OilGas.Physics;

/// <summary>Pure water and oilfield brine physical properties.</summary>
public static class Water
{
    /// <summary>
    /// Density of air-free pure water at 1 atm, kg/m³, by the Kell (1975) polynomial (valid 0–150 °C).
    /// </summary>
    public static double DensityKgM3(double temperatureC)
    {
        double t = temperatureC;
        double num = 999.83952 + 16.945176 * t - 7.9870401e-3 * t * t - 46.170461e-6 * t * t * t
                     + 105.56302e-9 * t * t * t * t - 280.54253e-12 * t * t * t * t * t;
        return num / (1 + 16.879850e-3 * t);
    }

    /// <summary>Density of pure water at 1 atm in lbm/ft³ (Kell 1975).</summary>
    public static double DensityLbmFt3(double temperatureF) => DensityKgM3((temperatureF - 32) / 1.8) / 16.01846337;

    /// <summary>
    /// Dynamic viscosity of pure liquid water, cP (mPa·s), by the Vogel-type fit μ = 2.414e-5·10^(247.8/(T−140)) Pa·s, T in K
    /// (within ~2.5 % of IAPWS 2008 between 0 and 370 °C).
    /// </summary>
    public static double ViscosityCp(double temperatureC)
    {
        double tk = temperatureC + 273.15;
        return 2.414e-5 * Math.Pow(10, 247.8 / (tk - 140.0)) * 1000.0;
    }

    /// <summary>Thermal conductivity of liquid water, W/(m·K), quadratic fit of IAPWS data (0–100 °C).</summary>
    public static double ThermalConductivityWmK(double temperatureC) =>
        0.5650 + 1.9e-3 * temperatureC - 7.9e-6 * temperatureC * temperatureC;

    /// <summary>
    /// Brine density at standard conditions (14.7 psia, 60 °F), lbm/ft³ — McCain (1991): ρ = 62.368 + 0.438603·S + 1.60074e-3·S².
    /// </summary>
    /// <param name="salinityWtPct">Total dissolved solids, weight percent.</param>
    public static double BrineDensityStandardLbmFt3(double salinityWtPct) =>
        62.368 + 0.438603 * salinityWtPct + 1.60074e-3 * salinityWtPct * salinityWtPct;

    /// <summary>Brine specific gravity at standard conditions (relative to water at 60 °F, 62.368 lbm/ft³), McCain (1991).</summary>
    public static double BrineSpecificGravity(double salinityWtPct) => BrineDensityStandardLbmFt3(salinityWtPct) / 62.368;

    /// <summary>
    /// Brine viscosity, cP — McCain (1991): atmospheric viscosity μ1 = A·T^(−B) with salinity-dependent A, B,
    /// corrected for pressure by μ/μ1 = 0.9994 + 4.0295e-5·p + 3.1062e-9·p². Valid 100–400 °F, S ≤ 26 wt%.
    /// </summary>
    public static double BrineViscosityCp(double temperatureF, double pressurePsia, double salinityWtPct)
    {
        double s = salinityWtPct;
        double a = 109.574 - 8.40564 * s + 0.313314 * s * s + 8.72213e-3 * s * s * s;
        double b = 1.12166 - 2.63951e-2 * s + 6.79461e-4 * s * s + 5.47119e-5 * s * s * s - 1.55586e-6 * s * s * s * s;
        double mu1 = a * Math.Pow(temperatureF, -b);
        return mu1 * (0.9994 + 4.0295e-5 * pressurePsia + 3.1062e-9 * pressurePsia * pressurePsia);
    }

    /// <summary>Converts salinity in ppm (mg/kg) to weight percent.</summary>
    public static double PpmToWeightPercent(double ppm) => ppm / 1e4;
}
