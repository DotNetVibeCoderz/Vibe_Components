// SolarAndOttv: sun position, shadows, OTTV (SNI 6389:2020), PV yield, zone simulation, wind pressure and GREENSHIP.
// Docs: docs/en/environment.md
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment;
using CivilEngineering.Environment.Daylight;
using CivilEngineering.Environment.Radiation;
using CivilEngineering.Environment.Rating;
using CivilEngineering.Environment.Shading;
using CivilEngineering.Environment.Solar;
using CivilEngineering.Environment.Thermal;
using CivilEngineering.Environment.Weather;
using CivilEngineering.Environment.Wind;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;

GeoLocation site = GeoLocation.Jakarta;

// 1. Sun position and sunrise/sunset. Times are local standard time of the site.
var date = new DateOnly(2026, 6, 21);
SolarPosition sun = SolarCalculator.Position(site, date.ToDateTime(new TimeOnly(9, 0)));
SunTimes times = SolarCalculator.SunTimes(site, date);
Console.WriteLine($"{site.Name} {date:yyyy-MM-dd} 09:00: altitude {sun.Altitude:F1} deg, azimuth {sun.Azimuth:F1} deg");
Console.WriteLine($"Sunrise {times.Sunrise:hh\\:mm}, solar noon {times.SolarNoon:hh\\:mm}, sunset {times.Sunset:hh\\:mm}");

// 2. Shadow and sun-hour maps around a 30 m tower (X = east, Y = north, Z = up).
var scene = new ObstructionScene(MeshBuilder.Box(new Vec3(20, 20, 0), new Vec3(15, 15, 30)));
AnalysisGrid grid = AnalysisGrid.FromBounds(new BoundingBox2(new Vec2(0, 0), new Vec2(60, 60)), cellSize: 2);
GridResult shadow = ShadowAnalysis.ShadowMask(scene, grid, site, date.ToDateTime(new TimeOnly(9, 0)));
GridResult sunHours = ShadowAnalysis.SunHours(scene, grid, site, date);
Console.WriteLine($"Shaded at 09:00: {shadow.Mean:P0}; sun hours {sunHours.Min:F1} to {sunHours.Max:F1} {sunHours.Unit}");
Console.WriteLine($"Vertical sky component: {SkyDaylight.VerticalSkyComponent(scene, new Vec3(27, 0, 2), facingAzimuth: 0):F1} %");

// 3. Envelope: U-value and OTTV per SNI 6389:2020.
Construction wall = Construction.PlasteredBrickWall;
Console.WriteLine($"{wall.Name}: U = {wall.UValue:F2} W/m2K, {wall.ArealMass:F0} kg/m2");

OttvFacade Facade(FacadeOrientation o, double gross, double glazing) => new(
    o, gross, glazing, WallU: wall.UValue, GlazingU: 2.8, WallAbsorptance: 0.3,
    ShadingCoefficient: 0.35, WallArealMass: wall.ArealMass);

OttvResult ottv = Ottv.Compute([
    Facade(FacadeOrientation.North, 600, 210),
    Facade(FacadeOrientation.South, 600, 210),
    Facade(FacadeOrientation.East, 400, 80),
    Facade(FacadeOrientation.West, 400, 80),
]);
foreach (OttvFacadeResult f in ottv.Facades)
    Console.WriteLine($"  {f.Facade.Orientation,-6} WWR {f.WindowToWallRatio:P0}  OTTV {f.Ottv:F1} W/m2");
Console.WriteLine($"OTTV = {ottv.Ottv:F1} W/m2, limit {ottv.Limit:F0} -> {(ottv.Complies ? "complies" : "does not comply")}");

// 4. Synthetic weather year (use EpwFile.Read for a real site), PV yield and zone simulation.
WeatherData weather = SyntheticWeather.Tropical(site);
PvYieldResult pv = PvYield.Estimate(weather, new PvSystem(CapacityKwp: 50, new SurfaceOrientation(Tilt: 10, Azimuth: 0)));
Console.WriteLine($"PV 50 kWp: {pv.AnnualKWh:F0} kWh/year, {pv.SpecificYield:F0} kWh/kWp, PR {pv.PerformanceRatio:F2}");

ThermalZone zone = ThermalZone.Box(12, 8, 3.5, wall, Construction.InsulatedConcreteRoof, wwr: 0.3);
ThermalSimulationResult thermal = ZoneSimulation.Run(zone, weather);
Console.WriteLine($"Cooling: {thermal.CoolingEnergyKWh:F0} kWh/year, peak {thermal.PeakCooling / 1000:F1} kW");

// 5. Wind: SNI 1727:2020 velocity pressure and a small lattice-Boltzmann run.
double qz = WindPressure.VelocityPressure(basicWindSpeed: 39, height: 30, ExposureCategory.B);
Console.WriteLine($"qz at 30 m = {qz:F0} Pa");
WindFlowResult wind = UrbanWind.Simulate(
    [Polygon2.Rectangle(15, 15, new Vec2(40, 30))],
    new BoundingBox2(new Vec2(0, 0), new Vec2(120, 75)), cellSize: 2.5, windSpeed: 3, windDirection: 270, steps: 800);
Console.WriteLine($"Maximum wind speed ratio: {wind.MaxSpeedRatio:F2}");

// 6. GREENSHIP New Building score.
RatingResult rating = GreenshipNb.Evaluate(
    new Dictionary<string, double> { ["EEC1"] = 12, ["EEC2"] = 3, ["WAC1"] = 6, ["WAC2"] = 2, ["ASD1"] = 2, ["IHC1"] = 1 },
    GreenshipNb.PrerequisiteCodes);
Console.WriteLine($"{rating.Scheme}: {rating.Points} / {rating.MaxPoints} points -> {rating.Rating}");
