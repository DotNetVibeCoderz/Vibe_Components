# Transportasi

[English](../en/transport.md) | Bahasa Indonesia

`CivilEngineering.Transport` mencakup geometri jalan dan rel, pekerjaan tanah, perkerasan, kapasitas, sinyal, simulasi lalu lintas, dan pembebanan jaringan.

```bash
dotnet add package CivilEngineering.Transport
```

Blok kode di halaman ini membentuk satu program. [samples/RoadAlignment](../../samples/RoadAlignment/Program.cs) juga menulis denah DXF.

## Standar dan metode

| Topik | Sumber |
|---|---|
| Desain geometrik | AASHTO Green Book 2018 bab 3, TPGJAK Bina Marga 1997 |
| Perkerasan lentur | AASHTO 1993 Bagian II |
| Beban sumbu standar | Pd T-05-2005 Bina Marga, MDP 2017 |
| Kapasitas jalan perkotaan | PKJI 2014 |
| Tingkat pelayanan ruas | Permenhub PM 96/2015 |
| Sinyal | Webster 1958, tingkat pelayanan HCM 2010 |
| Simulasi mikro | IDM (Treiber dkk. 2000), MOBIL (Kesting dkk. 2007) |
| Pembebanan jaringan | User equilibrium Frank–Wolfe dengan fungsi biaya BPR |
| Peninggian rel | Notasi EN 13803-1 |

## Kriteria desain

Kecepatan rencana dalam km/jam, jarak dalam meter, superelevasi dan kelandaian dalam desimal.

```csharp
using CivilEngineering.Transport.Design;

const double speed = 60;
double radius = 200;
Console.WriteLine($"Rmin {GeometricDesign.MinimumRadius(speed, maxSuperelevation: 0.08):F0} m");
Console.WriteLine($"Stopping sight distance {GeometricDesign.StoppingSightDistance(speed):F0} m");
Console.WriteLine($"Superelevation {GeometricDesign.DesignSuperelevation(speed, radius, 0.08):P1}");
Console.WriteLine($"Minimum spiral {GeometricDesign.MinimumSpiralLength(speed, radius):F1} m");
```

## Alinyemen horizontal dan vertikal

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Transport;
using CivilEngineering.Transport.Alignment;

// One curve definition for each interior PI.
HorizontalAlignment road = HorizontalAlignment.FromPis(
    [new Vec2(0, 0), new Vec2(400, 60), new Vec2(760, 320), new Vec2(1200, 340)],
    [CurveDefinition.SpiralCircleSpiral(radius, 40), CurveDefinition.FullCircle(300)]);
foreach (KeyStation key in road.KeyStations)
    Console.WriteLine($"{key.Label,-6}{key.StationText}");

Vec2 leftEdge = road.PointAt(station: 500, offset: -3.5);
var (station, offset, _) = road.StationOffset(leftEdge);
Console.WriteLine($"{Station.Format(station)}, offset {offset:F2} m");

var profile = new VerticalAlignment([
    new Pvi(0, 50), new Pvi(400, 62, CurveLength: 160), new Pvi(850, 51, CurveLength: 160), new Pvi(road.EndStation, 56)]);
foreach (VerticalCurve curve in profile.Curves)
    Console.WriteLine($"{curve.Type}: K = {curve.K:F1} m per %");
Console.WriteLine($"Required crest K {GeometricDesign.CrestK(speed):F1}, sag K {GeometricDesign.SagK(speed):F1}");
```

## Galian dan timbunan

```csharp
using CivilEngineering.Transport.Earthwork;

EarthworkResult earthwork = EarthworkCalculator.Compute(
    road, profile, new CrossSectionTemplate(LaneWidth: 3.5, ShoulderWidth: 1.5),
    ground: (x, y) => 54 + 3 * Math.Sin(x / 170) + 0.004 * y,
    startStation: 0, endStation: road.EndStation, interval: 25, fillShrinkageFactor: 1.1);
Console.WriteLine($"Cut {earthwork.TotalCutPrismoidal:F0} m3, fill {earthwork.TotalFillPrismoidal:F0} m3");
```

Permukaan tanah adalah fungsi z = f(x, y). `GroundGrid` menyediakannya dari grid, dan `DelaunayTriangulation.Interpolate` dapat menyediakannya dari titik survei. `MassOrdinate` di setiap stasiun membentuk diagram mass haul.

## Perkerasan

```csharp
using CivilEngineering.Transport.Pavement;

double w18 = Esal.DesignEsal(dailyEsalFirstYear: 900, growthRate: 0.05, years: 20);
FlexiblePavementDesign pavement = Aashto93.DesignLayers(new FlexiblePavementInput(
    W18: w18, Reliability: 90, StandardDeviation: 0.45, DeltaPsi: 1.7, SubgradeModulusPsi: 7500));
Console.WriteLine($"Asphalt {pavement.SurfaceMm:F0} mm, base {pavement.BaseMm:F0} mm, subbase {pavement.SubbaseMm:F0} mm");
```

Bagian ini memakai satuan Amerika seperti pada pedomannya. `Aashto93.PsiFromMpa` mengonversi modulus.

## Kapasitas dan sinyal

```csharp
using CivilEngineering.Transport.Traffic;

UrbanRoadCapacity capacity = PkjiUrbanRoad.Capacity(new UrbanRoadSegment(
    UrbanRoadType.FourLaneDivided, LaneWidth: 3.5, SideFrictionClass.Medium, SideClearance: 1.0,
    HasKerb: false, CityPopulationMillions: 2.5), flowPcu: 2400);
Console.WriteLine($"C = {capacity.Capacity:F0} pcu/h, DS = {capacity.DegreeOfSaturation:F2}, LOS {capacity.LevelOfService}");

SignalPlan plan = Webster.Design([new SignalPhase("North-South", 700, 1800), new SignalPhase("East-West", 520, 1800)]);
Console.WriteLine($"Cycle {plan.CycleLength:F0} s, delay {plan.AverageDelay:F1} s, LOS {plan.LevelOfService}");
```

## Simulasi dan pembebanan jaringan

```csharp
using CivilEngineering.Transport.Network;
using CivilEngineering.Transport.Simulation;

SimulationResult traffic = TrafficSimulation.Run(new SimulationSettings(
    RoadLength: 800, Inflow: 1200, Duration: 600, Signal: new SignalSettings(Position: 600, CycleLength: 80, GreenTime: 40)));
Console.WriteLine($"{traffic.VehiclesExited} vehicles, mean travel time {traffic.MeanTravelTime:F0} s, {traffic.Frames.Count} frames");

RoadNetwork network = RoadNetwork.Grid(4, 4, spacing: 500);
AssignmentResult equilibrium = TrafficAssignment.FrankWolfe(network, [new OdDemand(0, 15, 3000)], gapTolerance: 1e-3);
Console.WriteLine($"Relative gap {equilibrium.RelativeGap:E1}, {equilibrium.TotalTravelTime:F0} vehicle-hours per hour");
```

## Peninggian rel

```csharp
using CivilEngineering.Transport.Railway;

double cant = RailwayCurve.EquilibriumCant(80, 400, RailwayCurve.CapeGauge);       // 1067 mm gauge
double deficiency = RailwayCurve.CantDeficiency(80, 400, appliedCant: 100, RailwayCurve.CapeGauge);
Console.WriteLine($"Equilibrium cant {cant:F0} mm, deficiency {deficiency:F0} mm");
```

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `GeometricDesign` | Jarak pandang, jari-jari, superelevasi, panjang lengkung |
| `HorizontalAlignment`, `VerticalAlignment`, `Station` | Alinyemen dan stasioning |
| `EarthworkCalculator`, `CrossSectionTemplate`, `GroundGrid` | Potongan melintang, volume, mass haul |
| `Aashto93`, `Esal` | Perkerasan |
| `PkjiUrbanRoad`, `Webster`, `Greenshields`, `Greenberg`, `Underwood` | Rekayasa lalu lintas |
| `TrafficSimulation` | Simulasi mikroskopis |
| `RoadNetwork`, `TrafficAssignment` | Rute terpendek dan pembebanan |
| `RailwayCurve` | Lengkung rel |

## Batasan

- Template potongan melintang bersifat simetris, dengan puncak di sumbu jalan. Superelevasi dihitung tetapi tidak diterapkan pada potongan galian timbunan.
- Koreksi kelengkungan tidak diterapkan pada volume pekerjaan tanah.
- Lengkung vertikal berupa parabola simetris.
- PKJI mencakup segmen jalan perkotaan. Simpang, bagian jalinan, dan jalan bebas hambatan belum tersedia.
- Hanya perkerasan lentur yang didesain. Tebal minimum mengikuti AASHTO 93.
- Simulasi mikro memodelkan satu arah pada satu ruas jalan dengan paling banyak satu sinyal, dan kedatangan Poisson.
- Berkas alinyemen LandXML dan IFC tidak dibaca maupun ditulis.
