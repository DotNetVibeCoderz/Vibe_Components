# OilGas.DigitalTwin

## Ringkasan

`OilGas.DigitalTwin` menyatukan seluruh stack operasi. `TwinGraph` memodelkan lapangan, fasilitas, sumur, peralatan, pipa dan unit proses dengan binding telemetri ke tag SCADA serta relasi bertipe (kepemilikan, topologi aliran). `DigitalTwinEngine` menerima data langsung dari `ScadaScanner` atau driver push, menyimpan state terkini, merekam ke historian, menjalankan detektor anomali per tag dari `OilGas.AI` (memicu event dan secara opsional membuat work order prediktif di `OilGas.AssetManagement`), menghitung KPI, pembanding model fisika (prediksi vs. aktual) dan aturan, serta menyediakan snapshot untuk dasbor. Template tersedia untuk twin fasilitas, pipa dan kilang, dan `DemoOilfield` merangkai lapangan minyak digital live yang lengkap hanya dengan satu pemanggilan.

## Fitur

- `TwinNode` (jenis, properti, atribut, binding telemetri, aset terkait), `TwinGraph` (hierarki, penelusuran `FlowsTo`/`Feeds` ke hulu/hilir, indeks tag)
- `DigitalTwinEngine`: `AttachScanner`, `AttachDriver`, `Ingest`; KPI (`AddKpi`, `AddUptimeKpi`), detektor anomali per tag, pembanding model dengan toleransi, aturan/peringatan; perekaman historian; work order prediktif otomatis (ambang anomali berturut-turut, cooldown, de-duplikasi); kesehatan node (Normal/Warning/Alarm/Offline dari alarm dan anomali terbaru); `TwinSnapshot` untuk dasbor
- Event: `AnomalyDetectedEvent`, `ModelDeviationEvent`, `TwinAlertEvent` (ditambah event alarm SCADA dan work order pada `EventBus` yang sama)
- `TwinKpis`: efisiensi produksi, intensitas flaring, intensitas energi (kWh/BOE), BOE, water cut
- Template: `FacilityTwin` (sumur + manifold + separator + kompresor + flare + pipa ekspor, analitik bawaan), `PipelineTwin` (segmen di antara sensor tekanan, delegate `LeakDetector` yang dapat diganti; bawaan: neraca volume + lokalisasi perpotongan gradien tekanan), `RefineryTwin` (unit proses dengan tag feed/produk/suhu, KPI yield/utilisasi)
- `DemoOilfield`: simulator → scanner + alarm → twin → historian (kompresi swinging door, water cut/BOE terhitung), aset ISO 14224, work order, rencana PM dan suku cadang; mode live (`StartAsync`) atau mode dipercepat yang deterministik (`StepAsync`/`RunAsync`); `InjectFault` untuk degradasi ESP, kebocoran pipa, trip kompresor, level separator tinggi dan slugging

## Mulai cepat

```csharp
using OilGas.DigitalTwin;

// Satu pemanggilan: lapangan minyak simulasi live untuk dasbor (60× waktu nyata)
await using var demo = await DemoOilfield.StartAsync(new DemoOilfieldOptions { WellCount = 6, TimeScale = 60 });
demo.Twin.AnomalyDetected += a => Console.WriteLine($"[{a.Timestamp:HH:mm}] anomaly {a.Tag} score {a.Score:F1} WO={a.WorkOrderId}");
await Task.Delay(TimeSpan.FromSeconds(5));
demo.InjectFault(DemoScenario.EspDegradation, target: 0, severity: 5);
demo.InjectFault(DemoScenario.PipelineLeak, severity: 1.5);
await Task.Delay(TimeSpan.FromSeconds(20));

TwinSnapshot snap = demo.GetSnapshot();
foreach (var (name, value) in snap.Kpis) Console.WriteLine($"{name,-24} {value,10:F1} {demo.Twin.KpiUnit(name)}");
foreach (var n in snap.Nodes) if (n.Health != NodeHealth.Normal) Console.WriteLine($"{n.Id}: {n.Health}");
foreach (var alert in snap.Alerts) Console.WriteLine($"ALERT {alert}");
var leak = demo.Pipeline.Evaluate(demo.Twin.State);
Console.WriteLine($"Leak: {leak.LeakSuspected} {leak.ImbalancePercent:F1} % near km {leak.EstimatedLocationKm:F1}");

// Deterministik (pengujian/CLI): bangun, lalu majukan waktu simulasi
await using var sim = DemoOilfield.Create(new DemoOilfieldOptions { RandomUpsets = false });
await sim.RunAsync(TimeSpan.FromHours(6), TimeSpan.FromSeconds(10));
var oil = sim.Historian.Totalize("FIELD.QO", sim.SimulationTime.AddHours(-6), sim.SimulationTime);
Console.WriteLine($"Oil produced in 6 h: {oil:F0} bbl");
```

## API utama

| Tipe | Anggota utama |
|---|---|
| `TwinGraph`, `TwinNode` | `AddNode(node, parentId)`, `Bind`, `Connect(src, tgt, type)`, `Get`, `Children`, `OfKind`, `Downstream`, `Upstream`, `FindByTag`, `Tags`; `TwinNode.Bind(signal, tag, unit)`, `WithProperty`, `AssetId` |
| `DigitalTwinEngine` | `DigitalTwinEngine(graph, bus, historian, workOrders, alarms)`, `AttachScanner`, `AttachDriver`, `Ingest`, `AddKpi`, `AddUptimeKpi`, `AddAnomalyDetector`, `AddAnomalyDetectors`, `AddModelComparator`, `AddRule`, `EvaluateKpis`, `EvaluateModels`, `GetSnapshot`, `RecentAnomalies`, `State`, `TelemetryUpdated`, `AnomalyDetected` |
| `TwinState` | `Value(tag)`, `TryGet`, `Sum`, `Now`, `Snapshot()` |
| `TwinSnapshot`, `NodeSnapshot` | `Kpis`, `Nodes` (kesehatan, telemetri), `RecentAnomalies`, `Models`, `ActiveAlarms`, `Alerts` |
| `FacilityTwin` | `Create(wellCount, name, includePipeline)`, `AddDefaultAnalytics(engine, wellCount)`, `EspAssetId(i)` |
| `PipelineTwin` | `Create(id, sensorCount, lengthKm, graph, parentId)`, `FromGraph`, `Evaluate(state)`, `LeakDetector`, `Attach(engine)` |
| `RefineryTwin` | `Create(name, params units)`, `AddDefaultAnalytics(engine)` |
| `DemoOilfield` | `Create(options)`, `StartAsync(options)`, `Start`, `StopAsync`, `StepAsync(dt)`, `RunAsync(duration, step)`, `InjectFault(DemoScenario, target, severity)`, `ClearFaults`, `GetSnapshot`, `GetMaintenanceKpis`; `Driver`, `Tags`, `Alarms`, `Scanner`, `Historian`, `Assets`, `WorkOrders`, `Inventory`, `PmScheduler`, `Graph`, `Twin`, `Pipeline` |

## Referensi

- ISO 23247 (2021), *Digital twin framework for manufacturing* (konsep)
- Grieves, M., Vickers, J. (2017), *Digital Twin: Mitigating Unpredictable, Undesirable Emergent Behavior in Complex Systems*
- API RP 1130 (2022), *Computational Pipeline Monitoring for Liquids* (deteksi kebocoran berbasis neraca volume)

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
