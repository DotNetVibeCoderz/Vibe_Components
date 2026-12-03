// RoadAlignment: geometric design, alignment, earthwork, pavement, capacity, signals, microsimulation and a DXF plan.
// Docs: docs/en/transport.md, docs/en/cad-visualization.md
using CivilEngineering.CAD.Drawing;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Transport;
using CivilEngineering.Transport.Alignment;
using CivilEngineering.Transport.Design;
using CivilEngineering.Transport.Earthwork;
using CivilEngineering.Transport.Network;
using CivilEngineering.Transport.Pavement;
using CivilEngineering.Transport.Railway;
using CivilEngineering.Transport.Simulation;
using CivilEngineering.Transport.Traffic;

string output = Path.Combine(AppContext.BaseDirectory, "output");
Directory.CreateDirectory(output);

// 1. Design criteria for 60 km/h (AASHTO Green Book 2018).
const double speed = 60;
double rMin = GeometricDesign.MinimumRadius(speed, maxSuperelevation: 0.08);
double radius = 200;
double e = GeometricDesign.DesignSuperelevation(speed, radius, 0.08);
double spiral = Math.Ceiling(GeometricDesign.MinimumSpiralLength(speed, radius) / 10) * 10;
Console.WriteLine($"Rmin {rMin:F0} m; R {radius} m -> e = {e:P1}, spiral {spiral} m, SSD {GeometricDesign.StoppingSightDistance(speed):F0} m");

// 2. Horizontal alignment through PIs (X = easting, Y = northing, metres).
HorizontalAlignment horizontal = HorizontalAlignment.FromPis(
    [new Vec2(0, 0), new Vec2(400, 60), new Vec2(760, 320), new Vec2(1200, 340)],
    [CurveDefinition.SpiralCircleSpiral(radius, spiral), CurveDefinition.SpiralCircleSpiral(radius, spiral)]);
Console.WriteLine($"Length {horizontal.Length:F2} m");
foreach (KeyStation key in horizontal.KeyStations)
    Console.WriteLine($"  {key.Label,-6} {key.StationText,-12} E {key.Point.X,9:F3}  N {key.Point.Y,9:F3}");
var (station, offset, _) = horizontal.StationOffset(new Vec2(500, 150));
Console.WriteLine($"Point (500, 150) is at {Station.Format(station)}, offset {offset:F2} m (+ right)");

// 3. Vertical alignment with a crest and a sag curve.
var vertical = new VerticalAlignment([
    new Pvi(0, 50),
    new Pvi(400, 62, CurveLength: 160),
    new Pvi(850, 51, CurveLength: 160),
    new Pvi(horizontal.EndStation, 56),
]);
foreach (VerticalCurve c in vertical.Curves)
    Console.WriteLine($"  {c.Type}: K = {c.K:F1}, minimum K = {(c.Type == VerticalCurveType.Crest ? GeometricDesign.CrestK(speed) : GeometricDesign.SagK(speed)):F1}");

// 4. Earthwork and mass haul on a ground function z = f(x, y).
EarthworkResult earthwork = EarthworkCalculator.Compute(
    horizontal, vertical, new CrossSectionTemplate(),
    ground: (x, y) => 54 + 3 * Math.Sin(x / 170) + 0.004 * y,
    startStation: 0, endStation: horizontal.EndStation, interval: 25, fillShrinkageFactor: 1.1);
Console.WriteLine($"Cut {earthwork.TotalCutPrismoidal:F0} m3, fill {earthwork.TotalFillPrismoidal:F0} m3, {earthwork.BalancePoints.Count} balance points");

// 5. AASHTO 93 flexible pavement.
double w18 = Esal.DesignEsal(dailyEsalFirstYear: 900, growthRate: 0.05, years: 20);
FlexiblePavementDesign pavement = Aashto93.DesignLayers(new FlexiblePavementInput(
    W18: w18, Reliability: 90, StandardDeviation: 0.45, DeltaPsi: 1.7, SubgradeModulusPsi: 7500));
Console.WriteLine($"W18 = {w18:E2}: AC {pavement.SurfaceMm:F0} mm, base {pavement.BaseMm:F0} mm, subbase {pavement.SubbaseMm:F0} mm");

// 6. PKJI 2014 capacity and Webster signal timing.
UrbanRoadCapacity capacity = PkjiUrbanRoad.Capacity(new UrbanRoadSegment(
    UrbanRoadType.FourLaneDivided, LaneWidth: 3.5, SideFrictionClass.Medium, SideClearance: 1.0,
    HasKerb: false, CityPopulationMillions: 2.5), flowPcu: 2400);
Console.WriteLine($"PKJI: C = {capacity.Capacity:F0} pcu/h, DS = {capacity.DegreeOfSaturation:F2}, LOS {capacity.LevelOfService}");
SignalPlan plan = Webster.Design([new SignalPhase("North-South", 700, 1800), new SignalPhase("East-West", 520, 1800)]);
Console.WriteLine($"Webster: cycle {plan.CycleLength:F0} s, delay {plan.AverageDelay:F1} s/veh, LOS {plan.LevelOfService}");

// 7. Microsimulation (IDM + MOBIL) and user-equilibrium assignment.
SimulationResult traffic = TrafficSimulation.Run(new SimulationSettings(
    RoadLength: 800, Inflow: 1200, Duration: 600, Signal: new SignalSettings(Position: 600, CycleLength: 80, GreenTime: 40)));
Console.WriteLine($"Simulation: {traffic.VehiclesExited} vehicles exited, mean travel time {traffic.MeanTravelTime:F0} s");
RoadNetwork network = RoadNetwork.Grid(4, 4, spacing: 500);
AssignmentResult assignment = TrafficAssignment.FrankWolfe(network, [new OdDemand(0, 15, 3000)], gapTolerance: 1e-3);
Console.WriteLine($"Assignment: gap {assignment.RelativeGap:E1} after {assignment.Iterations} iterations");

// 8. Railway cant on Indonesia's 1067 mm gauge.
double cant = RailwayCurve.EquilibriumCant(80, 400, RailwayCurve.CapeGauge);
Console.WriteLine($"Equilibrium cant at 80 km/h, R 400 m: {cant:F0} mm");

// 9. DXF and SVG plan.
var drawing = new CadDocument(DrawingUnits.Meters);
drawing.AddLayer("C-ROAD-CNTR", AciColor.Red, "CENTER");
drawing.AddLayer("C-ROAD-TEXT", AciColor.White);
drawing.Add(CadPolyline.FromPoints(horizontal.ToPolyline3(5, vertical.Elevation).Points, is3D: true) with { Layer = "C-ROAD-CNTR" });
foreach (KeyStation key in horizontal.KeyStations)
    drawing.Add(new CadText(key.Point.ToVec3(), $"{key.Label} {key.StationText}", Height: 8) { Layer = "C-ROAD-TEXT" });
drawing.Save(Path.Combine(output, "alignment.dxf"));
CadSvgExporter.Save(drawing, Path.Combine(output, "alignment.svg"), new CadSvgOptions { ShowScaleBar = true });
StructuralGrid.FromSpacings([6, 6, 8], [7.5, 7.5]).Save(Path.Combine(output, "grid.dxf"));
Console.WriteLine($"DXF entities read back: {CadDocument.Load(Path.Combine(output, "alignment.dxf")).Entities.Count}");
Console.WriteLine($"Files written to {output}");
