# OilGas.Net Gallery

The Gallery is the living showcase of OilGas.Net. Every use case runs the real library with editable inputs and shows
its C# code. It ships in two flavours built on one catalog:

| | Web | Desktop |
|---|---|---|
| Project | `apps/OilGas.Gallery.Web` | `apps/OilGas.Gallery.Desktop` |
| UI | Blazor Server (.NET 10) | Avalonia 12 |
| Charts | Inline SVG (`OilGas.Visualization`) | Svg.Skia |
| 3D | Three.js (bundled, works offline) | ThreeNet |
| Run | `dotnet run --project apps/OilGas.Gallery.Web` | `dotnet run --project apps/OilGas.Gallery.Desktop` |

![Web Gallery home](../images/gallery-web-home.png)

## Design
The Gallery follows the **ISA-101 high-performance HMI** convention used in modern control rooms:
- neutral console greys;
- colour only when it means something (amber = attention, red = critical, green = within limits);
- monospaced numeric readouts with units.

Navigation is a **stratigraphic column**. Surface facilities sit at 0 m. Below them come midstream and downstream,
then the overburden (drilling), the reservoir sand (reservoir & production), the carbonate (exploration) and the
basement (platform internals). Type: Barlow Condensed (display), IBM Plex Sans (body), IBM Plex Mono (values and tags).

## Use cases
Tags encode module and number (e.g. `PR-270` = Production use case 270).

| Stratum | Tag | Use case |
|---|---|---|
| Digital oilfield | OF-001 | **Live field**: SCADA → alarms → historian → twin → anomalies → work orders, with fault injection |
| | AI-900 | **Engineering copilot**: LLM with OilGas.Net tools (OpenAI-compatible / Azure OpenAI) |
| | OF-010 | Historian compression (swinging door / deadband, Gorilla) |
| | OF-020 | Reliability & RBI (Weibull, API 580/581) |
| | OF-030 | Modbus TCP round trip (loopback server + client) |
| | OF-040 | OPC UA binary server + client on the simulated field |
| | OF-050 | Autonomous optimisation inside a safety envelope (baseline vs random vs optimiser) |
| | AI-910 | Drilling ROP optimisation (random forest + PSO) |
| | AI-920 | ESP failure prediction |
| | AI-930 | ML production forecast with P10–P90 band |
| Midstream | MS-310 | Field map & pipeline route (East Kalimantan, UTM 50S) |
| | MS-320 | Hydrate risk & inhibition |
| | MS-330 | Gas pipeline hydraulics (3D pressure tube) |
| | MS-340 | Surge analysis (water hammer, MOC) |
| | MS-350 | Pipeline leak detection (CUSUM + NPW) |
| Downstream | DS-510 | Gas processing flowsheet (recycle, Wegstein) |
| | DS-520 | Refinery model & LP crude slate |
| Drilling | DR-110 | Well trajectory planning & anti-collision (3D) |
| | DR-120 | Torque & drag |
| | DR-130 | Drilling hydraulics |
| | DR-140 | Well control kill sheet |
| Reservoir & production | RS-200 | Petrophysical interpretation (Indonesia equation) |
| | RS-250 / RS-260 | Black-oil PVT · EOS phase envelope & flash |
| | PR-270 / PR-280 / PR-290 | Nodal analysis · decline curves · ESP design |
| | RS-210 | Probabilistic volumetrics (1P/2P/3P) |
| | RS-220 | Waterflood simulation (IMPES + Rust PCG, 3D) |
| | RS-230 / RS-240 | Buckley-Leverett & Welge · pressure build-up test |
| | RS-300 | Eclipse / OPM deck round trip and run |
| | RS-310 / RS-320 | Fully implicit vs IMPES · compositional CO₂ injection |
| Exploration | EX-410 | SEG-Y & seismic processing |
| | EX-420 | Attributes & horizon tracking |
| | EX-430 | Synthetic seismogram |
| | EX-440 | Geological modelling (kriging, SGS, 3D) |
| Platform | PL-010 | Rust native engine benchmark |
| | PL-020 | Oilfield units |
| | PL-030 | CFD solvers (lid-driven cavity vs Ghia, Darcy streamlines) |
| | PL-040 | GPU seismic migration (wgpu vs Rust CPU vs managed) |
| | PL-050 | HPC domain decomposition (two-level Schwarz) |

## Adding a use case
1. Create a class deriving from `Demo` in `apps/OilGas.Gallery.Shared/Demos`. Give it a tag, title, module, stratum,
   summary (EN + ID), parameters and code, and implement `Run(IReadOnlyDictionary<string,double>)`.
2. Register it in `DemoRegistry.cs`.
3. `dotnet test tests/OilGas.Gallery.Tests` runs every use case with its defaults. It checks for NaN readouts and
   out-of-range percentages, and renders every chart and scene.

Both apps pick up the new use case automatically.

## Desktop command line
```bash
OilGas.Gallery.Desktop --demo RS-220                      # open a use case
OilGas.Gallery.Desktop --page live                        # open the live field
OilGas.Gallery.Desktop --demo DR-110 --screenshot out.png # save a screenshot and exit
```

## Copilot configuration
```bash
# OpenAI
OILGAS_LLM_API_KEY=sk-...   OILGAS_LLM_MODEL=gpt-4o-mini
# Azure OpenAI (v1 API; the api-key header is added automatically)
OILGAS_LLM_API_KEY=...  OILGAS_LLM_BASE_URL=https://<resource>.openai.azure.com/openai/v1  OILGAS_LLM_MODEL=gpt-5-mini
```
Reasoning models (gpt-5*, o-series) are detected automatically: no custom temperature is sent, and
`max_completion_tokens` replaces `max_tokens`.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
