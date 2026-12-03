using System.Text.Json;
using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Export;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Quantities;
using CivilEngineering.BIM.Query;
using CivilEngineering.BIM.Samples;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Gltf;

namespace CivilEngineering.BIM.Tests;

public class OfficeWorkflowTests
{
    private static readonly Lazy<IfcModel> Office = new(SampleModels.SmallOfficeBuilding);
    private static readonly Lazy<ModelGeometry> Geo = new(() => IfcGeometryExtractor.ExtractModel(Office.Value));

    [Fact]
    public void SpatialTreeAndElementViews()
    {
        var m = Office.Value;
        var tree = m.SpatialTree!;
        Assert.Equal("IfcProject", tree.IfcType);
        var site = Assert.Single(tree.Children);
        Assert.Equal("IfcSite", site.IfcType);
        var building = Assert.Single(site.Children);
        Assert.Equal("Office Block A", building.Name);
        Assert.Equal(["Level 1", "Level 2", "Level 3"], building.Children.Select(s => s.Name));
        Assert.Equal(m.Elements.Count, tree.AllElements().Count());

        var wall = m.Query().OfType("IfcWall").First();
        Assert.Equal("Level 1", wall.StoreyName);
        Assert.Equal(["Brick"], wall.Materials);
        Assert.Equal(true, wall.GetProperty("Pset_WallCommon", "IsExternal"));
        Assert.Equal("REI60", wall.GetProperty("Pset_WallCommon", "FireRating"));
        Assert.Equal(0.25, wall.GetQuantity("Width")!.Value, 9); // written in mm, read in m
        Assert.Equal("STANDARD", wall.PredefinedType);
        Assert.True(IfcGuid.IsValid(wall.GlobalId));

        var window = m.Query().OfType("IfcWindow").First();
        Assert.Equal("Level 1", window.StoreyName);
        Assert.NotNull(window.HostId);
        Assert.Equal("IfcWall", m.GetElement(window.HostId!.Value)!.IfcType);
        Assert.Equal(1.4, (double)window.GetProperty("Pset_WindowCommon", "ThermalTransmittance")!, 9);

        var all = m.Elements.Select(e => e.GlobalId).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Same(wall, m.FindByGlobalId(wall.GlobalId));
        Assert.Equal("ROOF", m.Query().OfType("IfcSlab").NameContains("Roof").Single().PredefinedType);
    }

    [Fact]
    public void FluentQueries()
    {
        var m = Office.Value;
        Assert.Equal(30, m.Query().OfType("IfcWall").WhereProperty("Pset_WallCommon", "IsExternal", true).Count());
        Assert.Equal(17, m.Query().OfType("IfcBeam").InStorey("level 2").Count());
        Assert.Equal(5, m.Query().OfType("IfcFlowSegment").Count());
        Assert.Equal(36, m.Query().WithMaterial("concrete").OfType("IfcColumn").Count());
        Assert.Equal(30, m.Query().OfType("IfcColumn").WhereProperty("*", "IsExternal", true).Count()); // 10 perimeter columns × 3
        Assert.Equal(m.Elements.Count, m.Query().OfType("IfcProduct").Count());
        var byType = m.Query().CountByType();
        Assert.Equal(("IfcBeam", 51), byType[0]);
    }

    [Theory]
    [InlineData("IfcWall[Pset_WallCommon.IsExternal=true]", 30)]
    [InlineData("IfcWall[Pset_WallCommon.IsExternal=false]", 0)]
    [InlineData("IfcBeam[Storey='Level 2']", 17)]
    [InlineData("IfcBeam[Storey=\"Level 2\"][Qto_BeamBaseQuantities.Length>6]", 8)]
    [InlineData("IfcDuctSegment, IfcPipeSegment", 5)]
    [InlineData("IfcBuildingElement[Material~=brick]", 30)]
    [InlineData("IfcSlab[PredefinedType=ROOF]", 1)]
    [InlineData("*[Name~='clash']", 1)]
    [InlineData("IfcColumn[LoadBearing=true and Storey='Level 1']", 12)]
    [InlineData("IfcColumn[*.Reference='C400x400' & Qto_ColumnBaseQuantities.Length>=3.4]", 36)]
    [InlineData("IfcWindow[Pset_WindowCommon.ThermalTransmittance<2]", 3)]
    [InlineData("IfcDoor", 0)]
    [InlineData("IfcSlab[Pset_SlabCommon.Reference]", 4)]
    public void TextQueries(string query, int expected) =>
        Assert.Equal(expected, Office.Value.Select(query).Count);

    [Theory]
    [InlineData("IfcWall[")]
    [InlineData("IfcWall[Name=]")]
    [InlineData("IfcWall[Name='x'")]
    [InlineData("IfcWall extra")]
    public void QuerySyntaxErrors(string query) =>
        Assert.Throws<FormatException>(() => QueryLanguage.Parse(query));

    [Fact]
    public void QuantityTakeoffPrefersElementQuantities()
    {
        var qto = QuantityTakeoff.Compute(Office.Value, Geo.Value);
        Assert.Equal(Office.Value.Elements.Count, qto.Items.Count);
        var slabs = qto.ByType().Single(g => g.Key == "IfcSlab");
        Assert.Equal(4, slabs.Count);
        Assert.Equal(4 * 18.4 * 14.4 * 0.2, slabs.Volume, 6);
        Assert.Equal(4 * 18.4 * 14.4, slabs.Area, 6);
        var walls = qto.ByType().Single(g => g.Key == "IfcWall");
        Assert.Equal(30, walls.Count);
        // Walls without openings use the written base quantities. The first wall hosts a window: its file only has
        // gross quantities, so the net values are measured on the voided geometry (0.1.0 reported the gross values).
        var plainWall = qto.Items.First(i => i.IfcType == "IfcWall" && Office.Value.GetElement(i.ElementId)!.OpeningIds.Count == 0);
        Assert.Equal(QuantitySource.ElementQuantity, plainWall.Source);
        Assert.Equal(AreaKind.SideArea, plainWall.AreaKind);
        Assert.Equal(plainWall.Volume!.Value, plainWall.GrossVolume!.Value, 9);
        var wallItem = qto.Items.First(i => i.IfcType == "IfcWall");
        Assert.Equal(QuantitySource.Geometry, wallItem.Source);
        Assert.Equal(wallItem.GrossVolume!.Value - 2.0 * 1.4 * 0.25, wallItem.Volume!.Value, 6);   // 2.0 x 1.4 m window
        Assert.Equal(wallItem.GrossArea!.Value - 2.0 * 1.4, wallItem.Area!.Value, 6);
        Assert.Equal(walls.GrossVolume - 3 * 2.0 * 1.4 * 0.25, walls.Volume, 6);

        // Geometry-only takeoff agrees with the written base quantities.
        var geo = QuantityTakeoff.Compute(Office.Value, Geo.Value, preferIfcQuantities: false);
        var geoWalls = geo.ByType().Single(g => g.Key == "IfcWall");
        Assert.Equal(walls.Volume, geoWalls.Volume, 6);
        Assert.Equal(walls.Area, geoWalls.Area, 6);
        var geoBeams = geo.ByType().Single(g => g.Key == "IfcBeam");
        Assert.Equal(qto.ByType().Single(g => g.Key == "IfcBeam").Length, geoBeams.Length, 6);
        var geoSlab = geo.Items.First(i => i.IfcType == "IfcSlab");
        Assert.Equal(18.4 * 14.4, geoSlab.Area!.Value, 6);
        Assert.Equal(QuantitySource.Geometry, geoSlab.Source);

        Assert.Equal(3, qto.ByStorey().Count);
        Assert.Contains(qto.ByMaterial(), g => g.Key == "Brick" && g.Count == 30);
        var csv = qto.ToCsv();
        Assert.StartsWith("GlobalId,IfcType,Name,Storey,Material,Volume_m3", csv);
        Assert.Equal(qto.Items.Count + 1, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("IfcSlab,4,", QuantityTakeoff.ToCsv(qto.ByType(), "IfcType"));
        Assert.True(qto.Total.Volume > slabs.Volume);
    }

    [Fact]
    public void ClashReportExports()
    {
        var report = ClashDetector.Detect(Geo.Value, new ClashOptions { Rules = [ClashRule.AllHard, ClashRule.MepVsStructure(0.05)] });
        Assert.True(report.CandidatePairs > 0);
        var csv = report.ToCsv().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, csv.Length);
        using var json = JsonDocument.Parse(report.ToJson());
        Assert.Equal(1, json.RootElement.GetProperty("hard").GetInt32());
        Assert.Equal(2, json.RootElement.GetProperty("clashes").GetArrayLength());
        Assert.Equal(2, report.Summary().Sum(s => s.Count));

        // Openings are now cut from the walls (CSG), so even without skipping hosted elements the windows sit in
        // their openings without clashing; only the deliberate duct-beam clash remains (0.1.0 reported 1 + 3).
        var noSkip = ClashDetector.Detect(Geo.Value, new ClashOptions { SkipHostedElements = false });
        Assert.Equal(1, noSkip.HardCount);
        Assert.Contains(noSkip.Clashes, c => (c.A.Name + c.B.Name).Contains("clash", StringComparison.Ordinal));

        // A rule set limited to walls never reports the duct clash.
        var wallsOnly = ClashDetector.Detect(Geo.Value, new ClashOptions { Rules = [new ClashRule("walls", "IfcWall", "*")] });
        Assert.Equal(0, wallsOnly.HardCount);
    }

    [Fact]
    public void ExportsGlbWithMetadataAndTypeColours()
    {
        var glb = BimExport.ToGlb(Office.Value);
        var gltf = GltfReader.Read(glb);
        var meshNodes = gltf.WorldMeshes().ToList();
        Assert.Equal(Office.Value.Elements.Count, meshNodes.Count);
        var ids = meshNodes.Select(n => (string)n.Node.Extras["GlobalId"]!).ToHashSet();
        Assert.Contains(Office.Value.Elements[0].GlobalId, ids);
        Assert.Contains(meshNodes, n => (string)n.Node.Extras["IfcType"]! == "IfcDuctSegment");
        Assert.True(gltf.Materials.Count >= 6);
        Assert.Contains(gltf.Materials, mt => mt.Name == "IfcWindow" && mt.AlphaMode == "BLEND");
        // Y-up: the roof top (z = 10.8 m) becomes the maximum Y.
        var maxY = meshNodes.Max(n => n.WorldMesh.Bounds.Max.Y);
        Assert.Equal(10.8, maxY, 4);
        // Spatial hierarchy is preserved: Project → Site → Building → Storeys.
        Assert.Contains(gltf.Nodes, n => n.Name == "Level 2" && (string)n.Extras["IfcType"]! == "IfcBuildingStorey");

        using var three = JsonDocument.Parse(BimExport.ToThreeJson(Office.Value));
        Assert.Equal("Scene", three.RootElement.GetProperty("object").GetProperty("type").GetString());
        Assert.Equal(Office.Value.Elements.Count, three.RootElement.GetProperty("geometries").GetArrayLength());
    }

    [Fact]
    public void Writes3DTilesTileset()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bim-tiles-" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = Tiles3D.Write(Office.Value, dir, new Tiles3DOptions { Location = new GeoLocation(-6.2, 106.8, 10) });
            Assert.Equal(3, result.ContentPaths.Count);
            Assert.All(result.ContentPaths, p => Assert.True(File.Exists(p)));
            using var doc = JsonDocument.Parse(File.ReadAllText(result.TilesetPath));
            var root = doc.RootElement;
            Assert.Equal("1.1", root.GetProperty("asset").GetProperty("version").GetString());
            var r = root.GetProperty("root");
            Assert.Equal(16, r.GetProperty("transform").GetArrayLength());
            Assert.Equal(12, r.GetProperty("boundingVolume").GetProperty("box").GetArrayLength());
            Assert.Equal("ADD", r.GetProperty("refine").GetString());
            var children = r.GetProperty("children");
            Assert.Equal(3, children.GetArrayLength());
            foreach (var c in children.EnumerateArray())
                Assert.True(File.Exists(Path.Combine(dir, c.GetProperty("content").GetProperty("uri").GetString()!)));
            var glb = GltfReader.Load(result.ContentPaths[0]);
            Assert.NotEmpty(glb.WorldMeshes());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void EnuToEcefAtEquator()
    {
        var t = new GeoLocation(0, 0, 0).EnuToEcef();
        Assert.Equal(6378137.0, t[12], 3);
        Assert.Equal(0, t[13], 6);
        Assert.Equal(1, t[1], 9);  // east = +Y (ECEF)
        Assert.Equal(1, t[6], 9);  // north = +Z
        Assert.Equal(1, t[8], 9);  // up = +X
        Assert.Null(GeoLocation.FromIfcSite(Office.Value));
    }

    [Fact]
    public void BuilderWritesValidMetreModelAndRejectsBadInput()
    {
        var b = new IfcBuilder("Metre test", IfcLengthUnit.Metre);
        var l1 = b.AddStorey("L1", 0);
        var w = b.AddWall(l1, new Vec2(0, 0), new Vec2(3, 4), 0.2, 3);
        b.AddDoor(w, 1.0, 0.9, 2.1);
        b.AddSlab(l1, new Polygon2([new(0, 0), new(10, 0), new(10, 10), new(0, 10)], [[new(4, 4), new(6, 4), new(6, 6), new(4, 6)]]), 0.25);
        b.AddMember(l1, new Vec3(0, 0, 0), new Vec3(0, 0, 3), new IfcProfile.IShape(0.2, 0.3, 0.01, 0.015));
        b.AddPropertySet(w, "Custom", new Dictionary<string, object?> { ["Length"] = IfcMeasure.Length(5), ["Note"] = "ok", ["N"] = 3 });
        Assert.Throws<ArgumentException>(() => b.AddWall(l1, new Vec2(1, 1), new Vec2(1, 1), 0.2, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => b.AddWall(l1, new Vec2(0, 0), new Vec2(1, 1), -0.2, 3));

        var text = b.ToStepText();
        Assert.Same(text, b.ToStepText());
        Assert.Throws<InvalidOperationException>(() => b.AddStorey("late", 5));
        var m = IfcModel.Parse(text);
        Assert.Equal(1.0, m.LengthUnitScale);
        var wall = m.Query().OfType("IfcWall").Single();
        Assert.Equal(5.0, (double)wall.GetProperty("Custom", "Length")!, 9);
        Assert.Equal(5.0, wall.GetQuantity("Length")!.Value, 9);
        var g = IfcGeometryExtractor.ExtractModel(m);
        Assert.DoesNotContain(g.Issues, i => i.Kind is GeometryIssueKind.Error or GeometryIssueKind.Unsupported);
        var wg = g.Elements.Single(e => e.Element.IsA("IfcWall"));
        // The 0.9 x 2.1 m door opening is now cut from the wall (net); the unvoided body stays as GrossMesh.
        Assert.Equal(5 * 0.2 * 3 - 0.9 * 2.1 * 0.2, wg.Mesh.Volume, 9);
        Assert.Equal(5 * 0.2 * 3, wg.GrossMesh.Volume, 9);
        Assert.Equal(1, wg.SubtractedOpenings);
        Assert.True(wg.Mesh.IsClosed);
        Assert.DoesNotContain(wg.Issues, i => i.Kind == GeometryIssueKind.OpeningsNotSubtracted);
        var slab = g.Elements.Single(e => e.Element.IsA("IfcSlab"));
        Assert.Equal((100 - 4) * 0.25, slab.Mesh.Volume, 9);
        var member = g.Elements.Single(e => e.Element.IsA("IfcMember"));
        Assert.Equal(3, member.SweepLength!.Value, 9);
        Assert.Equal(3, member.Bounds.Max.Z, 9);
        // Every rooted entity has a unique, valid GlobalId.
        var guids = m.File.Entities.Where(e => e.Arguments.Count > 1 && e[0].Kind == Step.StepValueKind.String && e[0].AsString()!.Length == 22 && e.Type.StartsWith("IFC"))
            .Select(e => e[0].AsString()!).ToList();
        Assert.True(guids.Count > 10);
        Assert.All(guids, gid => Assert.True(IfcGuid.IsValid(gid)));
        Assert.Equal(guids.Count, guids.Distinct().Count());
    }

    [Fact]
    public void SampleIsDeterministic() =>
        Assert.Equal(SampleModels.SmallOfficeBuildingText(), SampleModels.SmallOfficeBuildingText());
}

public class TriangleTests
{
    [Fact]
    public void CrossingTrianglesIntersect()
    {
        Assert.True(TriangleIntersection.Intersects(
            new(0, 0, 0), new(2, 0, 0), new(0, 2, 0),
            new(0.5, 0.5, -1), new(0.5, 0.5, 1), new(1.5, 0.2, 0.5)));
    }

    [Fact]
    public void TouchingAndSeparatedTrianglesDoNotIntersect()
    {
        // Coplanar overlap (touching faces).
        Assert.False(TriangleIntersection.Intersects(new(0, 0, 0), new(2, 0, 0), new(0, 2, 0), new(0.1, 0.1, 0), new(1, 0.1, 0), new(0.1, 1, 0)));
        // Vertex touching the other's plane only.
        Assert.False(TriangleIntersection.Intersects(new(0, 0, 0), new(2, 0, 0), new(0, 2, 0), new(0.5, 0.5, 0), new(0.5, 0.5, 1), new(1, 0.5, 1)));
        // Far apart.
        Assert.False(TriangleIntersection.Intersects(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(5, 5, -1), new(5, 5, 1), new(6, 5, 0)));
    }

    [Fact]
    public void TriangleDistance()
    {
        var (d, a, b) = TriangleIntersection.Distance(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(0, 0, 2), new(1, 0, 2), new(0, 1, 2));
        Assert.Equal(2, d, 12);
        Assert.Equal(2, Vec3.Distance(a, b), 12);
        var (d2, _, _) = TriangleIntersection.Distance(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(2, 2, -1), new(2, 2, 1), new(3, 3, 0));
        Assert.Equal(Math.Sqrt(2) * 1.5, d2, 9); // closest edge point (0.5,0.5,0) to (2,2,0)
    }
}
