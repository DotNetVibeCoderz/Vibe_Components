using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Quantities;
using CivilEngineering.BIM.Samples;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.BIM.Tests;

/// <summary>Openings cut by CSG; expected values are hand-computed box volumes and face areas.</summary>
public class OpeningTests
{
    private static IfcModel Model(IfcLengthUnit unit)
    {
        var b = new IfcBuilder("Openings", unit, deterministic: true);
        var l1 = b.AddStorey("L1", 0);
        var w = b.AddWall(l1, new Vec2(0, 0), new Vec2(6, 0), 0.25, 3, "Wall A");
        b.AddDoor(w, 0.5, 1.0, 2.1);
        b.AddWindow(w, 2.5, 0.9, 1.5, 1.2);
        b.AddWallOpening(w, 4.5, 2.0, 0.6, 0.4, "Duct sleeve");
        var s = b.AddSlab(l1, Polygon2.Rectangle(8, 6), 0.2, 0, "Slab A");
        b.AddSlabOpening(s, Polygon2.Rectangle(2, 1.5, new Vec2(3, 2)), "Stair void");
        return b.ToModel();
    }

    [Theory]
    [InlineData(IfcLengthUnit.Metre)]
    [InlineData(IfcLengthUnit.Millimetre)]
    public void WallAndSlabOpeningsAreSubtracted(IfcLengthUnit unit)
    {
        var m = Model(unit);
        var geo = IfcGeometryExtractor.ExtractModel(m);
        var wall = geo.Elements.Single(e => e.Element.Name == "Wall A");
        double openings = 1.0 * 2.1 + 1.5 * 1.2 + 0.6 * 0.4;
        Assert.Equal(6 * 3 * 0.25 - openings * 0.25, wall.Mesh.Volume, 7);
        Assert.Equal(6 * 3 * 0.25, wall.GrossMesh.Volume, 7);
        Assert.Equal(3, wall.SubtractedOpenings);
        Assert.Equal(0, wall.UnsubtractedOpenings);
        Assert.True(wall.Mesh.IsClosed);
        Assert.False(wall.IsApproximate);

        var slab = geo.Elements.Single(e => e.Element.Name == "Slab A");
        Assert.Equal((48 - 3) * 0.2, slab.Mesh.Volume, 7);
        Assert.True(slab.Mesh.IsClosed);

        var qto = QuantityTakeoff.Compute(m);
        var wq = qto.Items.Single(i => i.Name == "Wall A");
        Assert.Equal(6 * 3 * 0.25 - openings * 0.25, wq.Volume!.Value, 6);
        Assert.Equal(6 * 3 * 0.25, wq.GrossVolume!.Value, 6);
        Assert.Equal(18 - openings, wq.Area!.Value, 6);       // net side area
        Assert.Equal(18, wq.GrossArea!.Value, 6);
        var sq = qto.Items.Single(i => i.Name == "Slab A");
        Assert.Equal(45, sq.Area!.Value, 6);
        Assert.Equal(48, sq.GrossArea!.Value, 6);
        var walls = qto.ByType().Single(g => g.Key == "IfcWall");
        Assert.Equal(walls.GrossVolume - openings * 0.25, walls.Volume, 6);
    }

    [Fact]
    public void SubtractionCanBeDisabled()
    {
        var m = Model(IfcLengthUnit.Metre);
        var geo = IfcGeometryExtractor.ExtractModel(m, new GeometryOptions { SubtractOpenings = false });
        var wall = geo.Elements.Single(e => e.Element.Name == "Wall A");
        Assert.Equal(6 * 3 * 0.25, wall.Mesh.Volume, 9);
        Assert.Equal(3, wall.UnsubtractedOpenings);
        Assert.Contains(wall.Issues, i => i.Kind == GeometryIssueKind.OpeningsNotSubtracted);
    }

    [Fact]
    public void OfficeKeepsDuctBeamClashAndNetWalls()
    {
        var m = SampleModels.SmallOfficeBuilding();
        var geo = IfcGeometryExtractor.ExtractModel(m);
        Assert.DoesNotContain(geo.Issues, i => i.Kind == GeometryIssueKind.OpeningsNotSubtracted);
        var hosts = geo.Elements.Where(e => e.SubtractedOpenings > 0).ToList();
        Assert.Equal(3, hosts.Count);
        Assert.All(hosts, h => Assert.Equal(h.GrossMesh.Volume - 2.0 * 1.4 * 0.25, h.Mesh.Volume, 6));
        var report = ClashDetector.Detect(geo);
        var hard = Assert.Single(report.Clashes, c => c.Type == ClashType.Hard);
        Assert.Contains("clash", hard.A.Name + hard.B.Name, StringComparison.Ordinal);
    }
}
