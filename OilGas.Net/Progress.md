# OilGas.Net — Progress / Kemajuan

Development tracking. The roadmap is in [PLAN.md](PLAN.md).
*Pelacakan pengembangan. Roadmap ada di [PLAN.md](PLAN.md).*

Legend: ✅ done · 🟡 partial / documented limitation · ⬜ planned

## Release 1.0.0 — 2026-12-10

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

## Next up (see PLAN.md phase 4)
- ✅ Publish 1.0.0 to nuget.org (tag `oilgas-net-v1.0.0`)
- ✅ Native binaries for win-x64, linux-x64, linux-arm64, osx-arm64, osx-x64 (CI matrix)
- ⬜ GPU kernels, compositional simulator, OpenVDS/ZGY, full OPC UA stack
- ⬜ MAUI field app and OpenXR / HoloLens twin viewer
- ⬜ Integrations with GravicodeScience, HF.Net, GDAL.Net, GeoPandas.Net, Cesium.Net, IoTComNet, RLNet

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
