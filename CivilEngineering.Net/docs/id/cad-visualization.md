# CAD dan visualisasi

[English](../en/cad-visualization.md) | Bahasa Indonesia

`CivilEngineering.CAD` membaca dan menulis gambar DXF. `CivilEngineering.Visualization` mendeskripsikan scene, grafik, dan citra tanpa bergantung pada renderer. Keluarannya berupa berkas yang dapat ditampilkan browser, viewer, atau engine desktop.

```bash
dotnet add package CivilEngineering.CAD              # includes Visualization
dotnet add package CivilEngineering.Visualization
```

Blok kode di halaman ini membentuk satu program.

## Menggambar dan menyimpan DXF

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

## Gambar siap pakai

```csharp
using CivilEngineering.Geometry.Primitives;

CadDocument grid = StructuralGrid.FromSpacings(xSpacings: [6, 6, 8], ySpacings: [7.5, 7.5]);
grid.Save("grid.dxf");

CadDocument plan = PlanDrawing.Create([new PlanFootprint(Polygon2.Rectangle(18, 14), "Office")]);
CadSvgExporter.Save(plan, "plan.svg", new CadSvgOptions { ShowScaleBar = true });
```

## Membaca DXF

```csharp
using CivilEngineering.CAD.Dxf;

DxfReadResult read = DxfReader.ParseDetailed(File.ReadAllText("column.dxf"));
Console.WriteLine($"{read.Version}, {read.Document.Entities.Count} entities, {read.Skipped.Count} skipped types");
foreach (Polygon2 outline in read.Document.ToPolygons("S-COLS"))
    Console.WriteLine($"Area {outline.Area:F4} m2");
```

Gunakan `DrawingUnits.ToMetres` untuk menskalakan gambar yang dibuat dalam milimeter.

## Scene untuk web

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

Di browser, `THREE.GLTFLoader` membaca GLB dan `THREE.ObjectLoader` membaca JSON. Metadatanya tersedia di `userData`.

## Grafik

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

Grafik berupa teks SVG. Di Blazor, tampilkan dengan `@((MarkupString)chart.ToSvg())`.

## Citra

```csharp
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;

double[] values = Enumerable.Range(0, 64 * 64).Select(i => Math.Sin(i % 64 / 10.0) * Math.Cos(i / 64 / 10.0)).ToArray();
RasterImage.FromGrid(values, 64, 64, ColorMap.Viridis).Upscale(4).SavePng("field.png");
```

Peta warna bawaan adalah Viridis, Turbo, Terrain, CoolWarm, Blues, dan Grayscale.

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `CadDocument`, `CadLayer`, `CadBlock`, `CadEntity` | Model gambar |
| `DxfReader`, `DxfWriter` | Berkas DXF |
| `StructuralGrid`, `PlanDrawing`, `CadDimensions`, `CadSvgExporter` | Pembantu gambar |
| `Scene`, `SceneNode`, `Material` | Scene graph |
| `GltfWriter`, `GltfReader`, `ThreeJsExporter` | Pertukaran data 3D |
| `LineChart`, `BarChart`, `ContourPlot` | Grafik |
| `SvgCanvas`, `SvgWriter` | Gambar vektor khusus dalam koordinat dunia atau piksel |
| `RasterImage`, `ColorMap`, `Rgba`, `Palette` | Citra dan warna |

## Batasan

- DXF hanya dalam bentuk ASCII. DWG dan DXF biner tidak didukung.
- Penulis DXF menargetkan AutoCAD R12 (AC1009). Light-weight polyline menjadi `POLYLINE`, dan teks multibaris menjadi beberapa entitas `TEXT`.
- Pembaca DXF menerima berkas sampai rilis 2018. Paper space dan tipe yang tidak didukung seperti `HATCH` dan `DIMENSION` dilewati dan dihitung jumlahnya.
- Dimensi digambar sebagai garis dan teks biasa, jadi tidak ikut berubah saat geometrinya berubah.
- Pembaca glTF mengabaikan tekstur, skin, dan animasi. Penulisnya mengekspor geometri, material, dan metadata.
- Library ini tidak menggambar apa pun di layar. Gunakan Three.js, ThreeNet, atau engine lain. [Galeri](gallery.md) menunjukkan keduanya.
