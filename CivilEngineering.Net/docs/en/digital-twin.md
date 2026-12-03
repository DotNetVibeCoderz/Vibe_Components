# Digital twin

English | [Bahasa Indonesia](../id/digital-twin.md)

`CivilEngineering.DigitalTwin` models infrastructure assets as a graph, receives sensor data, evaluates rules and analyses structural health.

```bash
dotnet add package CivilEngineering.DigitalTwin
```

The code blocks on this page form one program. See also [samples/BridgeDigitalTwin](../../samples/BridgeDigitalTwin/Program.cs).

## Data flow

```mermaid
graph LR
    Sensor --> Transport[MQTT, in-memory, Kafka or Event Hubs]
    Transport --> Runtime[DigitalTwinRuntime]
    Runtime --> Store[TimeSeriesStore]
    Runtime --> Twin[Twin state]
    Runtime --> Rules[RuleEngine]
    Rules --> Events[Event stream for UIs]
```

## Standards and formats

| Topic | Source |
|---|---|
| Models | DTDL v3, with DTDL v2 accepted on import |
| Twin instances | Azure Digital Twins JSON |
| Telemetry | MQTT 3.1.1, QoS 0 and 1 |
| Cycle counting | ASTM E1049-85 rainflow |
| Fatigue | Palmgren–Miner, EN 1993-1-9 detail categories |
| Spectrum | Welch 1967 |

## Build the graph

```csharp
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Sensors;

var graph = new TwinGraph();
TwinFactory.CreateBridge(graph, "br1", new BridgeOptions(SpanLengths: [30, 40, 30]));
Twin span = graph["br1.span2"];
span.Set("inspectionYear", 2025);

var sensors = new SensorRegistry();
sensors.Register(Sensor.Create("strain_01", SensorType.Strain, span.Id, span.Location));
sensors.Register(Sensor.Create("temp_01", SensorType.Temperature, span.Id, span.Location));
Console.WriteLine($"{graph.TwinCount} twins, {graph.Descendants("br1").Count} parts, topic {sensors.All()[0].Topic}");
```

`TwinFactory` also creates buildings, roads and tunnels. Child ids follow `{rootId}.{part}`.

## Rules

```csharp
using CivilEngineering.DigitalTwin.Rules;

var rules = new RuleEngine()
    .Add(new ThresholdRule("strain-high", "strain_01", Comparison.AbsGreaterThan, 100, AlertSeverity.Critical) { Hysteresis = 10 })
    .Add(new StaleDataRule("strain-silent", "strain_01", maxAge: TimeSpan.FromMinutes(5)))
    .Add("hot-and-strained", "strain_01 > 60 && temp_01 > 30");
```

Expressions accept `||`, `&&`, comparisons, arithmetic, `abs`, `min`, `max` and `sqrt`. Variables are sensor ids. An expression with a sensor that has no data yet does not fire.

## Run the pipeline

`MqttMiniBroker` is a small broker for development. Point `MqttClientOptions` at your own broker in production.

```csharp
using CivilEngineering.DigitalTwin.Runtime;
using CivilEngineering.DigitalTwin.Telemetry.Mqtt;

await using MqttMiniBroker broker = new MqttMiniBroker().Start();
await using MqttTelemetryClient mqtt = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port));
await using var runtime = new DigitalTwinRuntime(graph, sensors, mqtt, rules: rules);
runtime.EventRaised += e =>
{
    if (e is AlertStateChanged a) Console.WriteLine($"{a.Change.Transition}: {a.Change.Alert.RuleId}");
};
await runtime.StartAsync();

DateTimeOffset now = DateTimeOffset.UtcNow;
double[] strainFeed = [45, 72, 118, 50];
for (int i = 0; i < strainFeed.Length; i++)
    await runtime.PublishAsync(new SensorReading("strain_01", now.AddSeconds(i), strainFeed[i]));

while (runtime.ProcessedCount < strainFeed.Length) await Task.Delay(20);
Console.WriteLine($"Latest strain: {runtime.Latest("strain_01")?.Value}");
```

- Devices publish JSON to `cenet/{twinId}/{sensorId}`, for example `{"sensorId":"strain_01","ts":1767225600000,"value":412.5}`.
- `InMemoryTelemetryBus` replaces MQTT inside one process. `runtime.Ingest` skips the transport.
- `runtime.EventsAsync()` gives each user interface its own asynchronous stream.

## Structural health

```csharp
using CivilEngineering.DigitalTwin.Shm;
using CivilEngineering.DigitalTwin.Synthetic;

var start = new DateTimeOffset(2026, 1, 1, 6, 0, 0, TimeSpan.Zero);
double[] Identify(SyntheticBridgeOptions o) => SpectralAnalysis.IdentifyNaturalFrequencies(
    new SyntheticBridgeGenerator(o).Acceleration(start, TimeSpan.FromMinutes(10)), o.AccelerationSamplingRateHz, modes: 2);

double[] baseline = Identify(new SyntheticBridgeOptions());
double[] current = Identify(new SyntheticBridgeOptions { DamageAt = start });
FrequencyShiftResult shift = FrequencyShiftIndicator.Evaluate(baseline, current);
Console.WriteLine($"{baseline[0]:F2} -> {current[0]:F2} Hz, damaged: {shift.IsDamaged}");

double[] strain = new SyntheticBridgeGenerator(new SyntheticBridgeOptions { HeavyVehicleStrain = 180 })
    .Strain(start, TimeSpan.FromHours(1), rateHz: 10);
double[] stress = strain.Select(s => s * 1e-6 * 200e9).ToArray();   // microstrain to Pa
FatigueResult fatigue = MinerRule.Analyze(stress, SnCurve.Eurocode3(71e6));
Console.WriteLine($"Damage in one hour {fatigue.Damage:E2}");

// A gauge that jumps by 120 microstrain after five minutes, without traffic.
double[] gauge = new SyntheticBridgeGenerator(new SyntheticBridgeOptions
{
    TrafficEventsPerHour = 0, StrainAnomalyAt = start.AddMinutes(5),
}).Strain(start, TimeSpan.FromMinutes(10));
int jump = ZScoreDetector.Detect(gauge, threshold: 6)[0];
Console.WriteLine($"First anomaly at {jump} s");
```

`ZScoreDetector` suits sudden jumps. `EwmaDetector` finds small lasting shifts, but it assumes a steady baseline: remove traffic and temperature effects from the signal first.

## Export to Azure Digital Twins

```csharp
using CivilEngineering.DigitalTwin.Dtdl;

File.WriteAllText("models.json", DtdlSerializer.Serialize(CenetModels.All));   // upload the models first
File.WriteAllText("twins.json", TwinGraphJson.Serialize(graph));
TwinGraph copy = TwinGraphJson.Deserialize(File.ReadAllText("twins.json"), CenetModels.All);
Console.WriteLine(copy.TwinCount == graph.TwinCount);
```

## Main types

| Type | Use |
|---|---|
| `TwinGraph`, `Twin`, `TwinFactory` | Assets and relationships |
| `Sensor`, `SensorRegistry`, `SensorReading` | Sensors |
| `ITelemetryTransport`, `InMemoryTelemetryBus`, `MqttTelemetryClient` | Transports |
| `TimeSeriesStore` | Ring buffers, range queries, downsampling, CSV and JSON Lines |
| `RuleEngine`, `ThresholdRule`, `RateOfChangeRule`, `StaleDataRule`, `CompositeRule`, `ExpressionRule` | Alerts |
| `DigitalTwinRuntime` | The complete pipeline |
| `SpectralAnalysis`, `Rainflow`, `MinerRule`, `ZScoreDetector`, `EwmaDetector` | Structural health |
| `DtdlSerializer`, `TwinGraphJson`, `CenetModels` | DTDL |

## Limitations

- The MQTT client has no TLS. Use a TLS-terminating proxy, or supply your own `ITelemetryTransport`.
- Kafka and Event Hubs need your adapter: implement `IKafkaClientAdapter` or `IEventHubAdapter` with the vendor client.
- The time-series store is in memory with a fixed capacity per sensor. Samples older than the newest one are rejected.
- `MqttMiniBroker` keeps no sessions and is not meant for production.
- `TwinGraph` is not safe for concurrent changes.
- Temperature also shifts natural frequencies by a few percent. Set damage thresholds above that natural variation, or compensate for temperature.
- `SyntheticBridgeGenerator` produces demonstration data, not measurements.
