namespace CivilEngineering.Environment.Weather;

/// <summary>
/// One hourly weather observation. Radiation values are hourly means (W/m², numerically equal to
/// Wh/m² accumulated over the hour) following the EnergyPlus EPW convention.
/// </summary>
/// <param name="Time">Local standard time at the <b>end</b> of the hour (EPW "hour 1" = 01:00).</param>
/// <param name="DryBulb">Dry-bulb air temperature in °C.</param>
/// <param name="DewPoint">Dew-point temperature in °C.</param>
/// <param name="RelativeHumidity">Relative humidity in percent (0…100).</param>
/// <param name="Pressure">Atmospheric station pressure in Pa.</param>
/// <param name="GlobalHorizontal">Global horizontal irradiance in W/m².</param>
/// <param name="DirectNormal">Direct (beam) normal irradiance in W/m².</param>
/// <param name="DiffuseHorizontal">Diffuse horizontal irradiance in W/m².</param>
/// <param name="WindDirection">Wind direction in degrees clockwise from north (direction the wind blows from).</param>
/// <param name="WindSpeed">Wind speed in m/s at 10 m.</param>
/// <param name="TotalSkyCover">Total sky cover in tenths (0…10).</param>
public readonly record struct WeatherRecord(
    DateTime Time,
    double DryBulb,
    double DewPoint,
    double RelativeHumidity,
    double Pressure,
    double GlobalHorizontal,
    double DirectNormal,
    double DiffuseHorizontal,
    double WindDirection,
    double WindSpeed,
    double TotalSkyCover)
{
    /// <summary>Middle of the hour the record represents (used for sun position).</summary>
    public DateTime MidpointTime => Time.AddMinutes(-30);
}

/// <summary>Hourly weather time series for a site (typically 8760 records for a year).</summary>
public sealed class WeatherData
{
    private readonly WeatherRecord[] _records;

    /// <summary>Creates a weather series.</summary>
    /// <exception cref="ArgumentException">No records supplied.</exception>
    public WeatherData(GeoLocation location, IEnumerable<WeatherRecord> records, string source = "")
    {
        ArgumentNullException.ThrowIfNull(records);
        Location = location.Validate();
        _records = [.. records];
        if (_records.Length == 0) throw new ArgumentException("Weather data needs at least one record.", nameof(records));
        Source = source;
    }

    /// <summary>Site the data belongs to.</summary>
    public GeoLocation Location { get; }

    /// <summary>Data source description (e.g. EPW file name or "Synthetic").</summary>
    public string Source { get; }

    /// <summary>Hourly records in chronological order.</summary>
    public IReadOnlyList<WeatherRecord> Records => _records;

    /// <summary>Number of hourly records.</summary>
    public int Count => _records.Length;

    /// <summary>Dry-bulb temperatures in °C, one per record.</summary>
    public double[] DryBulb() => Select(static r => r.DryBulb);

    /// <summary>Global horizontal irradiance in W/m², one per record.</summary>
    public double[] GlobalHorizontal() => Select(static r => r.GlobalHorizontal);

    /// <summary>Wind speeds in m/s, one per record.</summary>
    public double[] WindSpeed() => Select(static r => r.WindSpeed);

    /// <summary>Monthly mean dry-bulb temperatures in °C (index 0 = January; NaN for months without data).</summary>
    public double[] MonthlyMeanDryBulb()
    {
        var sum = new double[12];
        var n = new int[12];
        foreach (ref readonly var r in _records.AsSpan())
        {
            int m = r.MidpointTime.Month - 1;
            sum[m] += r.DryBulb;
            n[m]++;
        }
        for (int i = 0; i < 12; i++) sum[i] = n[i] > 0 ? sum[i] / n[i] : double.NaN;
        return sum;
    }

    /// <summary>Monthly global horizontal irradiation in kWh/m² (index 0 = January).</summary>
    public double[] MonthlyGlobalHorizontalKWh()
    {
        var sum = new double[12];
        foreach (ref readonly var r in _records.AsSpan()) sum[r.MidpointTime.Month - 1] += r.GlobalHorizontal / 1000.0;
        return sum;
    }

    private double[] Select(Func<WeatherRecord, double> f)
    {
        var a = new double[_records.Length];
        for (int i = 0; i < a.Length; i++) a[i] = f(_records[i]);
        return a;
    }
}
