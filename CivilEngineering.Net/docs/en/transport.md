# Transport

English | [Bahasa Indonesia](../id/transport.md)

`CivilEngineering.Transport` covers road and rail geometry, earthwork, pavement, capacity, signals, traffic simulation and assignment.

```bash
dotnet add package CivilEngineering.Transport
```

The code blocks on this page form one program. [samples/RoadAlignment](../../samples/RoadAlignment/Program.cs) also writes a DXF plan.

## Standards and methods

| Topic | Source |
|---|---|
| Geometric design | AASHTO Green Book 2018 chapter 3, Bina Marga TPGJAK 1997 |
| Flexible pavement | AASHTO 1993 Part II |
| Standard axle loads | Bina Marga Pd T-05-2005, MDP 2017 |
| Urban road capacity | PKJI 2014 |
| Level of service of links | Permenhub PM 96/2015 |
| Signals | Webster 1958, HCM 2010 level of service |
| Microsimulation | IDM (Treiber et al. 2000), MOBIL (Kesting et al. 2007) |
| Assignment | Frank–Wolfe user equilibrium with BPR costs |
| Rail cant | EN 13803-1 notation |

## Design criteria

Design speeds are in km/h. Distances are in metres. Superelevation and grades are decimals.

```csharp
using CivilEngineering.Transport.Design;

const double speed = 60;
double radius = 200;
Console.WriteLine($"Rmin {GeometricDesign.MinimumRadius(speed, maxSuperelevation: 0.08):F0} m");
Console.WriteLine($"Stopping sight distance {GeometricDesign.StoppingSightDistance(speed):F0} m");
Console.WriteLine($"Superelevation {GeometricDesign.DesignSuperelevation(speed, radius, 0.08):P1}");
Console.WriteLine($"Minimum spiral {GeometricDesign.MinimumSpiralLength(speed, radius):F1} m");
```

## Horizontal and vertical alignment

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

## Earthwork

```csharp
using CivilEngineering.Transport.Earthwork;

EarthworkResult earthwork = EarthworkCalculator.Compute(
    road, profile, new CrossSectionTemplate(LaneWidth: 3.5, ShoulderWidth: 1.5),
    ground: (x, y) => 54 + 3 * Math.Sin(x / 170) + 0.004 * y,
    startStation: 0, endStation: road.EndStation, interval: 25, fillShrinkageFactor: 1.1);
Console.WriteLine($"Cut {earthwork.TotalCutPrismoidal:F0} m3, fill {earthwork.TotalFillPrismoidal:F0} m3");
```

The ground is a function z = f(x, y). `GroundGrid` supplies one from a grid, and `DelaunayTriangulation.Interpolate` can supply one from survey points. The `MassOrdinate` of each station gives the mass-haul diagram.

## Pavement

```csharp
using CivilEngineering.Transport.Pavement;

double w18 = Esal.DesignEsal(dailyEsalFirstYear: 900, growthRate: 0.05, years: 20);
FlexiblePavementDesign pavement = Aashto93.DesignLayers(new FlexiblePavementInput(
    W18: w18, Reliability: 90, StandardDeviation: 0.45, DeltaPsi: 1.7, SubgradeModulusPsi: 7500));
Console.WriteLine($"Asphalt {pavement.SurfaceMm:F0} mm, base {pavement.BaseMm:F0} mm, subbase {pavement.SubbaseMm:F0} mm");
```

This part uses US units, as the Guide does. `Aashto93.PsiFromMpa` converts moduli.

## Capacity and signals

```csharp
using CivilEngineering.Transport.Traffic;

UrbanRoadCapacity capacity = PkjiUrbanRoad.Capacity(new UrbanRoadSegment(
    UrbanRoadType.FourLaneDivided, LaneWidth: 3.5, SideFrictionClass.Medium, SideClearance: 1.0,
    HasKerb: false, CityPopulationMillions: 2.5), flowPcu: 2400);
Console.WriteLine($"C = {capacity.Capacity:F0} pcu/h, DS = {capacity.DegreeOfSaturation:F2}, LOS {capacity.LevelOfService}");

SignalPlan plan = Webster.Design([new SignalPhase("North-South", 700, 1800), new SignalPhase("East-West", 520, 1800)]);
Console.WriteLine($"Cycle {plan.CycleLength:F0} s, delay {plan.AverageDelay:F1} s, LOS {plan.LevelOfService}");
```

## Simulation and assignment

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

## Railway cant

```csharp
using CivilEngineering.Transport.Railway;

double cant = RailwayCurve.EquilibriumCant(80, 400, RailwayCurve.CapeGauge);       // 1067 mm gauge
double deficiency = RailwayCurve.CantDeficiency(80, 400, appliedCant: 100, RailwayCurve.CapeGauge);
Console.WriteLine($"Equilibrium cant {cant:F0} mm, deficiency {deficiency:F0} mm");
```

## Main types

| Type | Use |
|---|---|
| `GeometricDesign` | Sight distance, radius, superelevation, curve lengths |
| `HorizontalAlignment`, `VerticalAlignment`, `Station` | Alignment and stationing |
| `EarthworkCalculator`, `CrossSectionTemplate`, `GroundGrid` | Cross-sections, volumes, mass haul |
| `Aashto93`, `Esal` | Pavement |
| `PkjiUrbanRoad`, `Webster`, `Greenshields`, `Greenberg`, `Underwood` | Traffic engineering |
| `TrafficSimulation` | Microscopic simulation |
| `RoadNetwork`, `TrafficAssignment` | Shortest paths and assignment |
| `RailwayCurve` | Rail curves |

## Limitations

- Cross-section templates are symmetric, with the crown at the centreline. Superelevation is calculated but not applied to the earthwork sections.
- Curvature corrections are not applied to earthwork volumes.
- Vertical curves are symmetric parabolas.
- PKJI covers urban road segments. Intersections, weaving sections and motorways are not included.
- Only flexible pavement is designed. Minimum thicknesses follow AASHTO 93.
- Microsimulation models one direction of a single road with at most one signal, and Poisson arrivals.
- LandXML and IFC alignment files are not read or written.
