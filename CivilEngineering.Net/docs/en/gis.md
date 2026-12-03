# GIS

English | [Bahasa Indonesia](../id/gis.md)

`CivilEngineering.GIS` covers coordinate systems, geodesy, vector features, rasters, terrain analysis, vegetation indices and LiDAR point clouds.

```bash
dotnet add package CivilEngineering.GIS
```

The code blocks on this page form one program. [samples/FloodStudy](../../samples/FloodStudy/Program.cs) uses the module in a full workflow.

## Coordinate systems

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Crs;
using CivilEngineering.GIS.Geodesy;

var toUtm = CoordinateTransformer.Create(4326, 32748);        // WGS 84 to UTM 48S
Vec2 monas = toUtm.Transform(new Vec2(106.8272, -6.1754));    // longitude, latitude
Console.WriteLine($"E {monas.X:F2}, N {monas.Y:F2}");

double distance = Geodesic.VincentyInverse(106.8272, -6.1754, 107.6191, -6.9175).Distance;
Console.WriteLine($"Jakarta to Bandung: {distance / 1000:F1} km");
```

| EPSG | System |
|---|---|
| 4326 | WGS 84, longitude and latitude in degrees |
| 3857 | Web Mercator |
| 32601–32660, 32701–32760 | WGS 84 / UTM north and south |
| 23830–23845 | DGN95 / Indonesia TM-3 |

The axis order is always X, Y. For geographic data that means longitude first.

## Features and GeoJSON

```csharp
using CivilEngineering.GIS.Features;

FeatureCollection parcels = GeoJson.Read("""
{ "type": "FeatureCollection", "features": [
  { "type": "Feature", "properties": { "use": "housing" },
    "geometry": { "type": "Polygon", "coordinates": [[[106.80,-6.20],[106.81,-6.20],[106.81,-6.19],[106.80,-6.19],[106.80,-6.20]]] } },
  { "type": "Feature", "properties": { "use": "park" },
    "geometry": { "type": "Polygon", "coordinates": [[[106.81,-6.20],[106.82,-6.20],[106.82,-6.19],[106.81,-6.19],[106.81,-6.20]]] } }
] }
""");

FeatureCollection projected = parcels.Transform(toUtm).WithMeasures();
AttributeTable byUse = projected.GroupBy("use").Aggregate(new Aggregation("area", AggregateFunction.Sum, "total_m2"));
Console.WriteLine(byUse.ToCsv());
```

`FeatureCollection` works like a small data frame: `Filter`, `Select`, `WithColumn`, `SortBy`, `GroupBy` and `ToTable` each return a new object.

## Rasters and terrain

```csharp
using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;

RasterGrid dem = SyntheticTerrain.Generate(columns: 200, rows: 200, cellSize: 10);
RasterGrid slope = TerrainAnalysis.Slope(dem);
RasterGrid hillshade = TerrainAnalysis.Hillshade(dem, azimuth: 315, altitude: 45);
Console.WriteLine($"Mean slope {slope.Statistics().Mean:F1} degrees, shade {hillshade.Statistics().Mean:F0}");

IReadOnlyList<ContourLine> contours = Contours.Generate(dem, interval: 5);
GeoJson.WriteFile("contours.geojson", Contours.ToFeatures(contours));

CutFillResult earth = TerrainAnalysis.CutFill(dem, designElevation: 130);
Console.WriteLine($"Cut {earth.CutVolume:E2} m3, fill {earth.FillVolume:E2} m3");

AsciiGrid.WriteFile("dem.asc", dem);
RasterGrid same = AsciiGrid.ReadFile("dem.asc");
Console.WriteLine(same.SameGeometry(dem));
```

`GridInterpolation.Idw` and `GridInterpolation.Tin` build a raster from survey points.

## Vegetation index

```csharp
using CivilEngineering.GIS.RemoteSensing;

RasterGrid red = RasterGrid.FromFunction(50, 50, 0, 0, 10, (x, y) => 0.10);
RasterGrid nir = RasterGrid.FromFunction(50, 50, 0, 0, 10, (x, y) => x < 250 ? 0.15 : 0.60);
ClassificationResult cover = SpectralIndices.Classify(SpectralIndices.Ndvi(nir, red), SpectralIndices.DefaultNdviClasses);
foreach (ClassSummary c in cover.Summary.Where(c => c.CellCount > 0))
    Console.WriteLine($"{c.Name}: {c.Area / 1e4:F1} ha");
```

## Point clouds

```csharp
using CivilEngineering.GIS.PointClouds;

// Flat ground with a 5 m high block in the middle.
var points = new List<Vec3>();
for (double px = 0; px < 60; px += 0.5)
    for (double py = 0; py < 60; py += 0.5)
        points.Add(new Vec3(px, py, px is > 25 and < 35 && py is > 25 and < 35 ? 5 : 0));

LasFile.Write("site.las", new PointCloud([.. points]));
PointCloud cloud = PointCloudProcessing.ClassifyGroundPmf(LasFile.Read("site.las"));
RasterGrid heights = PointCloudProcessing.HeightAboveGround(cloud, cellSize: 1);
Console.WriteLine($"Tallest object: {heights.Statistics().Max:F1} m");
```

## Methods

| Topic | Method |
|---|---|
| UTM and TM-3 | Krüger series to sixth order (Karney 2011) |
| Distance and azimuth | Vincenty 1975, with a spherical fallback for nearly antipodal points |
| Slope, aspect, hillshade | Horn 1981, as in ArcGIS and GDAL |
| Curvature | Zevenbergen and Thorne 1987 |
| Contours | Marching squares |
| Ground filter | Progressive morphological filter, Zhang et al. 2003 |
| GeoJSON | RFC 7946 |
| LAS | ASPRS LAS 1.2, point formats 0 to 3 |

## Main types

| Type | Use |
|---|---|
| `CoordinateReferenceSystem`, `CoordinateTransformer`, `UtmZone` | Projections |
| `Geodesic` | Distances, azimuths and areas on the ellipsoid |
| `GeoGeometry`, `Feature`, `FeatureCollection`, `GeoJson`, `SpatialOps` | Vector data |
| `RasterGrid`, `AsciiGrid`, `GridInterpolation` | Raster data |
| `TerrainAnalysis`, `Contours` | Terrain products |
| `SpectralIndices` | NDVI, NDWI, MNDWI, SAVI and classification |
| `PointCloud`, `LasFile`, `XyzFile`, `PointCloudProcessing` | LiDAR |

## Limitations

- No datum transformations. All supported systems are compatible with WGS 84 at the metre level.
- Raster files are ESRI ASCII Grid only. GeoTIFF is not supported, so convert it first, for example with `gdal_translate -of AAIGrid`.
- Compressed LAZ files and LAS point formats above 3 are not read.
- `SpatialOps.Buffer` is planar and does not merge self-overlaps at sharp inner corners. There are no polygon overlay operations such as union and intersection.
- Z values in GeoJSON are ignored.
- Rasters hold one band of `float` cells, entirely in memory.
