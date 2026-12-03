// FloodStudy: annual maxima -> design rain -> watershed -> design flood -> channel sizing -> 2D inundation -> detention pond.
// Docs: docs/en/hydrology.md, docs/en/gis.md
using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Crs;
using CivilEngineering.GIS.Features;
using CivilEngineering.GIS.Geodesy;
using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;
using CivilEngineering.Hydrology.Flood;
using CivilEngineering.Hydrology.Hydraulics;
using CivilEngineering.Hydrology.Irrigation;
using CivilEngineering.Hydrology.Rainfall;
using CivilEngineering.Hydrology.Reservoir;
using CivilEngineering.Hydrology.Runoff;
using CivilEngineering.Hydrology.Watershed;
using CivilEngineering.Visualization.Charts;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;

string output = Path.Combine(AppContext.BaseDirectory, "output");
Directory.CreateDirectory(output);

// 1. Frequency analysis of annual maximum daily rainfall (mm), illustrative data.
double[] annualMaxima = [98, 112, 87, 135, 104, 121, 93, 158, 110, 127, 101, 143, 89, 117, 132];
IReadOnlyList<FrequencyResult> fits = FrequencyAnalysis.FitAll(annualMaxima);
FrequencyResult best = fits[0];
double r24 = best.ValueFor(25);
Console.WriteLine($"Best fit: {best.Distribution} (D = {best.KolmogorovSmirnovD:F3} < {best.KolmogorovSmirnovCritical:F3}), R24 for 25 years = {r24:F1} mm");

// 2. Synthetic DEM (UTM 48S), terrain derivatives and watershed delineation.
RasterGrid dem = SyntheticTerrain.Generate(new SyntheticTerrainOptions(
    Columns: 150, Rows: 150, CellSize: 20, Seed: 42, OriginX: 700_000, OriginY: 9_300_000, Epsg: 32748));
RasterStatistics stats = dem.Statistics();
Console.WriteLine($"DEM {dem.Columns} x {dem.Rows}, {stats.Min:F1} to {stats.Max:F1} m, mean slope {TerrainAnalysis.Slope(dem).Statistics().Mean:F1} deg");

RasterGrid filled = FlowRouting.FillDepressions(dem);
FlowDirectionGrid directions = FlowRouting.D8(filled);
RasterGrid accumulation = FlowRouting.Accumulation(directions);

// Use the cell with the largest accumulation as the pour point.
int outletIndex = Array.IndexOf(accumulation.Data, accumulation.Data.Max());
Vec2 outlet = accumulation.CellCenter(outletIndex % dem.Columns, outletIndex / dem.Columns);
WatershedResult basin = Watersheds.Delineate(directions, outlet.X, outlet.Y, accumulation);
StreamNetworkResult streams = Watersheds.ExtractStreams(directions, accumulation, thresholdCells: 200);
Console.WriteLine($"Catchment {basin.AreaKm2:F2} km2, longest flow path {basin.LongestFlowPathLength:F0} m, Strahler order {streams.MaxOrder}");
GeoJson.WriteFile(Path.Combine(output, "streams.geojson"), streams.ToFeatures(dem.Epsg));

Vec2 lonLat = CoordinateTransformer.Create(32748, 4326).Transform(basin.Outlet);
Console.WriteLine($"Outlet: {lonLat.X:F5}, {lonLat.Y:F5}; {Geodesic.VincentyInverse(lonLat.X, lonLat.Y, 106.8272, -6.1754).Distance / 1000:F1} km from Monas, Jakarta");

// 3. Design flood: rational method and Nakayasu unit hydrograph.
double tc = TimeOfConcentration.Kirpich(basin.LongestFlowPathLength, Math.Max(basin.LongestFlowPathSlope, 0.001));
double intensity = Idf.Mononobe(r24, tc / 60);
double qRational = RationalMethod.PeakDischarge(runoffCoefficient: 0.45, intensity, basin.AreaKm2);
Console.WriteLine($"tc = {tc:F0} min, I = {intensity:F1} mm/h, rational Q25 = {qRational:F1} m3/s");

double[] hourlyRain = Idf.MononobeHourlyFractions(6).Select(f => f * r24).ToArray();
double[] excess = ScsCurveNumber.ExcessHyetograph(hourlyRain, curveNumber: 78);
UnitHydrograph unit = UnitHydrographs.Nakayasu(basin.AreaKm2, basin.LongestFlowPathLength / 1000, timeStepHours: 1).Normalized();
Hydrograph flood = UnitHydrographs.Convolve(unit, excess, baseflow: 0.5);
Console.WriteLine($"Nakayasu Q25 = {flood.Peak:F1} m3/s at t = {flood.TimeToPeak:F0} h, volume {flood.Volume:F0} m3");

// 4. Channel sizing.
SizingResult channel = ChannelDesign.SizeTrapezoidalChannel(flood.Peak, slope: 0.002, manningN: 0.015, sideSlope: 1.0);
var trapezoid = (TrapezoidalSection)channel.Section;
Console.WriteLine($"Channel: b = {trapezoid.BottomWidth:F2} m, depth {channel.Flow.Depth:F2} m, height {channel.TotalHeight:F2} m, V = {channel.Flow.Velocity:F2} m/s, {channel.Flow.Regime}");

// 5. Two-dimensional flood simulation with rain on the grid.
FloodSimulationResult simulation = FloodModels.LocalInertial(dem.Resample(60), new FloodModelOptions(
    DurationSeconds: 2 * 3600,
    ManningN: 0.05,
    Rainfall: new TimeSeries([0, 3600, 3601], [60, 60, 0])));
Console.WriteLine($"2D flood: {simulation.Steps} steps, flooded area {simulation.FloodedArea(0.1) / 1e4:F1} ha, mass balance error {simulation.MassBalanceError:E1}");

// 6. Detention pond routing (Modified Puls).
ReservoirRating rating = ReservoirRating.FromStageArea(
    elevations: [100, 101, 102, 103, 104], surfaceAreas: [80_000, 86_000, 92_000, 98_000, 104_000],
    spillwayCrest: 102.5, spillwayLength: 12, orificeArea: 3, orificeCentre: 100.75);
RoutingResult routed = ReservoirRouting.ModifiedPuls(rating, flood.Flows, flood.TimeStepHours * 3600, initialElevation: 100);
Console.WriteLine($"Pond: {routed.PeakInflow:F1} -> {routed.PeakOutflow:F1} m3/s ({routed.Attenuation:P0} attenuation), max level {routed.MaxElevation:F2} m");

// 7. Irrigation: FAO-56 reference evapotranspiration.
Et0Result et0 = Evapotranspiration.PenmanMonteith(new DailyWeather(
    DayOfYear: 200, TMin: 23, TMax: 32, LatitudeDegrees: -6.2, ElevationM: 8, WindSpeed: 2, RhMean: 75, SunshineHours: 7));
Console.WriteLine($"ET0 = {et0.Et0:F2} mm/day");

// 8. Figures.
RasterImage.FromGrid(dem.Data, dem.Columns, dem.Rows, ColorMap.Terrain, noData: dem.NoData)
    .ApplyShade(TerrainAnalysis.Hillshade(dem).Data.Select(v => v / 255.0).ToArray())
    .SavePng(Path.Combine(output, "dem.png"));
var chart = new LineChart { Title = "25-year design flood", XAxisLabel = "Time (h)", YAxisLabel = "Discharge (m3/s)", YIncludesZero = true };
chart.AddSeries("Inflow", flood.Times, flood.Flows).AddSeries("Pond outflow", routed.Times.Select(t => t / 3600), routed.Outflow);
chart.Save(Path.Combine(output, "hydrograph.svg"));
Console.WriteLine($"Files written to {output}");
