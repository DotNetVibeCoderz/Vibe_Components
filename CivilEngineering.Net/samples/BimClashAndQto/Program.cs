// BimClashAndQto: author an IFC4 model, query it, detect clashes, take off quantities and export glTF / Three.js / 3D Tiles.
// Docs: docs/en/bim.md
using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Export;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Quantities;
using CivilEngineering.BIM.Samples;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

string output = Path.Combine(AppContext.BaseDirectory, "output");
Directory.CreateDirectory(output);

// 1. Author a small model. All builder input is in metres.
var builder = new IfcBuilder("Guard house", IfcLengthUnit.Millimetre);
IfcHandle ground = builder.AddStorey("Ground floor", elevation: 0);
builder.AddSlab(ground, Polygon2.Rectangle(6, 4), thickness: 0.15, name: "Floor slab");
IfcHandle wall = builder.AddWall(ground, new Vec2(0, 0), new Vec2(6, 0), thickness: 0.15, height: 3.0, name: "Front wall");
builder.AddDoor(wall, offset: 1.0, width: 0.9, height: 2.1, name: "Main door");
builder.AddWindow(wall, offset: 3.5, sillHeight: 0.9, width: 1.5, height: 1.2);
builder.AddPropertySet(wall, "Pset_WallCommon", new Dictionary<string, object?>
{
    ["IsExternal"] = true,
    ["FireRating"] = "REI 60",
    ["ThermalTransmittance"] = IfcMeasure.ThermalTransmittance(2.1),
});
IfcHandle beam = builder.AddBeam(ground, new Vec3(0, 2, 2.75), new Vec3(6, 2, 2.75), new IfcProfile.Rectangle(0.25, 0.40), "B1");
// This pipe runs through beam B1 on purpose.
builder.AddPipe(ground, new Vec3(3, 0.5, 2.75), new Vec3(3, 3.5, 2.75), outerDiameter: 0.10, name: "Drain pipe");
string ifcPath = Path.Combine(output, "guard-house.ifc");
builder.Save(ifcPath);

// 2. Read it back and look around.
IfcModel model = IfcModel.Load(ifcPath);
Console.WriteLine($"{model.ProjectName}: {model.Schema}, {model.File.Count} STEP entities, {model.Elements.Count} elements");
foreach (SpatialNode node in model.SpatialTree!.Descendants())
    Console.WriteLine($"  {node.IfcType,-20} {node.Name} ({node.Elements.Count} elements)");

BimElement frontWall = model.Query().OfType("IfcWall").WhereProperty("Pset_WallCommon", "IsExternal", true).Single();
Console.WriteLine($"Front wall: fire rating {frontWall.GetProperty("Pset_WallCommon", "FireRating")}, material {frontWall.Material}");
Console.WriteLine($"Text query: {model.Select("IfcWall[Pset_WallCommon.IsExternal=true], IfcBeam").Count} elements");

// 3. Clash detection with a hard rule and an MEP clearance rule.
ClashReport clashes = ClashDetector.Detect(model, new ClashOptions
{
    Rules = [ClashRule.AllHard, ClashRule.MepVsStructure(clearance: 0.05)],
});
Console.WriteLine($"\nClashes: {clashes.HardCount} hard, {clashes.ClearanceCount} clearance");
foreach (Clash c in clashes.Clashes)
    Console.WriteLine($"  {c.Id} {c.Type}: {c.A.Name} x {c.B.Name} at {c.Location.X:F2}, {c.Location.Y:F2}, {c.Location.Z:F2}");
File.WriteAllText(Path.Combine(output, "clashes.csv"), clashes.ToCsv());

// 4. Quantity takeoff of the built-in three-storey office.
IfcModel office = SampleModels.SmallOfficeBuilding();
ModelGeometry geometry = IfcGeometryExtractor.ExtractModel(office);
QuantityTakeoff takeoff = QuantityTakeoff.Compute(office, geometry);
Console.WriteLine($"\nOffice: {office.Elements.Count} elements, {geometry.TriangleCount} triangles, {geometry.Issues.Count} geometry issues");
foreach (QuantityGroup g in takeoff.ByType())
    Console.WriteLine($"  {g.Key,-16} {g.Count,4} pcs {g.Volume,9:F2} m3 {g.Area,9:F2} m2 {g.Length,9:F2} m");
File.WriteAllText(Path.Combine(output, "takeoff.csv"), takeoff.ToCsv());

// 5. Exports for web viewers.
BimExport.Save(office, Path.Combine(output, "office.glb"));
File.WriteAllText(Path.Combine(output, "office.three.json"), BimExport.ToThreeJson(office));
TilesetResult tiles = Tiles3D.Write(office, Path.Combine(output, "tiles"), new Tiles3DOptions
{
    Location = new GeoLocation(LatitudeDegrees: -6.1754, LongitudeDegrees: 106.8272),
});
Console.WriteLine($"\n3D Tiles: {tiles.ContentPaths.Count} content files");
Console.WriteLine($"Files written to {output}");
