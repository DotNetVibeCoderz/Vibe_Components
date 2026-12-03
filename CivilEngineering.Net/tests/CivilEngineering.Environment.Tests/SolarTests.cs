using CivilEngineering.Environment.Radiation;
using CivilEngineering.Environment.Solar;

namespace CivilEngineering.Environment.Tests;

public class SolarTests
{
    // Reference: Reda & Andreas (2004), "Solar Position Algorithm for Solar Radiation Applications",
    // NREL/TP-560-34302, Table A4.1 example: 17 Oct 2003 12:30:30 local (UTC−7), 39.742476 N, 105.1786 W:
    // declination −9.31434°, equation of time 14.641503 min, topocentric zenith 50.11162°, azimuth 194.34024°.
    private static readonly GeoLocation Golden = new(39.742476, -105.1786, -7, 1830.14, "Golden CO");

    [Fact]
    public void Noaa_matches_nrel_spa_reference_example()
    {
        var p = SolarCalculator.Position(Golden, new DateTime(2003, 10, 17, 12, 30, 30));
        Assert.Equal(-9.31434, p.Declination, 0.01);
        Assert.Equal(14.641503, p.EquationOfTime, 0.05);
        Assert.Equal(50.11162, p.Zenith, 0.05);
        Assert.Equal(194.34024, p.Azimuth, 0.05);
        Assert.True(p.IsAboveHorizon);
        Assert.Equal(1.0, p.SunVector.Length, 12);
    }

    [Fact]
    public void Sunrise_sunset_match_spa_reference_within_two_minutes()
    {
        // NREL SPA reference output for the same day: sunrise 06:12:43, transit 11:46:04, sunset 17:20:19 local.
        var t = SolarCalculator.SunTimes(Golden, new DateOnly(2003, 10, 17));
        Assert.NotNull(t.Sunrise);
        Assert.NotNull(t.Sunset);
        Assert.InRange(Math.Abs((t.Sunrise!.Value - new TimeSpan(6, 12, 43)).TotalMinutes), 0, 2);
        Assert.InRange(Math.Abs((t.SolarNoon - new TimeSpan(11, 46, 4)).TotalMinutes), 0, 1);
        Assert.InRange(Math.Abs((t.Sunset!.Value - new TimeSpan(17, 20, 19)).TotalMinutes), 0, 2);
    }

    [Fact]
    public void London_midsummer_day_length()
    {
        // timeanddate.com, London 21 Jun 2024: sunrise 04:43, sunset 21:21 BST → 16 h 38 min.
        var t = SolarCalculator.SunTimes(GeoLocation.London, new DateOnly(2024, 6, 21));
        Assert.Equal(16.0 + 38.0 / 60.0, t.DayLengthHours, 0.05);
    }

    [Fact]
    public void Polar_night_has_no_sunrise()
    {
        var t = SolarCalculator.SunTimes(new GeoLocation(78.2, 15.6, 1), new DateOnly(2024, 12, 21));
        Assert.Null(t.Sunrise);
        Assert.Equal(0, t.DayLengthHours);
    }

    [Fact]
    public void Jakarta_day_is_about_twelve_hours_and_sun_is_high_at_noon()
    {
        var loc = GeoLocation.Jakarta;
        var t = SolarCalculator.SunTimes(loc, new DateOnly(2024, 3, 20));
        Assert.InRange(t.DayLengthHours, 12.0, 12.25);
        var noon = SolarCalculator.Position(loc, new DateOnly(2024, 3, 20).ToDateTime(TimeOnly.MinValue) + t.SolarNoon);
        // At the equinox the noon altitude is ≈ 90° − |latitude|.
        Assert.Equal(90 - 6.2, noon.Altitude, 0.6);
    }

    [Fact]
    public void Sun_path_contains_twelve_daily_arcs_above_horizon()
    {
        var d = SunPath.Compute(GeoLocation.Jakarta, 2024, stepMinutes: 60);
        Assert.Equal(12, d.DailyArcs.Count);
        Assert.All(d.DailyArcs, a => Assert.All(a.Points, p => Assert.InRange(p.Altitude, 0, 90)));
        Assert.True(d.Analemmas.Count >= 11);
        var poly = d.DailyArcs[5].ToPolyline(100, CivilEngineering.Core.Mathematics.Vec3.Zero);
        Assert.NotNull(poly);
        Assert.All(poly!.Points, p => Assert.Equal(100, p.Length, 6));
        var s = SunPath.Stereographic(90, 0);
        Assert.Equal(0, s.Length, 12);
        Assert.Equal(1, SunPath.Stereographic(0, 123).Length, 12);
    }

    [Fact]
    public void Julian_day_of_j2000_epoch()
    {
        // Meeus, Astronomical Algorithms: 2000 Jan 1.5 TT = JD 2451545.0.
        Assert.Equal(2451545.0, SolarCalculator.JulianDay(new DateTime(2000, 1, 1, 12, 0, 0)), 9);
    }
}

public class RadiationTests
{
    [Fact]
    public void Daily_extraterrestrial_matches_duffie_beckman_example_1_10_1()
    {
        // Duffie & Beckman (4th ed.) Example 1.10.1: φ = 43°, April 15 (n = 105) → H₀ = 33.8 MJ/m².
        double h0 = SolarRadiation.DailyExtraterrestrialHorizontal(43, 105);
        Assert.Equal(33.8e6, h0, 0.1e6);
    }

    [Fact]
    public void Hottel_beam_transmittance_matches_duffie_beckman_example_2_8_1()
    {
        // Example 2.8.1: Madison (270 m), Aug 22, 11:30 solar time, mid-latitude summer → τ_b = 0.62.
        // cos θz = cos43 cos11.4 cos7.5 + sin43 sin11.4 = 0.8456.
        double zenith = Math.Acos(0.8456) * 180 / Math.PI;
        Assert.Equal(0.62, ClearSky.HottelBeamTransmittance(zenith, 0.27, HottelClimate.MidlatitudeSummer), 0.005);
    }

    [Fact]
    public void Ashrae_clear_sky_matches_hand_calculation()
    {
        // Hand calculation of ASHRAE HoF 2013 ch.14 eqs. 15–19 for zenith 30°, n = 172, τb = 0.6, τd = 2.0.
        var sun = new SolarPosition(23.44, 0, 0, 30, 180, 1.016);
        var irr = ClearSky.Ashrae(sun, 172, 0.6, 2.0);
        double e0 = 1367 * (1 + 0.033 * Math.Cos(2 * Math.PI * 169 / 365.0));
        double m = 1 / (Math.Sin(60 * Math.PI / 180) + 0.50572 * Math.Pow(66.07995, -1.6364));
        double ab = 1.454 - 0.406 * 0.6 - 0.268 * 2.0 + 0.021 * 1.2;
        double ad = 0.507 + 0.205 * 0.6 - 0.080 * 2.0 - 0.190 * 1.2;
        Assert.Equal(e0 * Math.Exp(-0.6 * Math.Pow(m, ab)), irr.DirectNormal, 1e-9);
        Assert.Equal(e0 * Math.Exp(-2.0 * Math.Pow(m, ad)), irr.DiffuseHorizontal, 1e-9);
        Assert.InRange(irr.DirectNormal, 600, 900);
    }

    [Fact]
    public void Horizontal_surface_receives_global_horizontal_in_both_models()
    {
        var sun = new SolarPosition(0, 0, -30, 40, 120, 1);
        var irr = new Irradiance(700, 150, 700 * Math.Cos(40 * Math.PI / 180) + 150);
        var iso = TiltedSurface.Isotropic(sun, irr, SurfaceOrientation.Horizontal);
        var hd = TiltedSurface.HayDavies(sun, irr, SurfaceOrientation.Horizontal, 100);
        Assert.Equal(irr.GlobalHorizontal, iso.Total, 1e-9);
        Assert.Equal(irr.GlobalHorizontal, hd.Total, 1e-9);
    }

    [Fact]
    public void Surface_facing_away_from_sun_gets_no_beam_and_hay_davies_shifts_diffuse()
    {
        var sun = new SolarPosition(0, 0, -30, 40, 90, 1); // sun in the east
        var irr = new Irradiance(700, 150, 686);
        var west = TiltedSurface.HayDavies(sun, irr, SurfaceOrientation.Vertical(270), 100);
        var east = TiltedSurface.HayDavies(sun, irr, SurfaceOrientation.Vertical(90), 100);
        Assert.Equal(0, west.Beam, 12);
        Assert.True(east.Beam > 400);
        Assert.True(east.SkyDiffuse > TiltedSurface.Isotropic(sun, irr, SurfaceOrientation.Vertical(90)).SkyDiffuse);
        Assert.True(west.SkyDiffuse < TiltedSurface.Isotropic(sun, irr, SurfaceOrientation.Vertical(270)).SkyDiffuse);
        Assert.Equal(686 * 0.2 * 0.5, east.GroundReflected, 1e-9);
    }

    [Fact]
    public void Pv_power_matches_hand_calculation()
    {
        // 10 kWp, 800 W/m², 45 °C cell: DC = 10·0.8·(1 − 0.004·20) = 7.36 kW; AC = 7.36·0.86·0.96 = 6.07642 kW.
        var sys = new PvSystem(10, new SurfaceOrientation(10, 0));
        Assert.Equal(6.07642, PvYield.AcPower(sys, 800, 45), 1e-5);
        // NOCT model: 30 °C ambient, 800 W/m², NOCT 45 → 55 °C.
        Assert.Equal(55, PvYield.CellTemperature(30, 800, 45), 12);
    }

    [Fact]
    public void Annual_insolation_and_pv_yield_for_synthetic_jakarta_are_plausible()
    {
        var w = Weather.SyntheticWeather.Tropical(year: 2023, seed: 7);
        var horiz = Insolation.Compute(w, SurfaceOrientation.Horizontal, SkyDiffuseModel.Isotropic);
        double ghi = w.MonthlyGlobalHorizontalKWh().Sum();
        Assert.Equal(ghi, horiz.AnnualKWhPerM2, ghi * 0.005);
        Assert.InRange(ghi, 1300, 2000); // Jakarta long-term GHI ≈ 1600–1700 kWh/m²·yr (Global Solar Atlas)
        Assert.Equal(8760, horiz.Hourly.Length);

        var pv = PvYield.Estimate(w, new PvSystem(5, new SurfaceOrientation(10, 0)));
        Assert.InRange(pv.SpecificYield, 1000, 1600);
        Assert.InRange(pv.PerformanceRatio, 0.65, 0.85);
        Assert.Equal(pv.AnnualKWh, pv.MonthlyKWh.Sum(), 1e-6);
    }

    [Fact]
    public void Clear_sky_year_peaks_below_extraterrestrial()
    {
        var r = Insolation.ClearSkyYear(GeoLocation.Jakarta, 2023, SurfaceOrientation.Horizontal);
        Assert.Equal(8760, r.Hourly.Length);
        Assert.InRange(r.Peak, 800, 1100);
        Assert.InRange(r.AnnualKWhPerM2, 1900, 2600);
    }
}
