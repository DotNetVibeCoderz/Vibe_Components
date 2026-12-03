using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Environment.Solar;

/// <summary>
/// Apparent position of the sun for an observer, as computed by the NOAA solar calculator.
/// All angles are in degrees.
/// </summary>
/// <param name="Declination">Solar declination δ in degrees.</param>
/// <param name="EquationOfTime">Equation of time in minutes (apparent minus mean solar time).</param>
/// <param name="HourAngle">Hour angle ω in degrees, negative before solar noon.</param>
/// <param name="Zenith">Zenith angle in degrees, corrected for atmospheric refraction.</param>
/// <param name="Azimuth">Azimuth in degrees clockwise from true north (0 = N, 90 = E, 180 = S, 270 = W).</param>
/// <param name="EarthSunDistance">Earth–sun distance in astronomical units.</param>
public readonly record struct SolarPosition(double Declination, double EquationOfTime, double HourAngle, double Zenith, double Azimuth, double EarthSunDistance)
{
    /// <summary>Solar altitude (elevation) above the horizon in degrees, refraction-corrected.</summary>
    public double Altitude => 90.0 - Zenith;

    /// <summary>True when the sun's centre is above the horizon.</summary>
    public bool IsAboveHorizon => Zenith < 90.0;

    /// <summary>
    /// Unit vector pointing from the observer towards the sun in the model frame
    /// (X = east, Y = north, Z = up). Use it to cast shadow rays.
    /// </summary>
    public Vec3 SunVector => SolarCalculator.DirectionFromAngles(Altitude, Azimuth);
}

/// <summary>Sunrise, solar noon and sunset in local standard (clock) time.</summary>
/// <param name="Sunrise">Local clock time of sunrise; null during polar night or polar day.</param>
/// <param name="SolarNoon">Local clock time of solar transit.</param>
/// <param name="Sunset">Local clock time of sunset; null during polar night or polar day.</param>
/// <param name="DayLengthHours">Day length in hours (0 for polar night, 24 for polar day).</param>
public readonly record struct SunTimes(TimeSpan? Sunrise, TimeSpan SolarNoon, TimeSpan? Sunset, double DayLengthHours);

/// <summary>
/// NOAA solar position algorithm (NOAA Global Monitoring Laboratory "Solar Calculator"
/// spreadsheet, after Meeus, <i>Astronomical Algorithms</i>, 1991). Accuracy is about 0.01°
/// in position and one minute in sunrise/sunset for years 1800–2100.
/// </summary>
public static class SolarCalculator
{
    private const double Deg = Math.PI / 180.0;

    /// <summary>Julian day number of a UTC instant.</summary>
    public static double JulianDay(DateTime utc)
    {
        // Meeus ch. 7, Gregorian calendar.
        int y = utc.Year, m = utc.Month;
        double d = utc.Day + utc.TimeOfDay.TotalDays;
        if (m <= 2) { y -= 1; m += 12; }
        int a = y / 100;
        int b = 2 - a + a / 4;
        return Math.Floor(365.25 * (y + 4716)) + Math.Floor(30.6001 * (m + 1)) + d + b - 1524.5;
    }

    /// <summary>
    /// Sun position for local standard clock time <paramref name="localTime"/> at
    /// <paramref name="location"/> (the <see cref="DateTime.Kind"/> is ignored; the location's
    /// UTC offset converts it to UTC).
    /// </summary>
    public static SolarPosition Position(GeoLocation location, DateTime localTime) =>
        Position(location.Latitude, location.Longitude, localTime.AddHours(-location.UtcOffsetHours));

    /// <summary>Sun position for an absolute instant at a latitude/longitude in degrees (east positive).</summary>
    public static SolarPosition Position(double latitude, double longitude, DateTimeOffset time) =>
        Position(latitude, longitude, time.UtcDateTime);

    /// <summary>Sun position for a UTC instant at a latitude/longitude in degrees (east positive).</summary>
    public static SolarPosition Position(double latitude, double longitude, DateTime utc)
    {
        if (latitude < -90 || latitude > 90) throw new ArgumentOutOfRangeException(nameof(latitude));
        if (longitude < -180 || longitude > 180) throw new ArgumentOutOfRangeException(nameof(longitude));
        var p = Parameters(JulianDay(utc));

        double utcMinutes = utc.TimeOfDay.TotalMinutes;
        double trueSolarTime = utcMinutes + p.EquationOfTime + 4.0 * longitude;
        trueSolarTime %= 1440.0;
        if (trueSolarTime < 0) trueSolarTime += 1440.0;
        double hourAngle = trueSolarTime / 4.0 < 0 ? trueSolarTime / 4.0 + 180.0 : trueSolarTime / 4.0 - 180.0;

        double lat = latitude * Deg, dec = p.Declination * Deg, ha = hourAngle * Deg;
        double cosZen = Math.Sin(lat) * Math.Sin(dec) + Math.Cos(lat) * Math.Cos(dec) * Math.Cos(ha);
        cosZen = Math.Clamp(cosZen, -1.0, 1.0);
        double zenith = Math.Acos(cosZen) / Deg;

        double azimuth;
        double denom = Math.Cos(lat) * Math.Sin(zenith * Deg);
        if (Math.Abs(denom) < 1e-12)
        {
            azimuth = latitude > 0 ? 180.0 : 0.0;
        }
        else
        {
            double c = Math.Clamp((Math.Sin(lat) * cosZen - Math.Sin(dec)) / denom, -1.0, 1.0);
            double a = Math.Acos(c) / Deg;
            azimuth = hourAngle > 0 ? (a + 180.0) % 360.0 : (540.0 - a) % 360.0;
        }

        double elevation = 90.0 - zenith;
        double refraction = Refraction(elevation);
        return new SolarPosition(p.Declination, p.EquationOfTime, hourAngle, zenith - refraction, azimuth, p.RadiusVector);
    }

    /// <summary>
    /// Sunrise (zenith 90.833°, i.e. upper limb with standard refraction), solar noon and sunset in
    /// local standard time for <paramref name="date"/> at <paramref name="location"/>.
    /// </summary>
    public static SunTimes SunTimes(GeoLocation location, DateOnly date)
    {
        location.Validate();
        double lat = location.Latitude, lon = location.Longitude, tz = location.UtcOffsetHours;
        var midnightUtc = date.ToDateTime(TimeOnly.MinValue).AddHours(-tz);

        // First pass at local noon, then refine each event with the parameters at that event.
        double noon = SolarNoonMinutes(midnightUtc.AddHours(12), lon, tz);
        noon = SolarNoonMinutes(midnightUtc.AddMinutes(noon), lon, tz);

        double? rise = null, set = null;
        double? ha = SunriseHourAngle(lat, Parameters(JulianDay(midnightUtc.AddMinutes(noon))).Declination);
        double dayLength;
        if (ha is null)
        {
            double dec = Parameters(JulianDay(midnightUtc.AddMinutes(noon))).Declination;
            dayLength = lat * dec > 0 ? 24.0 : 0.0;
        }
        else
        {
            rise = noon - 4.0 * ha.Value;
            set = noon + 4.0 * ha.Value;
            for (int it = 0; it < 2; it++)
            {
                var pr = Parameters(JulianDay(midnightUtc.AddMinutes(rise.Value)));
                var haR = SunriseHourAngle(lat, pr.Declination) ?? ha.Value;
                rise = 720.0 - 4.0 * (lon + haR) - pr.EquationOfTime + tz * 60.0;
                var ps = Parameters(JulianDay(midnightUtc.AddMinutes(set.Value)));
                var haS = SunriseHourAngle(lat, ps.Declination) ?? ha.Value;
                set = 720.0 - 4.0 * (lon - haS) - ps.EquationOfTime + tz * 60.0;
            }
            dayLength = (set.Value - rise.Value) / 60.0;
        }

        return new SunTimes(
            rise is null ? null : TimeSpan.FromMinutes(rise.Value),
            TimeSpan.FromMinutes(noon),
            set is null ? null : TimeSpan.FromMinutes(set.Value),
            dayLength);
    }

    /// <summary>
    /// Unit vector towards a direction given by <paramref name="altitudeDeg"/> above the horizon and
    /// <paramref name="azimuthDeg"/> clockwise from north (X = east, Y = north, Z = up).
    /// </summary>
    public static Vec3 DirectionFromAngles(double altitudeDeg, double azimuthDeg)
    {
        double alt = altitudeDeg * Deg, az = azimuthDeg * Deg;
        double c = Math.Cos(alt);
        return new Vec3(c * Math.Sin(az), c * Math.Cos(az), Math.Sin(alt));
    }

    /// <summary>
    /// Hourly sun positions (at <paramref name="stepMinutes"/> spacing, starting at local midnight)
    /// for one day. Includes positions below the horizon; filter with <see cref="SolarPosition.IsAboveHorizon"/>.
    /// </summary>
    public static (DateTime LocalTime, SolarPosition Position)[] DailyPositions(GeoLocation location, DateOnly date, double stepMinutes = 60)
    {
        if (!(stepMinutes > 0) || stepMinutes > 1440) throw new ArgumentOutOfRangeException(nameof(stepMinutes));
        int n = (int)Math.Floor(1440.0 / stepMinutes + 1e-9);
        var start = date.ToDateTime(TimeOnly.MinValue);
        var result = new (DateTime, SolarPosition)[n];
        for (int i = 0; i < n; i++)
        {
            var t = start.AddMinutes(i * stepMinutes);
            result[i] = (t, Position(location, t));
        }
        return result;
    }

    internal readonly record struct SolarParameters(double Declination, double EquationOfTime, double RadiusVector);

    /// <summary>Declination (deg), equation of time (min) and radius vector (AU) at a Julian day.</summary>
    internal static SolarParameters Parameters(double julianDay)
    {
        double jc = (julianDay - 2451545.0) / 36525.0;
        double l0 = (280.46646 + jc * (36000.76983 + jc * 0.0003032)) % 360.0;
        if (l0 < 0) l0 += 360.0;
        double m = 357.52911 + jc * (35999.05029 - 0.0001537 * jc);
        double e = 0.016708634 - jc * (0.000042037 + 0.0000001267 * jc);
        double mr = m * Deg;
        double c = Math.Sin(mr) * (1.914602 - jc * (0.004817 + 0.000014 * jc))
                 + Math.Sin(2 * mr) * (0.019993 - 0.000101 * jc)
                 + Math.Sin(3 * mr) * 0.000289;
        double trueLong = l0 + c;
        double trueAnom = m + c;
        double radius = 1.000001018 * (1 - e * e) / (1 + e * Math.Cos(trueAnom * Deg));
        double omega = (125.04 - 1934.136 * jc) * Deg;
        double appLong = trueLong - 0.00569 - 0.00478 * Math.Sin(omega);
        double meanObliq = 23.0 + (26.0 + (21.448 - jc * (46.815 + jc * (0.00059 - jc * 0.001813))) / 60.0) / 60.0;
        double obliq = meanObliq + 0.00256 * Math.Cos(omega);
        double decl = Math.Asin(Math.Sin(obliq * Deg) * Math.Sin(appLong * Deg)) / Deg;

        double y = Math.Tan(obliq * Deg / 2);
        y *= y;
        double l0r = l0 * Deg;
        double eqTime = 4.0 / Deg * (y * Math.Sin(2 * l0r) - 2 * e * Math.Sin(mr) + 4 * e * y * Math.Sin(mr) * Math.Cos(2 * l0r)
                                     - 0.5 * y * y * Math.Sin(4 * l0r) - 1.25 * e * e * Math.Sin(2 * mr));
        return new SolarParameters(decl, eqTime, radius);
    }

    private static double SolarNoonMinutes(DateTime utc, double longitude, double tz) =>
        720.0 - 4.0 * longitude - Parameters(JulianDay(utc)).EquationOfTime + tz * 60.0;

    private static double? SunriseHourAngle(double latitude, double declination)
    {
        double lat = latitude * Deg, dec = declination * Deg;
        double c = Math.Cos(90.833 * Deg) / (Math.Cos(lat) * Math.Cos(dec)) - Math.Tan(lat) * Math.Tan(dec);
        if (c < -1 || c > 1) return null;
        return Math.Acos(c) / Deg;
    }

    /// <summary>NOAA approximate atmospheric refraction correction in degrees for an elevation in degrees.</summary>
    internal static double Refraction(double elevation)
    {
        if (elevation > 85.0) return 0;
        double te = Math.Tan(elevation * Deg);
        double r;
        if (elevation > 5.0) r = 58.1 / te - 0.07 / (te * te * te) + 0.000086 / Math.Pow(te, 5);
        else if (elevation > -0.575) r = 1735.0 + elevation * (-518.2 + elevation * (103.4 + elevation * (-12.79 + elevation * 0.711)));
        else r = -20.772 / te;
        return r / 3600.0;
    }
}
