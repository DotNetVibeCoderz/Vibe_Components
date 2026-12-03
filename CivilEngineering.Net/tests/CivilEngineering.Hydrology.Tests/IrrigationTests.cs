using CivilEngineering.Hydrology.Irrigation;

namespace CivilEngineering.Hydrology.Tests;

public class IrrigationTests
{
    [Fact]
    public void PenmanMonteith_Fao56Example18()
    {
        // FAO-56 Example 18 (Brussels, 6 July, J = 187): φ = 50°48'N, z = 100 m, Tmax 21.5, Tmin 12.3, RHmax 84, RHmin 63,
        // u = 10 km/h at 10 m, n = 9.25 h. Published: Δ = 0.122, γ = 0.0666, es = 1.997, ea = 1.409, u2 = 2.078, Ra = 41.09,
        // N = 16.1, Rs = 22.07, Rso = 30.90, Rns = 17.00, Rnl = 3.71, Rn = 13.28, ET0 = 3.9 mm/day.
        var w = new DailyWeather(187, 12.3, 21.5, 50 + 48.0 / 60, 100, WindSpeed: 10 / 3.6, WindHeight: 10, RhMin: 63, RhMax: 84, SunshineHours: 9.25);
        var r = Evapotranspiration.PenmanMonteith(w);
        Assert.Equal(0.122, r.Delta, 1e-3);
        Assert.Equal(0.0666, r.Gamma, 1e-4);
        Assert.Equal(1.997, r.SaturationVapourPressure, 2e-3);
        Assert.Equal(1.409, r.ActualVapourPressure, 2e-3);
        Assert.Equal(2.078, r.WindSpeed2m, 2e-3);
        Assert.Equal(41.09, r.ExtraterrestrialRadiation, 0.02);
        Assert.Equal(16.1, r.DaylightHours, 0.05);
        Assert.Equal(22.07, r.SolarRadiation, 0.03);
        Assert.Equal(30.90, r.ClearSkyRadiation, 0.03);
        Assert.Equal(17.00, r.NetShortwave, 0.03);
        Assert.Equal(3.71, r.NetLongwave, 0.03);
        Assert.Equal(13.28, r.NetRadiation, 0.05);
        Assert.Equal(3.9, r.Et0, 0.05);
    }

    [Fact]
    public void ExtraterrestrialRadiation_Fao56Examples8And9()
    {
        // FAO-56 Example 8/9: 20°S on 3 September (J = 246): Ra = 32.2 MJ m⁻² d⁻¹, N = 11.7 h.
        var (ra, n) = Evapotranspiration.ExtraterrestrialRadiation(-20, 246);
        Assert.Equal(32.2, ra, 0.05);
        Assert.Equal(11.7, n, 0.05);
        Assert.Equal(101.3, Evapotranspiration.AtmosphericPressure(0), 1e-9);
        Assert.Equal(81.8, Evapotranspiration.AtmosphericPressure(1800), 0.05); // FAO-56 Example 2
    }

    [Fact]
    public void Hargreaves_AndTemperatureOnlyPenmanMonteith()
    {
        double h = Evapotranspiration.Hargreaves(22, 32, -6.2, 200);
        Assert.InRange(h, 3, 7); // plausible tropical value
        var pm = Evapotranspiration.PenmanMonteith(new DailyWeather(200, 22, 32, -6.2, 8));
        Assert.InRange(pm.Et0, 2.5, 7);
    }

    [Fact]
    public void CropCoefficientCurve_Stages()
    {
        var c = new CropCoefficientCurve(0.3, 1.2, 0.4, 10, 20, 30, 20);
        Assert.Equal(80, c.SeasonDays);
        Assert.Equal(0.3, c.Kc(5));
        Assert.Equal(0.3 + 9.5 / 20 * 0.9, c.Kc(20), 1e-12); // midpoint of day 20 = 19.5 -> 9.5 days into development
        Assert.Equal(1.2, c.Kc(45));
        Assert.Equal(1.2 + 9.5 / 20 * (0.4 - 1.2), c.Kc(70), 1e-12);
        Assert.Equal(80, c.Daily().Length);
        var etc = c.CropEvapotranspiration(Enumerable.Repeat(5.0, 80).ToArray());
        Assert.Equal(6.0, etc[44], 1e-12);
        Assert.Throws<ArgumentOutOfRangeException>(() => c.Kc(81));
    }

    [Fact]
    public void EffectiveRainfall_Methods()
    {
        Assert.Equal(80, EffectiveRainfall.Monthly(100, EffectiveRainfallMethod.FixedPercentage), 1e-12);
        Assert.Equal(0.8 * 100 - 24, EffectiveRainfall.Monthly(100, EffectiveRainfallMethod.Dependable), 1e-12);
        Assert.Equal(0.6 * 50 - 10, EffectiveRainfall.Monthly(50, EffectiveRainfallMethod.Dependable), 1e-12);
        Assert.Equal(100 * (125 - 20) / 125.0, EffectiveRainfall.Monthly(100, EffectiveRainfallMethod.UsdaScs), 1e-12);
        Assert.Equal(125 + 30, EffectiveRainfall.Monthly(300, EffectiveRainfallMethod.UsdaScs), 1e-12);
        // R80 basic year: 10 years -> rank m = 10/5 + 1 = 3rd smallest.
        Assert.Equal(30, EffectiveRainfall.R80([90, 10, 50, 30, 70, 20, 60, 80, 40, 100]));
        // KP-01 paddy: Re = 0.7·R80/15.
        Assert.Equal(0.7 * 120 / 15, EffectiveRainfall.PaddyKp01(120), 1e-12);
    }

    [Fact]
    public void LandPreparation_VanDeGoorZijlstra()
    {
        // ET0 = 5 -> Eo = 5.5; P = 2 -> M = 7.5; T = 30, S = 250 -> k = 0.9; IR = 7.5·e^0.9/(e^0.9 − 1) = 12.64 mm/day
        // (KP-01 Table "Kebutuhan air irigasi selama penyiapan lahan": 12.7 for Eo+P = 7.5, T = 30, S = 250).
        Assert.Equal(7.5 * Math.Exp(0.9) / (Math.Exp(0.9) - 1), PaddyIrrigation.LandPreparationRequirement(5, 2), 1e-12);
        Assert.Equal(12.64, PaddyIrrigation.LandPreparationRequirement(5, 2), 0.01);
        Assert.True(PaddyIrrigation.LandPreparationRequirement(5, 2, 45, 300) < PaddyIrrigation.LandPreparationRequirement(5, 2, 30, 300));
    }

    [Fact]
    public void NetFieldRequirement_Kp01Breakdown()
    {
        var periods = new[]
        {
            new PaddyPeriod("Nov-1", 15, 4.5, 30, IsLandPreparation: true),
            new PaddyPeriod("Dec-1", 15, 4.0, 60, Kc: 1.10, WaterLayerReplacement: 3.3),
            new PaddyPeriod("Jan-1", 15, 4.0, 300, Kc: 1.05),
        };
        var r = PaddyIrrigation.NetFieldRequirement(periods);
        double lp = PaddyIrrigation.LandPreparationRequirement(4.5, 2);
        Assert.Equal(lp - 0.7 * 30 / 15, r[0].NetFieldRequirementMm, 1e-12);
        // Dec-1: ETc = 4.4, P = 2, WLR = 3.3, Re = 2.8 -> NFR = 6.9 mm/day = 0.799 l/s/ha; DR = 1.229 l/s/ha at e = 0.65.
        Assert.Equal(4.4, r[1].CropEt, 1e-12);
        Assert.Equal(6.9, r[1].NetFieldRequirementMm, 1e-12);
        Assert.Equal(6.9 / 8.64, r[1].NetFieldRequirementLps, 1e-12);
        Assert.Equal(6.9 / 8.64 / 0.65, r[1].DiversionRequirementLps, 1e-12);
        Assert.Equal(0, r[2].NetFieldRequirementMm); // heavy rain: no irrigation needed
    }
}
