<p align="center"><img src="assets/icon-128.png" width="96" alt="OilGas.Net logo" /></p>

<h1 align="center">OilGas.Net</h1>
<p align="center"><b>Unified Open Platform for Upstream, Midstream, Downstream & Digital Oilfield on .NET 10 + Rust</b><br/>
<i>Platform terbuka terpadu untuk hulu, midstream, hilir & lapangan digital di atas .NET 10 + Rust</i></p>

<p align="center">Made by <b>Gravicode Studios</b>, led by <b>Kang Fadhil</b> · <i>Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil</i></p>

<p align="center">35 libraries · Rust native engine with GPU kernels · 41 live Gallery use cases (Blazor + Avalonia) · TwinHub hosted twin · MAUI field app · OpenXR twin viewer · CLI · templates · 524 tests</p>

---

OilGas.Net is an open-source ecosystem of .NET libraries covering the whole oil & gas value chain: seismic and well logs,
PVT and reservoir simulation, drilling engineering, production optimisation, pipelines and flow assurance, process
plants and refineries, SCADA, historian, maintenance, AI and digital twins. The heavy numerics run on a Rust engine,
and every native kernel has a managed fallback.

*OilGas.Net adalah ekosistem library .NET open source untuk seluruh rantai nilai migas: seismik dan log sumur, PVT dan
simulasi reservoir, pemboran, optimasi produksi, pipa dan flow assurance, pabrik proses dan kilang, SCADA, historian,
pemeliharaan, AI dan digital twin. Komputasi berat berjalan di mesin Rust dengan fallback managed.*

![OilGas.Net Gallery (web) — the value chain drawn as a borehole through the strata](docs/images/gallery-web-home.png)

## Contents / Daftar isi
[Libraries](#libraries--library) · [Quick start](#quick-start--mulai-cepat) · [Gallery](#gallery) · [CLI](#cli) ·
[Templates](#templates) · [Rust engine](#rust-native-engine--mesin-native-rust) · [Build & test](#build--test) ·
[Documentation](#documentation--dokumentasi) · [Roadmap](PLAN.md) · [Progress](Progress.md)

## Libraries / Library

| Value chain | Package | What it does |
|---|---|---|
| **Platform** | [`OilGas.Core`](docs/en/modules/Core.md) | Oilfield units & `Quantity`, constants, domain events, plugins, time series, JSON |
| | [`OilGas.Math`](docs/en/modules/Math.md) | Linear algebra, root finding, Nelder-Mead / Levenberg-Marquardt / PSO, Kalman, statistics (P90/P50/P10), distributions |
| | [`OilGas.Physics`](docs/en/modules/Physics.md) | Dimensionless numbers, friction factors, water/brine properties, heat transfer, hydrostatics |
| | [`OilGas.Interop.Rust`](docs/en/modules/Interop.Rust.md) | Rust native engine: EOS, flash, SEG-Y IBM floats, AGC, Poisson SOR, sparse PCG, Nelder-Mead |
| | [`OilGas.Visualization`](docs/en/modules/Visualization.md) | SVG charts, heatmaps, well-log layouts, seismic wiggle, colormaps, 3D scene model, HTML reports |
| | [`OilGas.CFD`](docs/en/modules/CFD.md) | Convection-diffusion, heat conduction, Poisson, Navier-Stokes (projection), Darcy flow + streamlines |
| **Exploration** | [`OilGas.Exploration`](docs/en/modules/Exploration.md) | SEG-Y rev1/rev2 read/write, 3D geometry, SEG-D headers, survey geometry, **ZGY reader/writer** (pure C#), OpenVDS bridge |
| | [`OilGas.Seismic`](docs/en/modules/Seismic.md) | Wavelets, well tie, FFT filters, AGC, NMO/semblance/Dix, Kirchhoff migration, attributes, horizon tracking |
| | [`OilGas.Geology`](docs/en/modules/Geology.md) | Surfaces, 3D grids, variograms, kriging, SGS/SIS, structural modelling, volumetrics, GRDECL |
| **Reservoir** | [`OilGas.WellLog`](docs/en/modules/WellLog.md) | LAS 2.0/3.0, DLIS, petrophysics (Archie, Simandoux, **Indonesia**, Waxman-Smits), net pay |
| | [`OilGas.Thermo`](docs/en/modules/Thermo.md) | Components, C7+ characterisation, Peng-Robinson/SRK, flash, saturation pressures, black-oil PVT |
| | [`OilGas.Reservoir`](docs/en/modules/Reservoir.md) | Volumetrics (1P/2P/3P), material balance, aquifers, well test, Buckley-Leverett, **IMPES black-oil simulator**, EOR, history matching |
| **Drilling** | [`OilGas.Drilling`](docs/en/modules/Drilling.md) | Surveys & trajectory design, anti-collision, torque & drag, hydraulics, casing design, kill sheet, ROP/MSE |
| **Production** | [`OilGas.Production`](docs/en/modules/Production.md) | IPR, Beggs-Brill / Hagedorn-Brown VLP, nodal analysis, decline curves, ESP / gas lift / rod pump / PCP |
| **Midstream** | [`OilGas.Pipeline`](docs/en/modules/Pipeline.md) | Liquid & gas hydraulics, networks, water hammer (MOC), gas transients, leak detection, B31.8/B31G |
| | [`OilGas.FlowAssurance`](docs/en/modules/FlowAssurance.md) | Hydrates & inhibitors, wax, asphaltene, flow regimes, severe slugging, erosion, CO₂ corrosion |
| | [`OilGas.GIS`](docs/en/modules/GIS.md) | Geodesy, UTM (Indonesian zones), datums, GeoJSON/KML, spatial index, pipeline chainage, web tiles |
| **Downstream** | [`OilGas.Process`](docs/en/modules/Process.md) | Sequential-modular flowsheets with recycle, unit operations, column shortcut, equipment sizing |
| | [`OilGas.Refinery`](docs/en/modules/Refinery.md) | Crude assays, ADU/VDU/FCC/HCK/reformer/coker, blending, specs, LP crude-slate optimisation |
| **Digital oilfield** | [`OilGas.SCADA`](docs/en/modules/SCADA.md) | Tags, ISA-18.2 alarms, scanner, Modbus TCP/RTU, MQTT, **Sparkplug B protobuf**, DNP3 codec, **OPC UA binary client + server with security** (Basic256Sha256 / Aes256-RsaPss, certificates, user tokens), field simulator |
| | [`OilGas.Historian`](docs/en/modules/Historian.md) | Swinging-door/deadband compression, Gorilla file storage, aggregates, LTTB, calculated tags |
| | [`OilGas.AssetManagement`](docs/en/modules/AssetManagement.md) | ISO 14224 registry, work orders, PM, spares (EOQ), RBI, corrosion life, Weibull, KPIs |
| | [`OilGas.AI`](docs/en/modules/AI.md) | Pure C# ML, forecasting, failure prediction, ROP optimisation, virtual flow meter, **LLM copilot with tools** |
| | [`OilGas.DigitalTwin`](docs/en/modules/DigitalTwin.md) | Twin graph, live engine, KPIs, anomaly → work order, facility/pipeline/refinery twins, demo oilfield |
| | [`OilGas.Autonomy`](docs/en/modules/Autonomy.md) | Safety envelope + action guard, RL (RLNet DQN) and optimiser policies driving chokes/ESPs on the twin, LLM operations agent (Advisory / Supervised / Autonomous) |
| | [`OilGas.TwinServer`](docs/en/modules/TwinServer.md) | Multi-field twin hosting: per-field scan loops, REST API, SignalR hub, JWT/cookie auth, Viewer/Operator/Engineer/Admin roles, audit trail |
| **Simulation & HPC** | [`OilGas.Simulation`](docs/en/modules/Simulation.md) | Fully implicit two- and **three-phase** black-oil with dissolved gas, **CPR** preconditioner, IMPEC compositional (Peng-Robinson flash per cell), wellbore–reservoir coupling with tubing VLP |
| | [`OilGas.Hpc`](docs/en/modules/Hpc.md) | Two-level Schwarz domain decomposition, TCP coordinator/worker cluster with job reassignment, distributed Monte Carlo, ES-MDA history matching |
| **Interop** | [`OilGas.Interop.Formats`](docs/en/modules/InteropFormats.md) | Eclipse/OPM Flow decks (read, write, run), DWSIM flowsheet XML, OpenFOAM case export — **validated against real OPM, DWSIM and OpenFOAM files** |
| | [`OilGas.Integrations.*`](docs/en/modules/Integrations.md) | Bridges to the DotNetVibeCoderz ecosystem: GeoPandas.Net, Cesium.Net, IoTCom.Net, GDAL.Net, GravicodeScience, HF.Net |

## Quick start / Mulai cepat

```bash
dotnet add package OilGas.Production    # brings OilGas.Thermo, OilGas.Physics, OilGas.Core and OilGas.Math
```

```csharp
using OilGas.Production;
using OilGas.Thermo;

var fluid = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 600, temperatureF: 200);
var ipr   = new CompositeVogelIpr(ReservoirPressurePsia: 3500, BubblePointPsia: fluid.BubblePointPsia, ProductivityIndex: 2.5);
var well  = new WellSystem(ipr, fluid, new TubingString(LengthFt: 8000, InnerDiameterIn: 2.441), new BeggsBrill(),
                           wellheadPressurePsia: 200, wellheadTemperatureF: 100, bottomholeTemperatureF: 200, waterCut: 0.3);

var op = well.Solve();
Console.WriteLine($"Well flows {op.Rate:N0} STB/d at {op.FlowingPressurePsia:N0} psia");   // ≈ 2,550 STB/d at 2,478 psia
```

More: [Getting started](docs/en/GettingStarted.md) · [Memulai](docs/id/GettingStarted.md).

## Gallery

The Gallery shows every library through live, editable use cases, each with its C# code. It ships as a **Blazor
Server** web app (Three.js 3D) and an **Avalonia** desktop app (ThreeNet 3D), and both render the same use-case
catalog (`apps/OilGas.Gallery.Shared`).

*Galeri menampilkan setiap library lewat use case yang bisa diubah langsung, lengkap dengan kode C#-nya, dalam versi
web (Blazor + Three.js) dan desktop (Avalonia + ThreeNet).*

The look follows the **ISA-101 high-performance HMI** convention used in control rooms: neutral greys, with colour
reserved for meaning (amber = attention, red = critical). Navigation is a **stratigraphic depth column**: surface
facilities at the top, the reservoir and seismic below, and the platform internals at the "basement".

```bash
dotnet run --project apps/OilGas.Gallery.Web          # then open the URL it prints
dotnet run --project apps/OilGas.Gallery.Desktop
```

| | |
|---|---|
| ![Live digital oilfield](docs/images/gallery-web-live.png) **Live field**: SCADA → alarms → historian → twin → anomalies → work orders | ![Waterflood simulation](docs/images/gallery-web-waterflood.png) **Waterflood**: IMPES black-oil simulator, Rust pressure solver, 3D saturation |
| ![Petrophysics](docs/images/gallery-web-petrophysics.png) **Petrophysics**: Indonesia equation, composite log, pay zones | ![Nodal analysis](docs/images/gallery-web-nodal.png) **Nodal analysis**: composite Vogel × Beggs & Brill |
| ![Seismic](docs/images/gallery-web-seismic.png) **SEG-Y & processing**: bandpass, AGC, migration | ![Geological modelling](docs/images/gallery-web-geomodel.png) **Geomodelling**: kriging, SGS, 3D structure |
| ![Well planning](docs/images/gallery-web-well-planning.png) **Well planning**: trajectory, anti-collision, 3D | ![Refinery](docs/images/gallery-web-refinery.png) **Refinery**: unit chain, pools, LP crude slate |
| ![Gas pipeline](docs/images/gallery-web-gas-pipeline.png) **Gas pipeline**: P/T profile, 3D pressure tube | ![ROP optimisation](docs/images/gallery-web-rop.png) **AI**: random-forest ROP map + PSO optimum |
| ![Desktop Gallery — waterflood in ThreeNet](docs/images/gallery-desktop-waterflood.png) **Desktop (Avalonia + ThreeNet)** | ![Desktop live field](docs/images/gallery-desktop-live.png) **Desktop live field** |
| ![GPU migration](docs/images/gallery-web-gpu.png) **GPU (wgpu) Kirchhoff migration**: ≈20× faster than managed .NET | ![Fully implicit vs IMPES](docs/images/gallery-web-fully-implicit.png) **Fully implicit vs IMPES**: same answer, 300-day steps |
| ![Compositional](docs/images/gallery-web-compositional.png) **Compositional CO₂ injection**: Peng-Robinson flash per cell | ![Autonomy](docs/images/gallery-web-autonomy.png) **Autonomous optimisation** inside a safety envelope |
| ![OPC UA](docs/images/gallery-web-opcua.png) **OPC UA** binary server + client on the simulated field | ![HPC](docs/images/gallery-web-hpc.png) **HPC**: two-level Schwarz domain decomposition |

### TwinHub: hosted digital twin

| | |
|---|---|
| ![TwinHub overview](docs/images/twinhub-overview.png) | ![TwinHub dashboard (Operator)](docs/images/twinhub-dashboard-operator.png) |

`apps/OilGas.TwinHub` runs several oilfields at once. Each field is either a simulation or wired to Modbus / MQTT / OPC UA.
It serves a REST API, a SignalR hub and a role-based HMI. Viewers see; Operators acknowledge alarms and write set-points
inside the safety envelope; Engineers change limits and autonomy; Admins manage users and faults. Every write is audited.
See [docs/en/TwinHub.md](docs/en/TwinHub.md).

### Field app (.NET MAUI) and XR twin viewer

| | | |
|---|---|---|
| ![Field app — field status](docs/images/fieldapp-home-tablet.png) | ![Field app — operator rounds](docs/images/fieldapp-rounds.png) | ![XR viewer — facility twin](docs/images/xr-viewer-field.png) |

- **`apps/OilGas.FieldApp`** is a .NET MAUI tablet/phone app for operators: live field status and alarm acknowledgement,
  operator rounds with limits that raise work orders, offline engineering calculators and well trends.
  It runs on Windows (verified) and Android (builds an APK). See [docs/en/FieldApp.md](docs/en/FieldApp.md).
- **`apps/OilGas.XrViewer`** is a ThreeNet twin viewer with a live KPI/alarm HUD and four scenes. It has a desktop
  mode (verified) and renders to OpenXR headsets through ThreeNet 0.13.1 `XrSession` (D3D12/Vulkan swapchain;
  not yet run on a headset). See [docs/en/XrViewer.md](docs/en/XrViewer.md).

The **engineering copilot** (`/copilot`) connects to any OpenAI-compatible endpoint, including Azure OpenAI.
It calls OilGas.Net models as tools: ESP failure risk, ROP optimisation, permeability from logs and Arps forecasts.
Configure it with `OILGAS_LLM_API_KEY`, `OILGAS_LLM_BASE_URL` and `OILGAS_LLM_MODEL`.

## CLI

```bash
dotnet tool install -g OilGas.Cli
oilgas info                                   # version, Rust engine status, credits
oilgas units convert 3000 psi bar
oilgas pvt --api 35 --gor 600 --csv > pvt.csv
oilgas nodal --pr 3500 --pi 2.5 --tubing-id 2.441
oilgas decline production.csv --limit 25
oilgas las interpret samples/data/well-A1.las --sw-model Indonesia --out interpreted.las
oilgas segy samples/data/synthetic-2d.sgy
oilgas survey --horizontal --kop 2500 --bur 3 --tvd 8000 --disp 3500 --csv
oilgas volumetrics --area-p90 800 --area-p10 2400
oilgas hydrate --p 1200 --t 45 --inhibitor MEG
oilgas pipeline gas --length 75 --id 381 --q 3.5
oilgas pipeline integrity --od 406.4 --wt 12.7 --depth 4 --defect-length 150
oilgas refinery --crude Minas --rate 80000
oilgas field --hours 2 --fault EspDegradation
oilgas copilot "Optimise WOB and RPM at 8,500 ft, UCS 18 ksi, 10.5 ppg, 550 gpm"
oilgas native bench --size 128
oilgas deck run SPE1.DATA                     # Eclipse/OPM deck → OilGas.Net simulator
oilgas opcua serve --port 4840                # simulated field as an OPC UA server
oilgas opcua browse opc.tcp://localhost:4840 --node "ns=2;s=Tags"
OilGas.Hpc.Worker --coordinator host:5300     # join an OilGas.Hpc cluster
```

## Templates

```bash
dotnet new install OilGas.Templates
dotnet new oilgas-console  -n MyWellStudy      # PVT + nodal + forecast + HTML report
dotnet new oilgas-blazor   -n MyDashboard      # Blazor HMI dashboard with a live trend
dotnet new oilgas-avalonia -n MyDesktopTool    # Avalonia desktop app with a nodal chart
dotnet new oilgas-plugin   -n MyCalculators    # IOilGasPlugin calculator library
```

## Rust native engine / Mesin native Rust

`native/oilgas-native` is a dependency-free Rust `cdylib` with five modules: **Thermo** (batch cubic-EOS Z,
Rachford-Rice), **Seismic** (IBM↔IEEE floats, convolution, multi-threaded AGC), **CFD** (red-black SOR Poisson),
**Reservoir** (Jacobi-PCG on CSR, Buckley-Leverett) and **Optimizer** (Nelder-Mead calling back into .NET).
`OilGas.Interop.Rust` binds them with source-generated `LibraryImport` (NativeAOT-ready). The project build runs
`cargo build --release` when Rust is installed and copies the binary into the output and the NuGet package
(`runtimes/<rid>/native`). Without Rust, the identical managed implementations are used.

`oilgas native bench` measures roughly 6–7× faster Poisson solves than the managed fallback, and the reservoir
simulator in the Gallery uses the Rust PCG for its pressure equation.

**GPU kernels** (Cargo feature `gpu`, wgpu on DX12, Vulkan or Metal) add Kirchhoff migration and a Jacobi-PCG on CSR.
The PCG runs in f32 on the GPU inside an f64 refinement loop, so it still reaches 1e-10 residuals.
`NativeGpu.IsAvailable` reports the adapter. Calls fall back to the Rust CPU kernel and then to managed .NET.

| Workload (i7-8650U, Intel UHD 620) | Managed .NET | Rust CPU | Rust GPU |
|---|---|---|---|
| Kirchhoff, 240 traces × 1000 samples | ≈ 500 ms | ≈ 280 ms | ≈ 19 ms |
| CSR PCG, 99,856 cells, tol 1e-8 | ≈ 6.5 s | ≈ 2.8 s | ≈ 1.9 s |

## Build & test

Requirements: .NET SDK 10 and, optionally, Rust stable (without it, the managed fallbacks are used).

```bash
cd native/oilgas-native && cargo test --release --features gpu && cd ../..   # Rust kernels (GPU tests skip without an adapter)
dotnet build OilGas.Net.slnx
dotnet test  OilGas.Net.slnx                                     # 524 .NET tests in 13 projects
dotnet test tests/OilGas.Fluids.Tests --filter "FullyQualifiedName~Thermo"   # a subset
```

| Test project | Covers | Tests |
|---|---|---|
| `OilGas.Core.Tests` | Core, Math, Rust interop + GPU + Krylov parity | 61 |
| `OilGas.Fluids.Tests` | Physics, Thermo, Production, FlowAssurance | 55 |
| `OilGas.Subsurface.Tests` | WellLog, Exploration (incl. ZGY), Seismic, Geology | 60 |
| `OilGas.Engineering.Tests` | Drilling, Reservoir, GIS | 41 |
| `OilGas.Facilities.Tests` | Process, Refinery, Pipeline, CFD | 40 |
| `OilGas.Operations.Tests` | SCADA (incl. OPC UA security, Sparkplug B), Historian, AssetManagement, AI, DigitalTwin | 81 |
| `OilGas.Simulation.Tests` | Fully implicit (2- and 3-phase), CPR, compositional, wellbore coupling | 21 |
| `OilGas.Hpc.Tests` | Schwarz, cluster (incl. worker failure), distributed MC, ES-MDA | 17 |
| `OilGas.Autonomy.Tests` | Safety envelope, RL env, controller, LLM operations agent | 19 |
| `OilGas.Interop.Tests` | Eclipse decks, DWSIM, OpenFOAM (incl. real files) | 39 |
| `OilGas.Integrations.Tests` | GeoPandas, Cesium, IoTCom, GDAL, Science, HuggingFace | 14 |
| `OilGas.Gallery.Tests` | Every Gallery use case + live field (smoke + sanity) | 43 |
| `OilGas.TwinServer.Tests` | TwinHub auth/roles, fields, set-points, alarms, audit, hub | 33 |

Releases: pushing a tag `oilgas-net-vX.Y.Z` in the Vibe_Components monorepo builds the Rust engine for five runtimes and publishes every package to NuGet (`.github/workflows/oilgas-net.yml`). Locally, `./build/publish-nuget.ps1` builds the Rust engine and packs all libraries, the CLI tool and the templates
into `./artifacts`. With `-Push -ApiKeyFile <path>` it publishes them; the API key is read at run time and never
stored in the repository. Screenshots are produced with `build/screenshot.ps1` (web) and
`OilGas.Gallery.Desktop --demo <TAG> --screenshot <file>` (desktop).

## Documentation / Dokumentasi

- **English**: [docs/en](docs/en/README.md): getting started, architecture, Gallery, CLI, templates, tutorials, 24 module references
- **Bahasa Indonesia**: [docs/id](docs/id/README.md): panduan memulai, arsitektur, galeri, CLI, template, tutorial, 24 referensi modul
- Roadmap: [PLAN.md](PLAN.md) · Progress: [Progress.md](Progress.md)

## License

MIT © 2026 Gravicode Studios. **Made by Gravicode Studios, led by Kang Fadhil.**
*Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
