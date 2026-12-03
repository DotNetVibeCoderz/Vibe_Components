# Integrasi

[English](../en/integrations.md) | Bahasa Indonesia

Pustaka inti tidak memiliki dependensi NuGet. Paket `CivilEngineering.Integrations.*` menghubungkannya ke ekosistem lain. Setiap paket adalah adaptor tipis yang hanya Anda tambahkan ketika membutuhkan ekosistem tersebut.

| Paket | Terhubung ke | Bergantung pada | AOT |
|---|---|---|---|
| `CivilEngineering.Integrations.NetTopologySuite` | Geometri dan overlay NetTopologySuite (JTS) | NetTopologySuite 2.6.0, NetTopologySuite.Features 2.2.0 | tidak |
| `CivilEngineering.Integrations.SemanticKernel` | Microsoft.Extensions.AI dan Semantic Kernel | Microsoft.Extensions.AI 10.11.1, Microsoft.SemanticKernel.Core 1.82.0 | tidak |
| `CivilEngineering.Integrations.Mqtt` | Broker MQTT 3.1.1 / 5 apa pun melalui MQTTnet | MQTTnet 5.2.0 | ya |
| `CivilEngineering.Integrations.Data` | SQLite, PostgreSQL/PostGIS, DuckDB | Microsoft.Data.Sqlite 10.0.15, Npgsql 10.0.4, DuckDB.NET.Data.Full 1.5.6.1 | tidak |
| `CivilEngineering.Integrations.Azure` | Azure Digital Twins, Azure Event Hubs | Azure.DigitalTwins.Core 1.6.0, Azure.Messaging.EventHubs 5.12.2 | tidak |
| `CivilEngineering.Integrations.GeoPandas` | `GeoDataFrame` GeoPandas.Net | GeoPandas.Net.Core 0.5.0 | tidak |

Setiap blok kode di bawah adalah program lengkap (top-level statements) untuk proyek konsol yang mereferensikan paketnya.

## NetTopologySuite

```bash
dotnet add package CivilEngineering.Integrations.NetTopologySuite
```

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;
using CivilEngineering.Integrations.NetTopologySuite;

var lot = new GeoPolygon([new Vec2(0, 0), new Vec2(10, 0), new Vec2(10, 10), new Vec2(0, 10)]);
var easement = new GeoPolygon([new Vec2(5, 5), new Vec2(15, 5), new Vec2(15, 15), new Vec2(5, 15)]);

Console.WriteLine(lot.Union(easement).Area);           // 175
Console.WriteLine(lot.Intersection(easement).Area);    // 25
Console.WriteLine(lot.Difference(easement).Area);      // 75
Console.WriteLine(lot.Buffer(-1).Area);                // 64: sempadan 1 m

var bowTie = new GeoPolygon([new Vec2(0, 0), new Vec2(2, 2), new Vec2(2, 0), new Vec2(0, 2)]);
Console.WriteLine($"{bowTie.IsValid()}: {bowTie.ValidationError()}");
Console.WriteLine(bowTie.MakeValid().Area);            // 2: dipecah menjadi dua segitiga

// Konversi tanpa kehilangan data dua arah; kode EPSG menjadi SRID.
NetTopologySuite.Geometries.Geometry nts = lot.ToNts(NtsConverter.CreateFactory(32748));
GeoGeometry back = nts.ToGeo();

var parcels = new FeatureCollection(32748);
parcels.Add(lot, new Dictionary<string, object?> { ["zone"] = "R1" }, "lot-1");
parcels.Add(easement, new Dictionary<string, object?> { ["zone"] = "R1" }, "lot-2");
NetTopologySuite.Features.FeatureCollection ntsFeatures = parcels.ToNts();
FeatureCollection dissolved = parcels.Dissolve("zone");
Console.WriteLine($"{back.Type}, {ntsFeatures.Count} NTS features, dissolved area {dissolved[0].Geometry!.Area}");
```

- Konverter: `ToNts()` / `ToGeo()` untuk setiap jenis geometri (titik, garis, poligon berlubang, multi-geometri, koleksi) serta untuk fitur dan koleksi fitur. Id fitur dibawa pada atribut `_NetTopologySuite_id`, yang juga merupakan nama properti id bawaan NetTopologySuite.IO.GeoJSON4STJ.
- Operasi pada `GeoGeometry`: `Union`, `UnionAll` (bertingkat), `Intersection`, `Difference`, `SymmetricDifference`, `Buffer` (ujung bulat, rata, atau persegi; bagian yang bertumpuk digabung), `IsValid`, `ValidationError`, `MakeValid` (`GeometryFixer` NTS), `Simplify` (menjaga topologi atau Douglas–Peucker), `ConvexHull`, `Intersects`, `DistanceTo`. `FeatureCollection.Dissolve(kolom)` menggabungkan geometri per atribut.
- Jarak memakai satuan koordinat. Proyeksikan data lon/lat ke meter (misalnya TM-3 atau UTM) sebelum membuat buffer.
- Nilai Z dan M dari NTS dibuang karena geometri GIS bersifat 2D. Titik, garis, dan poligon kosong menjadi koleksi kosong.

## Semantic Kernel dan Microsoft.Extensions.AI

```bash
dotnet add package CivilEngineering.Integrations.SemanticKernel
```

```csharp
using CivilEngineering.Agents;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;
using CivilEngineering.Integrations.SemanticKernel;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;

// Penyedia kita (Claude, kompatibel OpenAI, Azure OpenAI, Gemini, Ollama) dari variabel lingkungan, lihat ai-agents.md.
if (!LlmClientFactory.TryFromEnvironment(out ILlmClient? llm)) return;

// 1. Klien kita di dalam Microsoft.Extensions.AI; pemanggilan fungsi MEAI menjalankan tool kita.
using IChatClient chat = new ChatClientBuilder(llm.AsChatClient()).UseFunctionInvocation().Build();
var tools = EngineeringAgents.CreateToolRegistry().AsAITools();
var reply = await chat.GetResponseAsync("Peak flow for C = 0.6, I = 100 mm/h, A = 50 ha?", new Microsoft.Extensions.AI.ChatOptions { Tools = tools });
Console.WriteLine(reply.Text);

// 2. IChatClient apa pun menjalankan agen rekayasa dan AgentLoop kita.
ILlmClient fromMeai = chat.AsLlmClient();
var answer = await new HydrologyAgent().RunAsync(fromMeai, "Size a culvert for 3 m³/s.");
Console.WriteLine(answer.FinalText);

// 3. Tool kita sebagai plugin Semantic Kernel yang dipanggil otomatis.
var builder = Kernel.CreateBuilder();
builder.AddCenetChatClient(llm);
Kernel kernel = builder.Build().AddEngineeringPlugins();
var settings = new PromptExecutionSettings { FunctionChoiceBehavior = FunctionChoiceBehavior.Auto() };
Console.WriteLine(await kernel.InvokePromptAsync("Convert 25 MPa to kgf/cm2.", new KernelArguments(settings)));
```

- `LlmChatClient` (`ILlmClient` → `IChatClient`) dan `ChatClientLlmClient` (`IChatClient` → `ILlmClient`) memetakan pesan, pemanggilan tool, hasil tool (termasuk penanda galat), opsi (model, token maksimum, temperatur, top-p, urutan henti, pilihan tool, tingkat penalaran), pemakaian token, dan alasan selesai. Streaming berjalan ke dua arah. Pesan yang berasal dari pihak kita menyimpan aslinya sebagai `RawRepresentation`, sehingga konten penyedia seperti blok berpikir Claude tetap utuh setelah bolak-balik.
- `ToolAIFunction` membungkus `Tool` sebagai `AIFunction` MEAI dengan JSON Schema milik tool itu sendiri (tanpa refleksi). `AsKernelFunction`, `AsKernelPlugin`, dan `AddEngineeringPlugins` (satu plugin per agen: `structural`, `bim`, `hydrology`, `environment`, `transport`, `cost`, `general`) mengekspor tool ke Semantic Kernel. `AIFunction.AsTool()` mengimpor fungsi MEAI ke `ToolRegistry`.
- `AddCenetChatClient` mendaftarkan klien yang dibungkus `UseKernelFunctionInvocation` milik Semantic Kernel. Tanpa pembungkus itu, Semantic Kernel tidak memanggil plugin secara otomatis saat berbicara dengan `IChatClient`.
- Argumen yang tidak valid dikembalikan ke model sebagai pesan validasi tool, bukan dilempar sebagai exception. Setel `ThrowOnError` pada `ToolAIFunction` agar exception dilempar.

## MQTT (MQTTnet)

```bash
dotnet add package CivilEngineering.Integrations.Mqtt
```

```csharp
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.Integrations.Mqtt;

var options = new MqttNetTransportOptions("broker.example.com", 8883)
{
    Protocol = MqttProtocol.V500,                  // atau MqttProtocol.V311
    ClientId = "bridge1-gateway",
    UserName = Environment.GetEnvironmentVariable("MQTT_USER"),
    Password = Environment.GetEnvironmentVariable("MQTT_PASSWORD"),
    Tls = new MqttTlsSettings(),                   // trust store sistem; tambahkan ClientCertificates untuk mutual TLS
    CleanSession = false,
    SessionExpiry = TimeSpan.FromHours(1),
    Will = new TelemetryMessage("cenet/bridge1/status", "offline"u8.ToArray(), QualityOfService.AtLeastOnce, Retain: true),
    ReconnectDelay = TimeSpan.FromSeconds(1),
    MaxReconnectDelay = TimeSpan.FromSeconds(30),
};
await using var mqtt = await MqttNetTelemetryTransport.ConnectAsync(options);
mqtt.Reconnected += () => Console.WriteLine($"reconnected ({mqtt.ReconnectCount})");

await using var sub = await mqtt.SubscribeAsync("cenet/+/strain_01", QualityOfService.AtLeastOnce);
var reading = new SensorReading("strain_01", DateTimeOffset.UtcNow, 412.5);
await mqtt.PublishAsync(new TelemetryMessage("cenet/bridge1/strain_01", TelemetryCodec.Encode(reading), QualityOfService.AtLeastOnce));
var message = await sub.Reader.ReadAsync();
Console.WriteLine(TelemetryCodec.DecodeSingle(message.Payload.Span, message.Topic));
```

- `MqttNetTelemetryTransport` mengimplementasikan `ITelemetryTransport`, sehingga dapat dipasang ke `DigitalTwinRuntime` menggantikan `MqttTelemetryClient`, dengan topik dan payload yang sama.
- Transport ini mendukung MQTT 3.1.1 dan 5.0, QoS 0 dan 1, pesan retained, last will, sesi persisten (clean session dimatikan, session expiry MQTT 5), serta TLS dengan SNI, rantai kepercayaan privat, sertifikat klien, atau callback validasi sendiri.
- Setelah koneksi terputus tanpa diminta, transport menyambung ulang dengan backoff eksponensial dan jitter. Jika broker tidak menyimpan sesi, semua filter yang aktif didaftarkan ulang. Publish selama penyambungan ulang menunggu paling lama `Timeout`.
- Transport ini diuji terhadap `MqttMiniBroker` dan `MqttTelemetryClient` dari modul DigitalTwin (3.1.1, dua arah), terhadap server MQTTnet (MQTT 5, wildcard, retain, QoS 1 berurutan, TLS), dan melewati restart broker.

## Penyimpanan data (SQLite, PostGIS, DuckDB)

```bash
dotnet add package CivilEngineering.Integrations.Data
```

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Features;
using CivilEngineering.Integrations.Data;

ICivilDataStore store = SqliteCivilStore.OpenFile("district.db");
// atau: new DuckDbCivilStore("Data Source=district.duckdb")
// atau: new PostgisCivilStore("Host=localhost;Username=cenet;Password=...;Database=city")

var parcels = new FeatureCollection(32748);
parcels.Add(new GeoPolygon([new Vec2(0, 0), new Vec2(30, 0), new Vec2(30, 20), new Vec2(0, 20)]),
    new Dictionary<string, object?> { ["zone"] = "R1", ["floors"] = 3.0 }, "p-001");
await store.SaveFeaturesAsync("parcels", parcels);
var nearby = await store.LoadFeaturesAsync("parcels", new BoundingBox2(new Vec2(-5, -5), new Vec2(10, 10)));

var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
await store.AppendReadingsAsync(Enumerable.Range(0, 86_400).Select(i => new SensorReading("strain_01", t0.AddSeconds(i), Math.Sin(i / 600.0))));
var hourly = await store.DownsampleAsync("strain_01", t0, t0.AddDays(1), TimeSpan.FromHours(1));   // GROUP BY di SQL
Console.WriteLine($"{nearby.Count} parcel(s), {hourly.Count} buckets, max {hourly.Max(b => b.Max):0.00}");

var graph = new TwinGraph();
graph.Add("bridge1", "dtmi:cenet:Bridge;1", TwinKind.Bridge).Set("totalLength", 40);
await store.SaveTwinGraphAsync("bridges", graph);
TwinGraph loaded = await store.LoadTwinGraphAsync("bridges");
await store.DisposeAsync();
```

- Ketiga penyimpanan berbagi satu antarmuka dan satu tata letak tabel (awalan `cenet_`): `layers` dan `features` (geometri, kotak batas, properti sebagai JSON), `readings` (`sensor_id`, `ticks` dalam tick UTC .NET, `value`), serta `graphs`, `twins`, dan `relationships`.
- Di SQLite dan DuckDB, geometri disimpan sebagai BLOB WKB. Di PostGIS, geometri berupa nilai `geometry` yang ditulis sebagai EWKB dengan kode EPSG layer sebagai SRID, dan indeks GiST dibuat. `Wkb.Write` dan `Wkb.Read` (WKB dan EWKB, kedua urutan byte, Z/M dilewati) bersifat publik.
- Penambahan massal memakai prepared statement dalam satu transaksi (SQLite), API appender (DuckDB), atau `COPY` biner (PostgreSQL). `DownsampleAsync` menghasilkan bucket yang sama dengan `TimeSeriesStore.Downsample`.
- Graf kembaran menyimpan model, jenis, nama, lokasi, properti, komponen beserta id modelnya, dan properti relasi. Telemetri yang di-cache tidak disimpan.
- `DuckDbCivilStore { LoadSpatialExtension = true }` memasang ekstensi `spatial` DuckDB dan menambahkan view `cenet_features_geo` dengan kolom `GEOMETRY`. Pemasangan pertama membutuhkan akses jaringan.
- Pengujian: SQLite dan DuckDB selalu dijalankan. PostGIS hanya dijalankan jika `CENET_POSTGIS_CS` berisi connection string; ekstensi PostGIS harus dapat dipasang.

## Azure (Digital Twins, Event Hubs)

```bash
dotnet add package CivilEngineering.Integrations.Azure
dotnet add package Azure.Identity
```

```csharp
using Azure.DigitalTwins.Core;
using Azure.Identity;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Synthetic;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.Integrations.Azure;

var (graph, _) = new SyntheticBridgeGenerator(new SyntheticBridgeOptions()).CreateDemoBridge(spanLength: 40);

var client = new DigitalTwinsClient(new Uri("https://my-instance.api.sea.digitaltwins.azure.net"), new DefaultAzureCredential());
var sync = new AzureDigitalTwinsSync(client);
await sync.UploadModelsAsync();                      // CenetModels.All, urut dependensi, yang sudah ada dilewati
TwinSyncResult result = await sync.SyncGraphAsync(graph);
Console.WriteLine($"{result.TwinsWritten} twins, {result.RelationshipsWritten} relationships, {result.Failures.Count} failures");

Twin span = graph["bridge1.span1"];
span.LatestTelemetry["strain_01"] = new TelemetryValue(DateTimeOffset.UtcNow, 412.5);
await sync.PatchFromTelemetryAsync(span, new Dictionary<string, string> { ["strain_01"] = "latestStrain" });

// Event Hubs sebagai ITelemetryTransport untuk DigitalTwinRuntime.
var (transport, adapter) = AzureTelemetry.CreateEventHubTransport(
    Environment.GetEnvironmentVariable("CENET_EVENTHUBS_CS")!, "cenet-telemetry", consumerGroup: "$Default");
await transport.PublishAsync(new TelemetryMessage("cenet/bridge1/strain_01", "{\"value\":412.5}"u8.ToArray()));
await transport.DisposeAsync();
await adapter.DisposeAsync();
```

- `AzureDigitalTwinsSync` memetakan `Twin` ke `BasicDigitalTwin` (properti, komponen dengan `$metadata`, `name`, serta `x`/`y`/`z` untuk model `dtmi:cenet:`) dan `TwinRelationship` ke `BasicRelationship`. Kembaran dibuat sebelum relasi, dan kegagalan dikumpulkan tanpa menghentikan proses. `BuildPropertyPatch` dan `BuildTelemetryPatch` membuat operasi JSON Patch `add`; kunci `komponen/properti` menargetkan sebuah komponen.
- Patch hanya dapat menulis properti seperti `latestStrain` jika model Anda mendeklarasikannya. Model pustaka tidak mendeklarasikan properti turunan telemetri, jadi perluas modelnya terlebih dahulu.
- `AzureEventHubAdapter` mengimplementasikan `IEventHubAdapter` dari modul DigitalTwin, yang melengkapi `EventHubTelemetryTransport` yang sudah ada. Adaptor mengemas event ke batch berbatas ukuran dengan topik sebagai partition key, dan membaca dari event terbaru dengan `EventHubConsumerClient`. Untuk pemrosesan dengan checkpoint, gunakan `EventProcessorClient`.
- Pengujian offline memakai dukungan mocking Azure SDK: konstruktor protected, metode virtual, `DigitalTwinsModelFactory`, `EventHubsModelFactory`. Uji langsung Event Hubs dijalankan jika `CENET_EVENTHUBS_CS` (dan bila perlu `CENET_EVENTHUB_NAME`) disetel.

## GeoPandas.Net

```bash
dotnet add package CivilEngineering.Integrations.GeoPandas
```

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;
using CivilEngineering.Integrations.GeoPandas;
using GeoPandas.Net;

var blocks = new FeatureCollection(32748);
blocks.Add(new GeoPolygon([new Vec2(0, 0), new Vec2(10, 0), new Vec2(10, 10), new Vec2(0, 10)]), new Dictionary<string, object?> { ["zone"] = "R" }, "b1");
blocks.Add(new GeoPolygon([new Vec2(10, 0), new Vec2(20, 0), new Vec2(20, 10), new Vec2(10, 10)]), new Dictionary<string, object?> { ["zone"] = "R" }, "b2");

GeoDataFrame gdf = blocks.ToGeoDataFrame();           // CRS EPSG:32748, kolom fid, zone, geometry
Console.WriteLine(gdf);
GeoDataFrame zones = gdf.Dissolve("zone");
FeatureCollection back = zones.ToFeatureCollection();  // Epsg = 32748
Console.WriteLine(back[0].Geometry!.Area);             // 200
```

- Geometri melewati NetTopologySuite, model geometri GeoPandas.Net, tanpa kehilangan data. Kode EPSG dipetakan ke `CoordinateReferenceSystem.FromEpsg`; kode yang tidak dikenal membuat CRS kosong.
- Tipe kolom ditentukan dari nilainya: angka menjadi `double`, teks menjadi `string`, boolean menjadi `bool`, dan masing-masing boleh berisi null. Nilai campuran dan JSON menjadi `object`. Saat dikonversi kembali, angka menjadi double.
- Id fitur ditulis ke kolom `fid`, yang hanya dibuat jika ada fitur yang memiliki id. Berikan `idColumn: null` untuk membuang id.
- Jembatan ini bergantung pada `GeoPandas.Net.Core`, bukan meta-paket `GeoPandas.Net` yang menarik 18 paket.

## Sampel kota pintar

Sampel galeri **Jalankan distrik pintar melewati hari banjir** (`SmartDistrictSample`, `gallery/CivilEngineering.Gallery.Shared/Samples/SmartCity/SmartDistrictSample.cs`) menggabungkan modul yang sudah dipakai galeri:

1. **Distrik**: 4 × 4 blok tapak gedung yang diekstrusi di atas medan buatan. Setiap gedung adalah kembaran `Building` di bawah kembaran distrik.
2. **Sensor**: pos duga muka air sungai, tiltmeter pada menara tepi sungai, dan sensor suhu udara mengalirkan telemetri satu hari melalui `DigitalTwinRuntime`. Aturan ambang dan aturan ekspresi memunculkan peringatan.
3. **Overlay banjir**: muka air sungai tertinggi hari itu diisikan ke medan yang terhubung dengan sungai (model bak terhubung). Gedung yang terendam ditandai beserta kedalaman banjirnya.
4. **Lalu lintas**: jalan dengan genangan lebih dari 15 cm ditutup, lalu arus komuter pagi dibebankan ke jaringan yang kering dengan keseimbangan pengguna Frank–Wolfe.
5. **Hasil**: ringkasan angka, peta (kedalaman banjir, volume/kapasitas, jalan ditutup, gedung, sensor), model 3D (medan, air, jalan, gedung), grafik muka air sungai dan kemiringan, serta tabel gedung di zona banjir dan peringatan.

Parameternya adalah muka air puncak, batas siaga, arus komuter, dan seed tata letak. Model banjir ini adalah metode penyaringan. Untuk dinamika banjir, gunakan sampel banjir 2D.

## Batasan

- Adaptor NetTopologySuite, Semantic Kernel, Data, Azure, dan GeoPandas tidak kompatibel dengan AOT karena dependensinya memakai refleksi. Adaptor MQTT kompatibel dengan AOT.
- Penyimpanan data menyimpan pembacaan apa adanya; stempel waktu ganda tidak digabung. Tabel DuckDB tidak memiliki primary key, dan layer serta graf selalu diganti secara utuh.
- Jalur PostGIS dan Azure Digital Twins hanya diperiksa secara offline: SQL-nya sama dengan yang diuji pada SQLite dan DuckDB, dan payload Azure diperiksa melalui mock SDK. Jalankan uji langsung terhadap layanan Anda sebelum produksi.
- Pembacaan Event Hubs dimulai dari event terbaru dan tidak menyimpan checkpoint.

Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
