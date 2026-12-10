# OilGas.Net — Development Plan / Rencana Pengembangan

> Unified Open Platform for Upstream, Midstream, Downstream & Digital Oilfield on .NET 10 + Rust
> Made by Gravicode Studios, led by Kang Fadhil · *Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*

This is the roadmap. Day-to-day status lives in [Progress.md](Progress.md).
*Dokumen ini adalah roadmap. Status harian ada di [Progress.md](Progress.md).*

## Vision / Visi

An open-source .NET ecosystem that covers the whole oil & gas value chain, from seismic to the refinery gate, with
correct, tested engineering methods and a Rust engine for the heavy numerics. The long-term target is an open
.NET equivalent of the Petrel + Eclipse + OLGA + PipeSim + HYSYS + PI System + Maximo stack.

*Ekosistem .NET open source yang mencakup seluruh rantai nilai migas, dari seismik hingga gerbang kilang, dengan
metode rekayasa yang benar dan teruji serta mesin Rust untuk komputasi berat.*

## Architecture principles / Prinsip arsitektur

1. **One library per domain** (`OilGas.<Domain>`), each depending only on `OilGas.Core` + `OilGas.Math`
   unless a domain dependency is essential (Production → Thermo/Physics, DigitalTwin → SCADA/Historian/AI).
2. **Field units first**, explicit unit suffixes in parameter names; `OilGas.Core.Units` for conversion.
3. **Managed by default, native when it matters**: every Rust kernel has a managed fallback with identical results.
4. **AOT/trim-friendly**: no reflection in libraries, `LibraryImport`, source-generated or `Utf8JsonWriter` JSON.
5. **Tested against literature**: worked examples from standard textbooks (McCain, Ahmed, Brown, Bourgoyne, Craft & Hawkins).
6. **Bilingual docs** (English + Bahasa Indonesia) for every module.

## Phases / Fase

### Phase 1 — Foundation (v1.0) ✅
- Core (units, events, plugins, time series, serialization), Math (linear algebra, optimisation, Kalman, statistics)
- Thermo (cubic EOS, flash, black-oil PVT), Physics
- WellLog (LAS, DLIS, petrophysics incl. the Indonesia equation), Production (IPR/VLP/nodal, decline, artificial lift)
- GIS (UTM, GeoJSON/KML, Indonesian sample field)
- Rust native engine + interop, Visualization (SVG charts, Three.js scene model)

### Phase 2 — Subsurface & Facilities (v1.0) ✅
- Drilling (surveys, trajectory design, torque & drag, hydraulics, casing, kill sheet)
- Reservoir (volumetrics, material balance, well test, Buckley-Leverett, IMPES black-oil simulator, history matching)
- Exploration (SEG-Y/SEG-D), Seismic (processing, attributes, migration, horizon tracking), Geology (kriging, SGS/SIS)
- Process (flowsheet engine, unit operations), Refinery (assay, ADU/VDU/FCC/HCK/reformer/coker, blending, LP)

### Phase 3 — Midstream & Digital Oilfield (v1.0) ✅
- Pipeline (steady state, networks, MOC transient, leak detection, integrity), FlowAssurance, CFD
- SCADA (Modbus TCP/RTU, MQTT, DNP3 codec, OPC UA abstraction, alarms), Historian (Swinging Door, Gorilla)
- AssetManagement (ISO 14224, work orders, RBI, Weibull), AI (pure C# ML, LLM copilot), DigitalTwin

### Phase 4 — Scale-out & Autonomy (v2.0) ✅
- [x] GPU kernels (wgpu: DX12/Vulkan/Metal) for Kirchhoff migration and CSR PCG (reservoir pressure), with Rust CPU and managed fallbacks
- [x] Distributed simulation: OilGas.Hpc (two-level Schwarz domain decomposition, TCP coordinator/worker cluster, distributed Monte Carlo, ES-MDA)
- [x] Fully implicit black-oil and IMPEC compositional simulators; wellbore–reservoir coupling with the nodal module (FI and IMPES)
- [x] OPC UA binary client + server (security None, anonymous) and Sparkplug B protobuf payloads, edge node and host driver
- [x] AI agents that run the twin: RL (RLNet DQN) and optimiser set-point control under a safety envelope; LLM operations agent
- [x] .NET MAUI field app (Windows verified, Android builds) and an OpenXR twin viewer (desktop verified; see limitations)
- [x] Interop: Eclipse/OPM Flow decks import/export/run, DWSIM flowsheet XML import/export, OpenFOAM case export
- [x] Integrations with the DotNetVibeCoderz ecosystem: GravicodeScience, HF.Net, GDAL.Net, GeoPandas.Net, Cesium.Net, IoTCom.Net
- [x] OpenVDS / ZGY readers: delivered in Phase 5 (ZGY native reader; OpenVDS via bridge)

Known limitations carried into Phase 5:
- **XR viewer:** ThreeNet 0.12.3 cannot submit frames to a headset yet, so the XR viewer shows a stereo mirror when a headset is attached.
- **OPC UA:** no security policies (certificates, signing, encryption) yet.
- **Unvalidated against the real tools:** DWSIM import was built against a reconstructed schema; generated decks have not been run in OPM Flow, and generated cases have not been run in OpenFOAM.
- **Simulator scope:** the fully implicit simulator is oil–water only (no dissolved gas yet).

### Phase 5 — Enterprise & field validation (v3.0) ✅
- [x] OPC UA security: Basic256Sha256, Aes128_Sha256_RsaOaep, Aes256_Sha256_RsaPss with Sign / SignAndEncrypt; certificate store with trust lists; UserName and X.509 user tokens; role-restricted writes
- [x] Three-phase fully implicit black-oil with dissolved gas (variable switching), CPR two-stage preconditioner (AMG-lite / ILU0 + flexible GMRES), Rust BiCGSTAB/GMRES + ILU0 backend
- [x] Headset XR: ThreeNet 0.13.0 adds OpenXR sessions with D3D12 / Vulkan swapchain submission; the XR viewer uses it (first headset run pending)
- [x] ZGY reader/writer in pure C# (validated against OpenZGY test files); OpenVDS via an `IVdsBridge` seam or SEG-Y export
- [x] Interop validated against real files: OPM decks (SPE1/3/9, model2) with an OPM reference comparison, DWSIM sample flowsheets, the OpenFOAM cavity tutorial
- [x] TwinHub: hosted multi-field digital twin with REST API, SignalR hub, JWT/cookie auth, Viewer/Operator/Engineer/Admin roles, audit trail and a role-based HMI

Still open after Phase 5 (Phase 6 candidates):
- **Not yet run with the real tools:** XR on a headset; OPC UA against UaExpert / open62541; generated decks in OPM Flow, cases in OpenFOAM, exports in DWSIM.
- **Formats:** ZFP-compressed ZGY (v4); native OpenVDS reading.
- **OPC UA:** GDS certificate management, CRL checks, ECC policies.
- **Simulation:** capillary pressure in the three-phase simulator, full AMG, multi-threaded native Krylov solvers.
- **TwinHub:** MQTT TLS, tamper-evident audit log, external identity provider (OIDC).

## Release & packaging / Rilis & paket
- NuGet packages per library + `OilGas.Cli` (dotnet tool `oilgas`) + `OilGas.Templates` (dotnet new).
- Native binaries packed under `runtimes/<rid>/native/` in `OilGas.Interop.Rust`.
- `build/publish-nuget.ps1` packs and (optionally) pushes; the API key is read at publish time and never committed.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
