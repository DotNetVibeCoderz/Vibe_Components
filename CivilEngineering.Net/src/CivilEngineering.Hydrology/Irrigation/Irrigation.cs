namespace CivilEngineering.Hydrology.Irrigation;

/// <summary>Daily weather input for FAO-56 Penman–Monteith.</summary>
/// <param name="DayOfYear">Julian day J (1–366).</param>
/// <param name="TMin">Daily minimum air temperature, °C.</param>
/// <param name="TMax">Daily maximum air temperature, °C.</param>
/// <param name="LatitudeDegrees">Latitude, degrees (south negative).</param>
/// <param name="ElevationM">Station elevation above sea level, m.</param>
/// <param name="WindSpeed">Wind speed at <paramref name="WindHeight"/>, m/s.</param>
/// <param name="WindHeight">Anemometer height, m (2 for standard).</param>
/// <param name="RhMin">Minimum relative humidity, %.</param>
/// <param name="RhMax">Maximum relative humidity, %.</param>
/// <param name="RhMean">Mean relative humidity, % (used when RhMin/RhMax are missing).</param>
/// <param name="DewPoint">Dew-point temperature, °C (preferred source of e_a when given).</param>
/// <param name="SunshineHours">Actual sunshine duration n, hours.</param>
/// <param name="SolarRadiation">Measured solar radiation R_s, MJ m⁻² day⁻¹ (overrides sunshine).</param>
/// <param name="Albedo">Surface albedo (0.23 for the grass reference).</param>
public sealed record DailyWeather(
    int DayOfYear, double TMin, double TMax, double LatitudeDegrees, double ElevationM,
    double WindSpeed = 2, double WindHeight = 2,
    double? RhMin = null, double? RhMax = null, double? RhMean = null, double? DewPoint = null,
    double? SunshineHours = null, double? SolarRadiation = null, double Albedo = 0.23);

/// <summary>FAO-56 reference evapotranspiration with intermediate terms (units as in FAO-56).</summary>
/// <param name="Et0">Reference evapotranspiration, mm/day.</param>
/// <param name="Delta">Slope of the saturation vapour pressure curve Δ, kPa/°C.</param>
/// <param name="Gamma">Psychrometric constant γ, kPa/°C.</param>
/// <param name="SaturationVapourPressure">e_s, kPa.</param>
/// <param name="ActualVapourPressure">e_a, kPa.</param>
/// <param name="WindSpeed2m">u₂, m/s.</param>
/// <param name="ExtraterrestrialRadiation">R_a, MJ m⁻² day⁻¹.</param>
/// <param name="DaylightHours">Maximum sunshine duration N, h.</param>
/// <param name="SolarRadiation">R_s, MJ m⁻² day⁻¹.</param>
/// <param name="ClearSkyRadiation">R_so, MJ m⁻² day⁻¹.</param>
/// <param name="NetShortwave">R_ns, MJ m⁻² day⁻¹.</param>
/// <param name="NetLongwave">R_nl, MJ m⁻² day⁻¹.</param>
/// <param name="NetRadiation">R_n, MJ m⁻² day⁻¹.</param>
public sealed record Et0Result(double Et0, double Delta, double Gamma, double SaturationVapourPressure, double ActualVapourPressure,
    double WindSpeed2m, double ExtraterrestrialRadiation, double DaylightHours, double SolarRadiation, double ClearSkyRadiation,
    double NetShortwave, double NetLongwave, double NetRadiation);

/// <summary>Reference evapotranspiration (Allen, Pereira, Raes &amp; Smith 1998, FAO Irrigation and Drainage Paper 56).</summary>
public static class Evapotranspiration
{
    private const double Gsc = 0.0820, Sigma = 4.903e-9;

    /// <summary>Saturation vapour pressure e°(T) = 0.6108·exp(17.27T/(T + 237.3)), kPa (FAO-56 eq. 11).</summary>
    public static double SaturationVapourPressure(double tempC) => 0.6108 * Math.Exp(17.27 * tempC / (tempC + 237.3));

    /// <summary>Atmospheric pressure P = 101.3·((293 − 0.0065z)/293)^5.26, kPa (eq. 7).</summary>
    public static double AtmosphericPressure(double elevationM) => 101.3 * Math.Pow((293 - 0.0065 * elevationM) / 293, 5.26);

    /// <summary>Wind speed at 2 m from height z: u₂ = u_z·4.87/ln(67.8z − 5.42) (eq. 47).</summary>
    public static double WindSpeedAt2m(double speed, double heightM) =>
        heightM == 2 ? speed : speed * 4.87 / Math.Log(67.8 * heightM - 5.42);

    /// <summary>
    /// Extraterrestrial radiation R_a (MJ m⁻² day⁻¹, eq. 21) and daylight hours N (eq. 34) for latitude (degrees) and day of year.
    /// </summary>
    public static (double Ra, double DaylightHours) ExtraterrestrialRadiation(double latitudeDegrees, int dayOfYear)
    {
        if (dayOfYear is < 1 or > 366) throw new ArgumentOutOfRangeException(nameof(dayOfYear), "Day of year must be 1–366.");
        if (Math.Abs(latitudeDegrees) > 90) throw new ArgumentOutOfRangeException(nameof(latitudeDegrees), "Latitude must be within ±90°.");
        double phi = latitudeDegrees * Math.PI / 180;
        double dr = 1 + 0.033 * Math.Cos(2 * Math.PI / 365 * dayOfYear);           // eq. 23
        double delta = 0.409 * Math.Sin(2 * Math.PI / 365 * dayOfYear - 1.39);     // eq. 24
        double ws = Math.Acos(Math.Clamp(-Math.Tan(phi) * Math.Tan(delta), -1, 1)); // eq. 25
        double ra = 24 * 60 / Math.PI * Gsc * dr * (ws * Math.Sin(phi) * Math.Sin(delta) + Math.Cos(phi) * Math.Cos(delta) * Math.Sin(ws));
        return (ra, 24 / Math.PI * ws);
    }

    /// <summary>
    /// Daily FAO-56 Penman–Monteith reference ET (eq. 6) for the hypothetical grass reference, soil heat flux G = 0:
    /// ET₀ = [0.408Δ(R_n − G) + γ·900/(T + 273)·u₂(e_s − e_a)] / [Δ + γ(1 + 0.34u₂)], mm/day.
    /// e_a from dew point (eq. 14), RH_max/RH_min (eq. 17), RH_max (eq. 18), RH_mean (eq. 19) or T_min as dew point (eq. 48), in that order.
    /// R_s from measurement, Ångström with n (eq. 35), or Hargreaves' temperature method k_Rs = 0.16 (eq. 50).
    /// </summary>
    public static Et0Result PenmanMonteith(DailyWeather w)
    {
        ArgumentNullException.ThrowIfNull(w);
        if (w.TMax < w.TMin) throw new ArgumentException("TMax must be ≥ TMin.", nameof(w));
        double tmean = (w.TMax + w.TMin) / 2;
        double p = AtmosphericPressure(w.ElevationM);
        double gamma = 0.665e-3 * p;
        double eTmax = SaturationVapourPressure(w.TMax), eTmin = SaturationVapourPressure(w.TMin);
        double es = (eTmax + eTmin) / 2;
        double delta = 4098 * SaturationVapourPressure(tmean) / ((tmean + 237.3) * (tmean + 237.3));
        double ea;
        if (w.DewPoint is double td) ea = SaturationVapourPressure(td);
        else if (w.RhMax is double rhx && w.RhMin is double rhn) ea = (eTmin * rhx / 100 + eTmax * rhn / 100) / 2;
        else if (w.RhMax is double rhx2) ea = eTmin * rhx2 / 100;
        else if (w.RhMean is double rhm) ea = rhm / 100 * es;
        else ea = eTmin;
        double u2 = WindSpeedAt2m(w.WindSpeed, w.WindHeight);
        var (ra, nMax) = ExtraterrestrialRadiation(w.LatitudeDegrees, w.DayOfYear);
        double rs = w.SolarRadiation
                    ?? (w.SunshineHours is double n ? (0.25 + 0.5 * Math.Min(n, nMax) / nMax) * ra
                        : 0.16 * Math.Sqrt(w.TMax - w.TMin) * ra);
        double rso = (0.75 + 2e-5 * w.ElevationM) * ra;
        double rns = (1 - w.Albedo) * rs;
        double tk4 = (Math.Pow(w.TMax + 273.16, 4) + Math.Pow(w.TMin + 273.16, 4)) / 2;
        double rnl = Sigma * tk4 * (0.34 - 0.14 * Math.Sqrt(ea)) * (1.35 * Math.Min(rs / rso, 1.0) - 0.35);
        double rn = rns - rnl;
        double et0 = (0.408 * delta * rn + gamma * 900 / (tmean + 273) * u2 * (es - ea)) / (delta + gamma * (1 + 0.34 * u2));
        return new Et0Result(Math.Max(0, et0), delta, gamma, es, ea, u2, ra, nMax, rs, rso, rns, rnl, rn);
    }

    /// <summary>Hargreaves ET₀ = 0.0023·(T_mean + 17.8)·(T_max − T_min)^0.5·0.408·R_a, mm/day (FAO-56 eq. 52), when only temperature is available.</summary>
    public static double Hargreaves(double tMin, double tMax, double latitudeDegrees, int dayOfYear)
    {
        if (tMax < tMin) throw new ArgumentException("TMax must be ≥ TMin.", nameof(tMax));
        var (ra, _) = ExtraterrestrialRadiation(latitudeDegrees, dayOfYear);
        return 0.0023 * ((tMax + tMin) / 2 + 17.8) * Math.Sqrt(tMax - tMin) * 0.408 * ra;
    }
}

/// <summary>
/// FAO-56 single crop coefficient curve (Allen et al. 1998, ch. 6, Fig. 25 and eq. 66): constant K_c,ini during the initial
/// stage, linear to K_c,mid over development, constant mid-season, linear to K_c,end over the late season.
/// </summary>
/// <param name="KcIni">Initial K_c.</param>
/// <param name="KcMid">Mid-season K_c.</param>
/// <param name="KcEnd">End-of-season K_c.</param>
/// <param name="InitialDays">L_ini, days.</param>
/// <param name="DevelopmentDays">L_dev, days.</param>
/// <param name="MidDays">L_mid, days.</param>
/// <param name="LateDays">L_late, days.</param>
public sealed record CropCoefficientCurve(double KcIni, double KcMid, double KcEnd, int InitialDays, int DevelopmentDays, int MidDays, int LateDays)
{
    /// <summary>Lowland rice: K_c 1.05 / 1.20 / 0.75 (FAO-56 Table 12 gives K_c,end 0.90–0.60) with illustrative 30/30/60/30-day stages.</summary>
    public static CropCoefficientCurve Rice { get; } = new(1.05, 1.20, 0.75, 30, 30, 60, 30);
    /// <summary>Grain maize: K_c 0.30 / 1.20 / 0.35 (FAO-56 Table 12) with 20/35/40/30-day stages (FAO-56 Table 11).</summary>
    public static CropCoefficientCurve Maize { get; } = new(0.30, 1.20, 0.35, 20, 35, 40, 30);

    /// <summary>Season length, days.</summary>
    public int SeasonDays => InitialDays + DevelopmentDays + MidDays + LateDays;

    /// <summary>K_c on day <paramref name="day"/> after planting (1-based, evaluated at the day's midpoint).</summary>
    public double Kc(int day)
    {
        if (day < 1 || day > SeasonDays) throw new ArgumentOutOfRangeException(nameof(day), $"Day must be within 1–{SeasonDays}.");
        double t = day - 0.5;
        if (t <= InitialDays) return KcIni;
        t -= InitialDays;
        if (t <= DevelopmentDays) return KcIni + t / DevelopmentDays * (KcMid - KcIni);
        t -= DevelopmentDays;
        if (t <= MidDays) return KcMid;
        t -= MidDays;
        return KcMid + t / LateDays * (KcEnd - KcMid);
    }

    /// <summary>Daily K_c for the whole season.</summary>
    public double[] Daily() => Enumerable.Range(1, SeasonDays).Select(Kc).ToArray();

    /// <summary>Crop evapotranspiration ET_c = K_c·ET₀ for each day given daily ET₀ (mm/day).</summary>
    public double[] CropEvapotranspiration(IReadOnlyList<double> dailyEt0)
    {
        ArgumentNullException.ThrowIfNull(dailyEt0);
        int n = Math.Min(dailyEt0.Count, SeasonDays);
        var r = new double[n];
        for (int d = 0; d < n; d++) r[d] = Kc(d + 1) * dailyEt0[d];
        return r;
    }
}

/// <summary>Effective rainfall estimation methods.</summary>
public enum EffectiveRainfallMethod
{
    /// <summary>P_eff = f·P (fixed fraction, default 0.8).</summary>
    FixedPercentage,
    /// <summary>FAO/AGLW dependable rain (monthly): 0.6P − 10 for P ≤ 70 mm, 0.8P − 24 otherwise (Smith 1992, CROPWAT).</summary>
    Dependable,
    /// <summary>USDA-SCS (monthly): P(125 − 0.2P)/125 for P ≤ 250 mm, 125 + 0.1P otherwise (CROPWAT).</summary>
    UsdaScs,
}

/// <summary>Effective rainfall for irrigation planning.</summary>
public static class EffectiveRainfall
{
    /// <summary>Monthly effective rainfall (mm) from monthly rainfall P (mm).</summary>
    public static double Monthly(double rainfallMm, EffectiveRainfallMethod method, double fraction = 0.8)
    {
        if (rainfallMm < 0) throw new ArgumentOutOfRangeException(nameof(rainfallMm), "Rainfall must be non-negative.");
        double p = rainfallMm;
        return method switch
        {
            EffectiveRainfallMethod.FixedPercentage => fraction * p,
            EffectiveRainfallMethod.Dependable => Math.Max(0, p <= 70 ? 0.6 * p - 10 : 0.8 * p - 24),
            _ => p <= 250 ? p * (125 - 0.2 * p) / 125 : 125 + 0.1 * p,
        };
    }

    /// <summary>
    /// Basic-year 80 % dependable rainfall R₈₀ (Harza method used in KP-01): sort the n yearly values ascending and take
    /// rank m = n/5 + 1 (1-based, rounded down).
    /// </summary>
    public static double R80(IReadOnlyList<double> yearlyValues)
    {
        ArgumentNullException.ThrowIfNull(yearlyValues);
        if (yearlyValues.Count < 2) throw new ArgumentException("At least two years are required.", nameof(yearlyValues));
        var s = yearlyValues.OrderBy(v => v).ToArray();
        int m = s.Length / 5 + 1;
        return s[Math.Min(m, s.Length) - 1];
    }

    /// <summary>
    /// Effective rainfall for paddy per KP-01 (Kriteria Perencanaan Irigasi, 2013): Re = 0.7·R₈₀ / days, mm/day,
    /// where R₈₀ is the period (usually half-monthly) dependable rainfall in mm.
    /// </summary>
    public static double PaddyKp01(double r80PeriodMm, int days = 15)
    {
        if (days < 1) throw new ArgumentOutOfRangeException(nameof(days), "Days must be positive.");
        return 0.7 * Math.Max(0, r80PeriodMm) / days;
    }

    /// <summary>Effective rainfall for upland crops (palawija) per KP-01: Re = 0.7·R₅₀ / days (mm/day) with the 50 % dependable rainfall.</summary>
    public static double PalawijaKp01(double r50PeriodMm, int days = 15) => PaddyKp01(r50PeriodMm, days);
}

/// <summary>One planning period (usually half a month) of a paddy irrigation schedule.</summary>
/// <param name="Label">Period label (e.g. "Nov-1").</param>
/// <param name="Days">Days in the period.</param>
/// <param name="Et0">Reference ET₀, mm/day.</param>
/// <param name="R80">80 % dependable rainfall over the period, mm.</param>
/// <param name="Kc">Crop coefficient (ignored during land preparation).</param>
/// <param name="IsLandPreparation">True during land preparation (pre-saturation, puddling).</param>
/// <param name="WaterLayerReplacement">WLR, mm/day (KP-01: 50 mm over half a month = 3.3 mm/day, applied 1 and 2 months after transplanting).</param>
/// <param name="Percolation">Percolation + seepage P, mm/day (1–3 for clay, 4–5 for loam).</param>
public sealed record PaddyPeriod(string Label, int Days, double Et0, double R80, double Kc = 1.05, bool IsLandPreparation = false,
    double WaterLayerReplacement = 0, double Percolation = 2);

/// <summary>Water requirement of one period.</summary>
/// <param name="Label">Period label.</param>
/// <param name="CropEt">ET_c = K_c·ET₀ (0 during land preparation), mm/day.</param>
/// <param name="LandPreparation">Land preparation requirement IR (0 outside land preparation), mm/day.</param>
/// <param name="EffectiveRain">Re, mm/day.</param>
/// <param name="NetFieldRequirementMm">NFR, mm/day (≥ 0).</param>
/// <param name="NetFieldRequirementLps">NFR, l/s/ha (= mm/day / 8.64).</param>
/// <param name="DiversionRequirementLps">DR = NFR / efficiency, l/s/ha.</param>
public sealed record PaddyRequirement(string Label, double CropEt, double LandPreparation, double EffectiveRain,
    double NetFieldRequirementMm, double NetFieldRequirementLps, double DiversionRequirementLps);

/// <summary>Paddy irrigation water requirements per KP-01 (Kriteria Perencanaan Irigasi, Ditjen SDA, 2013).</summary>
public static class PaddyIrrigation
{
    /// <summary>
    /// Land preparation requirement by van de Goor &amp; Zijlstra (1968), KP-01: IR = M·eᵏ/(eᵏ − 1), mm/day, with
    /// M = E₀ + P, E₀ = 1.1·ET₀ (open-water evaporation), k = M·T/S.
    /// </summary>
    /// <param name="et0">ET₀, mm/day.</param>
    /// <param name="percolation">P, mm/day.</param>
    /// <param name="days">Land preparation duration T, days (30–45).</param>
    /// <param name="saturationDepth">S = saturation + 50 mm layer, mm (250 or 300 per KP-01).</param>
    public static double LandPreparationRequirement(double et0, double percolation, int days = 30, double saturationDepth = 250)
    {
        if (days < 1) throw new ArgumentOutOfRangeException(nameof(days), "Duration must be positive.");
        if (!(saturationDepth > 0)) throw new ArgumentOutOfRangeException(nameof(saturationDepth), "Saturation depth must be positive.");
        double m = 1.1 * et0 + percolation;
        if (m <= 0) return saturationDepth / days;
        double k = m * days / saturationDepth;
        double ek = Math.Exp(k);
        return m * ek / (ek - 1);
    }

    /// <summary>
    /// Net field requirement per period (KP-01): NFR = ET_c + P + WLR − Re for growing periods, NFR = IR − Re for land preparation;
    /// diversion requirement DR = NFR / (8.64·e) l/s/ha with overall efficiency e (KP-01: 0.65 = 0.9 tertiary · 0.9 secondary · 0.8 primary).
    /// </summary>
    /// <param name="periods">Schedule periods.</param>
    /// <param name="efficiency">Overall irrigation efficiency e.</param>
    /// <param name="landPreparationDays">T for land preparation.</param>
    /// <param name="saturationDepth">S for land preparation, mm.</param>
    public static IReadOnlyList<PaddyRequirement> NetFieldRequirement(IReadOnlyList<PaddyPeriod> periods, double efficiency = 0.65,
        int landPreparationDays = 30, double saturationDepth = 250)
    {
        ArgumentNullException.ThrowIfNull(periods);
        if (!(efficiency > 0 && efficiency <= 1)) throw new ArgumentOutOfRangeException(nameof(efficiency), "Efficiency must be in (0, 1].");
        var r = new PaddyRequirement[periods.Count];
        for (int i = 0; i < r.Length; i++)
        {
            var p = periods[i];
            double re = EffectiveRainfall.PaddyKp01(p.R80, p.Days);
            double etc = p.IsLandPreparation ? 0 : p.Kc * p.Et0;
            double lp = p.IsLandPreparation ? LandPreparationRequirement(p.Et0, p.Percolation, landPreparationDays, saturationDepth) : 0;
            double nfr = p.IsLandPreparation ? lp - re : etc + p.Percolation + p.WaterLayerReplacement - re;
            nfr = Math.Max(0, nfr);
            double lps = nfr / 8.64;
            r[i] = new PaddyRequirement(p.Label, etc, lp, re, nfr, lps, lps / efficiency);
        }
        return r;
    }
}
