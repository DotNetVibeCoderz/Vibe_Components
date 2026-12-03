# Progress / Progres

> Made by Gravicode Studios, led by Kang Fadhil · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil

Status of version 0.1.0 against [PLAN.md](PLAN.md). Status versi 0.1.0 terhadap [PLAN.md](PLAN.md).

## Modules / Modul

| Module | Status | Tests | Notes / Catatan |
|---|---|---:|---|
| Core | Done | 27 | Units, vectors, dense/sparse/eigen solvers |
| Geometry | Done | 22 | Polygons, NURBS, Delaunay/Voronoi, ear clipping, meshes, KD-tree, BVH |
| GIS | Done | 72 | CRS incl. TM-3, GeoJSON, rasters, terrain, NDVI, LAS 1.2 |
| Hydrology | Done | 60 | Frequency, IDF, rational/SCS/Nakayasu, D8, hydraulics, 2D flood, irrigation |
| Visualization | Done | 41 | glTF/GLB, Three.js, SVG charts, PNG |
| BIM | Done | 55 | IFC2x3/4/4x3, query, clash, QTO, 3D Tiles |
| CAD | Done | 14 | DXF R12 read/write, plans, grids |
| Rust.Native | Done | 17 + 4 Rust | Sparse SPD solver, terrain, voxel kernels |
| Structural | Done | 49 | FEM, P-Delta, modal, SNI 1726 RSA/ELF, SNI 2847/1729/EC3 checks |
| Environment | Done | 49 | Solar, shadows, daylight, OTTV, 5R1C, LBM wind, ratings |
| Transport | Done | 53 | Alignment, earthwork, AASHTO 93, PKJI, Webster, IDM/MOBIL, assignment |
| DigitalTwin | Done | 81 | DTDL, MQTT 3.1.1, rules, FFT, rainflow, runtime |
| AI | Done | 32 | Claude, OpenAI-compatible, Azure, Gemini, Ollama; RAG |
| Agents | Done | 86 | Seven agents, 23 tools, offline routing |
| CLI `cenet` + MCP | Done | 27 | 40+ commands, stdio MCP server |
| Gallery.Shared + Web | Done | 165 | 38 samples, Blazor + Three.js |
| Gallery.Desktop | Done | smoke 38/38 | Avalonia + ThreeNet, `--smoke` mode |
| Docs (en/id), samples, templates | Done | – | 19 pages per language, 9 samples, 3 templates |

Live LLM check (2026-12-03): `cenet ask` answered a rational-method question correctly through Claude (`claude-opus-5-5`), DeepSeek and Azure OpenAI.

## Known limitations / Batasan yang diketahui

- BIM: openings are not cut from walls and slabs, so geometric quantities are gross; boolean results use the first operand.
- Structural: Euler–Bernoulli elements only, no rigid diaphragm; non-compact steel webs (F4/F5) are reported, not calculated.
- Code tables to check against the printed standards: SNI 1726 site coefficients, SNI 6389 solar factors, PKJI factors, BREEAM credits.
- Environment: the LBM wind model is 2D and qualitative; the daylight grid has no internal reflections.
- DigitalTwin: MQTT without TLS; the time-series store is in memory.
- AI: text-only messages, no built-in retries.

## Next / Berikutnya

- Phase 4 items in [PLAN.md](PLAN.md).
- Opening subtraction (CSG) for IFC geometry.
- Shell/plate elements and nonlinear materials.
