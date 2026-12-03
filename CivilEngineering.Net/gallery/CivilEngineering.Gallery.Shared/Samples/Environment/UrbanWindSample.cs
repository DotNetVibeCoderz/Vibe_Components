using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Wind;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;

namespace CivilEngineering.Gallery.Shared.Samples.Environment;

public sealed class UrbanWindSample : Sample
{
    public override string Id => "urban-wind";
    public override SampleCategory Category => SampleCategory.Environment;
    public override LocalizedText Title => "Blow wind through a city block | Alirkan angin di blok kota";
    public override LocalizedText Summary =>
        "Simulate pedestrian-level wind around buildings with the lattice Boltzmann method and find windy corners. | " +
        "Simulasikan angin setinggi pejalan kaki di sekitar bangunan dengan metode lattice Boltzmann dan temukan sudut berangin.";
    public override LocalizedText About => new(
        "A two-dimensional D2Q9 lattice Boltzmann solver with a Smagorinsky turbulence model moves air past the building footprints until the flow is developed. Results are ratios to the incoming speed: above 1 the buildings accelerate the wind.\n\nThis is a screening tool for comparing layouts. It ignores downwash from tall façades, so confirm critical cases with 3D CFD or a wind tunnel.",
        "Penyelesai lattice Boltzmann dua dimensi D2Q9 dengan model turbulensi Smagorinsky menggerakkan udara melewati denah bangunan sampai aliran berkembang. Hasil berupa rasio terhadap kecepatan datang: di atas 1 berarti bangunan mempercepat angin.\n\nIni alat penyaringan untuk membandingkan tata letak. Aliran turun dari fasad tinggi diabaikan, jadi pastikan kasus kritis dengan CFD 3D atau terowongan angin.");
    public override IReadOnlyList<string> Tags => ["LBM", "CFD", "comfort"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("speed", "Wind speed | Kecepatan angin", 5, 1, 15, 0.5, "m/s"),
        new NumberParameter("direction", "Wind from | Arah datang angin", 270, 0, 345, 15, "°"),
        new NumberParameter("gap", "Gap between towers | Celah antar menara", 14, 6, 40, 2, "m"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double gap = p.Number("gap");
        Polygon2[] buildings =
        [
            Polygon2.Rectangle(26, 44, new Vec2(70, 95 + gap / 2)), Polygon2.Rectangle(26, 44, new Vec2(70, 51 - gap / 2)),
            Polygon2.Rectangle(40, 20, new Vec2(135, 128)), Polygon2.Rectangle(40, 20, new Vec2(135, 42)),
            Polygon2.Circle(new Vec2(155, 95), 13, 28),
        ];
        var site = new BoundingBox2(Vec2.Zero, new Vec2(240, 190));

        WindFlowResult wind = UrbanWind.Simulate(buildings, site, cellSize: 2, p.Number("speed"), p.Number("direction"), settings: new LbmSettings(InletVelocity: 0.08));

        var fluid = Enumerable.Range(0, wind.Speed.Length).Where(i => !wind.Solid[i] && site.Contains(wind.CellCenter(i % wind.Columns, i / wind.Columns))).ToList();
        double top = Math.Max(1.4, fluid.Select(i => wind.SpeedRatio[i]).Order().ElementAt((int)(fluid.Count * 0.999)));
        double calm = 100.0 * fluid.Count(i => wind.Speed[i] < 1.5) / fluid.Count, windy = 100.0 * fluid.Count(i => wind.Speed[i] > 5) / fluid.Count;

        (string Label, double From, double To)[] classes = [("< 1.5", 0, 1.5), ("1.5–3.3", 1.5, 3.3), ("3.3–5.4", 3.3, 5.4), ("5.4–7.9", 5.4, 7.9), ("> 7.9", 7.9, 1e9)];
        return new SampleResult()
            .Metrics(
                new("Strongest acceleration | Percepatan terbesar", top, 2, "×", top > 1.8 ? Status.Warning : Status.Good, "Incoming wind = 1 | Angin datang = 1"),
                new("Strongest wind | Angin terkuat", top * wind.ReferenceSpeed, 1, "m/s"),
                new("Calm area (< 1.5 m/s) | Area tenang (< 1,5 m/s)", calm, 0, "%"),
                new("Windy area (> 5 m/s) | Area berangin (> 5 m/s)", windy, 0, "%"))
            .Image("Wind speed ratio | Rasio kecepatan angin", Map(wind, site, buildings, top), Draw.Scale(ColorMap.Viridis, "Speed / incoming speed | Kecepatan / kecepatan datang", "", 0, top),
                [new("Buildings | Bangunan", "#17183B")], "Streaks follow the flow; north is up. | Garis mengikuti aliran; utara di atas.")
            .Bars("Area by wind speed | Luas menurut kecepatan angin", "%", classes.Select(c => (LocalizedText)(c.Label + " m/s")),
                [new("Share of open area | Porsi area terbuka", [.. classes.Select(c => 100.0 * fluid.Count(i => wind.Speed[i] >= c.From && wind.Speed[i] < c.To) / fluid.Count)], SeriesPalette.Teal)]);
    }

    // Samples the wind-aligned grid on a north-up map and draws short streaks along the flow.
    private static RasterImage Map(WindFlowResult wind, BoundingBox2 site, Polygon2[] buildings, double top)
    {
        const int scale = 4;
        int w = (int)(site.Width * scale), h = (int)(site.Height * scale);
        var image = new RasterImage(w, h);
        int? Cell(Vec2 q)
        {
            var d = q - wind.FrameOrigin;
            int c = (int)(Vec2.Dot(d, wind.FlowAxis) / wind.CellSize), r = (int)(Vec2.Dot(d, wind.CrossAxis) / wind.CellSize);
            return c >= 0 && r >= 0 && c < wind.Columns && r < wind.Rows ? r * wind.Columns + c : null;
        }
        Vec2 World(int x, int y) => new((x + 0.5) / scale, site.Height - (y + 0.5) / scale);

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                image[x, y] = Cell(World(x, y)) is { } i ? ColorMap.Viridis.Map(wind.SpeedRatio[i], 0, top) : Rgba.Transparent;

        for (int sy = 7; sy < h; sy += 15)
            for (int sx = 7 + sy / 15 % 2 * 8; sx < w; sx += 16)
            {
                var q = World(sx, sy);
                for (int step = 0; step < 40; step++)
                {
                    if (Cell(q) is not { } i || wind.Solid[i]) break;
                    var v = new Vec2(wind.VelocityX[i], wind.VelocityY[i]);
                    if (v.Length < 0.05 * wind.ReferenceSpeed) break;
                    q += v * (0.25 / wind.ReferenceSpeed);
                    int x = (int)(q.X * scale), y = (int)((site.Height - q.Y) * scale);
                    if (x < 0 || y < 0 || x >= w || y >= h) break;
                    image[x, y] = Rgba.Lerp(image[x, y], Rgba.White, 0.15 + 0.5 * step / 40);
                }
            }

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (buildings.Any(b => b.Contains(World(x, y)))) image[x, y] = Rgba.FromHex("#17183B");
        return image;
    }
}
