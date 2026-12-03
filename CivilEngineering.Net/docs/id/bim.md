# BIM

[English](../en/bim.md) | Bahasa Indonesia

`CivilEngineering.BIM` membaca dan menulis berkas IFC, melakukan query, mengubah bentuk menjadi mesh, mencari clash, menghitung volume pekerjaan, dan mengekspor ke format web.

```bash
dotnet add package CivilEngineering.BIM
```

Blok kode di halaman ini membentuk satu program. Lihat juga [samples/BimClashAndQto](../../samples/BimClashAndQto/Program.cs).

## Standar dan format

| Format | Dukungan |
|---|---|
| ISO 10303-21 (STEP Part 21) | Baca dan tulis |
| IFC2x3, IFC4, IFC4x3 | Baca. `IfcBuilder` menulis IFC4 ADD2 TC1 |
| glTF 2.0 dan GLB, JSON Three.js | Tulis |
| OGC 3D Tiles 1.1 | Tulis, dengan isi GLB |

## Membuat model

Semua masukan builder dalam meter. Argumen kedua konstruktor menentukan satuan panjang yang ditulis ke berkas.

```csharp
using CivilEngineering.BIM.Ifc;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

var builder = new IfcBuilder("Guard house", IfcLengthUnit.Millimetre);
IfcHandle ground = builder.AddStorey("Ground floor", elevation: 0);
builder.AddSlab(ground, Polygon2.Rectangle(6, 4), thickness: 0.15);

IfcHandle wall = builder.AddWall(ground, new Vec2(0, 0), new Vec2(6, 0), thickness: 0.15, height: 3.0, name: "Front wall");
builder.AddDoor(wall, offset: 1.0, width: 0.9, height: 2.1);
builder.AddPropertySet(wall, "Pset_WallCommon", new Dictionary<string, object?>
{
    ["IsExternal"] = true,
    ["FireRating"] = "REI 60",
});

builder.AddBeam(ground, new Vec3(0, 2, 2.75), new Vec3(6, 2, 2.75), new IfcProfile.Rectangle(0.25, 0.40), "B1");
builder.AddPipe(ground, new Vec3(3, 0.5, 2.75), new Vec3(3, 3.5, 2.75), outerDiameter: 0.10, name: "Drain pipe");
builder.Save("guard-house.ifc");
```

Secara bawaan `IfcBuilder` bersifat deterministik: urutan pemanggilan yang sama menghasilkan GlobalId yang sama.

## Membaca dan melakukan query

```csharp
IfcModel model = IfcModel.Load("guard-house.ifc");
Console.WriteLine($"{model.ProjectName}, {model.Schema}, {model.Elements.Count} elements");

foreach (SpatialNode node in model.SpatialTree!.Descendants())
    Console.WriteLine($"{node.IfcType} {node.Name}: {node.Elements.Count}");

BimElement front = model.Query()
    .OfType("IfcWall")
    .InStorey("Ground floor")
    .WhereProperty("Pset_WallCommon", "IsExternal", true)
    .Single();
Console.WriteLine(front.GetProperty("Pset_WallCommon", "FireRating"));
```

Pilihan yang sama dalam bentuk teks, berguna untuk masukan pengguna dan CLI:

```csharp
IReadOnlyList<BimElement> walls = model.Select("IfcWall[Pset_WallCommon.IsExternal=true][Storey='Ground floor']");
IReadOnlyList<BimElement> services = model.Select("IfcDuctSegment, IfcPipeSegment");
Console.WriteLine($"{walls.Count} wall, {services.Count} service element");
```

- Tipe mencakup subtipenya. `*` cocok dengan semua tipe.
- Operatornya `=`, `!=`, `<`, `<=`, `>`, `>=`, dan `~=` (mengandung, tanpa membedakan huruf besar-kecil). Path tanpa operator memeriksa apakah properti itu ada.
- `*.Property` mencari di semua property set. `Name`, `GlobalId`, `Storey`, `Material`, `ObjectType`, `Tag`, `PredefinedType`, dan `Type` adalah atribut elemen.

Nilai properti dan kuantitas dikonversi ke SI, apa pun satuan yang dipakai berkasnya.

## Mendeteksi clash

```csharp
using CivilEngineering.BIM.Clash;

ClashReport report = ClashDetector.Detect(model, new ClashOptions
{
    Rules = [ClashRule.AllHard, ClashRule.MepVsStructure(clearance: 0.05)],
});
foreach (Clash clash in report.Clashes)
    Console.WriteLine($"{clash.Id} {clash.Type}: {clash.A.Name} x {clash.B.Name}, {clash.Distance * 1000:F0} mm");
File.WriteAllText("clashes.csv", report.ToCsv());
```

Bounding-volume hierarchy mencari pasangan kandidat, lalu pengujian segitiga yang eksak menentukan hasilnya. Bidang yang hanya bersentuhan bukan clash. Secara bawaan, detektor melewati bukaan, pasangan yang menempel (pintu dan dindingnya), serta agregat dan bagiannya.

## Menghitung volume pekerjaan

```csharp
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Quantities;
using CivilEngineering.BIM.Samples;

IfcModel office = SampleModels.SmallOfficeBuilding();
ModelGeometry geometry = IfcGeometryExtractor.ExtractModel(office);
QuantityTakeoff takeoff = QuantityTakeoff.Compute(office, geometry);
foreach (QuantityGroup g in takeoff.ByType())
    Console.WriteLine($"{g.Key,-16}{g.Count,5}{g.Volume,10:F2} m3{g.Area,10:F2} m2{g.Length,10:F2} m");
File.WriteAllText("takeoff.csv", takeoff.ToCsv());
```

`Compute` mengutamakan kuantitas yang tersimpan di berkas (`Qto_*BaseQuantities`) dan mengukur mesh bila datanya tidak ada. `ElementQuantities.Source` menunjukkan sumber yang dipakai. Gunakan `preferIfcQuantities: false` agar selalu diukur dari geometri.

### Bukaan dan operasi boolean

Ekstraktor memotong setiap `IfcOpeningElement` (yang terhubung lewat `IfcRelVoidsElement`) dari elemen induknya dengan CSG mesh, sehingga `ElementGeometry.Mesh` adalah badan neto. Badan tanpa bukaan tetap tersedia sebagai `GrossMesh`. `IfcBooleanResult` dan `IfcBooleanClippingResult` juga dievaluasi, untuk `DIFFERENCE`, `INTERSECTION`, dan `UNION`. Operand setengah ruang (`IfcHalfSpaceSolid`, `IfcBoxedHalfSpace`, dan `IfcPolygonalBoundedHalfSpace` pada `IfcPlane`) dipotong sebagai kotak besar yang terbatas.

```csharp
ElementGeometry window = geometry.Elements.First(e => e.SubtractedOpenings > 0);
Console.WriteLine($"{window.Element.Name}: gross {window.GrossMesh.Volume:F3} m3, net {window.Mesh.Volume:F3} m3");

ElementQuantities host = takeoff.Items.First(i => i.ElementId == window.Element.Id);
Console.WriteLine($"Net {host.Volume:F3} of {host.GrossVolume:F3} m3, net side area {host.Area:F2} of {host.GrossArea:F2} m2");

var shaft = new IfcBuilder("Shaft", IfcLengthUnit.Metre);
IfcHandle level = shaft.AddStorey("L1", 0);
IfcHandle floor = shaft.AddSlab(level, Polygon2.Rectangle(8, 6), 0.2);
shaft.AddSlabOpening(floor, Polygon2.Rectangle(2, 1.5, new Vec2(3, 2)), "Riser");
```

Karena itu perhitungan volume melaporkan volume dan luas neto. Bila berkas hanya menyimpan base quantities bruto untuk elemen induk yang berbukaan, nilai neto diukur pada geometri yang sudah dipotong, sedangkan `GrossVolume` dan `GrossArea` menyimpan nilai bruto. Elemen induk atau bukaan yang bukan solid tertutup tetap berbadan bruto dan mendapat catatan `OpeningsNotSubtracted`. Operasi boolean yang tidak dapat dievaluasi kembali ke operand pertamanya dan diberi tanda `Approximated`. Setel `GeometryOptions.SubtractOpenings` atau `EvaluateBooleans` ke false untuk kembali ke perilaku versi 0.1.

## Ekspor untuk viewer

```csharp
using CivilEngineering.BIM.Export;

BimExport.Save(office, "office.glb");
File.WriteAllText("office.three.json", BimExport.ToThreeJson(office));

TilesetResult tiles = Tiles3D.Write(office, "tiles", new Tiles3DOptions
{
    Location = new GeoLocation(LatitudeDegrees: -6.1754, LongitudeDegrees: 106.8272),
});
Console.WriteLine($"{tiles.ContentPaths.Count} tiles");
```

Setiap elemen menjadi satu node. GlobalId, tipe, lantai, dan propertinya masuk ke `extras` glTF atau `userData` Three.js, sehingga viewer dapat menampilkannya saat elemen dipilih.

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `IfcModel`, `BimElement`, `SpatialNode` | Tampilan bertipe dari berkas IFC |
| `IfcBuilder`, `IfcProfile`, `IfcMeasure` | Menulis model IFC4 |
| `BimQuery`, `QueryLanguage` | Query fluent dan teks |
| `IfcGeometryExtractor`, `ModelGeometry`, `GeometryIssue` | Bentuk tertriangulasi dan diagnostik |
| `ClashDetector`, `ClashRule`, `ClashReport` | Deteksi clash |
| `QuantityTakeoff`, `QuantityGroup`, `ElementQuantities` | Kuantitas neto dan bruto, CSV |
| `BimExport`, `BimSceneBuilder`, `Tiles3D` | glTF, Three.js, dan 3D Tiles |
| `StepFile`, `StepEntity`, `StepWriter` | Akses tingkat rendah ke berkas STEP apa pun |

## Batasan

- Bukaan dan operasi boolean memerlukan mesh operand yang tertutup. Bila tidak, badan bruto atau operand pertama dipertahankan dan diberi tanda. Setengah ruang harus berupa bidang datar. Permukaan dasar lengkung kembali ke operand pertama.
- CSV kuantitas berisi nilai neto. Nilai bruto tersedia lewat `GrossVolume` dan `GrossArea`.
- Ekstrusi meruncing dikonversi sebagai ekstrusi lurus dan diberi tanda.
- Bentuk yang tidak didukung diganti kotak pembatas bila `FallbackToBoundingBox` aktif (bawaannya aktif). Selalu periksa `ModelGeometry.Issues` sebelum mengandalkan hasil clash atau pengukuran.
- `IfcBuilder` mencakup dinding, pelat, kolom, balok, batang, duct, pipa, pintu, jendela, serta bukaan dinding dan pelat. Gunakan `StepWriter` untuk entitas lain.
- ifcXML dan ifcZIP tidak dapat dibaca.
