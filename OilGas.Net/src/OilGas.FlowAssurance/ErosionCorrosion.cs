namespace OilGas.FlowAssurance;

/// <summary>API RP 14E erosional-velocity check result.</summary>
/// <param name="MixtureDensityLbmFt3">Gas-liquid mixture density, lbm/ft³.</param>
/// <param name="ErosionalVelocityFtS">Erosional velocity limit Ve, ft/s.</param>
/// <param name="ActualVelocityFtS">Actual mixture velocity, ft/s (NaN if not computed).</param>
/// <param name="MinimumAreaIn2">Minimum flow area to stay below Ve, in².</param>
/// <param name="VelocityRatio">Actual / erosional velocity.</param>
/// <param name="Acceptable">True if actual ≤ erosional.</param>
public sealed record ErosionCheckResult(double MixtureDensityLbmFt3, double ErosionalVelocityFtS, double ActualVelocityFtS,
    double MinimumAreaIn2, double VelocityRatio, bool Acceptable);

/// <summary>API RP 14E erosional velocity for two-phase lines.</summary>
public static class Erosion
{
    /// <summary>Erosional velocity Ve = C/√ρm, ft/s (C = 100 continuous, 125 intermittent; up to 150–200 for non-corrosive service).</summary>
    public static double ErosionalVelocityFtS(double mixtureDensityLbmFt3, double cFactor = 100) => cFactor / Math.Sqrt(mixtureDensityLbmFt3);

    /// <summary>
    /// API RP 14E mixture density: ρm = (12409·SL·P + 2.7·R·Sg·P)/(198.7·P + R·T·Z), lbm/ft³ (P psia, T °R, R scf/bbl).
    /// </summary>
    public static double MixtureDensityLbmFt3(double pressurePsia, double temperatureF, double liquidSpecificGravity, double gasSpecificGravity,
        double gasLiquidRatioScfBbl, double z = 1.0)
    {
        double t = temperatureF + 459.67;
        return (12409 * liquidSpecificGravity * pressurePsia + 2.7 * gasLiquidRatioScfBbl * gasSpecificGravity * pressurePsia)
               / (198.7 * pressurePsia + gasLiquidRatioScfBbl * t * z);
    }

    /// <summary>API RP 14E minimum cross-sectional area A = (9.35 + Z·R·T/(21.25·P))/Ve, in² per 1000 bbl/d of liquid.</summary>
    public static double MinimumAreaIn2Per1000Bpd(double pressurePsia, double temperatureF, double gasLiquidRatioScfBbl, double z, double erosionalVelocityFtS) =>
        (9.35 + z * gasLiquidRatioScfBbl * (temperatureF + 459.67) / (21.25 * pressurePsia)) / erosionalVelocityFtS;

    /// <summary>Full API RP 14E check for a line of given ID carrying a liquid rate with a GLR.</summary>
    public static ErosionCheckResult Check(double pressurePsia, double temperatureF, double liquidRateBblD, double gasLiquidRatioScfBbl,
        double liquidSpecificGravity, double gasSpecificGravity, double innerDiameterIn, double z = 1.0, double cFactor = 100)
    {
        double rho = MixtureDensityLbmFt3(pressurePsia, temperatureF, liquidSpecificGravity, gasSpecificGravity, gasLiquidRatioScfBbl, z);
        double ve = ErosionalVelocityFtS(rho, cFactor);
        double amin = MinimumAreaIn2Per1000Bpd(pressurePsia, temperatureF, gasLiquidRatioScfBbl, z, ve) * liquidRateBblD / 1000;
        double area = Math.PI * innerDiameterIn * innerDiameterIn / 4;
        double v = ve * amin / area; // velocity scales inversely with area
        return new ErosionCheckResult(rho, ve, v, amin, v / ve, v <= ve);
    }
}

/// <summary>CO2 corrosion rate result.</summary>
/// <param name="Co2PartialPressureBar">CO2 partial pressure, bar.</param>
/// <param name="Co2FugacityBar">CO2 fugacity, bar.</param>
/// <param name="BaseRateMmPerYear">Uncorrected (worst-case) rate, mm/yr.</param>
/// <param name="ScaleFactor">Protective-scale factor (≤ 1).</param>
/// <param name="CorrosionRateMmPerYear">Predicted rate, mm/yr.</param>
public sealed record CorrosionResult(double Co2PartialPressureBar, double Co2FugacityBar, double BaseRateMmPerYear, double ScaleFactor, double CorrosionRateMmPerYear)
{
    /// <summary>Predicted rate in mils per year.</summary>
    public double CorrosionRateMpy => CorrosionRateMmPerYear * 39.3701;
}

/// <summary>de Waard &amp; Milliams CO2 corrosion of carbon steel.</summary>
public static class Co2Corrosion
{
    /// <summary>
    /// de Waard-Milliams (1975) nomogram equation: log10(V mm/yr) = 5.8 − 1710/T + 0.67·log10(pCO2), T in K, pCO2 in bar.
    /// </summary>
    public static double DeWaardMilliams1975MmPerYear(double temperatureF, double co2PartialPressurePsia)
    {
        double tk = (temperatureF - 32) / 1.8 + 273.15;
        double pco2 = co2PartialPressurePsia / 14.5037738;
        return Math.Pow(10, 5.8 - 1710 / tk + 0.67 * Math.Log10(pco2));
    }

    /// <summary>
    /// de Waard, Lotz &amp; Milliams (1991): base rate with CO2 fugacity (log a = (0.0031 − 1.4/T)·P) and protective scale factor
    /// log Fs = 2400/T − 0.6·log fCO2 − 6.7 (Fs ≤ 1).
    /// </summary>
    /// <param name="temperatureF">Temperature, °F.</param>
    /// <param name="totalPressurePsia">Total pressure, psia.</param>
    /// <param name="co2MoleFraction">CO2 mole fraction in the gas.</param>
    /// <param name="applyFugacity">Use fugacity instead of partial pressure.</param>
    /// <param name="applyScaleFactor">Apply the protective FeCO3 scale factor.</param>
    public static CorrosionResult DeWaardMilliams1991(double temperatureF, double totalPressurePsia, double co2MoleFraction,
        bool applyFugacity = true, bool applyScaleFactor = true)
    {
        double tk = (temperatureF - 32) / 1.8 + 273.15;
        double pBar = totalPressurePsia / 14.5037738;
        double pco2 = co2MoleFraction * pBar;
        double f = applyFugacity ? pco2 * Math.Pow(10, (0.0031 - 1.4 / tk) * pBar) : pco2;
        double v = Math.Pow(10, 5.8 - 1710 / tk + 0.67 * Math.Log10(f));
        double fs = applyScaleFactor ? Math.Min(1, Math.Pow(10, 2400 / tk - 0.6 * Math.Log10(f) - 6.7)) : 1;
        return new CorrosionResult(pco2, f, v, fs, v * fs);
    }

    /// <summary>Remaining life (years) for a corrosion allowance (mm) at a rate (mm/yr).</summary>
    public static double RemainingLifeYears(double corrosionAllowanceMm, double rateMmPerYear) => corrosionAllowanceMm / rateMmPerYear;
}
