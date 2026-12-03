# Lingkungan

[English](../en/environment.md) | Bahasa Indonesia

`CivilEngineering.Environment` mencakup matahari, bayangan, pencahayaan alami, selubung bangunan, kinerja termal, angin, dan skor bangunan hijau.

```bash
dotnet add package CivilEngineering.Environment
```

Blok kode di halaman ini membentuk satu program. Lihat juga [samples/SolarAndOttv](../../samples/SolarAndOttv/Program.cs).

## Standar dan metode

| Topik | Sumber |
|---|---|
| Posisi matahari | Kalkulator surya NOAA (menurut Meeus) |
| Radiasi langit cerah | ASHRAE 2013, Hottel 1976 |
| Permukaan miring | Model langit isotropik dan Hay–Davies |
| Selubung bangunan | SNI 6389:2020 (OTTV dan RTTV, batas 35 W/m²), ISO 6946 (nilai U) |
| Model termal per jam | Metode per jam sederhana ISO 13790:2008 (5R1C) |
| Beban pendinginan | CLTD/SCL/CLF ASHRAE 1997 |
| Pencahayaan alami | Faktor pencahayaan rata-rata BRE 209, langit mendung standar CIE |
| Tekanan angin | SNI 1727:2020 / ASCE 7-16 pers. 26.10-1 |
| Penilaian | GREENSHIP New Building v1.2, LEED v4.1 BD+C, BREEAM NC 2018 |
| Berkas cuaca | EnergyPlus EPW |

## Posisi matahari

Waktu yang dipakai adalah waktu standar setempat di lokasi, tanpa koreksi daylight saving.

```csharp
using CivilEngineering.Environment;
using CivilEngineering.Environment.Solar;

GeoLocation site = GeoLocation.Jakarta;   // or new GeoLocation(latitude, longitude, utcOffsetHours)
var date = new DateOnly(2026, 6, 21);

SolarPosition sun = SolarCalculator.Position(site, new DateTime(2026, 6, 21, 9, 0, 0));
SunTimes day = SolarCalculator.SunTimes(site, date);
Console.WriteLine($"Altitude {sun.Altitude:F1}, azimuth {sun.Azimuth:F1}, sunrise {day.Sunrise:hh\\:mm}");
```

## Bayangan dan pencahayaan alami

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

## OTTV menurut SNI 6389:2020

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

`ottv.Facades` memuat bagian konduksi dinding, konduksi kaca, dan radiasi matahari untuk setiap fasad. `Ottv.Roof` menghitung RTTV.

## Cuaca, fotovoltaik, dan pendinginan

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

## Angin

```csharp
using CivilEngineering.Environment.Wind;

double qz = WindPressure.VelocityPressure(basicWindSpeed: 39, height: 30, ExposureCategory.B);
WindFlowResult flow = UrbanWind.Simulate(
    [Polygon2.Rectangle(15, 15, new Vec2(40, 30))],
    new BoundingBox2(new Vec2(0, 0), new Vec2(120, 75)),
    cellSize: 2.5, windSpeed: 3, windDirection: 270, steps: 800);   // wind from the west
Console.WriteLine($"qz {qz:F0} Pa, largest speed ratio {flow.MaxSpeedRatio:F2}");
```

## Skor bangunan hijau

```csharp
using CivilEngineering.Environment.Rating;

RatingResult rating = GreenshipNb.Evaluate(
    new Dictionary<string, double> { ["EEC1"] = 12, ["EEC2"] = 3, ["WAC1"] = 6 },
    prerequisitesMet: GreenshipNb.PrerequisiteCodes);
Console.WriteLine($"{rating.Points} of {rating.MaxPoints} points: {rating.Rating}, {rating.PointsToNextLevel:F0} to the next level");
```

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `SolarCalculator`, `SunPath` | Posisi matahari dan diagram lintasan matahari |
| `ClearSky`, `Insolation`, `TiltedSurface`, `PvYield` | Radiasi dan fotovoltaik |
| `ObstructionScene`, `ShadowAnalysis`, `AnalysisGrid`, `GridResult` | Bayangan pada grid |
| `DaylightFactor`, `SkyDaylight`, `WindowToWallRatio` | Pencahayaan alami |
| `Construction`, `MaterialLibrary`, `Ottv`, `CoolingLoad`, `ZoneSimulation` | Selubung dan termal |
| `EpwFile`, `SyntheticWeather`, `WeatherData` | Cuaca |
| `WindProfile`, `WindPressure`, `LatticeBoltzmann2D`, `UrbanWind` | Angin |
| `GreenshipNb`, `LeedBdc`, `Breeam` | Penilaian |

## Batasan

- `SyntheticWeather` hanya untuk demonstrasi dan pengujian. Gunakan data terukur atau EPW untuk proyek nyata.
- `PvYield` cocok untuk perkiraan awal, bukan studi energi untuk pembiayaan.
- `SkyDaylight` hanya menghitung komponen langit, tanpa cahaya pantulan dalam ruang.
- `UrbanWind` adalah alat penyaringan dua dimensi yang bersifat kualitatif. Kesamaan bilangan Reynolds tidak dijaga. Jangan gunakan untuk beban angin struktur.
- `ZoneSimulation` memodelkan satu zona dengan sistem ideal dan beban sensibel saja.
- Nilai di `MaterialLibrary` bersifat tipikal. Gunakan data produk untuk pengajuan kepatuhan.
- Kalkulator penilaian hanya menjumlahkan poin. Kalkulator ini tidak memeriksa bukti dan tidak menggantikan sertifikasi. LEED dinilai per kategori, dan jumlah kredit BREEAM bersifat indikatif.
