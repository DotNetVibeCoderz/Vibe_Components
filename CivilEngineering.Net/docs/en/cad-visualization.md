# CAD and visualization

English | [Bahasa Indonesia](../id/cad-visualization.md)

`CivilEngineering.CAD` reads and writes DXF drawings. `CivilEngineering.Visualization` describes scenes, charts and images without depending on a renderer. The output is a file that a browser, a viewer or a desktop engine can show.

```bash
dotnet add package CivilEngineering.CAD              # includes Visualization
dotnet add package CivilEngineering.Visualization
```

The code blocks on this page form one program.

## Draw and save a DXF

```csharp
using CivilEngineering.CAD.Drawing;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;

var drawing = new CadDocument(DrawingUnits.Meters);
drawing.AddLayer("S-COLS", AciColor.Red);
drawing.AddLayer("S-NOTE", AciColor.White);
drawing.Add(CadPolyline.FromPoints([new Vec2(0, 0), new Vec2(0.4, 0), new Vec2(0.4, 0.4), new Vec2(0, 0.4)], closed: true) with { Layer = "S-COLS" });
drawing.Add(new CadCircle(new Vec3(0.2, 0.2, 0), 0.05) { Layer = "S-COLS" });
drawing.Add(new CadText(new Vec3(0, 0.5, 0), "K1 400x400", Height: 0.1) { Layer = "S-NOTE" });
CadDimensions.AddLinear(drawing, new Vec2(0, 0), new Vec2(0.4, 0), offset: -0.2, textHeight: 0.05);
drawing.Save("column.dxf");
File.WriteAllText("column.svg", drawing.ToSvg());
```

## Ready-made drawings

```csharp
using CivilEngineering.Geometry.Primitives;

CadDocument grid = StructuralGrid.FromSpacings(xSpacings: [6, 6, 8], ySpacings: [7.5, 7.5]);
grid.Save("grid.dxf");

CadDocument plan = PlanDrawing.Create([new PlanFootprint(Polygon2.Rectangle(18, 14), "Office")]);
CadSvgExporter.Save(plan, "plan.svg", new CadSvgOptions { ShowScaleBar = true });
```

## Read a DXF

```csharp
using CivilEngineering.CAD.Dxf;

DxfReadResult read = DxfReader.ParseDetailed(File.ReadAllText("column.dxf"));
Console.WriteLine($"{read.Version}, {read.Document.Entities.Count} entities, {read.Skipped.Count} skipped types");
foreach (Polygon2 outline in read.Document.ToPolygons("S-COLS"))
    Console.WriteLine($"Area {outline.Area:F4} m2");
```

Use `DrawingUnits.ToMetres` to scale drawings made in millimetres.

## Scenes for the web

```csharp
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Visualization.Gltf;
using CivilEngineering.Visualization.Scenes;
using CivilEngineering.Visualization.ThreeJs;

var scene = new Scene("Footing");
scene.Add("Pad", MeshBuilder.Box(new Vec3(-1, -1, 0), new Vec3(2, 2, 0.4)), Material.Concrete)
    .WithMetadata("mark", "F1");
SceneNode column = scene.Add("Column", MeshBuilder.Cylinder(radius: 0.2, height: 3), Material.Concrete);
column.Transform = Mat4.Translation(new Vec3(0, 0, 0.4));

GltfWriter.Save(scene, "footing.glb");
ThreeJsExporter.Save(scene, "footing.three.json");
Console.WriteLine($"{scene.Statistics.Triangles} triangles, height {scene.Bounds.Size.Z} m");
```

In the browser, `THREE.GLTFLoader` reads the GLB and `THREE.ObjectLoader` reads the JSON. Metadata arrives in `userData`.

## Charts

```csharp
using CivilEngineering.Visualization.Charts;

double[] x = Enumerable.Range(0, 61).Select(i => i / 10.0).ToArray();
new LineChart { Title = "Bending moment", XAxisLabel = "x (m)", YAxisLabel = "M (kN·m)", YIncludesZero = true }
    .AddSeries("Live load", x, x.Select(v => 20 * v * (6 - v) / 2))
    .AddReferenceLine(100, "Capacity")
    .Save("moment.svg");

var bars = new BarChart { Title = "Concrete volume", YAxisLabel = "m³", ShowValues = true };
bars.Categories.AddRange(["Level 1", "Level 2"]);
bars.AddSeries("Slabs", [42.1, 40.3]).AddSeries("Columns", [6.2, 5.8]).Save("volume.svg");

ContourPlot.FromFunction((px, py) => 25 * Math.Exp(-(px * px + py * py) / 50),
    new BoundingBox2(new Vec2(-15, -10), new Vec2(15, 10))).Save("settlement.svg");
```

Charts are SVG text. In Blazor, show one with `@((MarkupString)chart.ToSvg())`.

## Images

```csharp
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;

double[] values = Enumerable.Range(0, 64 * 64).Select(i => Math.Sin(i % 64 / 10.0) * Math.Cos(i / 64 / 10.0)).ToArray();
RasterImage.FromGrid(values, 64, 64, ColorMap.Viridis).Upscale(4).SavePng("field.png");
```

Built-in maps are Viridis, Turbo, Terrain, CoolWarm, Blues and Grayscale.

## Main types

| Type | Use |
|---|---|
| `CadDocument`, `CadLayer`, `CadBlock`, `CadEntity` | Drawing model |
| `DxfReader`, `DxfWriter` | DXF files |
| `StructuralGrid`, `PlanDrawing`, `CadDimensions`, `CadSvgExporter` | Drawing helpers |
| `Scene`, `SceneNode`, `Material` | Scene graph |
| `GltfWriter`, `GltfReader`, `ThreeJsExporter` | 3D exchange |
| `LineChart`, `BarChart`, `ContourPlot` | Charts |
| `SvgCanvas`, `SvgWriter` | Custom vector figures in world or pixel coordinates |
| `RasterImage`, `ColorMap`, `Rgba`, `Palette` | Images and colours |

## Limitations

- DXF is ASCII only. DWG and binary DXF are not supported.
- The writer targets AutoCAD R12 (AC1009). Light-weight polylines become `POLYLINE` and multi-line text becomes several `TEXT` entities.
- The reader accepts files up to the 2018 release. It skips and counts paper space and unsupported types such as `HATCH` and `DIMENSION`.
- Dimensions are drawn as plain lines and text, so they do not update with the geometry.
- The glTF reader ignores textures, skins and animations. The writer exports geometry, materials and metadata.
- The library draws nothing on screen. Use Three.js, ThreeNet or another engine. The [gallery](gallery.md) shows both.
