# CivilEngineering.Net

**Open BIM, GIS, structural analysis, environmental simulation and digital twins for .NET 10.**
Made by Gravicode Studios, led by Kang Fadhil (*Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*).

![CivilEngineering.Net Gallery](https://raw.githubusercontent.com/DotNetVibeCoderz/Vibe_Components/main/CivilEngineering.Net/docs/screenshots/web-home.png)

| Package | Contents |
|---|---|
| `CivilEngineering.Core` / `.Geometry` | Dimension-checked units (SI, kgf, imperial), linear algebra, polygons, NURBS, Delaunay/Voronoi, meshes |
| `CivilEngineering.BIM` / `.CAD` | IFC2x3/4/4.3 read and write, queries, clash detection, quantity takeoff, glTF and 3D Tiles; DXF |
| `CivilEngineering.GIS` / `.Hydrology` | CRS, GeoJSON, DEM and LiDAR; rainfall frequency, IDF, Nakayasu, watersheds, 2D flood, irrigation |
| `CivilEngineering.Structural` | 3D frame and shell FEM, P-Delta, modal and response spectrum (SNI 1726), pushover (N2), concrete and steel checks (SNI 2847 / 1729) |
| `CivilEngineering.Environment` / `.Transport` | Solar, shadows, OTTV, wind, GREENSHIP; alignments, earthwork, pavement, signals, traffic simulation |
| `CivilEngineering.DigitalTwin` | DTDL twins, MQTT, alerts, frequency identification, fatigue |
| `CivilEngineering.AI` / `.Agents` | Claude, OpenAI-compatible, Azure, Gemini and Ollama clients; RAG; engineering agents |
| `CivilEngineering.Visualization` / `.Rust.Native` | glTF, Three.js, SVG charts; Rust and GPU (wgpu) kernels with a managed fallback |
| `CivilEngineering.Cluster` | Distributed simulation: load cases, Monte Carlo floods, parameter sweeps, multi-tenant coordinator |
| `CivilEngineering.Integrations.*` | NetTopologySuite, Semantic Kernel/MEAI, MQTTnet, SQLite/PostGIS/DuckDB, Azure Digital Twins/Event Hubs, GeoPandas.Net |
| `CivilEngineering.Cli` / `.Templates` | The `cenet` tool with an MCP server; `dotnet new` templates |

```bash
dotnet add package CivilEngineering.Structural
dotnet tool install -g CivilEngineering.Cli
dotnet new install CivilEngineering.Templates
```

```csharp
using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Samples;

var model = SampleModels.SmallOfficeBuilding();
var report = ClashDetector.Detect(model);
Console.WriteLine($"{report.HardCount} hard clash(es)");
```

This is an early release (0.x). Results must be reviewed by a qualified engineer before they are used in a design;
some code-table values still need checking against the printed standards (see the limitations section of each docs page).

Documentation (English and Bahasa Indonesia), gallery apps and source:
https://github.com/DotNetVibeCoderz/Vibe_Components/tree/main/CivilEngineering.Net
