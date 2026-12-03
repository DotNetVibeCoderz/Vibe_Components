using CivilEngineering.Environment.Solar;
using CivilEngineering.Environment.Weather;

namespace CivilEngineering.Environment.Radiation;

/// <summary>Hourly insolation on a surface.</summary>
/// <param name="Surface">Surface orientation.</param>
/// <param name="Times">Local standard time at the end of each hour (as in the weather data).</param>
/// <param name="Hourly">Plane-of-array irradiance per hour in W/m² (= Wh/m² for the hour).</param>
/// <param name="MonthlyKWhPerM2">Monthly irradiation in kWh/m² (index 0 = January).</param>
/// <param name="AnnualKWhPerM2">Total irradiation over the series in kWh/m².</param>
public sealed record InsolationResult(SurfaceOrientation Surface, DateTime[] Times, double[] Hourly, double[] MonthlyKWhPerM2, double AnnualKWhPerM2)
{
    /// <summary>Peak hourly irradiance in W/m².</summary>
    public double Peak { get { double m = 0; foreach (var v in Hourly) if (v > m) m = v; return m; } }
}

/// <summary>Hourly insolation on arbitrary surfaces driven by weather data or a clear-sky model.</summary>
public static class Insolation
{
    /// <summary>
    /// Hourly plane-of-array irradiance for every weather record (sun position at mid-hour,
    /// NOAA algorithm; transposition by <paramref name="model"/>). Records with missing DNI/DHI are
    /// reconstructed from GHI with the Erbs correlation.
    /// </summary>
    public static InsolationResult Compute(WeatherData weather, SurfaceOrientation surface, SkyDiffuseModel model = SkyDiffuseModel.HayDavies, double albedo = 0.2)
    {
        ArgumentNullException.ThrowIfNull(weather);
        int n = weather.Count;
        var hourly = new double[n];
        var times = new DateTime[n];
        var monthly = new double[12];
        var loc = weather.Location;
        for (int i = 0; i < n; i++)
        {
            var r = weather.Records[i];
            times[i] = r.Time;
            var poa = PlaneOfArray(loc, r, surface, model, albedo);
            hourly[i] = poa.Total;
            monthly[r.MidpointTime.Month - 1] += poa.Total / 1000.0;
        }
        double annual = 0;
        foreach (var m in monthly) annual += m;
        return new InsolationResult(surface, times, hourly, monthly, annual);
    }

    /// <summary>
    /// Clear-sky hourly insolation for a whole year (Hottel model) — useful when no weather file
    /// is available. Values are at mid-hour, hour-ending timestamps like EPW.
    /// </summary>
    public static InsolationResult ClearSkyYear(GeoLocation location, int year, SurfaceOrientation surface, HottelClimate climate = HottelClimate.Tropical, SkyDiffuseModel model = SkyDiffuseModel.HayDavies, double albedo = 0.2)
    {
        location.Validate();
        int days = DateTime.IsLeapYear(year) ? 366 : 365;
        int n = days * 24;
        var hourly = new double[n];
        var times = new DateTime[n];
        var monthly = new double[12];
        var start = new DateTime(year, 1, 1);
        for (int i = 0; i < n; i++)
        {
            var end = start.AddHours(i + 1);
            var mid = end.AddMinutes(-30);
            times[i] = end;
            var sun = SolarCalculator.Position(location, mid);
            int doy = mid.DayOfYear;
            var irr = ClearSky.Hottel(sun, doy, location.Elevation / 1000.0, climate);
            var poa = TiltedSurface.Compute(sun, irr, surface, albedo, model, SolarRadiation.ExtraterrestrialNormal(doy));
            hourly[i] = poa.Total;
            monthly[mid.Month - 1] += poa.Total / 1000.0;
        }
        double annual = 0;
        foreach (var m in monthly) annual += m;
        return new InsolationResult(surface, times, hourly, monthly, annual);
    }

    /// <summary>POA irradiance for one weather record.</summary>
    public static PlaneOfArrayIrradiance PlaneOfArray(GeoLocation location, in WeatherRecord record, SurfaceOrientation surface, SkyDiffuseModel model = SkyDiffuseModel.HayDavies, double albedo = 0.2)
    {
        var mid = record.MidpointTime;
        var sun = SolarCalculator.Position(location, mid);
        int doy = mid.DayOfYear;
        var irr = ToIrradiance(record, sun, doy);
        return TiltedSurface.Compute(sun, irr, surface, albedo, model, SolarRadiation.ExtraterrestrialNormal(doy));
    }

    internal static Irradiance ToIrradiance(in WeatherRecord r, SolarPosition sun, int doy)
    {
        double ghi = double.IsNaN(r.GlobalHorizontal) ? 0 : Math.Max(0, r.GlobalHorizontal);
        if (double.IsNaN(r.DirectNormal) || double.IsNaN(r.DiffuseHorizontal))
            return SolarRadiation.SplitGlobal(ghi, sun, doy);
        return new Irradiance(Math.Max(0, r.DirectNormal), Math.Max(0, r.DiffuseHorizontal), ghi);
    }
}
