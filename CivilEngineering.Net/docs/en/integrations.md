# Integrations

English | [Bahasa Indonesia](../id/integrations.md)

The core libraries have no NuGet dependencies. The `CivilEngineering.Integrations.*` packages connect them to other ecosystems. Each one is a thin adapter that you add only when you need that ecosystem.

| Package | Connects to | Depends on | AOT |
|---|---|---|---|
| `CivilEngineering.Integrations.NetTopologySuite` | NetTopologySuite (JTS) geometry and overlay | NetTopologySuite 2.6.0, NetTopologySuite.Features 2.2.0 | no |
| `CivilEngineering.Integrations.SemanticKernel` | Microsoft.Extensions.AI and Semantic Kernel | Microsoft.Extensions.AI 10.11.1, Microsoft.SemanticKernel.Core 1.82.0 | no |
| `CivilEngineering.Integrations.Mqtt` | Any MQTT 3.1.1 / 5 broker through MQTTnet | MQTTnet 5.2.0 | yes |
| `CivilEngineering.Integrations.Data` | SQLite, PostgreSQL/PostGIS, DuckDB | Microsoft.Data.Sqlite 10.0.15, Npgsql 10.0.4, DuckDB.NET.Data.Full 1.5.6.1 | no |
| `CivilEngineering.Integrations.Azure` | Azure Digital Twins, Azure Event Hubs | Azure.DigitalTwins.Core 1.6.0, Azure.Messaging.EventHubs 5.12.2 | no |
| `CivilEngineering.Integrations.GeoPandas` | GeoPandas.Net `GeoDataFrame` | GeoPandas.Net.Core 0.5.0 | no |

Each code block below is a complete program (top-level statements) for a console project that references the package.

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
Console.WriteLine(lot.Buffer(-1).Area);                // 64: a 1 m setback

var bowTie = new GeoPolygon([new Vec2(0, 0), new Vec2(2, 2), new Vec2(2, 0), new Vec2(0, 2)]);
Console.WriteLine($"{bowTie.IsValid()}: {bowTie.ValidationError()}");
Console.WriteLine(bowTie.MakeValid().Area);            // 2: split into two triangles

// Lossless conversion in both directions; the EPSG code becomes the SRID.
NetTopologySuite.Geometries.Geometry nts = lot.ToNts(NtsConverter.CreateFactory(32748));
GeoGeometry back = nts.ToGeo();

var parcels = new FeatureCollection(32748);
parcels.Add(lot, new Dictionary<string, object?> { ["zone"] = "R1" }, "lot-1");
parcels.Add(easement, new Dictionary<string, object?> { ["zone"] = "R1" }, "lot-2");
NetTopologySuite.Features.FeatureCollection ntsFeatures = parcels.ToNts();
FeatureCollection dissolved = parcels.Dissolve("zone");
Console.WriteLine($"{back.Type}, {ntsFeatures.Count} NTS features, dissolved area {dissolved[0].Geometry!.Area}");
```

- Converters: `ToNts()` / `ToGeo()` for every geometry kind (points, lines, polygons with holes, multi-geometries, collections) and for features and feature collections. Feature ids travel in the attribute `_NetTopologySuite_id`, which is also the default id property of NetTopologySuite.IO.GeoJSON4STJ.
- Operations on `GeoGeometry`: `Union`, `UnionAll` (cascaded), `Intersection`, `Difference`, `SymmetricDifference`, `Buffer` (round, flat or square caps; overlapping parts are unioned), `IsValid`, `ValidationError`, `MakeValid` (NTS `GeometryFixer`), `Simplify` (topology preserving or Douglas–Peucker), `ConvexHull`, `Intersects`, `DistanceTo`. `FeatureCollection.Dissolve(column)` unions by attribute.
- Distances are in coordinate units. Project lon/lat data to metres (for example TM-3 or UTM) before buffering.
- Z and M values from NTS are dropped, because the GIS geometries are 2D. Empty points, lines and polygons become an empty collection.

## Semantic Kernel and Microsoft.Extensions.AI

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

// Our provider (Claude, OpenAI-compatible, Azure OpenAI, Gemini, Ollama) from the environment, see ai-agents.md.
if (!LlmClientFactory.TryFromEnvironment(out ILlmClient? llm)) return;

// 1. Our client inside Microsoft.Extensions.AI, with MEAI's function invocation running our tools.
using IChatClient chat = new ChatClientBuilder(llm.AsChatClient()).UseFunctionInvocation().Build();
var tools = EngineeringAgents.CreateToolRegistry().AsAITools();
var reply = await chat.GetResponseAsync("Peak flow for C = 0.6, I = 100 mm/h, A = 50 ha?", new Microsoft.Extensions.AI.ChatOptions { Tools = tools });
Console.WriteLine(reply.Text);

// 2. Any IChatClient driving our engineering agents and AgentLoop.
ILlmClient fromMeai = chat.AsLlmClient();
var answer = await new HydrologyAgent().RunAsync(fromMeai, "Size a culvert for 3 m³/s.");
Console.WriteLine(answer.FinalText);

// 3. Our tools as Semantic Kernel plugins, called automatically.
var builder = Kernel.CreateBuilder();
builder.AddCenetChatClient(llm);
Kernel kernel = builder.Build().AddEngineeringPlugins();
var settings = new PromptExecutionSettings { FunctionChoiceBehavior = FunctionChoiceBehavior.Auto() };
Console.WriteLine(await kernel.InvokePromptAsync("Convert 25 MPa to kgf/cm2.", new KernelArguments(settings)));
```

- `LlmChatClient` (`ILlmClient` → `IChatClient`) and `ChatClientLlmClient` (`IChatClient` → `ILlmClient`) map messages, tool calls, tool results (including the error flag), options (model, max tokens, temperature, top-p, stop sequences, tool choice, reasoning effort), usage and finish reasons. Streaming works in both directions. A message that came from our side keeps the original as `RawRepresentation`, so provider content such as Claude thinking blocks survives a round trip.
- `ToolAIFunction` wraps a `Tool` as an MEAI `AIFunction` that uses the tool's own JSON Schema (no reflection). `AsKernelFunction`, `AsKernelPlugin` and `AddEngineeringPlugins` (one plugin per agent: `structural`, `bim`, `hydrology`, `environment`, `transport`, `cost`, `general`) export the tools to Semantic Kernel. `AIFunction.AsTool()` imports MEAI functions into a `ToolRegistry`.
- `AddCenetChatClient` registers the client wrapped in Semantic Kernel's `UseKernelFunctionInvocation`. Without that wrapper, Semantic Kernel does not call plugins automatically when it talks to an `IChatClient`.
- Invalid arguments come back to the model as the tool's validation message and are not thrown. Set `ThrowOnError` on `ToolAIFunction` to throw them instead.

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
    Protocol = MqttProtocol.V500,                  // or MqttProtocol.V311
    ClientId = "bridge1-gateway",
    UserName = Environment.GetEnvironmentVariable("MQTT_USER"),
    Password = Environment.GetEnvironmentVariable("MQTT_PASSWORD"),
    Tls = new MqttTlsSettings(),                   // system trust store; add ClientCertificates for mutual TLS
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

- `MqttNetTelemetryTransport` implements `ITelemetryTransport`, so it plugs into `DigitalTwinRuntime` in place of `MqttTelemetryClient`, with the same topics and payloads.
- It supports MQTT 3.1.1 and 5.0, QoS 0 and 1, retained messages, last will, persistent sessions (clean session off, MQTT 5 session expiry), and TLS with SNI, a private trust chain, client certificates or a custom validation callback.
- After an unexpected disconnect it reconnects with exponential backoff and jitter. When the broker did not keep the session, it resubscribes every active filter. Publishes made while it is reconnecting wait up to `Timeout`.
- It is tested against the DigitalTwin module's `MqttMiniBroker` and `MqttTelemetryClient` (3.1.1, in both directions), against the MQTTnet server (MQTT 5, wildcards, retain, ordered QoS 1, TLS), and through a broker restart.

## Data stores (SQLite, PostGIS, DuckDB)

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
// or: new DuckDbCivilStore("Data Source=district.duckdb")
// or: new PostgisCivilStore("Host=localhost;Username=cenet;Password=...;Database=city")

var parcels = new FeatureCollection(32748);
parcels.Add(new GeoPolygon([new Vec2(0, 0), new Vec2(30, 0), new Vec2(30, 20), new Vec2(0, 20)]),
    new Dictionary<string, object?> { ["zone"] = "R1", ["floors"] = 3.0 }, "p-001");
await store.SaveFeaturesAsync("parcels", parcels);
var nearby = await store.LoadFeaturesAsync("parcels", new BoundingBox2(new Vec2(-5, -5), new Vec2(10, 10)));

var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
await store.AppendReadingsAsync(Enumerable.Range(0, 86_400).Select(i => new SensorReading("strain_01", t0.AddSeconds(i), Math.Sin(i / 600.0))));
var hourly = await store.DownsampleAsync("strain_01", t0, t0.AddDays(1), TimeSpan.FromHours(1));   // GROUP BY in SQL
Console.WriteLine($"{nearby.Count} parcel(s), {hourly.Count} buckets, max {hourly.Max(b => b.Max):0.00}");

var graph = new TwinGraph();
graph.Add("bridge1", "dtmi:cenet:Bridge;1", TwinKind.Bridge).Set("totalLength", 40);
await store.SaveTwinGraphAsync("bridges", graph);
TwinGraph loaded = await store.LoadTwinGraphAsync("bridges");
await store.DisposeAsync();
```

- All three stores share one interface and one table layout (prefix `cenet_`): `layers` and `features` (geometry, bounding box, properties as JSON), `readings` (`sensor_id`, `ticks` in .NET UTC ticks, `value`), and `graphs`, `twins` and `relationships`.
- Geometries are WKB BLOBs in SQLite and DuckDB. In PostGIS they are `geometry` values written as EWKB with the layer's EPSG code as SRID, and a GiST index is created. `Wkb.Write` and `Wkb.Read` (WKB and EWKB, both byte orders, Z/M skipped) are public.
- Bulk append uses a prepared statement in one transaction (SQLite), the appender API (DuckDB) or binary `COPY` (PostgreSQL). `DownsampleAsync` returns the same buckets as `TimeSeriesStore.Downsample`.
- Twin graphs keep model, kind, name, location, properties, components with their model ids, and relationship properties. Cached telemetry is not stored.
- `DuckDbCivilStore { LoadSpatialExtension = true }` installs the DuckDB `spatial` extension and adds the `cenet_features_geo` view with a `GEOMETRY` column. The first install needs network access.
- Tests: SQLite and DuckDB always run. PostGIS runs only when `CENET_POSTGIS_CS` holds a connection string; the PostGIS extension must be installable.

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
await sync.UploadModelsAsync();                      // CenetModels.All, dependency order, existing ones skipped
TwinSyncResult result = await sync.SyncGraphAsync(graph);
Console.WriteLine($"{result.TwinsWritten} twins, {result.RelationshipsWritten} relationships, {result.Failures.Count} failures");

Twin span = graph["bridge1.span1"];
span.LatestTelemetry["strain_01"] = new TelemetryValue(DateTimeOffset.UtcNow, 412.5);
await sync.PatchFromTelemetryAsync(span, new Dictionary<string, string> { ["strain_01"] = "latestStrain" });

// Event Hubs as an ITelemetryTransport for DigitalTwinRuntime.
var (transport, adapter) = AzureTelemetry.CreateEventHubTransport(
    Environment.GetEnvironmentVariable("CENET_EVENTHUBS_CS")!, "cenet-telemetry", consumerGroup: "$Default");
await transport.PublishAsync(new TelemetryMessage("cenet/bridge1/strain_01", "{\"value\":412.5}"u8.ToArray()));
await transport.DisposeAsync();
await adapter.DisposeAsync();
```

- `AzureDigitalTwinsSync` maps `Twin` to `BasicDigitalTwin` (properties, components with `$metadata`, `name`, and `x`/`y`/`z` for `dtmi:cenet:` models) and `TwinRelationship` to `BasicRelationship`. It creates twins before relationships and collects failures instead of stopping. `BuildPropertyPatch` and `BuildTelemetryPatch` create JSON Patch `add` operations; a key `component/property` targets a component.
- The patch writes a property such as `latestStrain` only if your model declares it. The library models do not declare telemetry-derived properties, so extend them first.
- `AzureEventHubAdapter` implements the DigitalTwin module's `IEventHubAdapter`, which completes the existing `EventHubTelemetryTransport`. It packs events into size-limited batches with the topic as partition key, and reads from the latest event with `EventHubConsumerClient`. For checkpointed processing, use an `EventProcessorClient`.
- The offline tests use the Azure SDK mocking support: protected constructors, virtual methods, `DigitalTwinsModelFactory`, `EventHubsModelFactory`. The live Event Hubs test runs when `CENET_EVENTHUBS_CS` (and optionally `CENET_EVENTHUB_NAME`) is set.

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

GeoDataFrame gdf = blocks.ToGeoDataFrame();           // CRS EPSG:32748, columns fid, zone, geometry
Console.WriteLine(gdf);
GeoDataFrame zones = gdf.Dissolve("zone");
FeatureCollection back = zones.ToFeatureCollection();  // Epsg = 32748
Console.WriteLine(back[0].Geometry!.Area);             // 200
```

- Geometries go through NetTopologySuite, the geometry model of GeoPandas.Net, without loss. The EPSG code maps to `CoordinateReferenceSystem.FromEpsg`; an unknown code leaves the CRS empty.
- Columns are typed from their values: numbers become `double`, text becomes `string`, booleans become `bool`, and nulls are allowed in each. Mixed values and JSON become `object`. On the way back, numbers become doubles.
- Feature ids go to the `fid` column, which is written only when some feature has an id. Pass `idColumn: null` to drop ids.
- The bridge depends on `GeoPandas.Net.Core`, not on the `GeoPandas.Net` meta-package, which pulls in 18 packages.

## Smart-city sample

The gallery sample **Run a smart district through a flood day** (`SmartDistrictSample`, `gallery/CivilEngineering.Gallery.Shared/Samples/SmartCity/SmartDistrictSample.cs`) combines the modules the gallery already uses:

1. **District**: 4 × 4 blocks of extruded building footprints on generated terrain. Each building is a `Building` twin under a district twin.
2. **Sensors**: a river level gauge, a tilt meter on the riverside tower and an air temperature sensor stream one day of telemetry through `DigitalTwinRuntime`. Threshold and expression rules raise alerts.
3. **Flood overlay**: the day's highest river level is filled over terrain connected to the river (a connected bathtub model). Buildings under water are flagged with their flood depth.
4. **Traffic**: streets with more than 15 cm of water close, and the morning commute is assigned to the dry network with Frank–Wolfe user equilibrium.
5. **Results**: metrics, a map (flood depth, volume/capacity, closed streets, buildings, sensors), a 3D model (terrain, water, streets, buildings), river level and tilt charts, and tables of buildings in the flood zone and alerts.

Parameters are the peak river level, the alarm level, the commute demand and the layout seed. The flood model is a screening method. For dynamics, use the 2D flood sample.

## Limitations

- The NetTopologySuite, Semantic Kernel, Data, Azure and GeoPandas adapters are not AOT compatible because their dependencies use reflection. The MQTT adapter is AOT compatible.
- The data stores store readings as given; duplicate timestamps are not merged. Their DuckDB tables have no primary keys, and layers and graphs are replaced as a whole.
- The PostGIS and Azure Digital Twins paths were checked offline only: the SQL is shared with the SQLite and DuckDB tests, and the Azure payloads were checked through SDK mocks. Run the live tests against your services before production.
- Event Hubs reading starts at the latest event and does not checkpoint.

Made by Gravicode Studios, led by Kang Fadhil.
