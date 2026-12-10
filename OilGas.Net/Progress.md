# OilGas.Net — Progress / Kemajuan

Development tracking. The roadmap is in [PLAN.md](PLAN.md).
*Pelacakan pengembangan. Roadmap ada di [PLAN.md](PLAN.md).*

Legend: ✅ done · 🟡 partial / documented limitation · ⬜ planned

## Release 3.0.0 — Phase 5: enterprise & field validation

| Item | Status | Notes |
|---|---|---|
| OPC UA security (Basic256Sha256, Aes128/Aes256-RsaPss; Sign / SignAndEncrypt) | ✅ / 🟡 | Certificate store, UserName/X.509 tokens, role-restricted writes, token renewal; P_SHA256 known-answer tests. Not yet tested against UaExpert/open62541 |
| Three-phase fully implicit black-oil (dissolved gas, Sg↔Rs switching, Stone II / Baker) | ✅ | Depletion within ~0.1 % of tank material balance; SPE1-like gas injection: gas cap growth, GOR breakthrough |
| CPR two-stage preconditioner + flexible GMRES, AMG-lite | ✅ | Two-phase heterogeneous: 59.7 → 5.1 iterations per solve |
| Rust Krylov backend (`og_csr_bicgstab`, `og_csr_gmres`, ILU0) | ✅ | Parity with managed; ~1.1–1.4× (single-threaded) |
| ZGY reader/writer (pure C#), `ZgyVolumeSource` | ✅ | Validated on OpenZGY test files; ZFP-compressed v4 not supported |
| OpenVDS | 🟡 | `IVdsBridge` seam + SEG-Y export route (SDK is C++-only) |
| Interop validated against real files | ✅ | SPE1CASE2_2P cumulative oil −0.3 % vs OPM reference; DWSIM samples import and solve; OpenFOAM cavity structure identical |
| TwinHub (multi-field hosted twin, API, SignalR, JWT/cookie, 4 roles, audit, HMI) | ✅ | `apps/OilGas.TwinHub`, `src/OilGas.TwinServer` |
| ThreeNet 0.13.0 `XrSession` (OpenXR D3D12/Vulkan swapchain) + XR viewer | ✅ / 🟡 | Built and unit-tested; first headset run pending |

**Tests 3.0.0:** 524 .NET tests in 13 projects (Core 61, Fluids 55, Subsurface 60, Engineering 41, Facilities 40,
Operations 81, Simulation 21, Hpc 17, Autonomy 19, Interop 39, Integrations 14, Gallery 43, TwinServer 33).
Network tests download real files on demand; `OILGAS_OFFLINE=1` makes them return early.

## Release 2.0.0 — Phase 4: scale-out & autonomy (published to NuGet)

| Item | Status | Notes |
|---|---|---|
| GPU kernels (wgpu) + `NativeGpu`, `SolveCsrGpu`, `KirchhoffTime2D` | ✅ | Kirchhoff ≈20× vs managed; PCG f32 GPU in f64 refinement; panic-safe FFI (`catch_unwind`) |
| OilGas.Hpc (Schwarz DD, TCP cluster, distributed MC, ES-MDA) + `OilGas.Hpc.Worker` | ✅ | 3.6× on 4 workers; job reassignment when a worker dies |
| OilGas.Simulation (fully implicit black-oil, IMPEC compositional, wellbore coupling) | ✅ / 🟡 | FI matches IMPES within 0.2 % with 300-day steps; oil–water only (dissolved gas planned) |
| IMPES `BlackOilSimulator.SetWellControl` / `GetWellInflow` + `ImpesCoupledModel` | ✅ | Coupling now works with both simulators |
| SCADA: OPC UA binary client/server, tag bridge; Sparkplug B protobuf edge node + host driver | ✅ / 🟡 | Security None / anonymous only |
| MQTT subscribe/SUBACK race (flaky on CI) | ✅ | Fixed in `MqttDriver` and `MqttBroker` |
| OilGas.Autonomy (safety envelope, action guard, RL DQN via RLNet, optimiser, LLM operations agent) | ✅ | RL +39.6 % oil, optimiser +38 %, zero envelope violations |
| OilGas.Interop.Formats (Eclipse/OPM, DWSIM, OpenFOAM) | ✅ / 🟡 | DWSIM schema reconstructed; OPM/OpenFOAM outputs not yet run in the real tools |
| OilGas.Integrations.* (GeoPandas, Cesium, IoTCom, Gdal, Science, HuggingFace) | ✅ | GDAL natives verified on Windows |
| Field app (.NET MAUI) | ✅ / 🟡 | Windows verified; Android APK builds (not run on device) |
| XR twin viewer (ThreeNet) | ✅ / 🟡 | Desktop verified; headset submission blocked on ThreeNet 0.12.3 |
| OpenVDS / ZGY readers | ⬜ deferred | Vendor C++ SDKs, no C API |
| Gallery: 7 new use cases (PL-040, PL-050, OF-040, OF-050, RS-300, RS-310, RS-320) | ✅ | 41 use cases total |
| CLI: `deck run/convert`, `opcua serve/browse`, GPU in `info` | ✅ | |
| CI: Rust `--features gpu` on 5 RIDs, MAUI Windows job | ✅ | |

**Tests 2.0.0:** 415 .NET tests in 12 projects (Core 42, Fluids 55, Subsurface 48, Engineering 41, Facilities 40,
Operations 67, Simulation 11, Hpc 17, Autonomy 19, Interop 18, Integrations 14, Gallery 43) + Rust 10 CPU / 13 with GPU.

## Release 1.0.0 — 2026-12-10 (published to NuGet)

### Platform
| Item | Status | Notes |
|---|---|---|
| OilGas.Core (units, Quantity, events, plugins, time series, JSON) | ✅ | ~80 units / 22 dimensions, LAS aliases |
| OilGas.Math (`OilGas.Numerics`) | ✅ | LU, CG, Thomas, Brent, cubic, Nelder-Mead, LM, PSO, Kalman, spline, P90/P50/P10 |
| OilGas.Physics | ✅ | Friction factors, water/brine, heat transfer, hydrostatics |
| Rust engine `native/oilgas-native` + OilGas.Interop.Rust | ✅ | 5 modules, 7 Rust tests, parity tests, ≈6–7× SOR speed-up |
| OilGas.Visualization | ✅ | SVG charts/heatmaps/logs/wiggle, colormaps, Scene3D (Three.js/ThreeNet), HTML reports |
| OilGas.CFD | ✅ | Navier-Stokes cavity within 0.06 of Ghia (1982) at Re = 100 |

### Subsurface, wells & production
| Item | Status | Notes |
|---|---|---|
| OilGas.Exploration (SEG-Y rev1/2, 3D scan, SEG-D headers) | ✅ / 🟡 | OpenVDS/ZGY readers throw `NotSupportedException` (need native SDKs) |
| OilGas.Seismic | ✅ | FFT, AGC, NMO, semblance, Dix, Kirchhoff, attributes, horizon tracking, well tie |
| OilGas.Geology | ✅ | Kriging, variograms, SGS/SIS, structural modelling, GRDECL |
| OilGas.WellLog (LAS, DLIS, petrophysics) | ✅ / 🟡 | DLIS: main EFLR/IFLR representation codes (documented) |
| OilGas.Thermo | ✅ | PR/SRK, flash, stability, Pb/Pd, black-oil correlations |
| OilGas.Reservoir | ✅ | IMPES black-oil simulator with pluggable pressure solver, MBAL, well test, EOR, history matching |
| OilGas.Drilling | ✅ | Surveys, planning, anti-collision, T&D, hydraulics, casing, kill sheet, ROP |
| OilGas.Production | ✅ | IPR, Beggs-Brill / Hagedorn-Brown, nodal, decline, ESP, gas lift, rod pump, PCP |

### Midstream & downstream
| Item | Status | Notes |
|---|---|---|
| OilGas.Pipeline | ✅ | Steady state, networks, MOC water hammer, gas transient, leak detection, B31.8/B31G/RSTRENG |
| OilGas.FlowAssurance | ✅ / 🟡 | de Boer boundaries are approximate (screening only) |
| OilGas.GIS | ✅ | UTM incl. Indonesian zones, Helmert presets, GeoJSON/KML, chainage, tiles, sample East Kalimantan field |
| OilGas.Process | ✅ | Sequential-modular flowsheet + Wegstein; simple thermo (screening) |
| OilGas.Refinery | ✅ | Assays (Arab Light, Minas, Brent, Maya; representative), unit models, blending, LP planner |

### Digital oilfield
| Item | Status | Notes |
|---|---|---|
| OilGas.SCADA | ✅ / 🟡 | Modbus TCP/RTU, MQTT 3.1.1 (+ broker, QoS 0/1), DNP3 codec, OPC UA abstraction + simulated client |
| OilGas.Historian | ✅ | Swinging door, Gorilla file store, aggregates, LTTB, calculated tags, CSV |
| OilGas.AssetManagement | ✅ | ISO 14224, work orders, PM, EOQ, RBI, corrosion life, Weibull, KPIs |
| OilGas.AI | ✅ | Pure C# ML, forecasting, domain models, LLM copilot with tools, Hugging Face client |
| LLM copilot verified against a real endpoint | ✅ | Azure OpenAI `gpt-5-mini`: tool calls `optimize_rop`, `esp_failure_risk` |
| OilGas.DigitalTwin | ✅ | Twin graph, engine, facility/pipeline/refinery twins, DemoOilfield with fault scenarios |

### Apps, tooling, docs
| Item | Status | Notes |
|---|---|---|
| Gallery web (Blazor Server, Three.js) | ✅ | 34 use cases + live field + copilot; ISA-101 HMI design; stratigraphic navigation |
| Gallery desktop (Avalonia 12, ThreeNet) | ✅ | Same catalog; `--demo` / `--page` / `--screenshot` switches |
| CLI `oilgas` (dotnet tool) | ✅ | 15 top-level commands (21 with subcommands) |
| Templates (`oilgas-console`, `-blazor`, `-avalonia`, `-plugin`) | ✅ | All four build from the packed NuGet packages |
| NuGet packaging (26 packages, icon, README, native runtimes win/linux/osx x64+arm64) | ✅ | CI on tag; local: `build/publish-nuget.ps1` |
| Documentation EN + ID (guides + 24 module references) | ✅ | Tutorials compile against the current API |
| Screenshots in README and docs | ✅ | `docs/images` (web via `build/screenshot.ps1`, desktop via `--screenshot`) |
| CI/CD (Rust engine for 5 RIDs, build, test, pack, NuGet publish on tag `oilgas-net-v*`) | ✅ | `.github/workflows/oilgas-net.yml` in the Vibe_Components monorepo |

### Test status
| Suite | Result |
|---|---|
| Rust (`cargo test --release`) | 7 / 7 ✅ |
| OilGas.Core.Tests | 34 / 34 ✅ |
| OilGas.Fluids.Tests | 55 / 55 ✅ |
| OilGas.Subsurface.Tests | 48 / 48 ✅ |
| OilGas.Engineering.Tests | 41 / 41 ✅ |
| OilGas.Facilities.Tests | 40 / 40 ✅ |
| OilGas.Operations.Tests | 49 / 49 ✅ |
| OilGas.Gallery.Tests | 36 / 36 ✅ |

## Next up (see PLAN.md, after phase 5)
- ✅ Publish 1.0.0 to nuget.org (tag `oilgas-net-v1.0.0`)
- ✅ Phase 4 complete except OpenVDS/ZGY (deferred) — release 2.0.0 (tag `oilgas-net-v2.0.0`)
- ✅ Phase 5 — release 3.0.0 (tag `oilgas-net-v3.0.0`)
- ⬜ Run with the real tools: XR on a headset, OPC UA vs UaExpert, decks in OPM Flow, cases in OpenFOAM
- ⬜ ZFP-compressed ZGY, GDS certificate management, capillary pressure in three-phase FI, OIDC for TwinHub

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
