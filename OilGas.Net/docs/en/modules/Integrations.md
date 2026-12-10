# OilGas.Integrations.*

Six small bridge packages connect OilGas.Net to the DotNetVibeCoderz ecosystem. Each one references only the OilGas libraries it needs plus one ecosystem library, so an application pulls in a dependency only when it uses it.

| Package | Ecosystem library | What it does |
|---|---|---|
| `OilGas.Integrations.GeoPandas` | GeoPandas.Net 0.5 | `GeoProject` / `FeatureLayer` ↔ `GeoDataFrame`, EPSG:4326 and UTM |
| `OilGas.Integrations.Cesium` | Cesium.Net 1.0 | CesiumJS scenes: wells, pipelines, platforms, leases and subsurface well trajectories |
| `OilGas.Integrations.IoTCom` | IoTCom.Net 0.30 (Core, Modbus, MQTT) | `IScadaDriver` adapters so `ScadaScanner` can poll IoTCom devices |
| `OilGas.Integrations.Gdal` | Gravicode.GDAL.Net 1.0.1 | Bathymetry/DEM rasters → `SurfaceGrid` / Scene3D `SurfaceObject`; `SurfaceGrid` → GeoTIFF |
| `OilGas.Integrations.Science` | GraviFrame / GraviNum 2.5 | Time series, PVT tables, petrophysics and decline forecasts ↔ `DataFrame`; `NdArray` helpers |
| `OilGas.Integrations.HuggingFace` | HF.Net GraviTransformers 0.12 | Embedding-based document search, registered as the `search_engineering_docs` copilot tool |

## GeoPandas

`GeoPandasBridge` converts OilGas.GIS features to GeoPandas.Net frames and back.

- **Coordinates.** Frames are created in EPSG:4326 with x = longitude and y = latitude. Pass `targetEpsg` to reproject on the way out, or call `ToUtm(frame)` to pick the UTM zone (326xx/327xx) that contains the frame's centre.
- **Attributes.** Every feature property becomes a column. `ToGeoDataFrame(GeoProject)` adds `layer` and `layer_kind` columns, so `ToGeoProject` can rebuild the layers.
- **Reading frames back.** A frame in another CRS is reprojected to EPSG:4326 first. Multi-part geometries are exploded into features with ids `id#1`, `id#2`, …
- **Geometry conversion.** `ToNts` / `FromNts` convert single geometries to and from NetTopologySuite.

```csharp
using OilGas.GIS;
using OilGas.Integrations.GeoPandas;

var project = SampleData.EastKalimantanOffshore();
var gdf = GeoPandasBridge.ToGeoDataFrame(project);          // EPSG:4326
var utm = GeoPandasBridge.ToUtm(gdf);                       // EPSG:32750 (UTM 50S)
var lengthsM = utm.GeomLength();                            // metric lengths/areas/buffers
var wellsBuffer = utm.Buffer(500);
GeoProject back = GeoPandasBridge.ToGeoProject(utm, "Copy"); // reprojected to WGS84 automatically
```

## Cesium

`CesiumSceneBuilder` builds a `CesiumScene`: a list of Cesium.Net `EntityOptions` plus an initial top-down `CameraView`.

| Source | Cesium entity |
|---|---|
| Wells (points) | `Point` marker with a label |
| Facilities (points) | `Box` platform. Height comes from `heightM` (default 40 m) and footprint from `footprintM` (default 60 m). |
| Pipelines (lines) | Geodesic `Polyline`. With `PipelinesOnSeabed`, a line is drawn at −`waterDepthM`. |
| Leases (polygons) | Translucent `Polygon` with an outline |
| Survey stations | `Polyline` below the ellipsoid, see below |

**Trajectory heights.** Each station's height is the wellhead elevation minus TVD (in m), so the trajectory sits below the ellipsoid. A dashed depth-fail material keeps it visible through the globe.

**Displaying the scene.** Cesium.Net.Blazor and Cesium.Net.Avalonia both expose a `CesiumController`. Call `scene.LoadAsync(controller)` to load the scene; it waits for the viewer's `ready` event, adds every entity and flies to the scene. Use `scene.CreateViewerOptions()` for the viewer options.

```csharp
using OilGas.Drilling;
using OilGas.GIS;
using OilGas.Integrations.Cesium;

var stations = Survey.Compute([0, 1000, 3000, 6000, 9000], [0, 0, 20, 35, 35], [0, 0, 45, 45, 45]);
var scene = new CesiumSceneBuilder("MKT field", new CesiumSceneOptions { PlatformHeightM = 55 })
    .AddProject(SampleData.EastKalimantanOffshore())
    .AddWellTrajectory("MKT-01", SampleData.PlatformLocation, stations, surfaceElevationM: 0)
    .Build();
// In a Blazor/Avalonia Cesium.Net view, once its controller is available:
// await scene.LoadAsync(controller);
```

## IoTCom (SCADA drivers)

`IoTComModbusDriver` wraps an IoTCom.Net `IModbusClient`.

- **Transports.** The client can use TCP, RTU/ASCII framing over any IoTCom transport, or an in-memory transport.
- **Addresses.** It uses the OilGas Modbus syntax `[unit/]area:offset[:type[:order]]`, for example `hr:100:f32` or `2/ir:0:i32:cdab`.
- **Reads.** `ReadManyAsync` merges contiguous points into block reads (up to 125 registers or 2000 bits per read).
- **Writes.** Writes go to coils and holding registers only.

`IoTComMqttDriver` wraps an IoTCom `MqttEndpoint`, or any `ISubscriber`/`IPublisher` pair of `ReadOnlyMemory<byte>`.

- **Subscription.** On connect it subscribes to a topic filter and caches the latest payload for each topic.
- **Addresses.** `site/w1/whp` reads a plain number or boolean payload. `site/w1/telemetry#flow.oil` reads a property path from a JSON payload.
- **Value quality.** Reads return quality Bad until a message arrives. Values older than `StaleAfter` are returned as Uncertain.
- **Subscribers** are notified when a message arrives.
- **Writes** publish the value as text, or as `{"field": value}` for `topic#field` addresses.

```csharp
using OilGas.Integrations.IoTCom;
using OilGas.SCADA;

var db = new TagDatabase();
db.Add(new Tag("WHP", "hr:100:f32", "PLC1", TagDataType.Float32, "psi"));
db.Add(new Tag("FLOW", "field/w1/telemetry#flow.oil", "MQTT", TagDataType.Float64, "bopd"));

await using var scanner = new ScadaScanner(db)
    .AddDriver(IoTComModbusDriver.CreateTcp("PLC1", "192.168.1.20", 502, unitId: 1))
    .AddDriver(IoTComMqttDriver.Create("MQTT", "broker.local", 1883, subscriptionFilter: "field/#"));
// Connect each driver and start polling: await driver.ConnectAsync(); scanner.Start();
```

## GDAL (rasters)

`GdalRasterIO` reads any raster format that GDAL supports (GeoTIFF, NetCDF, ESRI ASCII, …) into a `SurfaceGrid`. `ReadRaster` also returns the CRS (WKT and EPSG code) and the no-data value.

**Grid mapping.**
- Pixel centres become grid nodes. The grid's Y axis increases northwards.
- No-data pixels are read as NaN.
- `RasterReadOptions` provides `Scale` and `Offset` (use `Scale = -1` to turn elevation into depth) and `MaxSize` to downsample large DEMs.

**Writing.** `WriteGeoTiff` writes a DEFLATE-compressed single-band GeoTIFF with its georeference and no-data value.

**3D surfaces.** `ToSceneSurface` and `ReadSceneSurface` produce a Scene3D `SurfaceObject` for the Gallery viewers.

**Missing natives.** Gravicode.GDAL.Net ships GDAL 3.13 native binaries for Windows, Linux and macOS. If they cannot load, `IsAvailable` is false, `UnavailableReason` explains why, and every I/O call throws `GdalUnavailableException`.

```csharp
using OilGas.Geology;
using OilGas.Integrations.Gdal;
using OilGas.Visualization;

if (GdalRasterIO.IsAvailable)
{
    var grid = new SurfaceGrid(50, 40, 500_000, 9_890_000, 25, 25, name: "seabed");
    for (int k = 0; k < grid.Values.Length; k++) grid.Values[k] = -60 - k % 50 * 0.2;
    GdalRasterIO.WriteGeoTiff(grid, "seabed.tif", epsg: 32750);

    var depth = GdalRasterIO.ReadSurface("seabed.tif", new RasterReadOptions { Scale = -1 });
    var scene = new Scene3D().Add(GdalRasterIO.ReadSceneSurface("seabed.tif"));
}
```

## Science (GraviFrame / GraviNum)

`ScienceFrames` converts OilGas data to and from GraviFrame `DataFrame`s. Column names are stable snake_case, so frames can be saved and reloaded with GraviFrame's CSV, Excel and Arrow I/O.

| Data | Frame |
|---|---|
| `TimeSeries` | `time` plus one column named after the series. Several series form a wide frame on the union of timestamps, with NaN where a series has no sample. |
| `PvtRow[]` | 17 columns in `PvtColumns` order |
| `PetrophysicalResult` | `depth, vsh, phit, phie, sw, perm_md, bvw`, plus `lithology` (text) and `net_reservoir`, `net_pay` (boolean). It converts back to `PetrophysicalCurves`. |
| `ForecastPeriod[]` | The columns in `ForecastColumns` |
| `IDeclineModel` | `DeclineCurve` samples `time_days, rate, cumulative`. `FitArps(frame)` fits a model back. |

`NumBridge` creates GraviNum `NdArray`s from time series (values or elapsed days), PVT matrices, frame columns and row-major grids. It also converts arrays back to a `TimeSeries`.

```csharp
using OilGas.Integrations.Science;
using OilGas.Production;
using OilGas.Thermo;

var pvt = new BlackOilFluid(35, 0.75, 600, 200).Table(500, 4000, 15);
var pvtFrame = ScienceFrames.ToDataFrame(pvt);
pvtFrame.WriteCsv("pvt.csv");

var model = ArpsDecline.Hyperbolic(1000, 0.002, 0.8);
var forecast = ScienceFrames.ToDataFrame(ProductionForecast.Generate(model, 60));
var fit = ScienceFrames.FitArps(ScienceFrames.DeclineCurve(model, [0, 30, 60, 90, 180, 365]));
var matrix = NumBridge.ToMatrix(pvt);   // NdArray [15, 17]
```

## Hugging Face (document RAG)

`DocumentIndex` splits markdown into chunks by heading, with a window of at most `MaxChunkChars` characters. It embeds each chunk with an `ITextEmbedder` and searches by cosine similarity. Two embedders are available:

- `GraviTransformersEmbedder` uses an HF.Net GraviTransformers encoder.
  - `Load(repoId)` downloads the model from the Hub and caches it; the default is `sentence-transformers/all-MiniLM-L6-v2`.
  - `Open(directory)` loads a local snapshot and works offline.
- `HashingEmbedder` is a dependency-free lexical fallback, useful offline and in tests.

`EngineeringDocsTool.Register` adds the `search_engineering_docs` tool to an OilGas.AI `ToolRegistry`. Its arguments are `{"query", "top_k"}` and it returns JSON passages with their source file and heading. `RegisterDocs` indexes a whole docs folder; `FindDocsDirectory` locates `docs/en`.

```csharp
using OilGas.AI.Llm;
using OilGas.Integrations.HuggingFace;

var registry = new ToolRegistry();
var docs = EngineeringDocsTool.FindDocsDirectory() ?? "docs/en";
ITextEmbedder embedder = new HashingEmbedder();      // or GraviTransformersEmbedder.Load()
var index = EngineeringDocsTool.RegisterDocs(registry, docs, embedder);
string json = registry.Invoke("search_engineering_docs", """{"query":"capture OOIP before Run","top_k":3}""");
```

## Notes

- **AOT.** The bridge code avoids reflection; the JSON it handles uses `Utf8JsonWriter` and a source-generated context. Whether a package is AOT-compatible also depends on the ecosystem library underneath it.
- **Tests.** `tests/OilGas.Integrations.Tests` runs offline:
  - Modbus uses an in-memory IoTCom server.
  - MQTT uses an in-process fake bus.
  - Cesium uses a recording transport.
  - RAG uses the hashing embedder and a tiny fake embedder.
  - GDAL tests are skipped when the natives are missing.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
