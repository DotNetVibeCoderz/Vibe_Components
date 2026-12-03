# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

CivilEngineering.Net is a .NET 10 framework for BIM, GIS, structural, hydrology, environment, transport and digital-twin work, with Rust kernels. `solution-design.md` (Indonesian) is the original target design, `PLAN.md` the roadmap, `Progress.md` the status.

## Commands

```bash
dotnet build CivilEngineering.Net.slnx                      # also runs cargo when it is on PATH
dotnet build CivilEngineering.Net.slnx -p:SkipRustBuild=true
dotnet test CivilEngineering.Net.slnx
dotnet test tests/CivilEngineering.BIM.Tests                # one module
dotnet test tests/CivilEngineering.BIM.Tests --filter "FullyQualifiedName~Clash"
cargo test --release --manifest-path native/cenet_native/Cargo.toml
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Web
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop
dotnet run --project tools/CivilEngineering.Cli -- ifc sample -o office.ifc
dotnet pack CivilEngineering.Net.slnx -c Release            # output: artifacts/packages
```

`CENET_DISABLE_NATIVE=1` forces the managed fallback. The SDK is pinned in `global.json`.

## Architecture

Dependencies point downwards: `Agents` -> `AI` and the domain modules -> `Geometry` -> `Core`. Beyond that:

- `Hydrology` builds on `GIS` rasters; `BIM` and `CAD` export through `Visualization`; `Structural` solves through `Rust.Native`.
- `Geometry.Meshes.Mesh` is the interchange type between BIM, terrain, structural output and every exporter.
- Every `Rust.Native` kernel has a managed twin that must give the same result; tests compare both. The C ABI lives in `native/cenet_native`.
- `Gallery.Shared` holds all samples and returns UI-agnostic result blocks. The web and desktop galleries only render blocks, so a new sample needs no UI code. The code shown to users is extracted from the sample's own source file.
- `tools/CivilEngineering.Cli` (`cenet`) exposes the same `Agents` tools through `ask` and through a hand-written MCP stdio server (`cenet mcp`).
- `Rust.Native` also carries wgpu GPU kernels (cargo feature `gpu`, on by default in `dotnet build`): `SolverBackend.Gpu` for FEM and the LBM backend of `Environment`'s wind solver. `CENET_DISABLE_GPU=1` turns them off; GPU tests skip when there is no adapter.
- `Cluster` partitions jobs (load cases, Monte Carlo floods, sweeps) for a coordinator and workers; `tools/CivilEngineering.ClusterHost` serves it over HTTP, with Docker and Kubernetes files in `deploy/`.
- `Integrations.*` are the only projects with NuGet dependencies (NTS, Semantic Kernel/MEAI, MQTTnet, SQLite/Npgsql/DuckDB, Azure, GeoPandas.Net). Their live tests skip unless `CENET_POSTGIS_CS` or the Azure variables are set.

## Conventions

- Libraries under `src/` other than `Integrations.*` have no NuGet dependencies and are AOT compatible: use System.Text.Json source generation or `JsonNode`, not reflection.
- SI units inside every API; doc comments state the unit and cite the standard and clause. New formulas need a test against a published or hand-calculated value.
- Package versions are central, in `Directory.Packages.props`. The shared package version is in `Directory.Build.props`.
- Documentation is mirrored in `docs/en` and `docs/id`; change both. Doc examples must compile. Docs and apps carry the credit "Made by Gravicode Studios, led by Kang Fadhil" / "Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil".
- `PACKAGE.md` is the nuget.org readme (absolute image links); `README.md` and `README.id.md` are for GitHub.
- Use the `frontend-design` skill for gallery UI work.
- Never commit API keys. Live LLM runs take keys from environment variables (see `docs/en/ai-agents.md`).

## Release

CI is `.github/workflows/civilengineering-net.yml` at the root of the `Vibe_Components` repository. Pushing the tag `civilengineering-net-vX.Y.Z` builds the Rust kernels for five platforms, tests, packs and publishes to NuGet.
