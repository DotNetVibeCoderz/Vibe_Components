# OilGas.Integrations.*

Enam paket penghubung kecil menyambungkan OilGas.Net dengan ekosistem DotNetVibeCoderz. Setiap paket hanya mereferensikan pustaka OilGas yang diperlukan ditambah satu pustaka ekosistem, sehingga aplikasi baru menarik sebuah dependensi ketika benar-benar memakainya.

| Paket | Pustaka ekosistem | Fungsi |
|---|---|---|
| `OilGas.Integrations.GeoPandas` | GeoPandas.Net 0.5 | `GeoProject` / `FeatureLayer` ↔ `GeoDataFrame`, EPSG:4326 dan UTM |
| `OilGas.Integrations.Cesium` | Cesium.Net 1.0 | Scene CesiumJS: sumur, pipa, platform, blok konsesi, dan trajektori sumur di bawah permukaan |
| `OilGas.Integrations.IoTCom` | IoTCom.Net 0.30 (Core, Modbus, MQTT) | Adapter `IScadaDriver` agar `ScadaScanner` dapat membaca perangkat IoTCom |
| `OilGas.Integrations.Gdal` | Gravicode.GDAL.Net 1.0.1 | Raster batimetri/DEM → `SurfaceGrid` / `SurfaceObject` Scene3D; `SurfaceGrid` → GeoTIFF |
| `OilGas.Integrations.Science` | GraviFrame / GraviNum 2.5 | Time series, tabel PVT, petrofisika, dan forecast decline ↔ `DataFrame`; helper `NdArray` |
| `OilGas.Integrations.HuggingFace` | HF.Net GraviTransformers 0.12 | Pencarian dokumen berbasis embedding, didaftarkan sebagai tool copilot `search_engineering_docs` |

## GeoPandas

`GeoPandasBridge` mengonversi fitur OilGas.GIS ke frame GeoPandas.Net dan sebaliknya.

- **Koordinat.** Frame dibuat dalam EPSG:4326 dengan x = bujur dan y = lintang. Isi `targetEpsg` untuk memproyeksikan ulang saat ekspor, atau panggil `ToUtm(frame)` untuk memilih zona UTM (326xx/327xx) yang memuat titik tengah frame.
- **Atribut.** Setiap properti fitur menjadi kolom. `ToGeoDataFrame(GeoProject)` menambahkan kolom `layer` dan `layer_kind`, sehingga `ToGeoProject` dapat menyusun ulang layer-nya.
- **Membaca frame kembali.** Frame dengan CRS lain diproyeksikan dulu ke EPSG:4326. Geometri multi-bagian dipecah menjadi fitur dengan id `id#1`, `id#2`, …
- **Konversi geometri.** `ToNts` / `FromNts` mengonversi geometri tunggal ke dan dari NetTopologySuite.

```csharp
using OilGas.GIS;
using OilGas.Integrations.GeoPandas;

var project = SampleData.EastKalimantanOffshore();
var gdf = GeoPandasBridge.ToGeoDataFrame(project);          // EPSG:4326
var utm = GeoPandasBridge.ToUtm(gdf);                       // EPSG:32750 (UTM 50S)
var lengthsM = utm.GeomLength();                            // panjang/luas/buffer dalam meter
var wellsBuffer = utm.Buffer(500);
GeoProject back = GeoPandasBridge.ToGeoProject(utm, "Copy"); // otomatis kembali ke WGS84
```

## Cesium

`CesiumSceneBuilder` menyusun sebuah `CesiumScene`: daftar `EntityOptions` Cesium.Net ditambah `CameraView` awal yang memandang dari atas.

| Sumber | Entitas Cesium |
|---|---|
| Sumur (titik) | Penanda `Point` dengan label |
| Fasilitas (titik) | Platform `Box`. Tinggi diambil dari `heightM` (bawaan 40 m) dan luas tapak dari `footprintM` (bawaan 60 m). |
| Pipa (garis) | `Polyline` geodesik. Dengan `PipelinesOnSeabed`, garis digambar pada −`waterDepthM`. |
| Blok konsesi (poligon) | `Polygon` transparan dengan garis tepi |
| Stasiun survei | `Polyline` di bawah elipsoid, lihat di bawah |

**Ketinggian trajektori.** Ketinggian setiap stasiun adalah elevasi kepala sumur dikurangi TVD (dalam m), sehingga trajektori berada di bawah elipsoid. Material depth-fail putus-putus membuatnya tetap terlihat menembus globe.

**Menampilkan scene.** Cesium.Net.Blazor dan Cesium.Net.Avalonia sama-sama menyediakan `CesiumController`. Panggil `scene.LoadAsync(controller)` untuk memuat scene; metode ini menunggu event `ready` dari viewer, menambahkan semua entitas, lalu menerbangkan kamera ke scene. Gunakan `scene.CreateViewerOptions()` untuk opsi viewer.

```csharp
using OilGas.Drilling;
using OilGas.GIS;
using OilGas.Integrations.Cesium;

var stations = Survey.Compute([0, 1000, 3000, 6000, 9000], [0, 0, 20, 35, 35], [0, 0, 45, 45, 45]);
var scene = new CesiumSceneBuilder("Lapangan MKT", new CesiumSceneOptions { PlatformHeightM = 55 })
    .AddProject(SampleData.EastKalimantanOffshore())
    .AddWellTrajectory("MKT-01", SampleData.PlatformLocation, stations, surfaceElevationM: 0)
    .Build();
// Di view Cesium.Net Blazor/Avalonia, setelah controller tersedia:
// await scene.LoadAsync(controller);
```

## IoTCom (driver SCADA)

`IoTComModbusDriver` membungkus `IModbusClient` dari IoTCom.Net.

- **Transport.** Klien dapat memakai TCP, framing RTU/ASCII di atas transport IoTCom apa pun, atau transport in-memory.
- **Alamat.** Driver memakai sintaks Modbus OilGas `[unit/]area:offset[:type[:order]]`, misalnya `hr:100:f32` atau `2/ir:0:i32:cdab`.
- **Pembacaan.** `ReadManyAsync` menggabungkan titik yang bersebelahan menjadi pembacaan blok (maksimal 125 register atau 2000 bit per pembacaan).
- **Penulisan.** Penulisan hanya ke coil dan holding register.

`IoTComMqttDriver` membungkus `MqttEndpoint` IoTCom, atau pasangan `ISubscriber`/`IPublisher` apa pun bertipe `ReadOnlyMemory<byte>`.

- **Langganan.** Saat terhubung, driver berlangganan pada sebuah filter topik dan menyimpan payload terakhir untuk setiap topik.
- **Alamat.** `site/w1/whp` membaca payload berupa angka atau boolean biasa. `site/w1/telemetry#flow.oil` membaca path properti dari payload JSON.
- **Kualitas nilai.** Pembacaan berkualitas Bad sampai ada pesan masuk. Nilai yang lebih tua dari `StaleAfter` dikembalikan sebagai Uncertain.
- **Subscriber** diberi notifikasi setiap kali pesan masuk.
- **Penulisan** mem-publish nilai sebagai teks, atau `{"field": value}` untuk alamat `topic#field`.

```csharp
using OilGas.Integrations.IoTCom;
using OilGas.SCADA;

var db = new TagDatabase();
db.Add(new Tag("WHP", "hr:100:f32", "PLC1", TagDataType.Float32, "psi"));
db.Add(new Tag("FLOW", "field/w1/telemetry#flow.oil", "MQTT", TagDataType.Float64, "bopd"));

await using var scanner = new ScadaScanner(db)
    .AddDriver(IoTComModbusDriver.CreateTcp("PLC1", "192.168.1.20", 502, unitId: 1))
    .AddDriver(IoTComMqttDriver.Create("MQTT", "broker.local", 1883, subscriptionFilter: "field/#"));
// Hubungkan setiap driver lalu mulai polling: await driver.ConnectAsync(); scanner.Start();
```

## GDAL (raster)

`GdalRasterIO` membaca format raster apa pun yang didukung GDAL (GeoTIFF, NetCDF, ESRI ASCII, …) menjadi `SurfaceGrid`. `ReadRaster` juga mengembalikan CRS (WKT dan kode EPSG) serta nilai no-data.

**Pemetaan grid.**
- Pusat piksel menjadi node grid. Sumbu Y grid bertambah ke arah utara.
- Piksel no-data dibaca sebagai NaN.
- `RasterReadOptions` menyediakan `Scale` dan `Offset` (gunakan `Scale = -1` untuk mengubah elevasi menjadi kedalaman) serta `MaxSize` untuk memperkecil DEM berukuran besar.

**Penulisan.** `WriteGeoTiff` menulis GeoTIFF satu band dengan kompresi DEFLATE, lengkap dengan georeferensi dan nilai no-data.

**Permukaan 3D.** `ToSceneSurface` dan `ReadSceneSurface` menghasilkan `SurfaceObject` Scene3D untuk viewer Gallery.

**Jika native tidak tersedia.** Gravicode.GDAL.Net menyertakan biner native GDAL 3.13 untuk Windows, Linux, dan macOS. Jika biner tidak dapat dimuat, `IsAvailable` bernilai false, `UnavailableReason` menjelaskan penyebabnya, dan setiap pemanggilan I/O melempar `GdalUnavailableException`.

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

`ScienceFrames` mengonversi data OilGas ke dan dari `DataFrame` GraviFrame. Nama kolom berformat snake_case yang stabil, sehingga frame dapat disimpan dan dimuat ulang dengan IO CSV, Excel, dan Arrow milik GraviFrame.

| Data | Frame |
|---|---|
| `TimeSeries` | `time` ditambah satu kolom bernama sesuai series. Beberapa series membentuk frame lebar pada gabungan timestamp, dengan NaN jika suatu series tidak punya sampel. |
| `PvtRow[]` | 17 kolom dengan urutan `PvtColumns` |
| `PetrophysicalResult` | `depth, vsh, phit, phie, sw, perm_md, bvw`, ditambah `lithology` (teks) serta `net_reservoir`, `net_pay` (boolean). Dapat dikonversi kembali menjadi `PetrophysicalCurves`. |
| `ForecastPeriod[]` | Kolom-kolom `ForecastColumns` |
| `IDeclineModel` | `DeclineCurve` mengambil sampel `time_days, rate, cumulative`. `FitArps(frame)` mencocokkan model kembali. |

`NumBridge` membuat `NdArray` GraviNum dari time series (nilai atau selisih hari), matriks PVT, kolom frame, dan grid row-major. Helper ini juga mengonversi array kembali menjadi `TimeSeries`.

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

## Hugging Face (RAG dokumen)

`DocumentIndex` memecah markdown menjadi potongan berdasarkan heading, dengan jendela maksimal `MaxChunkChars` karakter. Setiap potongan di-embed dengan sebuah `ITextEmbedder`, lalu dicari dengan cosine similarity. Tersedia dua embedder:

- `GraviTransformersEmbedder` memakai encoder HF.Net GraviTransformers.
  - `Load(repoId)` mengunduh model dari Hub lalu menyimpannya di cache; bawaannya `sentence-transformers/all-MiniLM-L6-v2`.
  - `Open(directory)` memuat snapshot lokal dan dapat bekerja offline.
- `HashingEmbedder` adalah cadangan leksikal tanpa dependensi, berguna saat offline dan untuk pengujian.

`EngineeringDocsTool.Register` menambahkan tool `search_engineering_docs` ke `ToolRegistry` OilGas.AI. Argumennya `{"query", "top_k"}` dan hasilnya berupa JSON berisi potongan teks beserta file sumber dan heading-nya. `RegisterDocs` mengindeks seluruh folder dokumentasi; `FindDocsDirectory` mencari folder `docs/en`.

```csharp
using OilGas.AI.Llm;
using OilGas.Integrations.HuggingFace;

var registry = new ToolRegistry();
var docs = EngineeringDocsTool.FindDocsDirectory() ?? "docs/en";
ITextEmbedder embedder = new HashingEmbedder();      // atau GraviTransformersEmbedder.Load()
var index = EngineeringDocsTool.RegisterDocs(registry, docs, embedder);
string json = registry.Invoke("search_engineering_docs", """{"query":"capture OOIP before Run","top_k":3}""");
```

## Catatan

- **AOT.** Kode penghubung tidak memakai reflection; JSON yang ditanganinya memakai `Utf8JsonWriter` dan konteks hasil source generator. Kompatibilitas AOT sebuah paket tetap bergantung pada pustaka ekosistem di bawahnya.
- **Pengujian.** `tests/OilGas.Integrations.Tests` berjalan sepenuhnya offline:
  - Modbus memakai server IoTCom in-memory.
  - MQTT memakai bus tiruan di dalam proses.
  - Cesium memakai transport perekam.
  - RAG memakai hashing embedder dan embedder tiruan kecil.
  - Tes GDAL dilewati jika biner native tidak tersedia.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
