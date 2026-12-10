# Architecture

```text
┌──────────────────────────────────────────── Apps ─────────────────────────────────────────────┐
│ Gallery.Web (Blazor Server + Three.js)   Gallery.Desktop (Avalonia + ThreeNet)   oilgas CLI   │
│                       └──────── Gallery.Shared (use-case catalog, LiveField) ────────┘         │
├──────────────────────────────────────── Domain libraries ─────────────────────────────────────┤
│ Exploration  Seismic  Geology │ WellLog  Thermo  Reservoir │ Drilling │ Production  FlowAssur. │
│ Pipeline  GIS │ Process  Refinery │ SCADA  Historian  AssetManagement  AI  DigitalTwin  CFD    │
├──────────────────────────────────────────── Platform ─────────────────────────────────────────┤
│ Core (units, events, plugins, time series, JSON)   Math (OilGas.Numerics)   Physics           │
│ Visualization (SVG, 3D scene model, reports)       Interop.Rust ── P/Invoke ──► oilgas_native  │
└────────────────────────────────────────────────────────────────────────────────────────────────┘
```

## Dependency rules
- Every domain library depends only on **Core** and **Math**, plus a domain dependency where it is essential:
  - Production and FlowAssurance → Thermo, Physics
  - Seismic → Exploration (`SeismicVolume`)
  - DigitalTwin → SCADA, Historian, AssetManagement, AI
- Domain libraries never reference `Interop.Rust`. Native acceleration plugs in through small seams:
  - `IPressureSolver` (reservoir simulator)
  - `ICfdKernel` (CFD Poisson solves)
  - `ITransientKernel` (pipeline transients)

  The Gallery's `RustPressureSolver` shows the pattern in about 10 lines.
- `OilGas.Math` uses the namespace **`OilGas.Numerics`**. A namespace named `OilGas.Math` would shadow `System.Math`
  inside every `OilGas.*` namespace.

## Design rules
| Rule | Why |
|---|---|
| Oilfield units are explicit in parameter names | Engineering code fails silently on unit mistakes |
| Results are immutable `record`s | Easy to log, compare, serialize and cache |
| No reflection in libraries; `Utf8JsonWriter` / source-generated JSON; `LibraryImport` | NativeAOT and trimming (`IsAotCompatible=true`) |
| Spans, struct-of-arrays and `ArrayPool` in hot paths | Seismic volumes and time series are large |
| Every native kernel has a managed twin with a parity test | The packages work everywhere; Rust is a speed-up, not a requirement |
| Correlations cite their source in XML docs; tests check textbook values | Traceability for engineers |

## The Rust engine
`native/oilgas-native` is a `cdylib` with a C ABI. Every function:
- takes pointers and lengths;
- validates its inputs;
- returns a status code and never panics across FFI (`panic = "abort"`);
- never allocates memory that the caller must free.

`NativeEngine` installs a `DllImportResolver` that probes `runtimes/<rid>/native/`, the app folder and
`OILGAS_NATIVE_PATH`. The `OilGas.Interop.Rust` project build runs cargo and packs the binary into the NuGet package.
See [Interop.Rust](modules/Interop.Rust.md).

## Digital oilfield data flow
```text
SimulatedOilfieldDriver / ModbusDriver / MqttDriver / OpcUaDriver
        │ (IScadaDriver)
        ▼
  ScadaScanner ──► TagDatabase ──► AlarmEngine (ISA-18.2) ──► EventBus
        │                                               │
        ▼                                               ▼
  ProcessHistorian (swinging door, Gorilla)     DigitalTwinEngine ──► KPIs, model residuals
                                                        │
                                   streaming anomaly detectors (OilGas.AI)
                                                        │
                                           WorkOrderManager (AssetManagement)
```

## Gallery architecture
Each use case is a `Demo` subclass in `apps/OilGas.Gallery.Shared`. It has a tag, a stratum, parameters, a `Run`
method that returns a `DemoResult` (readouts, charts, heatmaps, logs, tables, 3D scene) and sample code.
- The **web** app renders results with `SvgRenderer` and Three.js (`wwwroot/js/oilgas-three.js`). It runs
  calculations off the circuit thread and caches deterministic results, so prerender and interactivity share one computation.
- The **desktop** app renders the same results with Svg.Skia and ThreeNet (`ThreeNetSceneBuilder`).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
