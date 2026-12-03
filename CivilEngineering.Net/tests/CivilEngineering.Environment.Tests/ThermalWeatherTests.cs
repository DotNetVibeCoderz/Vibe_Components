using CivilEngineering.Environment.Radiation;
using CivilEngineering.Environment.Thermal;
using CivilEngineering.Environment.Weather;

namespace CivilEngineering.Environment.Tests;

public class ThermalTests
{
    [Fact]
    public void U_value_of_plastered_brick_wall_hand_calculation()
    {
        // R = 0.13 + 0.04 + 2·0.015/0.533 + 0.15/0.807 = 0.412159 m²K/W → U = 2.42625 W/m²K (ISO 6946).
        var wall = Construction.PlasteredBrickWall;
        Assert.Equal(0.17 + 0.03 / 0.533 + 0.15 / 0.807, wall.TotalResistance, 1e-12);
        Assert.Equal(2.42625, wall.UValue, 1e-4);
        Assert.Equal(1568 * 0.03 + 1760 * 0.15, wall.ArealMass, 1e-9);
    }

    [Fact]
    public void Air_gap_uses_fixed_resistance()
    {
        var c = new Construction("Cavity", [new(MaterialLibrary.Brick, 0.1), new(MaterialLibrary.AirGap, 0.05), new(MaterialLibrary.Brick, 0.1)]);
        Assert.Equal(0.17 + 0.2 / 0.807 + 0.18, c.TotalResistance, 1e-12);
    }

    [Fact]
    public void Ottv_per_sni_6389_hand_calculation()
    {
        // West: WWR 0.4, α 0.6, Uw 2.43, Uf 5.8, SC 0.5, 300 kg/m² (TDek 10), SF 243:
        //   0.6·2.43·0.6·10 + 5.8·0.4·5 + 0.5·0.4·243 = 8.748 + 11.6 + 48.6 = 68.948 W/m².
        // North: WWR 0.2, SF 130: 0.6·2.43·0.8·10 + 5.8·0.2·5 + 0.5·0.2·130 = 11.664 + 5.8 + 13 = 30.464 W/m².
        // Overall (100 m² each): 49.706 W/m² > 35 → fails.
        var west = new OttvFacade(FacadeOrientation.West, 100, 40, 2.43, 5.8, 0.6, 0.5, 300);
        var north = new OttvFacade(FacadeOrientation.North, 100, 20, 2.43, 5.8, 0.6, 0.5, 300);
        var r = Ottv.Compute([west, north]);
        Assert.Equal(68.948, r.Facades[0].Ottv, 1e-9);
        Assert.Equal(30.464, r.Facades[1].Ottv, 1e-9);
        Assert.Equal(49.706, r.Ottv, 1e-9);
        Assert.False(r.Complies);
        Assert.Equal(FacadeOrientation.SouthWest, Ottv.OrientationFromAzimuth(230));
        Assert.Equal(FacadeOrientation.North, Ottv.OrientationFromAzimuth(350));
        Assert.Equal(15, Ottv.WallEquivalentTemperatureDifference(100));
        Assert.Equal(12, Ottv.WallEquivalentTemperatureDifference(150));
    }

    [Fact]
    public void Rttv_hand_calculation()
    {
        // Ar 900, As 100, Ur 0.5, Us 5.8, α 0.7, SC 0.4, 300 kg/m² (TDek 16):
        //   (0.7·900·0.5·16 + 100·5.8·5 + 100·0.4·316)/1000 = (5040 + 2900 + 12640)/1000 = 20.58 W/m².
        var r = Ottv.Roof(new RttvRoof(900, 100, 0.5, 5.8, 0.7, 0.4, 300));
        Assert.Equal(20.58, r.Rttv, 1e-9);
        Assert.True(r.Complies);
    }

    [Fact]
    public void Cltd_cooling_load_hand_calculation()
    {
        // Wall U 2.0, 50 m², CLTD 14: corrected = 14 + (25.5 − 24) + (35 − 5 − 29.4) = 16.1 K → 1610 W.
        var input = new CoolingLoadInput(
            [new OpaqueLoadElement("Wall W", 50, 2.0, 14)],
            [new GlazingLoadElement("Window W", 10, 5.8, 0.5, 600, 0.6, 7)],
            FloorArea: 40, RoomVolume: 120, Occupants: 4,
            LightingPowerDensity: 10, EquipmentPowerDensity: 15, OutdoorAirPerPerson: 10, InfiltrationAch: 0.5,
            OutdoorDesignTemperature: 35, OutdoorDailyRange: 10, IndoorTemperature: 24,
            OutdoorHumidityRatio: 0.020, IndoorHumidityRatio: 0.010);
        var r = CoolingLoad.Compute(input);
        Assert.Equal(1610, r.Components[0].Sensible, 1e-9);
        Assert.Equal(5.8 * 10 * (7 + 1.5 + 0.6), r.Components[1].Sensible, 1e-9);
        Assert.Equal(10 * 0.5 * 600 * 0.6, r.Components[2].Sensible, 1e-9);
        // Ventilation: Q = 4·10 + 0.5·120/3.6 = 56.667 L/s; sensible 1.23·Q·11, latent 3010·Q·0.010.
        double q = 40 + 60 / 3.6;
        Assert.Equal(1.23 * q * 11, r.Components[^1].Sensible, 1e-9);
        Assert.Equal(3010 * q * 0.010, r.Components[^1].Latent, 1e-9);
        Assert.Equal(r.Components.Sum(c => c.Total), r.Total, 1e-9);
        Assert.Equal(r.Total / 3517, r.Tons, 1e-12);
    }

    private static WeatherData Constant(double temperature, int hours)
    {
        var start = new DateTime(2023, 1, 1);
        var recs = Enumerable.Range(1, hours).Select(h => new WeatherRecord(start.AddHours(h), temperature, 5, 50, 101325, 0, 0, 0, 0, 0, 0));
        return new WeatherData(new GeoLocation(0, 0, 0), recs);
    }

    [Fact]
    public void Rc_model_steady_state_heating_matches_network_conductance()
    {
        // ISO 13790 5R1C at steady state: heat injected at the air node leaves through
        // H_eff = H_ve + 1/(1/H_tr,is + 1/(H_tr,w + H_tr,op)), since H_tr,ms and H_tr,em in series equal H_tr,op.
        var zone = new ThermalZone(100, 3,
            [new ZoneSurface("Wall", 100, 0.5, SurfaceOrientation.Vertical(0))],
            [new ZoneWindow("Win", 20, 3.0, 0.5, SurfaceOrientation.Vertical(0))],
            AirChangesPerHour: 0.5, InternalGainsDensity: 0, Mass: ThermalMassClass.Light, HeatingSetpoint: 20, CoolingSetpoint: null,
            IncludeSkyRadiation: false);
        var r = ZoneSimulation.Run(zone, Constant(10, 24 * 40));
        double hve = 1200 * 0.5 * 300 / 3600.0, his = 3.45 * 450, hw = 60, hop = 50;
        double heff = hve + 1 / (1 / his + 1 / (hw + hop));
        Assert.Equal(heff * 10, r.HeatingLoad[^1], 0.01 * heff * 10);
        Assert.Equal(20, r.AirTemperature[^1], 1e-6);
        Assert.Equal(0, r.CoolingEnergyKWh, 12);
    }

    [Fact]
    public void Free_running_zone_without_gains_follows_outdoor_temperature()
    {
        var zone = ThermalZone.Box(10, 10, 3, Construction.PlasteredBrickWall, Construction.InsulatedConcreteRoof, 0.3) with
        {
            InternalGainsDensity = 0,
            CoolingSetpoint = null,
        };
        var r = ZoneSimulation.Run(zone, Constant(28, 24 * 10));
        Assert.Equal(28, r.AirTemperature[^1], 0.05 + 1.0); // sky radiation term cools slightly below outdoor
        Assert.True(r.AirTemperature[^1] <= 28 + 1e-9);
    }

    [Fact]
    public void Jakarta_office_box_needs_cooling_year_round()
    {
        var w = SyntheticWeather.Tropical(seed: 3);
        var zone = ThermalZone.Box(20, 15, 3.5, Construction.PlasteredBrickWall, Construction.InsulatedConcreteRoof, 0.4, windowU: 5.8, shgc: 0.6) with
        {
            InternalGainsDensity = 25,
            CoolingSetpoint = 25,
        };
        var r = ZoneSimulation.Run(zone, w);
        Assert.Equal(8760, r.AirTemperature.Length);
        Assert.True(r.CoolingEnergyKWh > 10_000);
        Assert.All(r.MonthlyCoolingKWh(), m => Assert.True(m > 0));
        Assert.All(r.AirTemperature, t => Assert.InRange(t, 18, 25 + 1e-6));
        Assert.InRange(r.PeakCooling / zone.FloorArea, 40, 250); // W/m² typical of tropical offices
    }
}

public class WeatherTests
{
    [Fact]
    public void Synthetic_weather_is_deterministic_and_tropical()
    {
        var a = SyntheticWeather.Tropical(seed: 11);
        var b = SyntheticWeather.Tropical(seed: 11);
        var c = SyntheticWeather.Tropical(seed: 12);
        Assert.Equal(8760, a.Count);
        Assert.Equal(a.DryBulb(), b.DryBulb());
        Assert.NotEqual(a.DryBulb(), c.DryBulb());
        double mean = a.DryBulb().Average();
        Assert.InRange(mean, 26.5, 29.5);
        Assert.All(a.Records, r => Assert.InRange(r.RelativeHumidity, 30, 100));
        Assert.All(a.Records, r => Assert.True(r.GlobalHorizontal >= 0 && r.DirectNormal >= 0 && r.DiffuseHorizontal >= 0));
        Assert.True(a.Records.Where(r => r.Time.Hour is >= 1 and <= 5).All(r => r.GlobalHorizontal == 0));
    }

    [Fact]
    public void Epw_round_trip_preserves_location_and_values()
    {
        var w = SyntheticWeather.Tropical(year: 2023, seed: 5);
        var sw = new StringWriter();
        EpwFile.Write(w, sw);
        var back = EpwFile.Read(new StringReader(sw.ToString()), "test.epw");
        Assert.Equal(w.Count, back.Count);
        Assert.Equal(w.Location.Latitude, back.Location.Latitude, 4);
        Assert.Equal(w.Location.UtcOffsetHours, back.Location.UtcOffsetHours, 6);
        Assert.Equal("Jakarta", back.Location.Name);
        for (int i = 0; i < w.Count; i += 97)
        {
            Assert.Equal(w.Records[i].Time, back.Records[i].Time);
            Assert.Equal(w.Records[i].DryBulb, back.Records[i].DryBulb, 0.051);
            Assert.Equal(w.Records[i].GlobalHorizontal, back.Records[i].GlobalHorizontal, 0.51);
            Assert.Equal(w.Records[i].WindSpeed, back.Records[i].WindSpeed, 0.051);
        }
        Assert.Equal(new DateTime(2024, 1, 1), back.Records[^1].Time); // hour 24 of 31 Dec
    }

    [Fact]
    public void Epw_reader_maps_missing_values_to_nan_and_rejects_bad_headers()
    {
        const string epw = "LOCATION,Test,-,IDN,src,000,-6.2,106.8,7.0,8.0\n1\n2\n3\n4\n5\n6\n7\n" +
                           "2023,1,1,1,60,flags,99.9,24.0,85,100800,9999,9999,9999,0,9999,0,999999,999999,999999,9999,180,2.5,5,5\n";
        var w = EpwFile.Read(new StringReader(epw));
        Assert.True(double.IsNaN(w.Records[0].DryBulb));
        Assert.True(double.IsNaN(w.Records[0].DirectNormal));
        Assert.Equal(2.5, w.Records[0].WindSpeed);
        Assert.Throws<FormatException>(() => EpwFile.Read(new StringReader("NOTLOCATION,x\n")));
    }
}
