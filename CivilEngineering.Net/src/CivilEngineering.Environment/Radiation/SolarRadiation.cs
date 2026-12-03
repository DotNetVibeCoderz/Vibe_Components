using CivilEngineering.Environment.Solar;

namespace CivilEngineering.Environment.Radiation;

/// <summary>Beam/diffuse/global irradiance triple in W/m².</summary>
/// <param name="DirectNormal">Direct (beam) normal irradiance DNI in W/m².</param>
/// <param name="DiffuseHorizontal">Diffuse horizontal irradiance DHI in W/m².</param>
/// <param name="GlobalHorizontal">Global horizontal irradiance GHI in W/m².</param>
public readonly record struct Irradiance(double DirectNormal, double DiffuseHorizontal, double GlobalHorizontal)
{
    /// <summary>Zero irradiance (night).</summary>
    public static Irradiance Zero => default;
}

/// <summary>Extraterrestrial radiation and atmospheric helpers (Duffie &amp; Beckman, <i>Solar Engineering of Thermal Processes</i>, 4th ed., ch. 1–2).</summary>
public static class SolarRadiation
{
    /// <summary>Solar constant G_sc in W/m² (WRC value used by Duffie &amp; Beckman and ASHRAE).</summary>
    public const double SolarConstant = 1367.0;

    private const double Deg = Math.PI / 180.0;

    /// <summary>Extraterrestrial irradiance on a plane normal to the sun, W/m² (Duffie &amp; Beckman eq. 1.4.1a).</summary>
    public static double ExtraterrestrialNormal(int dayOfYear)
    {
        ValidateDay(dayOfYear);
        return SolarConstant * (1 + 0.033 * Math.Cos(2 * Math.PI * dayOfYear / 365.0));
    }

    /// <summary>Extraterrestrial irradiance on a horizontal plane, W/m² (zero when the sun is below the horizon).</summary>
    public static double ExtraterrestrialHorizontal(int dayOfYear, double zenithDeg) =>
        Math.Max(0, ExtraterrestrialNormal(dayOfYear) * Math.Cos(zenithDeg * Deg));

    /// <summary>Solar declination in degrees by Cooper's equation (Duffie &amp; Beckman eq. 1.6.1a).</summary>
    public static double DeclinationCooper(int dayOfYear)
    {
        ValidateDay(dayOfYear);
        return 23.45 * Math.Sin(2 * Math.PI * (284 + dayOfYear) / 365.0);
    }

    /// <summary>Sunset hour angle ω_s in degrees for a latitude and declination in degrees (Duffie &amp; Beckman eq. 1.6.10).</summary>
    public static double SunsetHourAngle(double latitudeDeg, double declinationDeg)
    {
        double c = -Math.Tan(latitudeDeg * Deg) * Math.Tan(declinationDeg * Deg);
        return Math.Acos(Math.Clamp(c, -1, 1)) / Deg;
    }

    /// <summary>
    /// Daily extraterrestrial irradiation on a horizontal surface H₀ in J/m² (Duffie &amp; Beckman
    /// eq. 1.10.3, declination by Cooper's equation).
    /// </summary>
    public static double DailyExtraterrestrialHorizontal(double latitudeDeg, int dayOfYear)
    {
        double dec = DeclinationCooper(dayOfYear);
        double ws = SunsetHourAngle(latitudeDeg, dec);
        double phi = latitudeDeg * Deg, d = dec * Deg;
        return 24 * 3600 * SolarConstant / Math.PI * (1 + 0.033 * Math.Cos(2 * Math.PI * dayOfYear / 365.0))
               * (Math.Cos(phi) * Math.Cos(d) * Math.Sin(ws * Deg) + Math.PI * ws / 180.0 * Math.Sin(phi) * Math.Sin(d));
    }

    /// <summary>Relative optical air mass by Kasten &amp; Young (1989); infinite when the sun is below the horizon.</summary>
    public static double AirMass(double zenithDeg)
    {
        double alt = 90.0 - zenithDeg;
        if (alt <= -2) return double.PositiveInfinity;
        return 1.0 / (Math.Sin(Math.Max(alt, 0) * Deg) + 0.50572 * Math.Pow(alt + 6.07995, -1.6364));
    }

    /// <summary>
    /// Erbs et al. (1982) diffuse fraction k_d = DHI/GHI as a function of the clearness index
    /// k_t = GHI / extraterrestrial horizontal (Duffie &amp; Beckman eq. 2.10.1).
    /// </summary>
    public static double ErbsDiffuseFraction(double clearnessIndex)
    {
        double kt = Math.Clamp(clearnessIndex, 0, 1);
        if (kt <= 0.22) return 1.0 - 0.09 * kt;
        if (kt <= 0.80) return 0.9511 - 0.1604 * kt + 4.388 * kt * kt - 16.638 * kt * kt * kt + 12.336 * kt * kt * kt * kt;
        return 0.165;
    }

    /// <summary>
    /// Splits a measured global horizontal irradiance into DNI/DHI with the Erbs correlation.
    /// </summary>
    public static Irradiance SplitGlobal(double globalHorizontal, SolarPosition sun, int dayOfYear)
    {
        if (globalHorizontal <= 0 || !sun.IsAboveHorizon) return Irradiance.Zero;
        double cosZ = Math.Max(Math.Cos(sun.Zenith * Deg), 0.0175); // limit at 89°
        double i0h = ExtraterrestrialNormal(dayOfYear) * cosZ;
        double kd = ErbsDiffuseFraction(globalHorizontal / i0h);
        double dhi = kd * globalHorizontal;
        double dni = Math.Max(0, (globalHorizontal - dhi) / cosZ);
        dni = Math.Min(dni, ExtraterrestrialNormal(dayOfYear));
        return new Irradiance(dni, dhi, globalHorizontal);
    }

    internal static void ValidateDay(int dayOfYear)
    {
        if (dayOfYear is < 1 or > 366) throw new ArgumentOutOfRangeException(nameof(dayOfYear), dayOfYear, "Day of year must be 1…366.");
    }
}
