namespace CivilEngineering.Environment.Thermal;

/// <summary>Opaque wall or roof for the CLTD method.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Area">Area in m².</param>
/// <param name="UValue">U-value in W/(m²·K).</param>
/// <param name="Cltd">Tabulated cooling load temperature difference at the design hour in K (ASHRAE CLTD tables for the wall/roof group and orientation).</param>
/// <param name="ColorFactor">Colour adjustment K (1.0 dark, 0.83 medium, 0.65 light).</param>
/// <param name="LatitudeMonthCorrection">Latitude–month correction LM in K.</param>
public sealed record OpaqueLoadElement(string Name, double Area, double UValue, double Cltd, double ColorFactor = 1.0, double LatitudeMonthCorrection = 0);

/// <summary>Glazing for the CLTD/SCL/CLF method.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Area">Glazed area in m².</param>
/// <param name="UValue">Glazing U-value in W/(m²·K).</param>
/// <param name="ShadingCoefficient">Shading coefficient SC (relative to 3 mm clear glass).</param>
/// <param name="MaxSolarHeatGainFactor">Maximum solar heat gain factor SHGF for the orientation and month in W/m².</param>
/// <param name="CoolingLoadFactor">Glass cooling load factor CLF at the design hour (0…1).</param>
/// <param name="Cltd">Glass conduction CLTD at the design hour in K (ASHRAE: 7–8 K mid-afternoon).</param>
public sealed record GlazingLoadElement(string Name, double Area, double UValue, double ShadingCoefficient, double MaxSolarHeatGainFactor, double CoolingLoadFactor, double Cltd = 7);

/// <summary>Space cooling-load inputs.</summary>
/// <param name="Opaque">Walls and roofs.</param>
/// <param name="Glazing">Windows and skylights.</param>
/// <param name="FloorArea">Conditioned floor area in m².</param>
/// <param name="RoomVolume">Room volume in m³.</param>
/// <param name="Occupants">Number of occupants.</param>
/// <param name="LightingPowerDensity">Lighting power density in W/m².</param>
/// <param name="EquipmentPowerDensity">Plug/equipment load density in W/m².</param>
/// <param name="OutdoorAirPerPerson">Ventilation air per person in L/s.</param>
/// <param name="InfiltrationAch">Infiltration in air changes per hour.</param>
/// <param name="OutdoorDesignTemperature">Outdoor design dry-bulb in °C.</param>
/// <param name="OutdoorDailyRange">Outdoor daily temperature range in K.</param>
/// <param name="IndoorTemperature">Indoor design dry-bulb in °C.</param>
/// <param name="OutdoorHumidityRatio">Outdoor humidity ratio in kg/kg dry air.</param>
/// <param name="IndoorHumidityRatio">Indoor humidity ratio in kg/kg dry air.</param>
/// <param name="SensiblePerPerson">Sensible gain per person in W (office work ≈ 75).</param>
/// <param name="LatentPerPerson">Latent gain per person in W (office work ≈ 55).</param>
public sealed record CoolingLoadInput(
    IReadOnlyList<OpaqueLoadElement> Opaque,
    IReadOnlyList<GlazingLoadElement> Glazing,
    double FloorArea,
    double RoomVolume,
    int Occupants,
    double LightingPowerDensity = 10,
    double EquipmentPowerDensity = 15,
    double OutdoorAirPerPerson = 10,
    double InfiltrationAch = 0.5,
    double OutdoorDesignTemperature = 33,
    double OutdoorDailyRange = 8,
    double IndoorTemperature = 25,
    double OutdoorHumidityRatio = 0.0200,
    double IndoorHumidityRatio = 0.0105,
    double SensiblePerPerson = 75,
    double LatentPerPerson = 55);

/// <summary>One line of the cooling-load breakdown in W.</summary>
/// <param name="Component">Component name.</param>
/// <param name="Sensible">Sensible load in W.</param>
/// <param name="Latent">Latent load in W.</param>
public readonly record struct LoadComponent(string Component, double Sensible, double Latent)
{
    /// <summary>Sensible + latent in W.</summary>
    public double Total => Sensible + Latent;
}

/// <summary>Cooling load result.</summary>
/// <param name="Components">Breakdown by component.</param>
/// <param name="Sensible">Total sensible load in W.</param>
/// <param name="Latent">Total latent load in W.</param>
/// <param name="FloorArea">Floor area in m².</param>
public sealed record CoolingLoadResult(IReadOnlyList<LoadComponent> Components, double Sensible, double Latent, double FloorArea)
{
    /// <summary>Total load in W.</summary>
    public double Total => Sensible + Latent;

    /// <summary>Total load in refrigeration tons (1 TR = 3517 W).</summary>
    public double Tons => Total / 3517.0;

    /// <summary>Sensible heat ratio.</summary>
    public double SensibleHeatRatio => Total > 0 ? Sensible / Total : 1;

    /// <summary>Load intensity in W/m² of floor.</summary>
    public double PerFloorArea => Total / FloorArea;
}

/// <summary>
/// Peak space cooling load by the CLTD/SCL/CLF method (ASHRAE Handbook—Fundamentals 1997,
/// ch. 28; also ASHRAE GRP-158). Conduction: q = U·A·CLTD_c with
/// CLTD_c = (CLTD + LM)·K + (25.5 − T_i) + (T_m − 29.4), T_m = T_o − DR/2.
/// Glass solar: q = A·SC·SHGF·CLF. Ventilation/infiltration: q_s = 1.23·Q·ΔT, q_l = 3010·Q·ΔW (Q in L/s).
/// </summary>
public static class CoolingLoad
{
    /// <summary>Corrected CLTD in K.</summary>
    public static double CorrectedCltd(double cltd, double indoorC, double outdoorDesignC, double dailyRange, double colorFactor = 1, double lm = 0) =>
        (cltd + lm) * colorFactor + (25.5 - indoorC) + (outdoorDesignC - dailyRange / 2 - 29.4);

    /// <summary>Computes the design-hour cooling load.</summary>
    public static CoolingLoadResult Compute(CoolingLoadInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!(input.FloorArea > 0)) throw new ArgumentOutOfRangeException(nameof(input), "Floor area must be positive.");
        if (input.RoomVolume < 0 || input.Occupants < 0) throw new ArgumentOutOfRangeException(nameof(input), "Volume and occupants must be non-negative.");
        var comps = new List<LoadComponent>();
        double ti = input.IndoorTemperature, to = input.OutdoorDesignTemperature, dr = input.OutdoorDailyRange;

        foreach (var e in input.Opaque ?? [])
        {
            double c = CorrectedCltd(e.Cltd, ti, to, dr, e.ColorFactor, e.LatitudeMonthCorrection);
            comps.Add(new LoadComponent($"Conduction: {e.Name}", e.UValue * e.Area * c, 0));
        }
        foreach (var g in input.Glazing ?? [])
        {
            double c = CorrectedCltd(g.Cltd, ti, to, dr);
            comps.Add(new LoadComponent($"Glass conduction: {g.Name}", g.UValue * g.Area * c, 0));
            comps.Add(new LoadComponent($"Glass solar: {g.Name}", g.Area * g.ShadingCoefficient * g.MaxSolarHeatGainFactor * g.CoolingLoadFactor, 0));
        }
        comps.Add(new LoadComponent("People", input.Occupants * input.SensiblePerPerson, input.Occupants * input.LatentPerPerson));
        comps.Add(new LoadComponent("Lighting", input.LightingPowerDensity * input.FloorArea, 0));
        comps.Add(new LoadComponent("Equipment", input.EquipmentPowerDensity * input.FloorArea, 0));

        double q = input.Occupants * input.OutdoorAirPerPerson + input.InfiltrationAch * input.RoomVolume / 3.6; // L/s
        double dt = to - ti, dw = Math.Max(0, input.OutdoorHumidityRatio - input.IndoorHumidityRatio);
        comps.Add(new LoadComponent("Ventilation + infiltration", 1.23 * q * dt, 3010 * q * dw));

        double s = 0, l = 0;
        foreach (var c in comps) { s += c.Sensible; l += c.Latent; }
        return new CoolingLoadResult(comps, s, l, input.FloorArea);
    }
}
