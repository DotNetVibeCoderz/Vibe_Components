# CivilEngineering.Net documentation

English | [Bahasa Indonesia](../id/index.md)

CivilEngineering.Net is an open-source .NET 10 framework for Open BIM, CAD, GIS, structural analysis, environmental simulation, hydrology, transportation and digital twins. Each discipline is a separate NuGet package. The libraries depend only on the .NET base class library, calculate in SI units, and cite the standard behind each engineering formula.

New here? Read [Getting started](getting-started.md), then open the page for your discipline.

## Guides

| Page | What you will find |
|---|---|
| [Getting started](getting-started.md) | Installation, a first program, units, building from source |
| [Architecture](architecture.md) | Layers, dependency graph, design principles |
| [Project templates](templates.md) | `dotnet new` starters for console, Blazor and Avalonia |
| [CLI and MCP server](cli.md) | The `cenet` command-line tool and its tools for AI assistants |
| [Gallery](gallery.md) | Web and desktop sample applications |
| [Samples](../../samples/README.md) | Small console programs for end-to-end workflows |
| [Publishing packages](publishing.md) | Packing and pushing to NuGet |
| [Contributing](contributing.md) | Code rules, tests, documentation |

## Modules

| Package | Purpose | Page |
|---|---|---|
| `CivilEngineering.Core` | Vectors, matrices, linear solvers, units | [Core and Geometry](core-geometry.md) |
| `CivilEngineering.Geometry` | Polygons, curves, triangulation, meshes, spatial indices | [Core and Geometry](core-geometry.md) |
| `CivilEngineering.BIM` | IFC reading and writing, queries, clash detection, quantity takeoff, glTF and 3D Tiles | [BIM](bim.md) |
| `CivilEngineering.GIS` | Coordinate systems, GeoJSON, rasters, terrain, vegetation indices, LiDAR | [GIS](gis.md) |
| `CivilEngineering.Structural` | 3D frame and truss analysis, seismic analysis, concrete and steel design | [Structural](structural.md) |
| `CivilEngineering.Hydrology` | Design rainfall, runoff, watersheds, hydraulics, flood, reservoirs, irrigation | [Hydrology](hydrology.md) |
| `CivilEngineering.Environment` | Sun, radiation, shading, daylight, OTTV, thermal, wind, green rating | [Environment](environment.md) |
| `CivilEngineering.Transport` | Alignments, earthwork, pavement, capacity, signals, traffic simulation | [Transport](transport.md) |
| `CivilEngineering.DigitalTwin` | Twin graph, MQTT telemetry, rules and alerts, structural health monitoring | [Digital twin](digital-twin.md) |
| `CivilEngineering.AI` | LLM clients, tool calling, document retrieval | [AI and agents](ai-agents.md) |
| `CivilEngineering.Agents` | Engineering agents built on the analysis modules | [AI and agents](ai-agents.md) |
| `CivilEngineering.CAD` | DXF reading and writing, plan drawings | [CAD and visualization](cad-visualization.md) |
| `CivilEngineering.Visualization` | Scene graph, glTF, Three.js, SVG charts, PNG | [CAD and visualization](cad-visualization.md) |
| `CivilEngineering.Rust.Native` | Rust kernels with a managed fallback | [Native kernels](native.md) |
| `CivilEngineering.Cluster` | Distributed simulation: load-case fan-out, Monte Carlo floods, parameter sweeps, multi-tenant coordinator | [Cluster](cluster.md) |
| `CivilEngineering.Integrations.*` | NetTopologySuite, Semantic Kernel/MEAI, MQTTnet, SQLite/PostGIS/DuckDB, Azure Digital Twins and Event Hubs, GeoPandas.Net | [Integrations](integrations.md) |

## Engineering responsibility

The library automates calculations. It does not replace the judgement of a qualified engineer. Check the assumptions and limitations listed on each page, and verify results independently before using them in a real design.

---

Made by Gravicode Studios, led by Kang Fadhil.
