# OilGas.GIS

Pustaka geospasial untuk aset migas: geodesi WGS84, UTM (termasuk zona Indonesia 46–54 Utara/Selatan), transformasi datum, model fitur berlapis, baca/tulis GeoJSON dan ekspor KML, kueri spasial, chainage pipa (KP), serta utilitas tile peta web untuk peta dasar jalan dan citra satelit. Pustaka ini tidak memiliki dependensi eksternal dan tidak memakai refleksi, sehingga ramah AOT.

## Fitur

- **Geodesi**: `GeoPoint`, jarak Haversine, Vincenty inverse/direct (elipsoid), azimut, titik tujuan, titik tengah dan titik antara, serta format DMS.
- **Proyeksi**: UTM maju/balik (Snyder), zona otomatis atau dipaksakan, kode EPSG, dan faktor skala.
- **Datum**: konversi geodetik ↔ ECEF dan transformasi Helmert 7 parameter. Preset: Batavia, ID74, DGN95, dan ED50 → WGS 84.
- **Model fitur**: geometri `Point`/`LineString`/`Polygon`, `GeoFeature` beserta atribut, dan jenis `FeatureLayer` (Sumur, Pipa, Fasilitas, Wilayah Kerja/Blok) yang dihimpun dalam `GeoProject`.
- **Format**: penulis/pembaca GeoJSON (`Utf8JsonWriter` / `JsonDocument`) dan ekspor KML 2.2 dengan gaya per layer.
- **Operasi spasial**: titik dalam poligon (mendukung lubang), luas geodesik (km², acre), panjang garis, jarak titik ke geometri, kueri buffer, serta indeks spasial grid untuk pencarian k-terdekat dan radius.
- **Chainage pipa**: KP di setiap vertex, titik pada KP mana pun, penanda KP, dan proyeksi titik ke jalur pipa (KP + offset).
- **Tile web**: konversi lat/lon ↔ tile XYZ, piksel, quadkey, batas dan cakupan tile, zoom-to-fit, serta resolusi permukaan. Preset `TileLayer` mencakup OpenStreetMap, Esri World Imagery (satelit), Esri Topo, Esri Ocean, dan OpenTopoMap.
- **Data contoh**: `SampleData.EastKalimantanOffshore()` membangun blok fiktif lepas pantai Kalimantan Timur berisi 10 sumur, platform, terminal darat, flowline, dan pipa ekspor 16 inci.

## Mulai cepat

```csharp
using OilGas.GIS;

var project = SampleData.EastKalimantanOffshore();
var wells = project.Layer(LayerKind.Wells)!;

// Koordinat UTM sebuah sumur
var w = (PointGeometry)wells.Find("MKT-03")!.Geometry;
Console.WriteLine($"{w.Coordinate.ToDms()} → {Utm.FromGeo(w.Coordinate)}");

// Chainage pipa ekspor
var route = new PipelineRoute(SampleData.ExportPipelineRoute);
var kp = route.Project(w.Coordinate);
Console.WriteLine($"Pipa ekspor {route.LengthKm:F1} km; MKT-03 berada di KP {kp.ChainageKm:F2}, offset {kp.OffsetM:F0} m");

// Sumur terdekat dari platform
var index = new GridSpatialIndex(wells.Features);
foreach (var n in index.Nearest(SampleData.PlatformLocation, k: 3))
    Console.WriteLine($"{n.Feature.Name}: {n.DistanceM:F0} m");

// Ekspor dan tile citra satelit
File.WriteAllText("lapangan.geojson", GeoJson.Write(project, indented: true));
File.WriteAllText("lapangan.kml", Kml.Write(project));
string url = TileLayer.EsriWorldImagery.GetUrl(SampleData.PlatformLocation, zoom: 12);
```

## API utama

| Tipe | Anggota | Kegunaan |
|---|---|---|
| `Geodesy` | `Haversine`, `VincentyInverse`, `VincentyDirect`, `Bearing`, `Destination` | Jarak dan azimut |
| `Utm` | `FromGeo`, `ToGeo`, `ZoneFor`, `IndonesianZones` | Proyeksi UTM |
| `HelmertTransform`, `Datum` | `Transform`, `Inverse`, `Presets`, `ToEcef`, `FromEcef` | Transformasi datum |
| `GeoFeature`, `FeatureLayer`, `GeoProject` | `Point`, `Line`, `Polygon`, `Layer`, `GetOrAddLayer` | Model fitur |
| `GeoJson`, `Kml` | `Write`, `Read`, `ReadProject` | Format data |
| `Spatial` | `Contains`, `AreaKm2`, `LengthM`, `DistanceM`, `WithinBuffer` | Operasi spasial |
| `GridSpatialIndex` | `Nearest`, `WithinRadius` | Indeks spasial |
| `PipelineRoute` | `PointAtChainage`, `Project`, `Markers` | Chainage KP |
| `WebTiles`, `TileLayer` | `FromGeo`, `TilesCovering`, `ZoomToFit`, `GetUrl` | Tile peta web |

Patuhi ketentuan penggunaan setiap penyedia tile dan tampilkan teks `Attribution`.

## Referensi

- Vincenty, Survey Review (1975).
- Snyder, *Map Projections — A Working Manual*, USGS PP 1395 (1987).
- IOGP EPSG Guidance Note 7-2.
- RFC 7946 (GeoJSON); OGC KML 2.2; konvensi tile slippy map OpenStreetMap.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
