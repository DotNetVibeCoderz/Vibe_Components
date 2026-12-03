# Hidrologi

[English](../en/hydrology.md) | Bahasa Indonesia

`CivilEngineering.Hydrology` membawa data hujan sampai ke banjir rencana, saluran, peta genangan, waduk, dan kebutuhan air irigasi.

```bash
dotnet add package CivilEngineering.Hydrology   # includes GIS
```

Blok kode di halaman ini membentuk satu program. [samples/FloodStudy](../../samples/FloodStudy/Program.cs) menambahkan peta dan grafik.

## Standar dan metode

| Topik | Sumber |
|---|---|
| Analisis frekuensi, metode rasional, Nakayasu | SNI 2415:2016, Soemarto 1987 |
| Curve number, hidrograf satuan SCS | NRCS NEH-630 |
| Waktu konsentrasi drainase | SNI 03-3424-1994, Pd T-02-2006-B |
| Pengisian cekungan, D8 | Barnes dkk. 2014, O'Callaghan dan Mark 1984 |
| Banjir 2D | Bates dkk. 2010, de Almeida dkk. 2012 |
| Penelusuran waduk | Modified Puls, Chow dkk. 1988 |
| Evapotranspirasi | FAO-56 Penman–Monteith |
| Kebutuhan air padi | KP-01 (2013), van de Goor dan Zijlstra 1968 |

## Hujan rencana

```csharp
using CivilEngineering.Hydrology.Rainfall;

double[] annualMaxima = [98, 112, 87, 135, 104, 121, 93, 158, 110, 127, 101, 143, 89, 117, 132]; // mm/day
foreach (FrequencyResult fit in FrequencyAnalysis.FitAll(annualMaxima))
    Console.WriteLine($"{fit.Distribution,-14} R25 = {fit.ValueFor(25):F1} mm, D = {fit.KolmogorovSmirnovD:F3}, passes: {fit.PassesKolmogorovSmirnov}");

double r24 = FrequencyAnalysis.Gumbel(annualMaxima).ValueFor(25);
Console.WriteLine($"1 hour intensity (Mononobe): {Idf.Mononobe(r24, 1):F1} mm/h");
```

`FitAll` mengurutkan distribusi menurut statistik Smirnov–Kolmogorov, yang terbaik lebih dulu. `Idf.FitAll` mencocokkan rumus Talbot, Sherman, dan Ishiguro dengan data hujan durasi pendek.

## DAS dari DEM

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Raster;
using CivilEngineering.Hydrology.Watershed;

RasterGrid dem = SyntheticTerrain.Generate(columns: 150, rows: 150, cellSize: 20);
FlowDirectionGrid directions = FlowRouting.D8(FlowRouting.FillDepressions(dem));
RasterGrid accumulation = FlowRouting.Accumulation(directions);

int cell = Array.IndexOf(accumulation.Data, accumulation.Data.Max());
Vec2 outlet = accumulation.CellCenter(cell % dem.Columns, cell / dem.Columns);
WatershedResult basin = Watersheds.Delineate(directions, outlet.X, outlet.Y, accumulation);
StreamNetworkResult streams = Watersheds.ExtractStreams(directions, accumulation, thresholdCells: 200);
Console.WriteLine($"{basin.AreaKm2:F2} km2, flow path {basin.LongestFlowPathLength:F0} m, order {streams.MaxOrder}");
```

Isi `snapRadius` bila koordinat outlet Anda tidak tepat berada di alur sungai.

## Banjir rencana

```csharp
using CivilEngineering.Hydrology.Runoff;

double tc = TimeOfConcentration.Kirpich(basin.LongestFlowPathLength, basin.LongestFlowPathSlope); // minutes
double rational = RationalMethod.PeakDischarge(0.45, Idf.Mononobe(r24, tc / 60), basin.AreaKm2);

double[] hourlyRain = Idf.MononobeHourlyFractions(6).Select(f => f * r24).ToArray();
double[] excess = ScsCurveNumber.ExcessHyetograph(hourlyRain, curveNumber: 78);
UnitHydrograph unit = UnitHydrographs.Nakayasu(basin.AreaKm2, basin.LongestFlowPathLength / 1000, timeStepHours: 1);
Console.WriteLine($"Unit hydrograph volume {unit.DepthMm:F3} mm");
Hydrograph flood = UnitHydrographs.Convolve(unit.Normalized(), excess, baseflow: 0.5);
Console.WriteLine($"Rational {rational:F1} m3/s, Nakayasu {flood.Peak:F1} m3/s");
```

Langkah waktu yang panjang dibandingkan waktu puncak mengubah volume hidrograf Nakayasu. Periksa `DepthMm`, yang seharusnya mendekati 1, lalu gunakan langkah yang lebih pendek atau panggil `Normalized()`.

## Saluran dan pipa

```csharp
using CivilEngineering.Hydrology.Hydraulics;

SizingResult channel = ChannelDesign.SizeTrapezoidalChannel(flood.Peak, slope: 0.002, manningN: 0.015, sideSlope: 1);
Console.WriteLine($"Depth {channel.Flow.Depth:F2} m, total height {channel.TotalHeight:F2} m, Fr {channel.Flow.Froude:F2}");

SizingResult culvert = ChannelDesign.SizeCircularPipe(discharge: 1.2, slope: 0.005, manningN: 0.013);
Console.WriteLine($"Culvert D = {((CircularSection)culvert.Section).Diameter * 1000:F0} mm, y/D = {culvert.DepthRatio:F2}");

PipeFlowResult main = PipeFlow.DarcyWeisbach(discharge: 0.05, diameter: 0.25, length: 1000, roughness: 0.00015);
Console.WriteLine($"Head loss {main.HeadLoss:F2} m");
```

## Genangan banjir

```csharp
using CivilEngineering.Hydrology.Flood;

FloodSimulationResult inundation = FloodModels.LocalInertial(dem.Resample(60), new FloodModelOptions(
    DurationSeconds: 2 * 3600,
    ManningN: 0.05,
    Rainfall: new TimeSeries([0, 3600, 3601], [60, 60, 0])));   // 60 mm/h for one hour
Console.WriteLine($"Flooded {inundation.FloodedArea(0.1) / 1e4:F1} ha, mass balance error {inundation.MassBalanceError:E1}");

InundationResult tide = FloodModels.Bathtub(dem, waterLevel: 105);
Console.WriteLine($"Below 105 m: {tide.FloodedArea / 1e4:F1} ha");
```

## Kolam detensi

```csharp
using CivilEngineering.Hydrology.Reservoir;

ReservoirRating rating = ReservoirRating.FromStageArea(
    elevations: [100, 101, 102, 103, 104], surfaceAreas: [80_000, 86_000, 92_000, 98_000, 104_000],
    spillwayCrest: 102.5, spillwayLength: 12, orificeArea: 3, orificeCentre: 100.75);
RoutingResult pond = ReservoirRouting.ModifiedPuls(rating, flood.Flows, flood.TimeStepHours * 3600, initialElevation: 100);
Console.WriteLine($"{pond.PeakInflow:F1} -> {pond.PeakOutflow:F1} m3/s, level {pond.MaxElevation:F2} m");
```

Penelusuran menghasilkan exception bila muka air melampaui tabel rating. Perpanjang tabelnya atau perbesar kolamnya.

## Irigasi

```csharp
using CivilEngineering.Hydrology.Irrigation;

Et0Result et0 = Evapotranspiration.PenmanMonteith(new DailyWeather(
    DayOfYear: 200, TMin: 23, TMax: 32, LatitudeDegrees: -6.2, ElevationM: 8, RhMean: 75, SunshineHours: 7));
IReadOnlyList<PaddyRequirement> demand = PaddyIrrigation.NetFieldRequirement([
    new PaddyPeriod("Nov-1", 15, et0.Et0, R80: 60, IsLandPreparation: true),
    new PaddyPeriod("Nov-2", 15, et0.Et0, R80: 75, IsLandPreparation: true),
    new PaddyPeriod("Dec-1", 15, et0.Et0, R80: 90, Kc: 1.10, WaterLayerReplacement: 3.3),
]);
foreach (PaddyRequirement p in demand)
    Console.WriteLine($"{p.Label}: {p.DiversionRequirementLps:F2} l/s/ha");
```

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `FrequencyAnalysis`, `Idf`, `TimeOfConcentration` | Hujan rencana |
| `RationalMethod`, `ScsCurveNumber`, `UnitHydrographs`, `Hydrograph` | Limpasan |
| `FlowRouting`, `Watersheds` | Hidrologi terrain |
| `OpenChannel`, `ChannelDesign`, `PipeFlow` | Hidraulika |
| `FloodModels` | Model 2D local-inertial dan genangan bathtub |
| `ReservoirRating`, `ReservoirRouting` | Waduk dan kolam |
| `Evapotranspiration`, `CropCoefficientCurve`, `EffectiveRainfall`, `PaddyIrrigation` | Irigasi |

## Batasan

- DEM harus memakai sistem proyeksi dengan satuan meter.
- Model local-inertial mengabaikan suku percepatan konvektif. Jangan gunakan untuk keruntuhan bendungan atau aliran superkritis. Model ini tidak memuat gorong-gorong, jembatan, atau jaringan pipa drainase.
- Fungsi saluran terbuka mencakup aliran seragam dan aliran kritis. Profil aliran balik (backwater) dan jaringan pipa belum tersedia.
- Metode rasional cocok untuk daerah tangkapan kecil, sekitar 3 sampai 5 km² dalam praktik di Indonesia.
- Nilai kritis Smirnov–Kolmogorov memakai bentuk asimtotik 1,36/√n.
- `CropCoefficientCurve.Rice` memakai panjang tahap tumbuh ilustratif. Ganti dengan data setempat.
