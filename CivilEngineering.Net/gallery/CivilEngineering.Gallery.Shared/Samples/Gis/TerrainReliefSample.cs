using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Scenes;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Gallery.Shared.Samples.Gis;

public sealed class TerrainReliefSample : Sample
{
    public override string Id => "terrain-relief";
    public override SampleCategory Category => SampleCategory.Gis;
    public override LocalizedText Title => "Map terrain with hillshade and contours | Petakan medan dengan hillshade dan kontur";
    public override LocalizedText Summary =>
        "Turn an elevation grid into a shaded relief map, contour lines, slope classes and a 3D surface. | " +
        "Ubah grid elevasi menjadi peta relief, garis kontur, kelas lereng, dan permukaan 3D.";
    public override LocalizedText About => new(
        "Slope and hillshade use Horn's 3 × 3 finite differences, the same as GDAL and ArcGIS. Contours are traced by marching squares with linear interpolation, so they are smooth at sub-cell scale.\n\nThe terrain is synthetic (`SyntheticTerrain`). Load your own with `AsciiGrid.ReadFile(\"demnas.asc\")`, or build one from LiDAR with `PointCloudProcessing.ToDtm`. Slope classes follow the common Indonesian land-capability limits of 8, 15, 25 and 40 %.",
        "Lereng dan hillshade memakai beda hingga 3 × 3 Horn, sama seperti GDAL dan ArcGIS. Kontur ditelusuri dengan marching squares dan interpolasi linear sehingga halus pada skala di bawah sel.\n\nMedan bersifat sintetis (`SyntheticTerrain`). Muat data Anda dengan `AsciiGrid.ReadFile(\"demnas.asc\")`, atau bangun dari LiDAR dengan `PointCloudProcessing.ToDtm`. Kelas lereng mengikuti batas kemampuan lahan yang umum di Indonesia: 8, 15, 25, dan 40 %.");
    public override IReadOnlyList<string> Tags => ["DEM", "hillshade", "contours", "slope"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("seed", "Terrain number | Nomor medan", 7, 1, 60),
        new NumberParameter("interval", "Contour interval | Interval kontur", 10, 5, 40, 5, "m"),
        new NumberParameter("azimuth", "Sun azimuth | Azimut matahari", 315, 0, 355, 5, "°"),
        new NumberParameter("altitude", "Sun altitude | Tinggi matahari", 40, 10, 80, 5, "°"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        RasterGrid dem = SyntheticTerrain.Generate(new SyntheticTerrainOptions(Columns: 240, Rows: 160, CellSize: 20, Seed: p.Integer("seed"), Relief: 150, FeatureSize: 1500, ValleyDepth: 45));
        RasterGrid shade = TerrainAnalysis.Hillshade(dem, p.Number("azimuth"), p.Number("altitude"));
        RasterGrid slope = TerrainAnalysis.Slope(dem, SlopeUnit.Percent);
        var contours = Contours.Generate(dem, p.Number("interval"));
        var z = dem.Statistics();

        // Relief image with the contours drawn over it; every fifth line is an index contour.
        var map = new SvgCanvas(1080, 720) { Margin = 0, Background = null };
        map.Image(dem.Extent, Draw.Relief(dem, shade, Draw.Elevation).ToPngDataUri());
        foreach (var line in contours)
        {
            bool index = Math.Abs(Math.Round(line.Level / p.Number("interval")) % 5) < 0.5;
            map.Polyline(line.Points, line.IsClosed, SvgStyle.StrokeOnly("#3A2A18", index ? 1.3 : 0.5) with { StrokeOpacity = index ? 0.85 : 0.5 });
        }

        double[] limits = [0, 8, 15, 25, 40, double.PositiveInfinity];
        LocalizedText[] classes = ["0–8 %, flat | 0–8 %, datar", "8–15 %, gentle | 8–15 %, landai", "15–25 %, moderate | 15–25 %, agak curam", "25–40 %, steep | 25–40 %, curam", "> 40 %, very steep | > 40 %, sangat curam"];
        double[] hectares = [.. Enumerable.Range(0, 5).Select(i => slope.Data.Count(v => !slope.IsNoData(v) && v >= limits[i] && v < limits[i + 1]) * dem.CellArea / 1e4)];

        var scene = new Scene("Terrain");
        Draw.Surface(scene, "Elevation", dem, (c, r) => 1.5 * (dem[c, r] - z.Min), (c, r) => dem[c, r], Draw.Elevation, z.Min, z.Max, bands: 20, step: 2);

        return new SampleResult()
            .Metrics(
                new("Lowest | Terendah", z.Min, 1, "m"), new("Highest | Tertinggi", z.Max, 1, "m"),
                new("Mean slope | Lereng rata-rata", slope.Statistics().Mean, 1, "%"), new("Contour lines | Garis kontur", contours.Count, 0))
            .Svg("Shaded relief | Peta relief", map.ToSvg(), "Contours in metres; every fifth line is heavier. | Kontur dalam meter; setiap garis kelima lebih tebal.")
            .Model("Surface | Permukaan", scene, new CameraHint(200, 32, 1.45), scale: Draw.Scale(Draw.Elevation, "Elevation | Elevasi", "m", z.Min, z.Max),
                caption: "Vertical scale × 1.5. | Skala vertikal × 1,5.")
            .Bars("Slope classes | Kelas lereng", "Area (ha) | Luas (ha)", classes, [new("Area | Luas", hectares, SeriesPalette.Amber)], horizontal: true);
    }
}
