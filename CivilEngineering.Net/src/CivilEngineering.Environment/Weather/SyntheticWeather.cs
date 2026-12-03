using CivilEngineering.Environment.Radiation;
using CivilEngineering.Environment.Solar;

namespace CivilEngineering.Environment.Weather;

/// <summary>Monthly climate normals that drive <see cref="SyntheticWeather"/>.</summary>
/// <param name="MeanTemperature">Monthly mean dry-bulb temperature in °C (12 values, January first).</param>
/// <param name="DiurnalRange">Monthly mean daily temperature range in K (12 values) for a clear day.</param>
/// <param name="Cloudiness">Monthly mean cloud fraction 0…1 (12 values).</param>
/// <param name="MeanDewPoint">Monthly mean dew point in °C (12 values).</param>
/// <param name="MeanWindSpeed">Monthly mean wind speed at 10 m in m/s (12 values).</param>
/// <param name="PrevailingWindDirection">Monthly prevailing wind direction in degrees from north (12 values).</param>
public sealed record ClimateNormals(
    double[] MeanTemperature,
    double[] DiurnalRange,
    double[] Cloudiness,
    double[] MeanDewPoint,
    double[] MeanWindSpeed,
    double[] PrevailingWindDirection)
{
    /// <summary>
    /// Approximate Jakarta (Kemayoran) normals: humid tropical, wet NW monsoon Dec–Mar,
    /// drier SE monsoon Jun–Sep.
    /// </summary>
    public static ClimateNormals JakartaLike => new(
        [27.0, 27.0, 27.6, 28.1, 28.4, 28.0, 27.8, 28.1, 28.4, 28.6, 28.2, 27.6],
        [6.0, 6.2, 6.8, 7.2, 7.6, 7.8, 8.2, 8.6, 8.6, 8.2, 7.2, 6.4],
        [0.78, 0.76, 0.66, 0.56, 0.46, 0.42, 0.36, 0.32, 0.36, 0.46, 0.60, 0.72],
        [23.6, 23.7, 23.8, 24.0, 23.8, 23.0, 22.2, 21.8, 22.0, 22.8, 23.4, 23.6],
        [3.2, 3.4, 2.8, 2.4, 2.6, 2.8, 3.0, 3.2, 3.2, 3.0, 2.6, 2.8],
        [280, 280, 290, 30, 60, 90, 90, 90, 80, 50, 320, 290]);

    internal void Validate()
    {
        foreach (var a in new[] { MeanTemperature, DiurnalRange, Cloudiness, MeanDewPoint, MeanWindSpeed, PrevailingWindDirection })
            if (a is null || a.Length != 12) throw new ArgumentException("Every climate normal array must have 12 monthly values.");
    }
}

/// <summary>
/// Deterministic synthetic hourly weather generator for demos and tests. Radiation follows the
/// Hottel clear-sky model attenuated by cloud cover with the Kasten–Czeplak (1980) relation
/// G = G_clear (1 − 0.75 N^3.4), split into beam/diffuse by Erbs; temperature follows a
/// sinusoidal diurnal cycle (minimum ≈ 06:00, maximum ≈ 14:00) whose range shrinks on cloudy
/// days; day-to-day cloud cover is an AR(1) process. The same seed always yields the same year.
/// </summary>
public static class SyntheticWeather
{
    /// <summary>
    /// Generates a full year (8760/8784 hourly records) for a tropical site (Jakarta by default).
    /// </summary>
    public static WeatherData Tropical(GeoLocation? location = null, int year = 2023, ulong seed = 42, ClimateNormals? normals = null)
    {
        var loc = (location ?? GeoLocation.Jakarta).Validate();
        var nrm = normals ?? ClimateNormals.JakartaLike;
        nrm.Validate();
        if (year is < 1 or > 9998) throw new ArgumentOutOfRangeException(nameof(year));
        var rng = new DeterministicRandom(seed);
        int days = DateTime.IsLeapYear(year) ? 366 : 365;
        var records = new WeatherRecord[days * 24];
        double cloudAnomaly = 0;
        double pressure = 101325 * Math.Pow(1 - 2.25577e-5 * loc.Elevation, 5.25588);
        var start = new DateTime(year, 1, 1);

        for (int d = 0; d < days; d++)
        {
            var date = start.AddDays(d);
            int m = date.Month - 1;
            cloudAnomaly = 0.6 * cloudAnomaly + 0.18 * rng.NextGaussian();
            double cloud = Math.Clamp(nrm.Cloudiness[m] + cloudAnomaly, 0.02, 1.0);
            double tMean = nrm.MeanTemperature[m] + 0.6 * rng.NextGaussian() - 0.8 * (cloud - nrm.Cloudiness[m]);
            double range = nrm.DiurnalRange[m] * (1.15 - 0.6 * cloud);
            double dew = nrm.MeanDewPoint[m] + 0.5 * rng.NextGaussian() + 0.8 * (cloud - nrm.Cloudiness[m]);
            double windBase = Math.Max(0.5, nrm.MeanWindSpeed[m] * (1 + 0.25 * rng.NextGaussian()));
            double dirBase = nrm.PrevailingWindDirection[m] + 25 * rng.NextGaussian();

            for (int h = 0; h < 24; h++)
            {
                var end = date.AddHours(h + 1);
                var mid = end.AddMinutes(-30);
                double hour = h + 0.5;

                // Temperature: cosine from Tmin at 06:00 to Tmax at 14:00, then decay back to the next minimum.
                double phase = hour >= 6 && hour <= 14
                    ? -Math.Cos(Math.PI * (hour - 6) / 8.0)
                    : Math.Cos(Math.PI * (((hour - 14) % 24 + 24) % 24) / 16.0);
                double t = tMean + 0.5 * range * phase + 0.25 * rng.NextGaussian();

                double hourCloud = Math.Clamp(cloud + 0.12 * rng.NextGaussian(), 0, 1);
                var sun = SolarCalculator.Position(loc, mid);
                double ghi = 0, dni = 0, dhi = 0;
                if (sun.IsAboveHorizon)
                {
                    var clear = ClearSky.Hottel(sun, mid.DayOfYear, loc.Elevation / 1000.0, HottelClimate.Tropical);
                    ghi = clear.GlobalHorizontal * (1 - 0.75 * Math.Pow(hourCloud, 3.4));
                    var split = SolarRadiation.SplitGlobal(ghi, sun, mid.DayOfYear);
                    dni = split.DirectNormal;
                    dhi = split.DiffuseHorizontal;
                }

                double td = Math.Min(dew + 0.2 * rng.NextGaussian(), t - 0.3);
                double rh = 100.0 * SaturationPressure(td) / SaturationPressure(t);
                double ws = Math.Max(0.2, windBase * (1 + 0.35 * Math.Sin(Math.PI * (hour - 9) / 12.0)) + 0.4 * rng.NextGaussian());
                double wd = ((dirBase + 15 * rng.NextGaussian()) % 360 + 360) % 360;

                records[d * 24 + h] = new WeatherRecord(end, Math.Round(t, 2), Math.Round(td, 2), Math.Round(rh, 1), Math.Round(pressure),
                    Math.Round(ghi, 1), Math.Round(dni, 1), Math.Round(dhi, 1), Math.Round(wd), Math.Round(ws, 2), Math.Round(10 * hourCloud));
            }
        }

        return new WeatherData(loc, records, $"Synthetic tropical (seed {seed})");
    }

    /// <summary>Saturation vapour pressure over water in Pa (Magnus–Tetens, Alduchov &amp; Eskridge 1996) for temperature in °C.</summary>
    public static double SaturationPressure(double temperatureC) =>
        610.94 * Math.Exp(17.625 * temperatureC / (temperatureC + 243.04));
}
