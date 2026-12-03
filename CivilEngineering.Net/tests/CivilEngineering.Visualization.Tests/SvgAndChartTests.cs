using System.Globalization;
using System.Xml.Linq;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Charts;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Visualization.Tests;

public class SvgCanvasTests
{
    private static readonly XNamespace Ns = "http://www.w3.org/2000/svg";

    internal static string OutDir
    {
        get
        {
            var d = Path.Combine(Path.GetTempPath(), "CivilEngineering.Visualization.Tests");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    [Fact]
    public void Canvas_ProducesValidXml_WithLayersAndEvenOdd()
    {
        var c = new SvgCanvas(800, 600) { Title = "Plan", ShowTitle = true, ShowScaleBar = true };
        var slab = new Polygon2(
            [new Vec2(0, 0), new Vec2(20, 0), new Vec2(20, 12), new Vec2(0, 12)],
            [[new Vec2(8, 4), new Vec2(12, 4), new Vec2(12, 8), new Vec2(8, 8)]]);
        c.Layer("slabs", SvgStyle.Filled("#e0e0e0", "#333")).Polygon(slab);
        c.Layer("grid", SvgStyle.StrokeOnly("#888", 0.5, "6 3")).Line(new Vec2(0, -2), new Vec2(0, 14)).Circle(new Vec2(0, 15), 0.8);
        c.Text(new Vec2(10, 6), "Void <A&B>", SvgStyle.Text(12, anchor: "middle"));
        c.Arrow(new Vec2(-3, 0), new Vec2(0, 0));
        c.Dimension(new Vec2(0, 0), new Vec2(20, 0), -24);
        c.Arc(new Vec2(20, 12), 2, 0, Math.PI / 2);
        c.Marker(new Vec2(5, 5));
        string svg = c.ToSvg();
        File.WriteAllText(Path.Combine(OutDir, "canvas.svg"), svg);

        var doc = XDocument.Parse(svg);
        Assert.Equal("svg", doc.Root!.Name.LocalName);
        var ids = doc.Descendants(Ns + "g").Select(g => (string?)g.Attribute("id")).Where(i => i is not null).ToList();
        Assert.Contains("slabs", ids);
        Assert.Contains("grid", ids);
        Assert.Contains(doc.Descendants(Ns + "path"), p => (string?)p.Attribute("fill-rule") == "evenodd");
        Assert.Contains(doc.Descendants(Ns + "text"), t => t.Value == "20.00");
        Assert.Contains(doc.Descendants(Ns + "text"), t => t.Value == "Void <A&B>");
        Assert.Contains(doc.Descendants(Ns + "text"), t => t.Value == "Plan");
    }

    [Fact]
    public void AutoFit_KeepsContentInsideMargins_AndFlipsY()
    {
        var c = new SvgCanvas(400, 300) { Margin = 20 };
        c.Line(new Vec2(1000, 2000), new Vec2(1100, 2050));
        var a = c.WorldToScreen(new Vec2(1000, 2000));
        var b = c.WorldToScreen(new Vec2(1100, 2050));
        foreach (var p in new[] { a, b })
        {
            Assert.InRange(p.X, 19.99, 380.01);
            Assert.InRange(p.Y, 19.99, 280.01);
        }
        Assert.True(b.Y < a.Y, "higher world Y must be higher on screen (smaller pixel y)");
        Assert.Equal(360.0, b.X - a.X, 6); // width-limited fit: 100 m → 360 px
        Assert.Equal(3.6, c.Scale, 6);

        c.ViewWindow = new BoundingBox2(new Vec2(0, 0), new Vec2(10, 10));
        var o = c.WorldToScreen(Vec2.Zero);
        Assert.Equal(280, o.Y, 6);
    }

    [Fact]
    public void EmptyCanvas_IsValid()
    {
        var doc = XDocument.Parse(new SvgCanvas().ToSvg());
        Assert.NotNull(doc.Root);
    }

    [Fact]
    public void SvgWriter_EscapesAndBalancesGroups()
    {
        var w = new SvgWriter(100, 100, "#fff", "T&\"x\"");
        w.BeginGroup("g1").BeginGroup();
        w.Rect(0, 0, 10, 10, tooltip: "a<b");
        string s = w.Finish();
        var doc = XDocument.Parse(s);
        Assert.Equal(2, doc.Descendants(Ns + "g").Count());
        Assert.Equal("a<b", doc.Descendants(Ns + "rect").Last().Element(Ns + "title")!.Value);
        Assert.Throws<InvalidOperationException>(() => w.Rect(0, 0, 1, 1));
        Assert.Equal("1.23", SvgWriter.Num(1.2345));
        Assert.Equal("0", SvgWriter.Num(-0.001));
    }
}

public class ChartTests
{
    private static readonly XNamespace Ns = "http://www.w3.org/2000/svg";

    [Fact]
    public void LineChart_MultiSeries_HasLegendTitleAndLines()
    {
        var x = Enumerable.Range(0, 51).Select(i => i * 0.2).ToArray();
        var chart = new LineChart { Title = "Bending moment", Subtitle = "Simply supported beam, L = 10 m", XAxisLabel = "x (m)", YAxisLabel = "M (kN·m)" };
        chart.AddSeries("Dead load", x, x.Select(v => 5 * v * (10 - v)))
             .AddSeries("Live load", x, x.Select(v => 3 * v * (10 - v)), dashed: true)
             .AddSeries("Gap", [0, 1, 2, 3], [1, double.NaN, 3, 4], markers: true)
             .AddReferenceLine(100, "Capacity");
        string svg = chart.ToSvg();
        File.WriteAllText(Path.Combine(SvgCanvasTests.OutDir, "line.svg"), svg);
        var doc = XDocument.Parse(svg);
        Assert.Contains(doc.Descendants(Ns + "g"), g => (string?)g.Attribute("id") == "legend");
        Assert.Contains(doc.Descendants(Ns + "text"), t => t.Value == "Bending moment");
        Assert.Contains(doc.Descendants(Ns + "text"), t => t.Value == "Capacity");
        var series = doc.Descendants(Ns + "g").Single(g => (string?)g.Attribute("id") == "series");
        var paths = series.Elements(Ns + "path").ToList();
        Assert.Equal(3, paths.Count);
        Assert.Equal("#257de0", (string?)paths[0].Attribute("stroke"));
        Assert.Equal(2, paths[2].Attribute("d")!.Value.Count(ch => ch == 'M')); // NaN breaks the line
        Assert.Contains(doc.Descendants(Ns + "g"), g => (string?)g.Attribute("id") == "end-labels");
        // Ticks at nice values.
        Assert.Contains(doc.Descendants(Ns + "text"), t => t.Value == "150");
    }

    [Fact]
    public void LineChart_SingleSeries_HasNoLegend_AndManySeriesFallBackToGrey()
    {
        var one = new LineChart();
        one.AddSeries("only", [0, 1], [0, 1]);
        Assert.DoesNotContain("id=\"legend\"", one.ToSvg());

        var many = new LineChart();
        for (int i = 0; i < 10; i++) many.AddSeries($"s{i}", [0, 1], [i, i + 1]);
        var doc = XDocument.Parse(many.ToSvg());
        var strokes = doc.Descendants(Ns + "g").Single(g => (string?)g.Attribute("id") == "series")
            .Elements(Ns + "path").Select(p => (string?)p.Attribute("stroke")).ToList();
        Assert.Equal(8, strokes.Take(8).Distinct().Count());
        Assert.Equal("#9e9e9e", strokes[8]);
        Assert.Equal("#9e9e9e", strokes[9]);
        Assert.Throws<ArgumentException>(() => new LineChart().AddSeries("bad", [1, 2], [1]));
    }

    [Fact]
    public void BarChart_GroupedBars()
    {
        var chart = new BarChart { Title = "Concrete volume by storey", YAxisLabel = "Volume (m³)", ShowValues = true };
        chart.Categories.AddRange(["Level 1", "Level 2", "Level 3"]);
        chart.AddSeries("Slabs", [42.1, 42.1, 40.3]).AddSeries("Columns", [6.2, -1.5, double.NaN]);
        string svg = chart.ToSvg();
        File.WriteAllText(Path.Combine(SvgCanvasTests.OutDir, "bar.svg"), svg);
        var doc = XDocument.Parse(svg);
        var bars = doc.Descendants(Ns + "g").Single(g => (string?)g.Attribute("id") == "bars").Elements(Ns + "path").ToList();
        Assert.Equal(5, bars.Count);
        Assert.Contains(doc.Descendants(Ns + "title"), t => t.Value.Contains("Level 2 · Columns: -1.5"));
        Assert.Contains(doc.Descendants(Ns + "g"), g => (string?)g.Attribute("id") == "legend");

        chart.AddSeries("Bad", [1]);
        Assert.Throws<InvalidOperationException>(() => chart.ToSvg());
    }

    [Fact]
    public void BarChart_LongLabels_AreRotated()
    {
        var chart = new BarChart { Width = 300 };
        chart.Categories.AddRange(["IfcWallStandardCase", "IfcBuildingElementProxy", "IfcFlowSegment", "IfcSlab"]);
        chart.AddSeries("Count", [10, 3, 7, 4]);
        var doc = XDocument.Parse(chart.ToSvg());
        Assert.Contains(doc.Descendants(Ns + "text"), t => ((string?)t.Attribute("transform"))?.StartsWith("rotate(-35") == true);
    }

    [Fact]
    public void ContourPlot_HeatmapAndContours()
    {
        var extent = new BoundingBox2(new Vec2(0, 0), new Vec2(100, 60));
        var plot = ContourPlot.FromFunction((x, y) => Math.Sqrt((x - 50) * (x - 50) + (y - 30) * (y - 30)), extent, 60, 40);
        plot.Title = "Distance field";
        plot.ValueLabel = "m";
        plot.XAxisLabel = "Easting (m)";
        plot.YAxisLabel = "Northing (m)";
        plot.Map = ColorMap.Turbo;
        plot.Overlays.Add(Polygon2.Rectangle(10, 10, new Vec2(45, 25)));
        string svg = plot.ToSvg();
        File.WriteAllText(Path.Combine(SvgCanvasTests.OutDir, "contour.svg"), svg);
        var doc = XDocument.Parse(svg);
        Assert.Single(doc.Descendants(Ns + "image"));
        Assert.Contains(doc.Descendants(Ns + "linearGradient"), g => (string?)g.Attribute("id") == "colorbar");
        var contourPaths = doc.Descendants(Ns + "g").Single(g => (string?)g.Attribute("id") == "contours").Elements(Ns + "path").ToList();
        Assert.True(contourPaths.Count >= 5);

        plot.ShowHeatmap = false;
        Assert.Empty(XDocument.Parse(plot.ToSvg()).Descendants(Ns + "image"));
        Assert.Throws<ArgumentException>(() => new ContourPlot([1, 2, 3], 2, 2, extent));
    }

    [Fact]
    public void NiceScale_Ticks()
    {
        var s = NiceScale.Create(0.3, 97.2, 6);
        Assert.Equal(0, s.Min);
        Assert.Equal(100, s.Max);
        Assert.Equal(20, s.Step);
        Assert.Equal([0, 20, 40, 60, 80, 100], s.Ticks.ToArray());
        Assert.Equal("40", s.Format(40));

        var small = NiceScale.Create(-0.013, 0.042, 6);
        Assert.Equal(0.02, small.Step, 12);
        Assert.Equal("0.02", small.Format(0.02));

        var big = NiceScale.Create(0, 48_000, 6);
        Assert.Equal("40K", big.Format(40_000));

        var flat = NiceScale.Create(5, 5);
        Assert.True(flat.Max > flat.Min);
    }

    [Fact]
    public void Contours_ConeGivesClosedRing()
    {
        int n = 81;
        var extent = new BoundingBox2(new Vec2(-10, -10), new Vec2(10, 10));
        var v = new double[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                double x = -10 + i * 20.0 / (n - 1), y = -10 + j * 20.0 / (n - 1);
                v[j * n + i] = Math.Sqrt(x * x + y * y);
            }
        var lines = Contours.Isolines(v, n, n, 5.0, extent);
        Assert.Single(lines);
        Assert.True(lines[0].IsClosed);
        foreach (var p in lines[0].Points) Assert.Equal(5.0, p.Length, 1);
        var poly = new Polygon2(lines[0].Points);
        Assert.Equal(Math.PI * 25, poly.Area, 0.2);

        // Level touching the boundary gives an open line.
        var open = Contours.Isolines(v, n, n, 12.0, extent);
        Assert.Equal(4, open.Count);
        Assert.All(open, l => Assert.False(l.IsClosed));

        var levels = Contours.NiceLevels(0, 14.1, 7);
        Assert.Equal([2, 4, 6, 8, 10, 12, 14], levels.ToArray());
    }

    [Fact]
    public void Contours_Saddle_ProducesTwoSegments()
    {
        double[] v = [1, 0, 0, 1]; // row 0: (1, 0); row 1: (0, 1)
        var lines = Contours.Isolines(v, 2, 2, 0.5);
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Equal(2, l.Points.Count));
    }
}
