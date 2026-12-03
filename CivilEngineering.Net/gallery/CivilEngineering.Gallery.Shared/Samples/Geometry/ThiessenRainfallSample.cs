using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Triangulation;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Gallery.Shared.Samples.Geometry;

public sealed class ThiessenRainfallSample : Sample
{
    public override string Id => "thiessen-rainfall";
    public override SampleCategory Category => SampleCategory.Geometry;
    public override LocalizedText Title => "Average rainfall with Thiessen polygons | Rata-rata hujan dengan poligon Thiessen";
    public override LocalizedText Summary =>
        "Use Voronoi cells and a Delaunay triangulation to weight rain gauges by the area each one represents. | " +
        "Gunakan sel Voronoi dan triangulasi Delaunay untuk memberi bobot stasiun hujan menurut luas yang diwakilinya.";
    public override LocalizedText About => new(
        "The Voronoi cell of a gauge holds every point that is closer to it than to any other gauge; hydrologists call it a Thiessen polygon. Areal rainfall is the mean weighted by cell area. Delaunay triangles join neighbouring gauges and give a second estimate by linear interpolation.\n\nA plain average treats a cluster of gauges as if each stood for the same area, which is why the three results differ.",
        "Sel Voronoi sebuah stasiun memuat semua titik yang lebih dekat kepadanya daripada ke stasiun lain; ahli hidrologi menyebutnya poligon Thiessen. Hujan wilayah adalah rata-rata berbobot luas sel. Segitiga Delaunay menghubungkan stasiun bertetangga dan memberi perkiraan kedua dengan interpolasi linear.\n\nRata-rata biasa menganggap kumpulan stasiun mewakili luas yang sama, sehingga ketiga hasil berbeda.");
    public override IReadOnlyList<string> Tags => ["Voronoi", "Delaunay", "rainfall"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("gauges", "Rain gauges | Stasiun hujan", 14, 4, 60),
        new NumberParameter("layout", "Layout number | Nomor susunan", 3, 1, 99),
        new ChoiceParameter("triangles", "Delaunay triangles | Segitiga Delaunay", "show", [new("show", "Show | Tampilkan"), new("hide", "Hide | Sembunyikan")]),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        // Gauges at random places (km); rain grows towards the mountains in the north-east.
        var random = new Random(p.Integer("layout"));
        var region = new BoundingBox2(Vec2.Zero, new Vec2(30, 20));
        Vec2[] gauges = [.. Enumerable.Range(0, p.Integer("gauges")).Select(_ => new Vec2(1 + 28 * random.NextDouble(), 1 + 18 * random.NextDouble()))];
        double[] rain = [.. gauges.Select(g => 45 + 2.1 * g.X + 2.6 * g.Y + 14 * random.NextDouble())];

        IReadOnlyList<Polygon2?> cells = Voronoi.Cells(gauges, region);
        DelaunayTriangulation mesh = DelaunayTriangulation.Build(gauges);

        double thiessen = cells.Select((c, i) => (c?.Area ?? 0) * rain[i]).Sum() / region.Area;
        double plain = rain.Average();
        double hull = 0, volume = 0;
        foreach (var t in mesh.Triangles)
        {
            double a = Math.Abs(Vec2.Cross(gauges[t.B] - gauges[t.A], gauges[t.C] - gauges[t.A])) / 2;
            hull += a;
            volume += a * (rain[t.A] + rain[t.B] + rain[t.C]) / 3;
        }

        var svg = new SvgCanvas(960, 660) { Margin = 24 };
        double lo = rain.Min(), hi = rain.Max();
        for (int i = 0; i < gauges.Length; i++)
            if (cells[i] is { } cell)
                svg.Polygon(cell, SvgStyle.Filled(Visualization.Colors.Rgba.Lerp(Visualization.Colors.Rgba.FromHex("#E6EFFA"), Visualization.Colors.Rgba.FromHex("#3B82CF"), (rain[i] - lo) / Math.Max(hi - lo, 1e-9)).ToHex(), "#ffffff", 2.5));
        if (p.Text("triangles") == "show")
            foreach (var (a, b) in mesh.Edges()) svg.Line(gauges[a], gauges[b], SvgStyle.StrokeOnly("#17183B", 1, "5 4"));
        for (int i = 0; i < gauges.Length; i++)
        {
            svg.Marker(gauges[i], 5, SvgStyle.Filled("#D9327C", "#ffffff", 1.5));
            svg.Text(gauges[i], Format.Number(rain[i], 0), SvgStyle.Text(14, "#17183B", "middle", "700"), offsetPx: new Vec2(0, -14));
        }

        return new SampleResult()
            .Metrics(
                new("Thiessen rainfall | Hujan Thiessen", thiessen, 1, "mm"), new("Plain average | Rata-rata biasa", plain, 1, "mm"),
                new("Delaunay average | Rata-rata Delaunay", volume / hull, 1, "mm", detail: "Inside the hull | Di dalam hull"),
                new("Triangles | Segitiga", mesh.Triangles.Count, 0))
            .Svg("Gauges and their areas | Stasiun dan wilayahnya", svg.ToSvg(), "Rainfall in mm; darker cells are wetter. The region is 30 × 20 km. | Hujan dalam mm; sel lebih gelap lebih basah. Wilayah 30 × 20 km.")
            .Table("Gauge weights | Bobot stasiun", ["Gauge | Stasiun", "Rainfall (mm) | Hujan (mm)", "Area (km²) | Luas (km²)", "Weight (%) | Bobot (%)"],
                gauges.Select((_, i) => new LocalizedText[] { $"G{i + 1}", Format.Number(rain[i], 1), Format.Number(cells[i]?.Area ?? 0, 1), Format.Number(100 * (cells[i]?.Area ?? 0) / region.Area, 1) }));
    }
}
