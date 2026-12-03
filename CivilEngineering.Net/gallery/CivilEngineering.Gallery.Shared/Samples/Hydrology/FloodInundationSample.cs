using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;
using CivilEngineering.Hydrology.Flood;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared.Samples.Hydrology;

public sealed class FloodInundationSample : Sample
{
    public override string Id => "flood-inundation";
    public override SampleCategory Category => SampleCategory.Hydrology;
    public override LocalizedText Title => "Simulate a river flood | Simulasi banjir sungai";
    public override LocalizedText Summary =>
        "Send a flood wave down a valley, watch it spread over the plain, and map depth and flooded area. | " +
        "Alirkan gelombang banjir ke lembah, lihat air meluas di dataran, lalu petakan kedalaman dan luas genangan.";
    public override LocalizedText About => new(
        "The 2D local-inertial equations (Bates et al. 2010, with the de Almeida 2012 flux weighting) are solved on the terrain grid with an adaptive time step. They keep the gravity and friction terms of the shallow-water equations and drop advection, which is adequate for slow floodplain flow and much faster.\n\nThe inflow hydrograph is triangular: it rises to the peak in the first quarter of the event. The mass-balance error in the metrics is the check that no water was lost.",
        "Persamaan inersia lokal 2D (Bates dkk. 2010, dengan pembobotan fluks de Almeida 2012) diselesaikan pada grid medan dengan langkah waktu adaptif. Suku gravitasi dan gesekan persamaan air dangkal dipertahankan, suku adveksi dihilangkan; ini memadai untuk aliran lambat di dataran banjir dan jauh lebih cepat.\n\nHidrograf masukan berbentuk segitiga: naik ke puncak pada seperempat awal kejadian. Galat neraca massa pada ringkasan menunjukkan tidak ada air yang hilang.");
    public override IReadOnlyList<string> Tags => ["2D", "shallow water", "animation", "DEM"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("peak", "Peak inflow | Debit puncak", 600, 50, 1200, 10, "m³/s"),
        new NumberParameter("hours", "Event duration | Durasi kejadian", 2, 1, 4, 0.5, "h | jam"),
        new NumberParameter("n", "Manning n", 0.045, 0.025, 0.12, 0.005),
        new NumberParameter("rain", "Rainfall | Hujan", 0, 0, 100, 5, "mm/h | mm/jam"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        RasterGrid dem = Valley();
        double duration = p.Number("hours") * 3600, q = p.Number("peak");

        // The river enters at the lowest cell of the northern edge.
        int entry = Enumerable.Range(4, dem.Columns - 8).MinBy(c => dem[c, 1]);
        var hydrograph = new TimeSeries([0, duration / 4, duration * 0.8, duration], [0.1 * q, q, 0.1 * q, 0.1 * q]);

        FloodSimulationResult flood = FloodModels.LocalInertial(dem, new FloodModelOptions(duration,
            ManningN: p.Number("n"),
            Rainfall: TimeSeries.Constant(p.Number("rain")),
            Inflows: [new PointInflow(dem.ColumnCenterX(entry), dem.RowCenterY(1), hydrograph)],
            SnapshotIntervalSeconds: duration / 60,
            BoundarySlope: 0.004));

        double deepest = Math.Max(0.5, flood.MaxDepth.Data.Order().ElementAt((int)(dem.Length * 0.995)));
        RasterImage ground = Draw.Relief(dem, TerrainAnalysis.Hillshade(dem, altitude: 35, zFactor: 2), Land, 0.75).Upscale(6);
        double[] time = [.. flood.Snapshots.Select(s => s.TimeSeconds / 3600)];
        double[] area = [.. flood.Snapshots.Select(s => s.Depth.Data.Count(d => d > 0.1) * dem.CellArea / 1e4)];

        var z = dem.Statistics();
        var scene = new Scene("Flood");
        Draw.Surface(scene, "Ground", dem, (c, r) => 2 * (dem[c, r] - z.Min), (c, r) => dem[c, r], Land, z.Min, z.Max, 10);
        Draw.Surface(scene, "Water", dem, (c, r) => 2 * (dem[c, r] + flood.MaxDepth[c, r] - z.Min) + 0.2,
            (c, r) => flood.MaxDepth[c, r] < 0.1 ? double.NaN : flood.MaxDepth[c, r], Water, 0, deepest, 8, opacity: 0.85);

        return new SampleResult()
            .Metrics(
                new("Flooded area (> 0.1 m) | Luas genangan (> 0,1 m)", flood.FloodedArea() / 1e4, 1, "ha"),
                new("Deepest water | Kedalaman terbesar", flood.MaxDepth.Data.Max(), 2, "m"),
                new("Water supplied | Volume air masuk", (flood.InflowVolume + flood.RainfallVolume) / 1e6, 2, "million m³ | juta m³"),
                new("Mass-balance error | Galat neraca massa", 100 * Math.Abs(flood.MassBalanceError) / (flood.InflowVolume + flood.RainfallVolume), 4, "%", Status.Good))
            .Add(new AnimationBlock(ground.Width, ground.Height, [.. flood.Snapshots.Select(s => new AnimationFrame(s.TimeSeconds, [], DepthImage(s.Depth, deepest).ToPng()))], 12)
            {
                Title = "Flood depth over time | Kedalaman banjir terhadap waktu", BackgroundPng = ground.ToPng(), TimeUnit = "min",
                Scale = Draw.Scale(Water, "Depth | Kedalaman", "m", 0, deepest),
            })
            .Chart("Inflow | Debit masuk", "t (h) | t (jam)", "m³/s",
                [new("Inflow | Debit masuk", time, [.. time.Select(h => hydrograph.ValueAt(h * 3600))], SeriesStyle.Area, SeriesPalette.Indigo)], half: true)
            .Chart("Flooded area | Luas genangan", "t (h) | t (jam)", "ha", [new("Area > 0.1 m | Luas > 0,1 m", time, area, SeriesStyle.Area, SeriesPalette.Sky)], half: true)
            .Model("Maximum water surface | Muka air maksimum", scene, new CameraHint(190, 34, 1.45), caption: "Vertical scale × 2. | Skala vertikal × 2.");
    }

    private static readonly ColorMap Land = new("land", [new(0, Rgba.FromHex("#B9C9A0")), new(0.45, Rgba.FromHex("#DAD6B4")), new(1, Rgba.FromHex("#C2A98A"))]);
    private static readonly ColorMap Water = new("water", [new(0, Rgba.FromHex("#8FC7F2")), new(0.5, Rgba.FromHex("#2E7BD6")), new(1, Rgba.FromHex("#14246E"))]);

    private static RasterImage DepthImage(RasterGrid depth, double deepest)
    {
        var image = new RasterImage(depth.Columns, depth.Rows);
        for (int r = 0; r < depth.Rows; r++)
            for (int c = 0; c < depth.Columns; c++)
                if (depth[c, r] > 0.05) image[c, r] = Water.Map(depth[c, r], 0, deepest).WithOpacity(0.88);
        return image;
    }

    // A meandering river in a flat plain between hills, falling 4 m per km to the south; 25 m cells.
    private static RasterGrid Valley()
    {
        var noise = SyntheticTerrain.Generate(new SyntheticTerrainOptions(Columns: 120, Rows: 78, CellSize: 25, Seed: 9, Relief: 34, FeatureSize: 700, ValleyDepth: 0, RegionalSlope: 0, BaseElevation: 0));
        double low = noise.Statistics().Min;
        return RasterGrid.FromFunction(120, 78, 0, 0, 25, (x, y) =>
        {
            double river = 1500 + 420 * Math.Sin(y / 330) + 140 * Math.Sin(y / 140 + 1), d = Math.Abs(x - river);
            double hills = Math.Clamp((d - 380) / 900, 0, 1);
            return 20 + 0.004 * y + hills * (8 + 1.6 * (noise.SampleBilinear(x, y)!.Value - low)) + 0.001 * Math.Min(d, 380) - 1.5 * Math.Exp(-d * d / 2600);
        });
    }
}
