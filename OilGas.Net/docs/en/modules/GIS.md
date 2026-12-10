# OilGas.GIS

Geospatial toolkit for oil and gas assets: geodesy on WGS84, UTM (including Indonesian zones 46–54 N/S), datum shifts, a feature model with typed layers, GeoJSON and KML I/O, spatial queries, pipeline chainage (KP), and web map tile helpers for street and satellite basemaps. It has no external dependencies and does not use reflection, so it is AOT friendly.

## Features

- **Geodesy**: `GeoPoint`, Haversine distance, Vincenty inverse/direct (ellipsoidal), bearings, destination point, midpoint and intermediate points, and DMS formatting.
- **Projections**: UTM forward/inverse (Snyder), automatic or forced zone, EPSG codes and scale factor.
- **Datums**: geodetic ↔ ECEF conversion and 7-parameter Helmert transforms. Presets: Batavia, ID74, DGN95 and ED50 → WGS 84.
- **Feature model**: `Point`/`LineString`/`Polygon` geometries, `GeoFeature` with properties, and `FeatureLayer` kinds (Wells, Pipelines, Facilities, Leases) grouped in a `GeoProject`.
- **Formats**: GeoJSON writer/reader (`Utf8JsonWriter` / `JsonDocument`) and KML 2.2 export with per-layer styles.
- **Spatial operations**: point-in-polygon (with holes), geodesic area (km², acres), line length, point-to-geometry distance, buffer queries, and a grid spatial index for nearest-k and radius search.
- **Pipeline chainage**: KP at vertices, point at any KP, KP markers, and projection of points onto the route (KP + offset).
- **Web tiles**: lat/lon ↔ XYZ tiles, pixels, quadkeys, tile bounds and covering, zoom-to-fit, ground resolution. `TileLayer` presets cover OpenStreetMap, Esri World Imagery (satellite), Esri Topo, Esri Ocean and OpenTopoMap.
- **Sample data**: `SampleData.EastKalimantanOffshore()` builds a fictional offshore East Kalimantan block with 10 wells, a platform, an onshore terminal, flowlines and a 16-inch export pipeline.

## Quick start

```csharp
using OilGas.GIS;

var project = SampleData.EastKalimantanOffshore();
var wells = project.Layer(LayerKind.Wells)!;

// UTM of a well
var w = (PointGeometry)wells.Find("MKT-03")!.Geometry;
Console.WriteLine($"{w.Coordinate.ToDms()} → {Utm.FromGeo(w.Coordinate)}");

// Pipeline chainage
var route = new PipelineRoute(SampleData.ExportPipelineRoute);
var kp = route.Project(w.Coordinate);
Console.WriteLine($"Export line {route.LengthKm:F1} km; MKT-03 is at KP {kp.ChainageKm:F2}, offset {kp.OffsetM:F0} m");

// Nearest wells to the platform
var index = new GridSpatialIndex(wells.Features);
foreach (var n in index.Nearest(SampleData.PlatformLocation, k: 3))
    Console.WriteLine($"{n.Feature.Name}: {n.DistanceM:F0} m");

// Export and satellite basemap tile
File.WriteAllText("field.geojson", GeoJson.Write(project, indented: true));
File.WriteAllText("field.kml", Kml.Write(project));
string url = TileLayer.EsriWorldImagery.GetUrl(SampleData.PlatformLocation, zoom: 12);
```

## Key API

| Type | Members | Purpose |
|---|---|---|
| `Geodesy` | `Haversine`, `VincentyInverse`, `VincentyDistance`, `VincentyDirect`, `Bearing`, `Destination`, `Midpoint` | Distances and bearings |
| `Utm` | `FromGeo`, `ToGeo`, `ZoneFor`, `CentralMeridian`, `ScaleFactor`, `IndonesianZones` | UTM projection (`UtmCoordinate`) |
| `HelmertTransform`, `Datum` | `Transform`, `Apply`, `Inverse`, `Presets`, `ToEcef`, `FromEcef` | Datum shifts |
| `GeoFeature`, `FeatureLayer`, `GeoProject` | `Point`, `Line`, `Polygon`, `Layer`, `GetOrAddLayer`, `Bounds` | Feature model |
| `GeoJson`, `Kml` | `Write`, `Read`, `ReadProject` | Formats |
| `Spatial` | `Contains`, `AreaKm2`, `AreaAcres`, `LengthM`, `DistanceM`, `IsWithinDistance`, `WithinBuffer` | Spatial operations |
| `GridSpatialIndex` | `Insert`, `Nearest`, `WithinRadius` | Spatial index |
| `PipelineRoute` | `PointAtChainage`, `Project`, `Markers`, `LengthKm` | KP chainage |
| `WebTiles`, `TileLayer` | `FromGeo`, `Bounds`, `TilesCovering`, `ZoomToFit`, `GetUrl` | Web map tiles |

Respect each tile provider's terms of use and display the `Attribution` text.

## References

- Vincenty, "Direct and Inverse Solutions of Geodesics on the Ellipsoid", Survey Review (1975).
- Snyder, *Map Projections — A Working Manual*, USGS PP 1395 (1987).
- IOGP EPSG Guidance Note 7-2 (Helmert / position vector transformation).
- RFC 7946 (GeoJSON); OGC KML 2.2; OpenStreetMap slippy map tile names.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
