# Digital twin

[English](../en/digital-twin.md) | Bahasa Indonesia

`CivilEngineering.DigitalTwin` memodelkan aset infrastruktur sebagai graf, menerima data sensor, mengevaluasi aturan, dan menganalisis kesehatan struktur.

```bash
dotnet add package CivilEngineering.DigitalTwin
```

Blok kode di halaman ini membentuk satu program. Lihat juga [samples/BridgeDigitalTwin](../../samples/BridgeDigitalTwin/Program.cs).

## Aliran data

```mermaid
graph LR
    Sensor --> Transport[MQTT, in-memory, Kafka or Event Hubs]
    Transport --> Runtime[DigitalTwinRuntime]
    Runtime --> Store[TimeSeriesStore]
    Runtime --> Twin[Twin state]
    Runtime --> Rules[RuleEngine]
    Rules --> Events[Event stream for UIs]
```

## Standar dan format

| Topik | Sumber |
|---|---|
| Model | DTDL v3, dan DTDL v2 diterima saat impor |
| Instans twin | JSON Azure Digital Twins |
| Telemetri | MQTT 3.1.1, QoS 0 dan 1 |
| Penghitungan siklus | Rainflow ASTM E1049-85 |
| Fatik | Palmgren–Miner, kategori detail EN 1993-1-9 |
| Spektrum | Welch 1967 |

## Menyusun graf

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

`TwinFactory` juga membuat gedung, jalan, dan terowongan. Id anak mengikuti pola `{rootId}.{part}`.

## Aturan

```csharp
using CivilEngineering.DigitalTwin.Rules;

var rules = new RuleEngine()
    .Add(new ThresholdRule("strain-high", "strain_01", Comparison.AbsGreaterThan, 100, AlertSeverity.Critical) { Hysteresis = 10 })
    .Add(new StaleDataRule("strain-silent", "strain_01", maxAge: TimeSpan.FromMinutes(5)))
    .Add("hot-and-strained", "strain_01 > 60 && temp_01 > 30");
```

Ekspresi menerima `||`, `&&`, perbandingan, aritmetika, `abs`, `min`, `max`, dan `sqrt`. Variabelnya adalah id sensor. Ekspresi dengan sensor yang belum memiliki data tidak akan aktif.

## Menjalankan pipeline

`MqttMiniBroker` adalah broker kecil untuk pengembangan. Di produksi, arahkan `MqttClientOptions` ke broker Anda sendiri.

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

- Perangkat mengirim JSON ke `cenet/{twinId}/{sensorId}`, misalnya `{"sensorId":"strain_01","ts":1767225600000,"value":412.5}`.
- `InMemoryTelemetryBus` menggantikan MQTT di dalam satu proses. `runtime.Ingest` melewati lapisan transport.
- `runtime.EventsAsync()` memberi setiap antarmuka pengguna aliran asinkronnya sendiri.

## Kesehatan struktur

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

`ZScoreDetector` cocok untuk lonjakan mendadak. `EwmaDetector` menemukan pergeseran kecil yang menetap, tetapi mengasumsikan kondisi dasar yang stabil: hilangkan dulu pengaruh lalu lintas dan suhu dari sinyalnya.

## Ekspor ke Azure Digital Twins

```csharp
using CivilEngineering.DigitalTwin.Dtdl;

File.WriteAllText("models.json", DtdlSerializer.Serialize(CenetModels.All));   // upload the models first
File.WriteAllText("twins.json", TwinGraphJson.Serialize(graph));
TwinGraph copy = TwinGraphJson.Deserialize(File.ReadAllText("twins.json"), CenetModels.All);
Console.WriteLine(copy.TwinCount == graph.TwinCount);
```

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `TwinGraph`, `Twin`, `TwinFactory` | Aset dan relasi |
| `Sensor`, `SensorRegistry`, `SensorReading` | Sensor |
| `ITelemetryTransport`, `InMemoryTelemetryBus`, `MqttTelemetryClient` | Transport |
| `TimeSeriesStore` | Ring buffer, query rentang, downsampling, CSV dan JSON Lines |
| `RuleEngine`, `ThresholdRule`, `RateOfChangeRule`, `StaleDataRule`, `CompositeRule`, `ExpressionRule` | Alert |
| `DigitalTwinRuntime` | Pipeline lengkap |
| `SpectralAnalysis`, `Rainflow`, `MinerRule`, `ZScoreDetector`, `EwmaDetector` | Kesehatan struktur |
| `DtdlSerializer`, `TwinGraphJson`, `CenetModels` | DTDL |

## Batasan

- Klien MQTT tidak mendukung TLS. Gunakan proxy yang mengakhiri TLS, atau sediakan `ITelemetryTransport` sendiri.
- Kafka dan Event Hubs memerlukan adapter buatan Anda: implementasikan `IKafkaClientAdapter` atau `IEventHubAdapter` dengan klien dari vendornya.
- Penyimpanan time series berada di memori dengan kapasitas tetap per sensor. Sampel yang lebih lama dari sampel terbaru ditolak.
- `MqttMiniBroker` tidak menyimpan sesi dan tidak ditujukan untuk produksi.
- `TwinGraph` tidak aman untuk perubahan bersamaan dari beberapa thread.
- Suhu juga menggeser frekuensi alami beberapa persen. Tetapkan ambang kerusakan di atas variasi alami itu, atau kompensasikan suhunya.
- `SyntheticBridgeGenerator` menghasilkan data demonstrasi, bukan hasil pengukuran.
