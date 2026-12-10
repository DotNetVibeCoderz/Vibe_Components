# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is
OilGas.Net: an open-source .NET 10 + Rust library ecosystem for the oil & gas value chain (35 libraries under `src/`),
a Rust native engine (`native/oilgas-native`), a Gallery in Blazor and Avalonia, a CLI (`oilgas`), `dotnet new`
templates, and bilingual docs (EN + ID). The original brief (Indonesian) is `OilGas.Net.txt`, the target design is
`solution-design.md`, the roadmap is `PLAN.md`, and status is `Progress.md`. Keep `Progress.md` updated when work lands.

## Commands
```bash
dotnet build OilGas.Net.slnx                       # also runs `cargo build --release` via OilGas.Interop.Rust (skip: -p:OilGasBuildNative=false)
dotnet test OilGas.Net.slnx                        # 13 test projects
dotnet test tests/OilGas.Fluids.Tests --filter "FullyQualifiedName~Thermo"     # single class / subset
dotnet test tests/OilGas.Gallery.Tests             # runs EVERY Gallery use case with defaults (smoke + sanity)
cd native/oilgas-native && cargo test --release    # Rust kernel tests
dotnet run --project apps/OilGas.Gallery.Web       # needs ASPNETCORE_ENVIRONMENT=Development when run with --no-launch-profile (static web assets)
dotnet run --project apps/OilGas.Gallery.Desktop -- --demo RS-220 [--screenshot out.png]
dotnet run --project tools/OilGas.Cli -- nodal --pr 3500
./build/publish-nuget.ps1                          # pack 37 packages to ./artifacts (-Push -ApiKeyFile <path> to publish)
./build/screenshot.ps1 -Url http://localhost:5199/demo/rs-220 -Out docs/images/x.png   # real-time CDP screenshot
```
The SDK is pinned in `global.json` (10.0.401, rollForward latestFeature). Package versions are centrally managed in
`Directory.Packages.props`: use `<PackageReference>` without a version. `Directory.Build.props` makes everything under
`src/` packable, AOT-compatible, XML-documented and icon/README-packed.

## Architecture (big picture)
- **Layering:** every domain library depends only on `OilGas.Core` + `OilGas.Math`, except where a domain dependency is essential:
  - Production / FlowAssurance → Thermo, Physics
  - Seismic → Exploration
  - DigitalTwin → SCADA, Historian, AssetManagement, AI
  - Autonomy → DigitalTwin (+ RLNet); Simulation → Reservoir, Thermo, Production; Hpc → Reservoir; Interop.Formats → Reservoir, Process, CFD
  - Integrations.* each wrap one DotNetVibeCoderz package (GeoPandas.Net, Cesium.Net, IoTCom.Net, GDAL.Net, GravicodeScience, HF.Net)
- **Native code stays out of domain libraries.** Libraries never reference `OilGas.Interop.Rust`; the Rust engine plugs in through seams:
  - `IPressureSolver` (Reservoir.Simulation)
  - `ICfdKernel` (CFD)
  - `ITransientKernel` (Pipeline)

  See `RustPressureSolver` in `apps/OilGas.Gallery.Shared/Demos/ReservoirDemos.cs`.
- **Rust engine:** `native/oilgas-native` is a C-ABI `cdylib`. Modules: thermo, seismic, cfd, reservoir, optimizer.
  - `OilGas.Interop.Rust` binds it with `LibraryImport`, and every wrapper falls back to an identical managed implementation (`NativeEngine.IsAvailable`).
  - Adding a kernel needs four pieces: the Rust fn, a Rust test, `NativeMethods` + a wrapper with fallback, and a parity test in `tests/OilGas.Core.Tests/NativeInteropTests.cs`.
- **Gallery:** each use case is a `Demo` subclass in `apps/OilGas.Gallery.Shared/Demos`, registered in `DemoRegistry.cs`.
  - A `Demo` returns a `DemoResult` (readouts, `Chart`/`Heatmap`/`LogLayout` from OilGas.Visualization, tables, `Scene3D`) plus sample code.
  - Web renders charts with `SvgRenderer` and 3D with `wwwroot/js/oilgas-three.js` (bundled Three.js 0.170). It runs demos with `Task.Run` + `Demo.RunCached`, so the prerender and interactive passes share one computation.
  - Desktop renders charts with Svg.Skia and 3D with ThreeNet (`ThreeNetSceneBuilder`; colours converted sRGB→linear; the camera is set explicitly via `OrbitController`).
  - `LiveField` wraps `DigitalTwin.DemoOilfield` for the live dashboards.
- **Digital oilfield chain:** `IScadaDriver` → `ScadaScanner` → `TagDatabase` → `AlarmEngine` (ISA-18.2, `EventBus`) → `ProcessHistorian` → `DigitalTwinEngine` (KPIs, anomaly detectors from OilGas.AI) → `WorkOrderManager`.

## Gotchas
- **Namespace collisions:**
  - Never create a namespace `OilGas.Math`: the Math package uses namespace `OilGas.Numerics`, because `OilGas.Math` would shadow `System.Math`.
  - The historian class is `ProcessHistorian` and its codecs live in `OilGas.Historian.Codecs`.
  - The process stream type is `MaterialStream`.
- **Unit conventions:** upstream APIs use oilfield units with the unit in the parameter name (`pressurePsia`, `temperatureF`); Process/Refinery/Pipeline/CFD use SI (kPa, K).
- **Simulator OOIP:** `BlackOilSimulator.OilInPlaceStb` is the *current* oil in place; capture it before `Run` to get OOIP.
- **Gallery KPIs:** DigitalTwin KPIs are already in % where the unit is `%`.
- **LLM copilot configuration:** reads `OILGAS_LLM_API_KEY`, `OILGAS_LLM_BASE_URL` and `OILGAS_LLM_MODEL`.
  - Azure (`*.azure.com`) automatically gets an `api-key` header.
  - Reasoning models (`gpt-5*`, `o1/o3/o4`) get no temperature and use `max_completion_tokens`.
  - `CopilotTools.CreateDefault()` registers all tools, falling back to synthetic-trained models.
- **Running apps lock their binaries:** stop `OilGas.Gallery.Web` before rebuilding, or the build fails copying DLLs.
- **Headless screenshots:** `msedge --screenshot --virtual-time-budget` breaks Blazor Server (SignalR timeouts) and misses async/WebGL frames. Use `build/screenshot.ps1`.

## Required by the brief (keep these true)
- **Credit:** "Made by Gravicode Studios, led by Kang Fadhil" / "Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil" appears in the docs and in both apps (`OilGasInfo.CreditEn` / `CreditId`).
- **Bilingual docs:** every module has `docs/en/modules/X.md` and `docs/id/modules/X.md`, ending with the credit line.
- **Gallery design:** UI work uses the `frontend-design` skill. The Gallery follows the ISA-101 HMI tokens in `wwwroot/app.css` and `ChartTheme.Hmi`.
- **Credentials:** they live outside the repo; never copy their contents into the repo, docs or logs.
  - NuGet key: `C:\Users\mifma\Documents\CodeSandbox\PackageCredentials.txt` (used only via `publish-nuget.ps1 -ApiKeyFile`)
  - LLM keys: `C:\Users\mifma\Documents\CodeSandbox\testkey.txt`
  - Hugging Face token: `C:\Users\mifma\Documents\CodeSandbox\HFToken.txt`
- **Supporting libraries:** prefer the DotNetVibeCoderz libraries (ThreeNet, RLNet, Visual.Net, GravicodeScience, HF.Net, GDAL.Net, GeoPandas.Net, Cesium.Net, IoTComNet) when a new integration needs them. URLs are in `OilGas.Net.txt`.

## Monorepo & release
This folder lives in the `DotNetVibeCoderz/Vibe_Components` monorepo. CI/CD is `../.github/workflows/oilgas-net.yml`:
- it builds the Rust engine for win-x64, linux-x64, linux-arm64, osx-arm64 and osx-x64;
- it places those binaries in `native/runtimes/<rid>/native/`, which `OilGas.Interop.Rust.csproj` packs, and the folder is gitignored;
- it builds, tests and packs everything.

To release, bump the version, then push a tag `oilgas-net-vX.Y.Z`; the workflow publishes to NuGet with the `NUGET_API_KEY` repository secret. The original brief `OilGas.Net.txt` is excluded through `.git/info/exclude`.

## Phase 4 notes
- **GPU:** the Rust `gpu` feature (wgpu) is enabled by the `OilGas.Interop.Rust` build (it falls back to CPU-only if that fails).
  - A cold build takes 4–5 min.
  - Runtime fallback order is GPU → Rust CPU → managed. `OILGAS_DISABLE_GPU=1` forces the CPU path.
  - The first GPU call per process creates the device and compiles shaders (≈1–2 s). Warm up before timing (see `GpuMigrationDemo`).
- **`apps/OilGas.FieldApp` (MAUI) is not in the .slnx.** It needs MAUI workloads. Build it with
  `dotnet build apps/OilGas.FieldApp/OilGas.FieldApp.csproj -p:FieldAppTargets=net10.0-windows10.0.19041.0`.
  Never pass `-p:TargetFrameworks=...`: it leaks into the referenced projects and breaks their restore.
  Android also needs `-p:AndroidSdkDirectory=...`. CI builds it in a separate `field-app` job.
- **`apps/OilGas.XrViewer`** compiles `apps/OilGas.Gallery.Desktop/ThreeNetSceneBuilder.cs` directly; keep that file self-contained.
- **Coupling:** `BlackOilSimulator.SetWellControl` / `GetWellInflow` exist for coupling, and `OilGas.Simulation.ImpesCoupledModel` adapts it to `ICoupledReservoirModel`.
- **Autonomy safety:** every write goes through `ActionGuard` + `SafetyEnvelope`, and the default is to reject. Never bypass it in new controllers.
- **Validation status** (see `PLAN.md`): OPC UA security is implemented but not yet interop-tested against UaExpert/open62541; ZGY is validated on OpenZGY test files, OpenVDS needs an `IVdsBridge`; interop formats are validated against real OPM/DWSIM/OpenFOAM files but outputs are not run in those tools.

## Phase 5 notes
- **TwinHub:** `dotnet run --project apps/OilGas.TwinHub` serves on http://localhost:5280.
  - Demo users are documented in `docs/en/TwinHub.md`. Stop it before rebuilding, because it locks its DLLs.
  - `TwinHub__EnableDevAutoLogin=true` (Development + loopback only) is used just for screenshots.
  - `build/screenshot.ps1` needs an absolute `-Out` path.
- **Network tests:** tests that fetch real files are `[Trait("Category","Network")]` and cache under `%TEMP%\oilgas-real-files`.
  - `OILGAS_OFFLINE=1` makes them return early; `--filter "Category!=Network"` excludes them.
  - Licence rule: only MIT/ODbL fixtures are committed, and GPL files (DWSIM, OpenFOAM) are downloaded on demand. Keep it that way.
- **Rust `krylov` module:** `og_csr_bicgstab` / `og_csr_gmres` (Jacobi or ILU0).
  - `OilGas.Simulation` must not reference `Interop.Rust`. The `RustBiCgStabSolver : ILinearSolver` adapter lives in the tests and the docs.
  - `OilGas.Simulation.Tests` references `Interop.Rust`, so building it runs cargo.
- **Three-phase FI** (`ThreePhaseBlackOilSimulator`) uses variable switching (Sg ↔ Rs). `CprSolver` works with both FI simulators; the block layout is set automatically.
- **XR:** the viewer targets ThreeNet ≥ 0.13 `XrSession` (D3D12/Vulkan). It falls back to the desktop/stereo mirror when `XrSession.TryCreate` fails.
