<p align="center"><img src="assets/icon-512.png" width="128" alt="CivilEngineering.Net" /></p>

# CivilEngineering.Net

English | [Bahasa Indonesia](README.id.md)

[![CI](https://github.com/DotNetVibeCoderz/Vibe_Components/actions/workflows/civilengineering-net.yml/badge.svg)](https://github.com/DotNetVibeCoderz/Vibe_Components/actions/workflows/civilengineering-net.yml)
[![NuGet](https://img.shields.io/nuget/v/CivilEngineering.Core)](https://www.nuget.org/packages?q=CivilEngineering)

**Open BIM, GIS, structural analysis, environmental simulation and digital twins for .NET 10.**
Made by Gravicode Studios, led by Kang Fadhil.

![Gallery](docs/screenshots/web-home.png)

## Quick start

```bash
dotnet add package CivilEngineering.BIM
dotnet add package CivilEngineering.Structural
```

```csharp
using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Samples;
using CivilEngineering.Core.Units;
using CivilEngineering.Structural.Seismic;

Console.WriteLine(UnitConverter.Convert(25, "MPa", "kgf/cm2"));          // 254.93

var spectrum = new Sni1726Spectrum(0.8, 0.35, SiteClass.SD);             // SNI 1726:2019
Console.WriteLine($"SDS = {spectrum.Sds:F3} g, SD1 = {spectrum.Sd1:F3} g");

var office = SampleModels.SmallOfficeBuilding();                         // an IFC4 model
Console.WriteLine($"{ClashDetector.Detect(office).HardCount} hard clash");
```

## Packages

Every package is named `CivilEngineering.<Module>`. The core libraries use only the .NET base class library; the `Integrations.*` adapters bring in their ecosystems' packages.

| Module | Contents |
|---|---|
| [`Core`, `Geometry`](docs/en/core-geometry.md) | Dimension-checked units (SI, kgf, imperial), dense and sparse algebra, NURBS, Delaunay/Voronoi, meshes |
| [`BIM`](docs/en/bim.md) | IFC2x3/IFC4/IFC4x3 read and write, openings cut by mesh CSG, queries, clash detection, net and gross quantity takeoff, glTF and 3D Tiles |
| [`CAD`, `Visualization`](docs/en/cad-visualization.md) | DXF, glTF/GLB, Three.js, SVG charts and drawings, colour maps |
| [`GIS`](docs/en/gis.md) | UTM, TM-3 and Web Mercator, GeoJSON, DEM analysis, contours, NDVI, LAS point clouds |
| [`Structural`](docs/en/structural.md) | 3D frame and shell FEM, Timoshenko beams, rigid diaphragms, P-Delta, modal, response spectrum (SNI 1726), pushover with the N2 method, concrete (SNI 2847) and steel (SNI 1729, EC3) checks |
| [`Hydrology`](docs/en/hydrology.md) | Rainfall frequency, IDF, rational, SCS, Nakayasu, watersheds, 2D flood, FAO-56 and KP-01 irrigation |
| [`Environment`](docs/en/environment.md) | Sun path, shadows, daylight, OTTV (SNI 6389), thermal zone, wind, GREENSHIP/LEED/BREEAM |
| [`Transport`](docs/en/transport.md) | Alignments, earthwork, AASHTO 93, PKJI 2014, Webster, traffic simulation and assignment |
| [`DigitalTwin`](docs/en/digital-twin.md) | DTDL twins, MQTT 3.1.1, alerts, natural frequencies, rainflow fatigue |
| [`AI`, `Agents`](docs/en/ai-agents.md) | Claude, OpenAI-compatible, Azure OpenAI, Gemini and Ollama; tool calling, offline RAG, seven engineering agents |
| [`Rust.Native`](docs/en/native.md) | Sparse solver, terrain and point-cloud kernels in Rust; GPU (wgpu) solvers for FEM and wind; managed fallback |
| [`Cluster`](docs/en/cluster.md) | Distributed simulation: load-case fan-out, Monte Carlo floods, sweeps; multi-tenant coordinator with Docker and Kubernetes files |
| [`Integrations.*`](docs/en/integrations.md) | NetTopologySuite, Semantic Kernel/MEAI, MQTTnet, SQLite/PostGIS/DuckDB, Azure Digital Twins and Event Hubs, GeoPandas.Net |

## CLI, MCP, templates

```bash
dotnet tool install -g CivilEngineering.Cli
dotnet new install CivilEngineering.Templates      # cenet-console, cenet-blazor, cenet-avalonia
```

```bash
cenet ifc sample -o office.ifc
cenet ifc clash office.ifc --clearance 0.05
cenet struct example -o portal.json
cenet struct analyze portal.json --report report.md
cenet ask "Hitung debit rencana metode rasional C=0.7, I=80 mm/jam, A=1.5 km2"
claude mcp add cenet -- cenet mcp
```

`cenet ask` works offline, or with a language model when an API key is configured. See the [CLI reference](docs/en/cli.md) and [templates](docs/en/templates.md).

## Gallery

43 samples with editable inputs and the C# that produced each result, in English and Indonesian. [More about the gallery](docs/en/gallery.md).

```bash
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Web        # Blazor + Three.js
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop    # Avalonia + ThreeNet
```

| | |
|---|---|
| ![IFC](docs/screenshots/web-ifc-viewer.png) | ![Structure](docs/screenshots/web-portal-frame.png) |
| ![Flood](docs/screenshots/web-flood.png) | ![Twin](docs/screenshots/web-bridge-twin-dark.png) |
| ![Smart district](docs/screenshots/web-smart-district.png) | ![Pushover](docs/screenshots/web-pushover.png) |
| ![Desktop gallery](docs/screenshots/desktop-ifc-viewer.png) | ![Desktop gallery](docs/screenshots/desktop-watershed-id-dark.png) |

## Build from source

```bash
dotnet build CivilEngineering.Net.slnx -c Release     # add -p:SkipRustBuild=true to skip the Rust build
dotnet test CivilEngineering.Net.slnx -c Release
```

[Documentation](docs/en/index.md) · [Samples](samples/README.md) · [Plan](PLAN.md) · [Progress](Progress.md) · [Publishing](docs/en/publishing.md)

## Status

Early release (0.x): APIs may change. Results need review by a qualified engineer before use in a design. Some tabulated code values still need checking against the printed standards; each module page lists its limitations.

Licence: [MIT](LICENSE)
