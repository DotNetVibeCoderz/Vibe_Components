using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment;
using CivilEngineering.Environment.Shading;
using CivilEngineering.Environment.Solar;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared.Samples.Environment;

public sealed class ShadowStudySample : Sample
{
    public override string Id => "shadow-study";
    public override SampleCategory Category => SampleCategory.Environment;
    public override LocalizedText Title => "Study the shadows of a new tower | Kaji bayangan menara baru";
    public override LocalizedText Summary =>
        "Animate shadows across a city block from morning to evening and count the hours of direct sun on the ground. | " +
        "Animasikan bayangan di blok kota dari pagi sampai sore dan hitung jam matahari langsung di permukaan tanah.";
    public override LocalizedText About => new(
        "For every hour a ray goes from each ground cell towards the sun; if a building blocks it, the cell is in shade. Rays are tested against a bounding volume hierarchy, so the study scales to large city models.\n\nThe study compares the block with and without the tower. Planning guidance such as BRE 209 asks for at least two hours of sun on half of an open space on 21 March.",
        "Untuk setiap jam, sinar ditarik dari tiap sel tanah ke arah matahari; bila terhalang bangunan, sel berada dalam bayangan. Sinar diuji terhadap bounding volume hierarchy sehingga kajian dapat dipakai pada model kota besar.\n\nKajian membandingkan blok dengan dan tanpa menara. Pedoman seperti BRE 209 meminta minimal dua jam matahari pada separuh ruang terbuka pada 21 Maret.");
    public override IReadOnlyList<string> Tags => ["shadows", "sun hours", "BVH", "animation"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        ChoiceParameter.Of("city", "City | Kota", "Jakarta", "Jakarta", "Surabaya", "Denpasar", "London"),
        new NumberParameter("month", "Month | Bulan", 3, 1, 12),
        new NumberParameter("tower", "Tower height | Tinggi menara", 90, 10, 200, 10, "m"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        GeoLocation site = p.Text("city") switch { "Surabaya" => GeoLocation.Surabaya, "Denpasar" => GeoLocation.Denpasar, "London" => GeoLocation.London, _ => GeoLocation.Jakarta };
        var date = new DateOnly(2026, p.Integer("month"), 21);

        // Width × depth footprints at (x, y) and their heights; the last one is the new tower.
        (double X, double Y, double W, double D, double H)[] blocks =
        [
            (20, 20, 40, 26, 18), (75, 15, 30, 40, 26), (20, 62, 28, 34, 14), (190, 20, 34, 30, 22), (190, 66, 34, 50, 32),
            (20, 112, 50, 24, 20), (95, 120, 44, 22, 16), (155, 128, 22, 22, 12), (132, 30, 26, 26, p.Number("tower")),
        ];
        Mesh[] meshes = [.. blocks.Select(b => MeshBuilder.Box(new Vec3(b.X, b.Y, 0), new Vec3(b.W, b.D, b.H)))];
        var withTower = new ObstructionScene(meshes);
        var withoutTower = new ObstructionScene(meshes[..^1]);
        var grid = AnalysisGrid.FromBounds(new BoundingBox2(Vec2.Zero, new Vec2(245, 165)), 1.5);

        // Cells under buildings are not open space.
        bool Open(Vec3 q) => !blocks.Any(b => q.X >= b.X && q.X <= b.X + b.W && q.Y >= b.Y && q.Y <= b.Y + b.D);
        int[] open = [.. Enumerable.Range(0, grid.Count).Where(i => Open(grid.Point(i)))];

        var frames = new List<AnimationFrame>();
        for (double hour = 6.5; hour <= 17.5; hour += 0.25)
        {
            var sun = SolarCalculator.Position(site, date.ToDateTime(TimeOnly.MinValue).AddHours(hour));
            if (sun.Altitude < 1) continue;
            var mask = ShadowAnalysis.ShadowMask(withTower, grid, sun.SunVector);
            frames.Add(new AnimationFrame(hour * 3600, [], ShadowImage(mask).ToPng()));
        }

        GridResult hours = ShadowAnalysis.SunHours(withTower, grid, site, date, stepMinutes: 15);
        GridResult before = ShadowAnalysis.SunHours(withoutTower, grid, site, date, stepMinutes: 15);
        double mean = open.Average(i => hours.Values[i]), meanBefore = open.Average(i => before.Values[i]);
        double enough = 100.0 * open.Count(i => hours.Values[i] >= 2) / open.Length;
        double max = hours.Max;

        // Ground coloured by sun hours, buildings on top. The raster's first row is north.
        var map = new GIS.Raster.RasterGrid(grid.Columns, grid.Rows, grid.Origin.X, grid.Origin.Y, grid.CellSize);
        for (int r = 0; r < grid.Rows; r++)
            for (int c = 0; c < grid.Columns; c++) map[c, r] = (float)hours[c, grid.Rows - 1 - r];
        var scene = new Scene("City block");
        Draw.Surface(scene, "Sun hours", map, (_, _) => 0, (c, r) => map[c, r], Sun, 0, max, 12);
        var existing = new Material("Existing buildings", Rgba.FromHex("#D5D8E4"), 0, 0.9);
        for (int i = 0; i < meshes.Length; i++)
            scene.Add(i == meshes.Length - 1 ? "New tower" : $"Building {i + 1}", meshes[i], i == meshes.Length - 1 ? Material.FromColor("New tower", Rgba.FromHex("#D9327C")) : existing)
                .WithMetadata("Height (m)", blocks[i].H);

        double scale = 4;
        FrameShape[] plan = [.. blocks.Select((b, i) => new FrameShape(ShapeKind.Rectangle,
            [(b.X - grid.Origin.X) * scale, (grid.Rows * grid.CellSize - (b.Y - grid.Origin.Y) - b.D) * scale, b.W * scale, b.D * scale], i == blocks.Length - 1 ? "#D9327C" : "#5A6080"))];
        return new SampleResult()
            .Metrics(
                new("Mean sun on open ground | Rata-rata matahari", mean, 1, "h | jam", detail: new LocalizedText($"{meanBefore:0.0} h without the tower", $"{meanBefore:0.0} jam tanpa menara")),
                new("Ground with 2 h or more | Tanah ≥ 2 jam", enough, 0, "%", enough >= 50 ? Status.Good : Status.Warning, "Target 50 %"),
                new("Longest noon shadow | Bayangan tengah hari", NoonShadow(site, date, p.Number("tower")), 0, "m"))
            .Add(new AnimationBlock(grid.Columns * grid.CellSize * scale, grid.Rows * grid.CellSize * scale, [.. frames.Select(f => f with { Shapes = plan })], 8)
            {
                Title = "Shadows through the day | Bayangan sepanjang hari", TimeUnit = "clock",
                Background = [new(ShapeKind.Rectangle, [0, 0, grid.Columns * grid.CellSize * scale, grid.Rows * grid.CellSize * scale], "#F3EBD6")],
                Legend = [new("Shade | Bayangan", "#5C6490"), new("Existing | Eksisting", "#5A6080"), new("New tower | Menara baru", "#D9327C")],
                Caption = "North is up. | Utara di atas.",
            })
            .Model("Hours of direct sun | Jam matahari langsung", scene, new CameraHint(160, 36, 1.4), scale: Draw.Scale(Sun, "Direct sun | Matahari langsung", "h | jam", 0, max));
    }

    private static readonly ColorMap Sun = new("sun", [new(0, Rgba.FromHex("#3A3F7A")), new(0.4, Rgba.FromHex("#B86F8C")), new(0.75, Rgba.FromHex("#F2B45C")), new(1, Rgba.FromHex("#FFF1C2"))]);

    private static double NoonShadow(GeoLocation site, DateOnly date, double height)
    {
        var noon = SolarCalculator.SunTimes(site, date).SolarNoon;
        return ShadowAnalysis.ShadowOffset(height, SolarCalculator.Position(site, date.ToDateTime(TimeOnly.MinValue) + noon).SunVector).Length;
    }

    private static RasterImage ShadowImage(GridResult mask)
    {
        var image = new RasterImage(mask.Grid.Columns, mask.Grid.Rows);
        for (int r = 0; r < mask.Grid.Rows; r++)
            for (int c = 0; c < mask.Grid.Columns; c++)
                if (mask[c, r] > 0.5) image[c, mask.Grid.Rows - 1 - r] = Rgba.FromHex("#4A5286").WithOpacity(0.8);
        return image;
    }
}
