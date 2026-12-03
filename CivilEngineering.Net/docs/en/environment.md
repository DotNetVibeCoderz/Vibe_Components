# Environment

English | [Bahasa Indonesia](../id/environment.md)

`CivilEngineering.Environment` covers the sun, shading, daylight, the building envelope, thermal performance, wind and green building scores.

```bash
dotnet add package CivilEngineering.Environment
```

The code blocks on this page form one program. See also [samples/SolarAndOttv](../../samples/SolarAndOttv/Program.cs).

## Standards and methods

| Topic | Source |
|---|---|
| Sun position | NOAA solar calculator (after Meeus) |
| Clear-sky radiation | ASHRAE 2013, Hottel 1976 |
| Tilted surfaces | Isotropic and Hay–Davies sky models |
| Envelope | SNI 6389:2020 (OTTV and RTTV, limit 35 W/m²), ISO 6946 (U-value) |
| Hourly thermal model | ISO 13790:2008 simple hourly method (5R1C) |
| Cooling load | ASHRAE 1997 CLTD/SCL/CLF |
| Daylight | BRE 209 average daylight factor, CIE standard overcast sky |
| Wind pressure | SNI 1727:2020 / ASCE 7-16 eq. 26.10-1 |
| Ratings | GREENSHIP New Building v1.2, LEED v4.1 BD+C, BREEAM NC 2018 |
| Weather files | EnergyPlus EPW |

## Sun position

Times are local standard time at the site. There is no daylight saving correction.

```csharp
using CivilEngineering.Environment;
using CivilEngineering.Environment.Solar;

GeoLocation site = GeoLocation.Jakarta;   // or new GeoLocation(latitude, longitude, utcOffsetHours)
var date = new DateOnly(2026, 6, 21);

SolarPosition sun = SolarCalculator.Position(site, new DateTime(2026, 6, 21, 9, 0, 0));
SunTimes day = SolarCalculator.SunTimes(site, date);
Console.WriteLine($"Altitude {sun.Altitude:F1}, azimuth {sun.Azimuth:F1}, sunrise {day.Sunrise:hh\\:mm}");
```

## Shadows and daylight

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Daylight;
using CivilEngineering.Environment.Shading;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;

var scene = new ObstructionScene(MeshBuilder.Box(new Vec3(20, 20, 0), new Vec3(15, 15, 30)));
AnalysisGrid grid = AnalysisGrid.FromBounds(new BoundingBox2(new Vec2(0, 0), new Vec2(60, 60)), cellSize: 2);

GridResult shadow = ShadowAnalysis.ShadowMask(scene, grid, site, new DateTime(2026, 6, 21, 9, 0, 0));
GridResult hours = ShadowAnalysis.SunHours(scene, grid, site, date);
Console.WriteLine($"{shadow.Mean:P0} of the site is shaded at 09:00, sun hours {hours.Min:F1} to {hours.Max:F1}");

double vsc = SkyDaylight.VerticalSkyComponent(scene, new Vec3(27, 0, 2), facingAzimuth: 0);
Console.WriteLine($"Vertical sky component {vsc:F1} %");
```

## OTTV by SNI 6389:2020

```csharp
using CivilEngineering.Environment.Thermal;

Construction wall = Construction.PlasteredBrickWall;   // or build your own from Layer and MaterialLibrary
OttvFacade Facade(FacadeOrientation orientation, double gross, double glazing) => new(
    orientation, gross, glazing, WallU: wall.UValue, GlazingU: 2.8, WallAbsorptance: 0.3,
    ShadingCoefficient: 0.35, WallArealMass: wall.ArealMass);

OttvResult ottv = Ottv.Compute([
    Facade(FacadeOrientation.North, 600, 210),
    Facade(FacadeOrientation.South, 600, 210),
    Facade(FacadeOrientation.East, 400, 80),
    Facade(FacadeOrientation.West, 400, 80),
]);
Console.WriteLine($"OTTV {ottv.Ottv:F1} W/m2, complies: {ottv.Complies}");
```

`ottv.Facades` holds the wall conduction, glass conduction and solar parts of each façade. `Ottv.Roof` gives the RTTV.

## Weather, photovoltaics and cooling

```csharp
using CivilEngineering.Environment.Radiation;
using CivilEngineering.Environment.Weather;

WeatherData weather = SyntheticWeather.Tropical(site);     // EpwFile.Read("site.epw") for real data
var array = new PvSystem(CapacityKwp: 50, new SurfaceOrientation(Tilt: 10, Azimuth: 0));
PvYieldResult pv = PvYield.Estimate(weather, array);
Console.WriteLine($"{pv.AnnualKWh:F0} kWh per year, performance ratio {pv.PerformanceRatio:F2}");

ThermalZone zone = ThermalZone.Box(12, 8, 3.5, wall, Construction.InsulatedConcreteRoof, wwr: 0.3);
ThermalSimulationResult year = ZoneSimulation.Run(zone, weather);
Console.WriteLine($"Cooling {year.CoolingEnergyKWh:F0} kWh, peak {year.PeakCooling / 1000:F1} kW");
```

## Wind

```csharp
using CivilEngineering.Environment.Wind;

double qz = WindPressure.VelocityPressure(basicWindSpeed: 39, height: 30, ExposureCategory.B);
WindFlowResult flow = UrbanWind.Simulate(
    [Polygon2.Rectangle(15, 15, new Vec2(40, 30))],
    new BoundingBox2(new Vec2(0, 0), new Vec2(120, 75)),
    cellSize: 2.5, windSpeed: 3, windDirection: 270, steps: 800);   // wind from the west
Console.WriteLine($"qz {qz:F0} Pa, largest speed ratio {flow.MaxSpeedRatio:F2}");
```

## Green building score

```csharp
using CivilEngineering.Environment.Rating;

RatingResult rating = GreenshipNb.Evaluate(
    new Dictionary<string, double> { ["EEC1"] = 12, ["EEC2"] = 3, ["WAC1"] = 6 },
    prerequisitesMet: GreenshipNb.PrerequisiteCodes);
Console.WriteLine($"{rating.Points} of {rating.MaxPoints} points: {rating.Rating}, {rating.PointsToNextLevel:F0} to the next level");
```

## Main types

| Type | Use |
|---|---|
| `SolarCalculator`, `SunPath` | Sun position and sun-path diagrams |
| `ClearSky`, `Insolation`, `TiltedSurface`, `PvYield` | Radiation and photovoltaics |
| `ObstructionScene`, `ShadowAnalysis`, `AnalysisGrid`, `GridResult` | Shading on a grid |
| `DaylightFactor`, `SkyDaylight`, `WindowToWallRatio` | Daylight |
| `Construction`, `MaterialLibrary`, `Ottv`, `CoolingLoad`, `ZoneSimulation` | Envelope and thermal |
| `EpwFile`, `SyntheticWeather`, `WeatherData` | Weather |
| `WindProfile`, `WindPressure`, `LatticeBoltzmann2D`, `UrbanWind` | Wind |
| `GreenshipNb`, `LeedBdc`, `Breeam` | Ratings |

## Limitations

- `SyntheticWeather` is for demonstrations and tests. Use measured or EPW data for real projects.
- `PvYield` suits early-stage estimates, not bankable yield studies.
- `SkyDaylight` gives the sky component only. It leaves out internally reflected light.
- `UrbanWind` is a two-dimensional, qualitative screening tool. Reynolds similarity is not enforced. Do not use it for structural wind loads.
- `ZoneSimulation` models one zone with an ideal system and sensible loads only.
- Material values in `MaterialLibrary` are typical. Use product data for compliance submissions.
- Rating calculators add up points. They do not check evidence and do not replace certification. LEED is scored per category, and the available BREEAM credits are indicative.
