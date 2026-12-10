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

### Phase 4 — Scale-out & Autonomy (v1.x → v2)
- [ ] GPU kernels (CUDA/wgpu) for the reservoir simulator and seismic migration
- [ ] Distributed simulation (HPC cluster runner, MPI-style domain decomposition)
- [ ] Fully implicit compositional simulator; well-model coupling with the nodal module
- [ ] OpenVDS / ZGY readers through native SDK bindings
- [ ] Full OPC UA client stack, Sparkplug B protobuf payloads
- [ ] AI agents that run the twin: autonomous choke/ESP optimisation with RL (RLNet) under safety envelopes
- [ ] .NET MAUI mobile field app and a HoloLens / OpenXR twin viewer
- [ ] Interop: OPM Flow decks import/export, DWSIM flowsheet import, OpenFOAM case export
- [ ] Integrations with the DotNetVibeCoderz ecosystem: GravicodeScience, HF.Net, GDAL.Net, GeoPandas.Net, Cesium.Net, IoTComNet

## Release & packaging / Rilis & paket
- NuGet packages per library + `OilGas.Cli` (dotnet tool `oilgas`) + `OilGas.Templates` (dotnet new).
- Native binaries packed under `runtimes/<rid>/native/` in `OilGas.Interop.Rust`.
- `build/publish-nuget.ps1` packs and (optionally) pushes; the API key is read at publish time and never committed.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
