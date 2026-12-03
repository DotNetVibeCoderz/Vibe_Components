# Architecture

English | [Bahasa Indonesia](../id/architecture.md)

## Layers

| Layer | Projects | Responsibility |
|---|---|---|
| Applications | `cenet` CLI, gallery, templates | User interfaces |
| AI | `AI`, `Agents` | LLM clients, tool calling, retrieval, engineering agents |
| Domain | `BIM`, `GIS`, `CAD`, `Structural`, `Environment`, `Hydrology`, `Transport`, `DigitalTwin` | Engineering calculations and data formats |
| Presentation | `Visualization` | Scenes, charts and exports, without a renderer |
| Foundation | `Core`, `Geometry`, `Rust.Native` | Mathematics, units, geometry, native kernels |

## Dependency graph

An arrow means "references".

```mermaid
graph TD
    Geometry --> Core
    Native[Rust.Native] --> Core
    AI --> Core
    Visualization --> Geometry
    GIS --> Geometry
    Environment --> Geometry
    Transport --> Geometry
    DigitalTwin --> Geometry
    Structural --> Geometry
    Structural --> Native
    Hydrology --> GIS
    BIM --> Geometry
    BIM --> Visualization
    CAD --> Geometry
    CAD --> Visualization
    Agents --> AI
    Agents --> Structural
    Agents --> Hydrology
    Agents --> BIM
    Agents --> Environment
    Agents --> Transport
```

Lower layers never reference higher ones. A hydrology service, for example, does not pull in BIM or the LLM clients.

## Design principles

**Base class library only.** The library projects have no third-party package references. IFC, DXF, LAS, GeoJSON, EPW, glTF, PNG and MQTT are implemented in this repository. This keeps the dependency tree small and easy to audit.

**SI inside, any unit outside.** Calculations use m, N, Pa, kg and s. `UnitSystem` (SI, MKS, Imperial) only decides how values are displayed and read.

**Double precision.** Project coordinates such as UTM eastings lose precision in `float`. Geometry stays in `double` and becomes `float` only on export. The exporters can move large coordinates near the origin first (`SceneExportOptions.Recenter`).

**Native where it pays off.** Three kernels are written in Rust: the sparse solver, terrain derivatives and voxel downsampling. Each has a managed implementation, so a missing native library never breaks a program. See [Native kernels](native.md).

**Trimming and AOT.** All libraries set `IsAotCompatible`. JSON is read and written with source generation or the `System.Text.Json` DOM, not with reflection. AI tools are explicit delegates for the same reason.

**Traceable formulas.** XML documentation names the standard and clause or the paper behind a formula. Tests compare results with published examples or hand calculations. Design checks return their calculation steps, not only a ratio.

**Errors are reported, not hidden.** An unstable structure throws `StructuralInstabilityException` and names the node and degree of freedom when they are known. IFC geometry that cannot be converted exactly is listed in `ModelGeometry.Issues`.

## Coordinate conventions

| Context | Convention |
|---|---|
| Engineering and BIM models | Right-handed, Z up, metres |
| Environment | X east, Y north, Z up. Azimuth in degrees clockwise from north |
| Transport | X easting, Y northing. Azimuth in radians clockwise from north. Offsets positive to the right |
| GIS geographic | X longitude, Y latitude, degrees |
| Rasters | Row 0 at the north edge, origin at the lower-left corner |
| glTF and Three.js exports | Y up. The exporter applies the rotation |

## Names that appear in more than one module

Some type names are repeated because each discipline has its own meaning for them. Use a `using` alias when you need two in one file.

| Name | Namespaces |
|---|---|
| `Material` | `Structural.Model`, `Environment.Thermal`, `Visualization.Scenes` |
| `GeoLocation` | `Environment`, `BIM.Export` |
| `Contours` | `GIS.Terrain`, `Visualization.Charts` |

```csharp
using ThermalMaterial = CivilEngineering.Environment.Thermal.Material;
using SteelMaterial = CivilEngineering.Structural.Model.Material;

ThermalMaterial brick = CivilEngineering.Environment.Thermal.MaterialLibrary.Brick;
SteelMaterial steel = SteelMaterial.SteelGrade("BJ 41");
Console.WriteLine($"{brick.Name}, {steel.Name}");
```

Inside a namespace that starts with `CivilEngineering`, the name `Environment` refers to `CivilEngineering.Environment`. Write `System.Environment` for the .NET class.

## Roadmap

The brief also calls for storage adapters (PostGIS, DuckDB, SQLite), GPU solvers and distributed simulation. They belong to phase 4 and do not exist yet. See [PLAN.md](../../PLAN.md).
