using System.Xml.Linq;
using CivilEngineering.CAD.Drawing;
using CivilEngineering.CAD.Dxf;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.CAD.Tests;

public class DxfTests
{
    private static string Dxf(params string[] pairs) => string.Join("\n", pairs) + "\n";

    private const string Header = "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n";
    private const string Tables = "0\nSECTION\n2\nTABLES\n0\nTABLE\n2\nLAYER\n70\n1\n0\nLAYER\n2\nWALLS\n70\n0\n62\n1\n6\nCONTINUOUS\n0\nENDTAB\n0\nENDSEC\n";

    private static CadDocument Doc(string entities, string blocks = "") =>
        DxfReader.Parse(Header + Tables + blocks + "0\nSECTION\n2\nENTITIES\n" + entities + "0\nENDSEC\n0\nEOF\n");

    [Fact]
    public void ReadsHeaderUnitsAndLayers()
    {
        var doc = Doc("0\nLINE\n8\nWALLS\n10\n0\n20\n0\n30\n0\n11\n1000\n21\n0\n31\n0\n");
        Assert.Equal(DrawingUnits.Millimeters, doc.Units);
        Assert.Equal(0.001, doc.Units.ToMetres(), 12);
        var layer = doc.GetLayer("WALLS");
        Assert.NotNull(layer);
        Assert.Equal(1, layer!.Color);
        var line = Assert.IsType<CadLine>(Assert.Single(doc.Entities));
        Assert.Equal("WALLS", line.Layer);
        Assert.Equal(1000, line.Length, 9);
    }

    [Fact]
    public void ReadsCircleArcPointTextAndMText()
    {
        var doc = Doc(
            "0\nCIRCLE\n8\n0\n10\n5\n20\n5\n30\n0\n40\n2\n" +
            "0\nARC\n8\n0\n10\n0\n20\n0\n30\n0\n40\n1\n50\n0\n51\n90\n" +
            "0\nPOINT\n8\n0\n10\n3\n20\n4\n30\n5\n" +
            "0\nTEXT\n8\n0\n10\n1\n20\n2\n30\n0\n40\n0.5\n1\nGrid A\n50\n30\n" +
            "0\nMTEXT\n8\n0\n10\n0\n20\n0\n30\n0\n40\n0.3\n1\n{\\fArial|b1;Hello}\\PWorld\n");
        Assert.Equal(2, Assert.Single(doc.Entities.OfType<CadCircle>()).Radius);
        var arc = Assert.Single(doc.Entities.OfType<CadArc>());
        Assert.Equal(90, arc.SweepAngle, 9);
        Assert.True(arc.EndPoint.ApproximatelyEquals(new Vec3(0, 1, 0), 1e-9));
        Assert.Equal(new Vec3(3, 4, 5), Assert.Single(doc.Entities.OfType<CadPoint>()).Position);
        var text = Assert.Single(doc.Entities.OfType<CadText>());
        Assert.Equal("Grid A", text.Value);
        Assert.Equal(30, text.Rotation, 9);
        var mtext = Assert.Single(doc.Entities.OfType<CadMText>());
        Assert.Equal("Hello\nWorld", DxfText.StripMText(mtext.Value));
    }

    [Fact]
    public void LwPolylineBulgeBecomesSemicircle()
    {
        // Two vertices with bulge 1 (180°) and closed: a full circle of radius 1 made of two semicircles.
        var doc = Doc("0\nLWPOLYLINE\n8\n0\n90\n2\n70\n1\n10\n-1\n20\n0\n42\n1\n10\n1\n20\n0\n42\n1\n");
        var pl = Assert.IsType<CadPolyline>(Assert.Single(doc.Entities));
        Assert.True(pl.IsClosed);
        Assert.True(pl.HasBulges);
        var pts = pl.TessellatedPoints(2);
        Assert.All(pts, p => Assert.Equal(1, p.XY.Length, 6));
        var poly = pl.ToPolygon2(1);
        Assert.Equal(Math.PI, poly.Area, 2);
    }

    [Fact]
    public void BulgeArcGeometry()
    {
        var arc = CadGeometry.BulgeArc(new Vec2(0, 0), new Vec2(2, 0), Math.Tan(Math.PI / 8)); // 90° arc
        Assert.NotNull(arc);
        var (center, radius, _, sweep) = arc!.Value;
        Assert.Equal(Math.Sqrt(2), radius, 9);
        Assert.Equal(Math.PI / 2, Math.Abs(sweep), 9);
        Assert.True(center.ApproximatelyEquals(new Vec2(1, 1), 1e-9) || center.ApproximatelyEquals(new Vec2(1, -1), 1e-9));
    }

    [Fact]
    public void Polyline3DWithVertices()
    {
        var doc = Doc("0\nPOLYLINE\n8\n0\n66\n1\n70\n8\n" +
                      "0\nVERTEX\n8\n0\n10\n0\n20\n0\n30\n0\n70\n32\n" +
                      "0\nVERTEX\n8\n0\n10\n3\n20\n4\n30\n12\n70\n32\n" +
                      "0\nSEQEND\n");
        var pl = Assert.IsType<CadPolyline>(Assert.Single(doc.Entities));
        Assert.True(pl.Is3D);
        Assert.Equal(13, pl.ToPolyline3().Length, 9);
    }

    [Fact]
    public void InsertTransformsBlockEntities()
    {
        string blocks = "0\nSECTION\n2\nBLOCKS\n0\nBLOCK\n8\n0\n2\nCOL\n70\n0\n10\n1\n20\n0\n30\n0\n" +
                        "0\nLINE\n8\n0\n10\n1\n20\n0\n30\n0\n11\n2\n21\n0\n31\n0\n0\nENDBLK\n0\nENDSEC\n";
        var doc = Doc("0\nINSERT\n8\nWALLS\n2\nCOL\n10\n10\n20\n10\n30\n0\n41\n2\n42\n2\n43\n2\n50\n90\n", blocks);
        var ins = Assert.IsType<CadInsert>(Assert.Single(doc.Entities));
        Assert.Equal("COL", ins.BlockName);
        var line = Assert.IsType<CadLine>(Assert.Single(doc.Explode()));
        // Block line (1,0)-(2,0) relative to base (1,0) → (0,0)-(1,0); scale 2 → (0,0)-(2,0); rotate 90° → (0,0)-(0,2); move to (10,10).
        Assert.True(line.Start.ApproximatelyEquals(new Vec3(10, 10, 0), 1e-9));
        Assert.True(line.End.ApproximatelyEquals(new Vec3(10, 12, 0), 1e-9));
        Assert.Equal("WALLS", line.Layer); // layer 0 inside blocks inherits the insert layer
    }

    [Fact]
    public void Reads3DFace()
    {
        var doc = Doc("0\n3DFACE\n8\n0\n10\n0\n20\n0\n30\n0\n11\n1\n21\n0\n31\n0\n12\n1\n22\n1\n32\n1\n13\n1\n23\n1\n33\n1\n");
        var f = Assert.IsType<CadFace3D>(Assert.Single(doc.Entities));
        Assert.True(f.IsTriangle);
        Assert.Equal(3, f.Corners.Count);
    }

    [Fact]
    public void MalformedInputReportsLine()
    {
        var ex = Assert.Throws<DxfException>(() => DxfReader.Parse("0\nSECTION\n2\nENTITIES\n0\nLINE\n10\nabc\n0\nENDSEC\n0\nEOF\n"));
        Assert.Contains("line", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteReadRoundTripPreservesEntities()
    {
        var doc = new CadDocument(DrawingUnits.Meters);
        doc.AddLayer("A-WALL", AciColor.Yellow);
        doc.AddLayer("S-GRID", AciColor.Red, "CENTER");
        doc.Add(new CadLine(new Vec3(0, 0, 0), new Vec3(10, 0, 0)) { Layer = "A-WALL" });
        doc.Add(new CadPolyline([new(new Vec3(0, 0, 0), 0.5), new(new Vec3(4, 0, 0)), new(new Vec3(4, 3, 0))], true) { Layer = "A-WALL" });
        doc.Add(new CadPolyline([new(new Vec3(0, 0, 0)), new(new Vec3(1, 1, 5))]) { Is3D = true });
        doc.Add(new CadCircle(new Vec3(5, 5, 0), 1.5) { Layer = "S-GRID", Color = AciColor.Blue });
        doc.Add(new CadArc(new Vec3(0, 0, 0), 2, 45, 135));
        doc.Add(new CadPoint(new Vec3(1, 2, 3)));
        doc.Add(new CadText(new Vec3(1, 1, 0), "Café 'A'", 0.4, 15));
        doc.Add(new CadMText(new Vec3(2, 2, 0), "Line1\nLine2", 0.3));
        doc.Add(new CadFace3D(new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(1, 1, 1), new Vec3(0, 1, 1)));
        var block = new CadBlock("BUBBLE");
        block.Add(new CadCircle(Vec3.Zero, 0.5));
        doc.AddBlock(block);
        doc.Add(new CadInsert("BUBBLE", new Vec3(3, 3, 0), 2, 30));

        string dxf = doc.ToDxf();
        Assert.Contains("AC1009", dxf);
        Assert.DoesNotContain("LWPOLYLINE", dxf); // R12 has no LWPOLYLINE
        Assert.EndsWith("EOF\r\n", dxf);

        var back = DxfReader.Parse(dxf);
        Assert.Equal(DrawingUnits.Meters, back.Units);
        Assert.Equal(AciColor.Yellow, back.GetLayer("A-WALL")!.Color);
        Assert.Equal("CENTER", back.GetLayer("S-GRID")!.LineType, ignoreCase: true);
        Assert.Single(back.Entities.OfType<CadLine>());
        var polys = back.Entities.OfType<CadPolyline>().ToList();
        Assert.Equal(2, polys.Count);
        Assert.Contains(polys, p => p.IsClosed && p.Vertices[0].Bulge == 0.5);
        Assert.Contains(polys, p => p.Is3D && p.Vertices[1].Position.Z == 5);
        Assert.Equal(AciColor.Blue, back.Entities.OfType<CadCircle>().Single().Color);
        Assert.Equal(90, back.Entities.OfType<CadArc>().Single().SweepAngle, 9);
        Assert.Contains(back.Entities.OfType<CadText>(), t => t.Value == "Café 'A'");
        // R12 has no MTEXT: each paragraph is written as a TEXT line.
        Assert.Contains(back.Entities.OfType<CadText>(), t => t.Value == "Line2");
        Assert.Single(back.Entities.OfType<CadFace3D>());
        var ins = back.Entities.OfType<CadInsert>().Single();
        Assert.Equal(2, ins.Scale.X, 9);
        Assert.Equal(30, ins.Rotation, 9);
        Assert.True(back.Blocks.ContainsKey("BUBBLE"));
        Assert.Equal(doc.Bounds().Min.X, back.Bounds().Min.X, 6);
        Assert.Equal(doc.Bounds().Max.Y, back.Bounds().Max.Y, 6);
    }

    [Fact]
    public void WrittenDxfHasBalancedSections()
    {
        var doc = StructuralGrid.FromSpacings([6, 6, 6], [7, 7]);
        var lines = doc.ToDxf().Split("\r\n");
        int sections = 0, ends = 0;
        for (int i = 0; i + 1 < lines.Length; i += 2)
        {
            Assert.True(int.TryParse(lines[i].Trim(), out _), $"Group code expected at line {i + 1}: '{lines[i]}'");
            if (lines[i].Trim() == "0" && lines[i + 1] == "SECTION") sections++;
            if (lines[i].Trim() == "0" && lines[i + 1] == "ENDSEC") ends++;
        }
        Assert.Equal(sections, ends);
        Assert.True(sections >= 3);
    }

    [Fact]
    public void StructuralGridCounts()
    {
        var doc = StructuralGrid.FromSpacings([6, 6, 6], [7, 7], new GridOptions { ShowDimensions = false });
        var gridLines = doc.Entities.OfType<CadLine>().Where(l => l.Layer == "S-GRID").ToList();
        Assert.Equal(4 + 3, gridLines.Count);
        Assert.Equal(2 * 7, doc.Entities.OfType<CadCircle>().Count()); // bubbles at both ends
        var labels = doc.Entities.OfType<CadText>().Select(t => t.Value).ToHashSet();
        Assert.Contains("1", labels);
        Assert.Contains("4", labels);
        Assert.Contains("C", labels);
        Assert.Equal("J", StructuralGrid.LetterLabel(8)); // skips I
        Assert.Equal("AA", StructuralGrid.LetterLabel(24));

        var withDims = StructuralGrid.FromSpacings([6, 6, 6], [7, 7]);
        Assert.Contains(withDims.Entities.OfType<CadText>(), t => t.Value == "18000");
    }

    [Fact]
    public void PlanFromFootprints()
    {
        var hole = new[] { new Vec2(4, 4), new Vec2(6, 4), new Vec2(6, 6), new Vec2(4, 6) };
        var fp = new Polygon2([new(0, 0), new(10, 0), new(10, 10), new(0, 10)], [hole]);
        var doc = PlanDrawing.Create([new PlanFootprint(fp, "Block A"), new PlanFootprint(Polygon2.Rectangle(5, 3, new Vec2(15, 0)), "Shed")]);
        Assert.Equal(3, doc.Entities.OfType<CadPolyline>().Count()); // two outers + one hole
        Assert.Contains(doc.Entities.OfType<CadText>(), t => t.Value == "Block A");
        Assert.Contains(doc.Entities.OfType<CadText>(), t => t.Value == "96.0 m²");
        double filled = doc.Entities.OfType<CadSolid>().Where(s => s.Layer == "A-FOOTPRINT-FILL")
            .Sum(s => Math.Abs(Polygon2.SignedArea(s.Corners.Select(c => c.XY).ToArray())));
        Assert.Equal(96 + 15, filled, 6);
        Assert.Contains(doc.Entities.OfType<CadText>(), t => t.Value == "20000"); // overall width 0..20 m

        var polygons = doc.ToPolygons("A-FOOTPRINT");
        Assert.Equal(3, polygons.Count);
    }

    [Fact]
    public void SvgExportHasOneGroupPerLayer()
    {
        var doc = StructuralGrid.FromSpacings([6, 6], [5]);
        PlanDrawing.Draw(doc, [new PlanFootprint(Polygon2.Rectangle(12, 5), "Hall")]);
        string svg = CadSvgExporter.ToSvg(doc, new CadSvgOptions { Title = "Grid" });
        var x = XDocument.Parse(svg);
        XNamespace ns = "http://www.w3.org/2000/svg";
        var ids = x.Descendants(ns + "g").Select(g => (string?)g.Attribute("id")).Where(i => i is not null).ToHashSet();
        foreach (var layer in new[] { "S-GRID", "S-GRID-IDEN", "A-FOOTPRINT", "A-FOOTPRINT-FILL", "A-ANNO-TEXT" })
            Assert.Contains(layer, ids);
        Assert.Contains(x.Descendants(ns + "text"), t => t.Value == "Hall");
        Assert.Contains(x.Descendants(ns + "text"), t => t.Value == "B");
    }

    [Fact]
    public void LoadsFileFromDisk()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cad-test-{Guid.NewGuid():N}.dxf");
        try
        {
            var doc = StructuralGrid.FromSpacings([5], [5]);
            doc.Save(path);
            var back = CadDocument.Load(path);
            Assert.Equal(doc.Entities.Count, back.Entities.Count);
        }
        finally { File.Delete(path); }
    }
}
