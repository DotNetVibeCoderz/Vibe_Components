using CivilEngineering.Environment.Weather;

namespace CivilEngineering.Environment.Radiation;

/// <summary>Simple grid-tied photovoltaic system description.</summary>
/// <param name="CapacityKwp">DC nameplate capacity in kWp at STC (1000 W/m², 25 °C cell).</param>
/// <param name="Orientation">Array tilt and azimuth.</param>
/// <param name="TemperatureCoefficient">Power temperature coefficient γ in 1/K (crystalline Si ≈ −0.004).</param>
/// <param name="NoctC">Nominal operating cell temperature in °C (at 800 W/m², 20 °C ambient, 1 m/s).</param>
/// <param name="SystemLosses">Combined DC losses (soiling, wiring, mismatch, degradation) as a fraction 0…1.</param>
/// <param name="InverterEfficiency">Inverter efficiency 0…1.</param>
/// <param name="Albedo">Ground reflectance 0…1.</param>
public sealed record PvSystem(
    double CapacityKwp,
    SurfaceOrientation Orientation,
    double TemperatureCoefficient = -0.004,
    double NoctC = 45,
    double SystemLosses = 0.14,
    double InverterEfficiency = 0.96,
    double Albedo = 0.2)
{
    /// <summary>Checks the parameter ranges.</summary>
    public PvSystem Validate()
    {
        if (!(CapacityKwp > 0)) throw new ArgumentOutOfRangeException(nameof(CapacityKwp), "Capacity must be positive.");
        if (SystemLosses is < 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(SystemLosses));
        if (InverterEfficiency is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(InverterEfficiency));
        if (Albedo is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(Albedo));
        return this;
    }
}

/// <summary>PV yield estimate.</summary>
/// <param name="HourlyAcKw">AC output per hour in kW (= kWh for the hour).</param>
/// <param name="HourlyPoa">Plane-of-array irradiance per hour in W/m².</param>
/// <param name="HourlyCellTemperature">Cell temperature per hour in °C.</param>
/// <param name="MonthlyKWh">Monthly AC energy in kWh (index 0 = January).</param>
/// <param name="AnnualKWh">Total AC energy in kWh.</param>
/// <param name="SpecificYield">Final yield in kWh/kWp.</param>
/// <param name="PerformanceRatio">Performance ratio = final yield / reference yield (POA kWh/m² ÷ 1 kW/m²).</param>
/// <param name="CapacityFactor">AC energy ÷ (capacity × hours).</param>
public sealed record PvYieldResult(double[] HourlyAcKw, double[] HourlyPoa, double[] HourlyCellTemperature, double[] MonthlyKWh, double AnnualKWh, double SpecificYield, double PerformanceRatio, double CapacityFactor);

/// <summary>
/// PV energy yield: P_DC = P_STC · G/1000 · [1 + γ (T_c − 25)] with the NOCT cell-temperature
/// model T_c = T_a + (NOCT − 20)/800 · G (Duffie &amp; Beckman §23.3), then fixed DC losses and
/// inverter efficiency. Intended for early-stage estimates, not bankable yield studies.
/// </summary>
public static class PvYield
{
    /// <summary>Estimates hourly and annual AC energy from hourly weather data.</summary>
    public static PvYieldResult Estimate(WeatherData weather, PvSystem system, SkyDiffuseModel model = SkyDiffuseModel.HayDavies)
    {
        ArgumentNullException.ThrowIfNull(weather);
        ArgumentNullException.ThrowIfNull(system);
        system.Validate();
        int n = weather.Count;
        var ac = new double[n];
        var poa = new double[n];
        var tc = new double[n];
        var monthly = new double[12];
        double total = 0, poaTotal = 0;
        for (int i = 0; i < n; i++)
        {
            var r = weather.Records[i];
            double g = Insolation.PlaneOfArray(weather.Location, r, system.Orientation, model, system.Albedo).Total;
            double ta = double.IsNaN(r.DryBulb) ? 25 : r.DryBulb;
            double cell = CellTemperature(ta, g, system.NoctC);
            double p = AcPower(system, g, cell);
            ac[i] = p;
            poa[i] = g;
            tc[i] = cell;
            monthly[r.MidpointTime.Month - 1] += p;
            total += p;
            poaTotal += g / 1000.0;
        }
        double specific = total / system.CapacityKwp;
        double pr = poaTotal > 0 ? specific / poaTotal : 0;
        return new PvYieldResult(ac, poa, tc, monthly, total, specific, pr, total / (system.CapacityKwp * n));
    }

    /// <summary>NOCT cell temperature in °C for ambient <paramref name="ambientC"/> °C and POA irradiance in W/m².</summary>
    public static double CellTemperature(double ambientC, double poaIrradiance, double noctC = 45) =>
        ambientC + (noctC - 20.0) / 800.0 * Math.Max(0, poaIrradiance);

    /// <summary>AC power in kW for POA irradiance (W/m²) and cell temperature (°C).</summary>
    public static double AcPower(PvSystem system, double poaIrradiance, double cellTemperatureC)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (poaIrradiance <= 0) return 0;
        double dc = system.CapacityKwp * poaIrradiance / 1000.0 * (1 + system.TemperatureCoefficient * (cellTemperatureC - 25.0));
        return Math.Max(0, dc * (1 - system.SystemLosses) * system.InverterEfficiency);
    }
}
