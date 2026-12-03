# CivilEngineering.Net — Development Plan / Rencana Pengembangan

> Made by Gravicode Studios, led by Kang Fadhil · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil

This roadmap follows the four phases in [solution-design.md](solution-design.md). Live status is tracked in [Progress.md](Progress.md).
Roadmap ini mengikuti empat fase di [solution-design.md](solution-design.md). Status terkini ada di [Progress.md](Progress.md).

## Principles / Prinsip

| English | Bahasa Indonesia |
|---|---|
| Native .NET 10 first. Core libraries depend only on the BCL, so they stay AOT/trim compatible and easy to audit. | Utamakan .NET 10 native. Library inti hanya bergantung pada BCL agar kompatibel AOT/trim dan mudah diaudit. |
| Rust only where it pays off (large sparse solves, point clouds, raster kernels), always with a managed fallback. | Rust hanya bila sepadan (solver sparse besar, point cloud, kernel raster), selalu dengan fallback managed. |
| SI units internally; unit systems (SI, MKS/kgf, Imperial) only change input and display. | Satuan SI di dalam; sistem satuan (SI, MKS/kgf, Imperial) hanya mengubah input dan tampilan. |
| Every engineering formula cites its standard/clause and is tested against a published or hand-calculated value. | Setiap rumus teknik mencantumkan standar/pasalnya dan diuji terhadap nilai terpublikasi atau hitungan tangan. |
| Indonesian standards first-class: SNI 1726, 1727, 2847, 1729, 6389, PKJI 2014, Bina Marga, KP-01, GREENSHIP. | Standar Indonesia diutamakan: SNI 1726, 1727, 2847, 1729, 6389, PKJI 2014, Bina Marga, KP-01, GREENSHIP. |

## Phase 1 — Foundations / Fondasi
- **Core**: double-precision vectors and matrices, dimension-checked units, dense/sparse linear algebra, eigen solvers.
- **Geometry**: polygons with section properties, curves (NURBS), Delaunay/Voronoi, ear clipping, meshes, KD-tree, BVH.
- **BIM**: IFC2x3/IFC4/IFC4x3 STEP reader/writer, query engine, geometry extraction, clash detection, quantity takeoff, glTF and 3D Tiles export.
- **GIS**: CRS (WGS84/UTM/Web Mercator), GeoJSON, rasters, terrain analysis, NDVI, LiDAR (LAS).
- **CAD**: DXF read/write.
- **Visualization**: scene graph, glTF/GLB, Three.js JSON, SVG charts, PNG, colour maps.

## Phase 2 — Analysis / Analisis
- **Structural**: 3D frame/truss FEM, load combinations (SNI 1727), P-Delta, modal, response spectrum and ELF (SNI 1726), Newmark time history, concrete (SNI 2847/ACI 318) and steel (SNI 1729/AISC 360, EC3) checks.
- **Environment**: solar position and radiation, shadows and sun hours, daylight, OTTV (SNI 6389), single-zone thermal, lattice-Boltzmann wind, GREENSHIP/LEED/BREEAM scoring.
- **Hydrology**: rainfall frequency and IDF, rational/SCS/Nakayasu, D8 watersheds, open-channel and pipe hydraulics, 2D flood (local inertial), reservoir routing, FAO-56 and KP-01 irrigation.
- **Transport**: horizontal/vertical alignment, superelevation, earthwork and mass haul, AASHTO 93 pavement, PKJI capacity, Webster signals, IDM+MOBIL simulation, traffic assignment.
- **Rust.Native**: sparse SPD solver, raster and point-cloud kernels.

## Phase 3 — Digital Twin & AI
- **DigitalTwin**: DTDL-compatible twin graph, sensors, in-memory bus and MQTT 3.1.1 client, time series, rules and alerts, SHM analytics (FFT, rainflow, anomaly detection).
- **AI**: provider-agnostic LLM clients (Claude, OpenAI-compatible, Azure OpenAI, Ollama, Gemini), tool calling, offline BM25 and hybrid RAG.
- **Agents**: Structural, BIM, Hydrology, Environment, Transport and Cost Estimation agents using framework tools; MCP server in the CLI.

## Developer experience / Pengalaman pengembang
- `cenet` CLI (dotnet tool) and an MCP server mode for AI assistants.
- `dotnet new` templates: console, Blazor and Avalonia starters.
- CivilEngineering.Net Gallery: Blazor web (Three.js) and Avalonia desktop (ThreeNet).
- Bilingual documentation (English and Bahasa Indonesia) with screenshots.
- NuGet packages with icon, README, symbols and native runtimes.

## Phase 4 — Scale / Skala (0.2.0)
- Done: distributed simulation cluster (coordinator/worker, multi-tenant, Docker, Kubernetes) — `CivilEngineering.Cluster`.
- Done: GPU solvers (wgpu): mixed-precision PCG for FEM, D2Q9 LBM for wind — `CivilEngineering.Rust.Native`.
- Done: smart-city building blocks — SQLite/PostGIS/DuckDB stores, Azure Digital Twins and Event Hubs, MQTTnet, smart-district sample.
- Done: adapters for Semantic Kernel/MEAI, NetTopologySuite, GeoPandas.Net, MQTTnet — `CivilEngineering.Integrations.*`.
- Done: shell elements (MITC4), Timoshenko beams, rigid diaphragms, pushover with plastic hinges and N2, IFC openings and booleans by mesh CSG.
- Later: AWS TwinMaker, Cesium.Net streaming, GDAL.Net and xBIM adapters, fibre sections, persistent cluster state.
