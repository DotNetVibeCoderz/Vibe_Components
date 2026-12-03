using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Samples;

namespace CivilEngineering.BIM.Tests;

public class SampleModelTests
{
    private static readonly Lazy<IfcModel> Office = new(SampleModels.SmallOfficeBuilding);
    private static readonly Lazy<ModelGeometry> OfficeGeometry = new(() => IfcGeometryExtractor.ExtractModel(Office.Value));

    [Fact]
    public void OfficeLoadsWithExpectedCounts()
    {
        var m = Office.Value;
        Assert.Equal(IfcSchemaVersion.Ifc4, m.Schema);
        Assert.Equal(0.001, m.LengthUnitScale, 12);
        Assert.Equal(36, m.OfType("IfcColumn").Count());
        Assert.Equal(51, m.OfType("IfcBeam").Count());
        Assert.Equal(4, m.OfType("IfcSlab").Count());
        Assert.Equal(30, m.OfType("IfcWall").Count());
        Assert.Equal(3, m.OfType("IfcWindow").Count());
        Assert.Equal(4, m.OfType("IfcDuctSegment").Count());
        Assert.Single(m.OfType("IfcPipeSegment"));
        Assert.Equal(5, m.OfType("IfcFlowSegment").Count());
        Assert.Equal(3, m.Storeys.Count);
        Assert.Equal(7.2, m.Storeys[2].Elevation!.Value, 9);
        Assert.Equal(36 + 51 + 4 + 30 + 3 + 5, m.Elements.Count);
    }

    [Fact]
    public void OfficeGeometryExtractsEveryElement()
    {
        var g = OfficeGeometry.Value;
        Assert.Equal(Office.Value.Elements.Count, g.Elements.Count);
        Assert.DoesNotContain(g.Issues, i => i.Kind is GeometryIssueKind.Error or GeometryIssueKind.Unsupported or GeometryIssueKind.BoundingBoxFallback);
        var col = g.Elements.First(e => e.Element.IsA("IfcColumn"));
        Assert.Equal(0.4 * 0.4 * 3.4, col.Mesh.Volume, 6);
        var b = g.Bounds;
        Assert.Equal(-0.2, b.Min.X, 6);
        Assert.Equal(18.2, b.Max.X, 6);
        Assert.Equal(-0.2, b.Min.Z, 6);
        Assert.Equal(10.8, b.Max.Z, 6);
    }

    [Fact]
    public void OfficeHasOneHardAndOneClearanceClash()
    {
        var report = ClashDetector.Detect(OfficeGeometry.Value, new ClashOptions { Rules = [ClashRule.AllHard, ClashRule.MepVsStructure(0.05)] });
        Assert.Equal(1, report.HardCount);
        Assert.Equal(1, report.ClearanceCount);
        var hard = report.Clashes.Single(c => c.Type == ClashType.Hard);
        Assert.Contains(new[] { hard.A.IfcType, hard.B.IfcType }, t => t == "IfcDuctSegment");
        Assert.Contains(new[] { hard.A.IfcType, hard.B.IfcType }, t => t == "IfcBeam");
        Assert.Equal(0.225, hard.Distance, 6);
        Assert.Equal(9.0, hard.Location.X, 6);
        Assert.Equal(7.0, hard.Location.Y, 6);
        var clear = report.Clashes.Single(c => c.Type == ClashType.Clearance);
        Assert.Equal(0.03, clear.Distance, 4);
        Assert.Contains(new[] { clear.A.IfcType, clear.B.IfcType }, t => t == "IfcPipeSegment");
    }
}
