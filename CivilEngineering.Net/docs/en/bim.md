# BIM

English | [Bahasa Indonesia](../id/bim.md)

`CivilEngineering.BIM` reads and writes IFC files, queries their content, converts shapes to meshes, finds clashes, measures quantities and exports to web formats.

```bash
dotnet add package CivilEngineering.BIM
```

The code blocks on this page form one program. See also [samples/BimClashAndQto](../../samples/BimClashAndQto/Program.cs).

## Standards and formats

| Format | Support |
|---|---|
| ISO 10303-21 (STEP Part 21) | Read and write |
| IFC2x3, IFC4, IFC4x3 | Read. `IfcBuilder` writes IFC4 ADD2 TC1 |
| glTF 2.0 and GLB, Three.js JSON | Write |
| OGC 3D Tiles 1.1 | Write, with GLB content |

## Create a model

All builder input is in metres. The second constructor argument sets the length unit written to the file.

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

`IfcBuilder` is deterministic by default: the same calls produce the same GlobalIds.

## Read and query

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

The same selection as text, which is useful for user input and the CLI:

```csharp
IReadOnlyList<BimElement> walls = model.Select("IfcWall[Pset_WallCommon.IsExternal=true][Storey='Ground floor']");
IReadOnlyList<BimElement> services = model.Select("IfcDuctSegment, IfcPipeSegment");
Console.WriteLine($"{walls.Count} wall, {services.Count} service element");
```

- Types include their subtypes. `*` matches every type.
- Operators are `=`, `!=`, `<`, `<=`, `>`, `>=` and `~=` (contains, case-insensitive). A path without an operator tests that the property exists.
- `*.Property` searches every property set. `Name`, `GlobalId`, `Storey`, `Material`, `ObjectType`, `Tag`, `PredefinedType` and `Type` are element attributes.

Property measures and quantities are converted to SI, whatever unit the file uses.

## Detect clashes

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

A bounding-volume hierarchy finds candidate pairs, then exact triangle tests decide. Faces that only touch are not clashes. By default the detector skips openings, hosted pairs (a door and its wall) and an aggregate with its parts.

## Measure quantities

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

`Compute` prefers the quantities stored in the file (`Qto_*BaseQuantities`) and measures the mesh when they are missing. `ElementQuantities.Source` tells you which one was used. Pass `preferIfcQuantities: false` to always measure.

### Openings and booleans

The extractor cuts every `IfcOpeningElement` (linked by `IfcRelVoidsElement`) out of its host with mesh CSG, so `ElementGeometry.Mesh` is the net body. The unvoided body stays available as `GrossMesh`. `IfcBooleanResult` and `IfcBooleanClippingResult` are evaluated too, for `DIFFERENCE`, `INTERSECTION` and `UNION`. Half-space operands (`IfcHalfSpaceSolid`, `IfcBoxedHalfSpace` and `IfcPolygonalBoundedHalfSpace` on an `IfcPlane`) are clipped as large bounded boxes.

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

Quantity takeoff therefore reports net volumes and areas. When the file only stores gross base quantities for a host with openings, the net values are measured on the cut geometry and `GrossVolume` and `GrossArea` keep the gross ones. A host or opening that is not a closed solid keeps its gross body and gets an `OpeningsNotSubtracted` issue. A boolean that cannot be evaluated falls back to its first operand and is flagged `Approximated`. Set `GeometryOptions.SubtractOpenings` or `EvaluateBooleans` to false to restore the 0.1 behaviour.

## Export for viewers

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

Each element becomes a node. Its GlobalId, type, storey and properties go to glTF `extras` or Three.js `userData`, so a viewer can show them on selection.

## Main types

| Type | Use |
|---|---|
| `IfcModel`, `BimElement`, `SpatialNode` | Typed view of an IFC file |
| `IfcBuilder`, `IfcProfile`, `IfcMeasure` | Writing IFC4 models |
| `BimQuery`, `QueryLanguage` | Fluent and text queries |
| `IfcGeometryExtractor`, `ModelGeometry`, `GeometryIssue` | Triangulated shapes and diagnostics |
| `ClashDetector`, `ClashRule`, `ClashReport` | Clash detection |
| `QuantityTakeoff`, `QuantityGroup`, `ElementQuantities` | Net and gross quantities, CSV |
| `BimExport`, `BimSceneBuilder`, `Tiles3D` | glTF, Three.js and 3D Tiles |
| `StepFile`, `StepEntity`, `StepWriter` | Low-level access to any STEP file |

## Limitations

- Openings and booleans need closed operand meshes. Otherwise the gross body or first operand is kept and flagged. Half spaces must be planar. Curved base surfaces fall back to the first operand.
- The quantity CSV holds the net values. Gross values are available through `GrossVolume` and `GrossArea`.
- Tapered extrusions are converted as straight ones and flagged.
- An unsupported shape becomes a bounding box when `FallbackToBoundingBox` is on, which is the default. Always check `ModelGeometry.Issues` before relying on clashes or measured quantities.
- `IfcBuilder` covers walls, slabs, columns, beams, members, ducts, pipes, doors, windows and wall and slab openings. Use `StepWriter` for other entities.
- ifcXML and ifcZIP are not read.
