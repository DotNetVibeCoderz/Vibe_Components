# GIS

[English](../en/gis.md) | Bahasa Indonesia

`CivilEngineering.GIS` mencakup sistem koordinat, geodesi, fitur vektor, raster, analisis terrain, indeks vegetasi, dan point cloud LiDAR.

```bash
dotnet add package CivilEngineering.GIS
```

Blok kode di halaman ini membentuk satu program. [samples/FloodStudy](../../samples/FloodStudy/Program.cs) memakai modul ini dalam alur kerja lengkap.

## Sistem koordinat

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

| EPSG | Sistem |
|---|---|
| 4326 | WGS 84, bujur dan lintang dalam derajat |
| 3857 | Web Mercator |
| 32601–32660, 32701–32760 | WGS 84 / UTM utara dan selatan |
| 23830–23845 | DGN95 / Indonesia TM-3 |

Urutan sumbunya selalu X, Y. Untuk data geografis artinya bujur lebih dulu.

## Fitur dan GeoJSON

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

`FeatureCollection` bekerja seperti data frame kecil: `Filter`, `Select`, `WithColumn`, `SortBy`, `GroupBy`, dan `ToTable` masing-masing mengembalikan objek baru.

## Raster dan terrain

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

`GridInterpolation.Idw` dan `GridInterpolation.Tin` membentuk raster dari titik survei.

## Indeks vegetasi

```csharp
using CivilEngineering.GIS.RemoteSensing;

RasterGrid red = RasterGrid.FromFunction(50, 50, 0, 0, 10, (x, y) => 0.10);
RasterGrid nir = RasterGrid.FromFunction(50, 50, 0, 0, 10, (x, y) => x < 250 ? 0.15 : 0.60);
ClassificationResult cover = SpectralIndices.Classify(SpectralIndices.Ndvi(nir, red), SpectralIndices.DefaultNdviClasses);
foreach (ClassSummary c in cover.Summary.Where(c => c.CellCount > 0))
    Console.WriteLine($"{c.Name}: {c.Area / 1e4:F1} ha");
```

## Point cloud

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

## Metode

| Topik | Metode |
|---|---|
| UTM dan TM-3 | Deret Krüger sampai orde enam (Karney 2011) |
| Jarak dan azimut | Vincenty 1975, dengan cadangan rumus bola untuk titik yang hampir antipodal |
| Kemiringan, aspek, hillshade | Horn 1981, seperti ArcGIS dan GDAL |
| Kelengkungan | Zevenbergen dan Thorne 1987 |
| Kontur | Marching squares |
| Filter tanah | Progressive morphological filter, Zhang dkk. 2003 |
| GeoJSON | RFC 7946 |
| LAS | ASPRS LAS 1.2, format titik 0 sampai 3 |

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `CoordinateReferenceSystem`, `CoordinateTransformer`, `UtmZone` | Proyeksi |
| `Geodesic` | Jarak, azimut, dan luas pada elipsoid |
| `GeoGeometry`, `Feature`, `FeatureCollection`, `GeoJson`, `SpatialOps` | Data vektor |
| `RasterGrid`, `AsciiGrid`, `GridInterpolation` | Data raster |
| `TerrainAnalysis`, `Contours` | Produk terrain |
| `SpectralIndices` | NDVI, NDWI, MNDWI, SAVI, dan klasifikasi |
| `PointCloud`, `LasFile`, `XyzFile`, `PointCloudProcessing` | LiDAR |

## Batasan

- Tidak ada transformasi datum. Semua sistem yang didukung kompatibel dengan WGS 84 pada tingkat meter.
- Berkas raster hanya ESRI ASCII Grid. GeoTIFF tidak didukung, jadi konversikan lebih dulu, misalnya dengan `gdal_translate -of AAIGrid`.
- Berkas LAZ terkompresi dan format titik LAS di atas 3 tidak dapat dibaca.
- `SpatialOps.Buffer` bersifat planar dan tidak menggabungkan tumpang tindih di sudut dalam yang tajam. Belum ada operasi overlay poligon seperti union dan intersection.
- Nilai Z pada GeoJSON diabaikan.
- Raster memuat satu band bertipe `float`, seluruhnya di memori.
