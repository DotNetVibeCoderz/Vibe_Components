# Progress / Progres

> Made by Gravicode Studios, led by Kang Fadhil · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil

Status of version 0.2.0 against [PLAN.md](PLAN.md). Status versi 0.2.0 terhadap [PLAN.md](PLAN.md).

Releases: 0.1.0 (2026-12-03, Phases 1–3) · 0.2.0 (Phase 4).

## Modules / Modul

| Module | Status | Tests | Notes / Catatan |
|---|---|---:|---|
| Core | Done | 27 | Units, vectors, dense/sparse/eigen solvers |
| Geometry | Done | 31 | Polygons, NURBS, Delaunay/Voronoi, ear clipping, meshes, mesh CSG, KD-tree, BVH |
| GIS | Done | 72 | CRS incl. TM-3, GeoJSON, rasters, terrain, NDVI, LAS 1.2 |
| Hydrology | Done | 60 | Frequency, IDF, rational/SCS/Nakayasu, D8, hydraulics, 2D flood, irrigation |
| Visualization | Done | 41 | glTF/GLB, Three.js, SVG charts, PNG |
| BIM | Done | 61 | IFC2x3/4/4x3, openings and booleans by CSG, query, clash, net/gross QTO, 3D Tiles |
| CAD | Done | 14 | DXF R12 read/write, plans, grids |
| Rust.Native | Done | 25 + 6 Rust | Sparse SPD solver, terrain, voxel kernels; wgpu GPU PCG and LBM |
| Structural | Done | 66 | Frame and MITC4 shell FEM, Timoshenko, diaphragms, P-Delta, modal, SNI 1726 RSA/ELF, pushover + N2, SNI 2847/1729/EC3 |
| Environment | Done | 53 | Solar, shadows, daylight, OTTV, 5R1C, LBM wind, ratings |
| Transport | Done | 53 | Alignment, earthwork, AASHTO 93, PKJI, Webster, IDM/MOBIL, assignment |
| DigitalTwin | Done | 81 | DTDL, MQTT 3.1.1, rules, FFT, rainflow, runtime |
| AI | Done | 32 | Claude, OpenAI-compatible, Azure, Gemini, Ollama; RAG |
| Agents | Done | 86 | Seven agents, 23 tools, offline routing |
| CLI `cenet` + MCP | Done | 27 | 40+ commands, stdio MCP server |
| Gallery.Shared + Web | Done | 185 | 43 samples, Blazor + Three.js |
| Gallery.Desktop | Done | smoke 43/43 | Avalonia + ThreeNet, `--smoke` mode |
| Cluster + ClusterHost | Done | 20 | Coordinator/worker, leases, tenants and quotas, Docker, Kubernetes |
| Integrations (6 adapters) | Done | 46 + 5 skipped | NTS, Semantic Kernel/MEAI, MQTTnet, SQLite/PostGIS/DuckDB, Azure, GeoPandas.Net |
| Docs (en/id), samples, templates | Done | – | 21 pages per language, 9 samples, 3 templates |

Live LLM check (2026-12-03): `cenet ask` answered a rational-method question correctly through Claude (`claude-opus-5-5`), DeepSeek and Azure OpenAI.

## Known limitations / Batasan yang diketahui

- Structural: hinges carry moment only and pushover has no P-Δ; shells are flat with a penalty drilling stiffness.
- BIM: CSG needs closed inputs (otherwise the element keeps its gross shape, flagged); only planar half-spaces.
- GPU: single-precision PCG with double refinement; ill-conditioned systems fall back to the CPU; the first call compiles shaders (seconds). Speed-ups appear only above ~100k equations on integrated GPUs.
- Cluster: the coordinator keeps state in memory, so run one replica.
- Integrations: PostGIS and Azure Digital Twins are tested offline only; five adapters are not AOT compatible.
- Code tables to check against the printed standards: SNI 1726 site coefficients, SNI 6389 solar factors, PKJI factors, BREEAM credits.
- Environment: the LBM wind model is 2D and qualitative. DigitalTwin: built-in MQTT client has no TLS (use Integrations.Mqtt).

## Next / Berikutnya

- Persistent cluster state (PostgreSQL) and coordinator high availability.
- Fibre sections with P–M interaction hinges; geometric stiffness for shells.
- Live CI tests against PostGIS and Azure Digital Twins.
