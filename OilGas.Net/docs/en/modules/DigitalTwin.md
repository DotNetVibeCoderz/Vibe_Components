# OilGas.DigitalTwin

## Overview

`OilGas.DigitalTwin` ties the operations stack together. A `TwinGraph` models fields, facilities, wells, equipment, pipelines and process units with telemetry bindings to SCADA tags and typed relationships (containment, flow topology). The `DigitalTwinEngine` ingests live data from a `ScadaScanner` or push drivers, keeps the current state, records to the historian, runs per-tag anomaly detectors from `OilGas.AI` (raising events and optionally creating predictive work orders in `OilGas.AssetManagement`), evaluates KPIs, physics-model comparators (predicted vs. actual) and rules, and exposes dashboard snapshots. Templates build facility, pipeline and refinery twins, and `DemoOilfield` wires a complete live digital oilfield in one call.

## Features

- `TwinNode` (kind, properties, attributes, telemetry bindings, linked asset), `TwinGraph` (hierarchy, `FlowsTo`/`Feeds` traversal upstream/downstream, tag index)
- `DigitalTwinEngine`: `AttachScanner`, `AttachDriver`, `Ingest`; KPIs (`AddKpi`, `AddUptimeKpi`), anomaly detectors per tag, model comparators with tolerance, rules/alerts; historian recording; automatic predictive work orders (consecutive-anomaly threshold, cooldown, de-duplication); node health (Normal/Warning/Alarm/Offline from alarms and recent anomalies); `TwinSnapshot` for dashboards
- Events: `AnomalyDetectedEvent`, `ModelDeviationEvent`, `TwinAlertEvent` (plus SCADA alarm and work-order events on the same `EventBus`)
- `TwinKpis`: production efficiency, flaring intensity, energy intensity (kWh/BOE), BOE, water cut
- Templates: `FacilityTwin` (wells + manifold + separator + compressor + flare + export pipeline, default analytics), `PipelineTwin` (segments between pressure sensors, pluggable `LeakDetector` delegate; default volume balance + pressure-gradient-intersection localisation), `RefineryTwin` (process units with feed/product/temperature tags, yield/utilisation KPIs)
- `DemoOilfield`: simulator → scanner + alarms → twin → historian (swinging-door compressed, calculated water cut/BOE), ISO 14224 assets, work orders, PM plans and spare parts; live mode (`StartAsync`) or deterministic accelerated mode (`StepAsync`/`RunAsync`); `InjectFault` for ESP degradation, pipeline leak, compressor trip, separator high level and slugging

## Quick start

```csharp
using OilGas.DigitalTwin;

// One call: live simulated oilfield for a dashboard (60× real time)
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

// Deterministic (tests/CLI): build, then step simulated time
await using var sim = DemoOilfield.Create(new DemoOilfieldOptions { RandomUpsets = false });
await sim.RunAsync(TimeSpan.FromHours(6), TimeSpan.FromSeconds(10));
var oil = sim.Historian.Totalize("FIELD.QO", sim.SimulationTime.AddHours(-6), sim.SimulationTime);
Console.WriteLine($"Oil produced in 6 h: {oil:F0} bbl");
```

## Key API

| Type | Key members |
|---|---|
| `TwinGraph`, `TwinNode` | `AddNode(node, parentId)`, `Bind`, `Connect(src, tgt, type)`, `Get`, `Children`, `OfKind`, `Downstream`, `Upstream`, `FindByTag`, `Tags`; `TwinNode.Bind(signal, tag, unit)`, `WithProperty`, `AssetId` |
| `DigitalTwinEngine` | `DigitalTwinEngine(graph, bus, historian, workOrders, alarms)`, `AttachScanner`, `AttachDriver`, `Ingest`, `AddKpi`, `AddUptimeKpi`, `AddAnomalyDetector`, `AddAnomalyDetectors`, `AddModelComparator`, `AddRule`, `EvaluateKpis`, `EvaluateModels`, `GetSnapshot`, `RecentAnomalies`, `State`, `TelemetryUpdated`, `AnomalyDetected` |
| `TwinState` | `Value(tag)`, `TryGet`, `Sum`, `Now`, `Snapshot()` |
| `TwinSnapshot`, `NodeSnapshot` | `Kpis`, `Nodes` (health, telemetry), `RecentAnomalies`, `Models`, `ActiveAlarms`, `Alerts` |
| `FacilityTwin` | `Create(wellCount, name, includePipeline)`, `AddDefaultAnalytics(engine, wellCount)`, `EspAssetId(i)` |
| `PipelineTwin` | `Create(id, sensorCount, lengthKm, graph, parentId)`, `FromGraph`, `Evaluate(state)`, `LeakDetector`, `Attach(engine)` |
| `RefineryTwin` | `Create(name, params units)`, `AddDefaultAnalytics(engine)` |
| `DemoOilfield` | `Create(options)`, `StartAsync(options)`, `Start`, `StopAsync`, `StepAsync(dt)`, `RunAsync(duration, step)`, `InjectFault(DemoScenario, target, severity)`, `ClearFaults`, `GetSnapshot`, `GetMaintenanceKpis`; `Driver`, `Tags`, `Alarms`, `Scanner`, `Historian`, `Assets`, `WorkOrders`, `Inventory`, `PmScheduler`, `Graph`, `Twin`, `Pipeline` |

## References

- ISO 23247 (2021), *Digital twin framework for manufacturing* (concepts)
- Grieves, M., Vickers, J. (2017), *Digital Twin: Mitigating Unpredictable, Undesirable Emergent Behavior in Complex Systems*
- API RP 1130 (2022), *Computational Pipeline Monitoring for Liquids* (volume balance leak detection)

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
