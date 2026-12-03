using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.RemoteSensing;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.Gallery.Shared.Samples.Gis;

public sealed class VegetationIndexSample : Sample
{
    public override string Id => "vegetation-index";
    public override SampleCategory Category => SampleCategory.Gis;
    public override LocalizedText Title => "Classify land cover from NDVI | Klasifikasi tutupan lahan dari NDVI";
    public override LocalizedText Summary =>
        "Compute NDVI from red and near-infrared bands, then measure how much land is water, built-up or green. | " +
        "Hitung NDVI dari kanal merah dan inframerah dekat, lalu ukur luas air, lahan terbangun, dan vegetasi.";
    public override LocalizedText About => new(
        "NDVI = (NIR − Red) / (NIR + Red). Healthy leaves reflect near-infrared and absorb red, so dense vegetation approaches 0.8 and water is negative.\n\nThe two bands are synthetic reflectances derived from a terrain model: river in the valley, a town beside it and forest uphill. With real data, read Sentinel-2 bands 4 and 8 into two `RasterGrid` objects and the remaining lines stay the same.",
        "NDVI = (NIR − Merah) / (NIR + Merah). Daun sehat memantulkan inframerah dekat dan menyerap merah, sehingga vegetasi lebat mendekati 0,8 dan air bernilai negatif.\n\nKedua kanal adalah reflektansi sintetis dari model medan: sungai di lembah, kota di sampingnya, dan hutan di perbukitan. Dengan data nyata, baca kanal 4 dan 8 Sentinel-2 ke dua `RasterGrid`; baris kode lainnya tetap sama.");
    public override IReadOnlyList<string> Tags => ["NDVI", "remote sensing", "Sentinel-2"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("town", "Town radius | Radius kota", 620, 0, 1400, 20, "m"),
        new NumberParameter("drought", "Drought stress | Stres kekeringan", 0, 0, 60, 5, "%"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var (red, nir) = Bands(p.Number("town"), p.Number("drought") / 100);

        RasterGrid ndvi = SpectralIndices.Ndvi(nir, red);
        ClassificationResult cover = SpectralIndices.Classify(ndvi, SpectralIndices.DefaultNdviClasses);
        var stats = ndvi.Statistics();

        return new SampleResult()
            .Metrics(
                new("Mean NDVI | NDVI rata-rata", stats.Mean, 2),
                new("Greenest cell | Sel terhijau", stats.Max, 2),
                new("Area | Luas", ndvi.ValidArea() / 1e6, 2, "km²"))
            .Image("NDVI", Draw.Image(ndvi, Greenness, -0.2, 0.9), Draw.Scale(Greenness, "NDVI", "", -0.2, 0.9))
            .Bars("Land cover | Tutupan lahan", "Area (ha) | Luas (ha)", cover.Summary.Select(s => (LocalizedText)s.Name),
                [new("Area | Luas", [.. cover.Summary.Select(s => s.Area / 1e4)], SeriesPalette.Teal)], horizontal: true)
            .Table("Classes | Kelas", ["Class | Kelas", "Cells | Sel", "Area (ha) | Luas (ha)", "Share (%) | Porsi (%)"],
                cover.Summary.Select(s => new LocalizedText[] { s.Name, Format.Number(s.CellCount, 0), Format.Number(s.Area / 1e4, 1), Format.Number(s.Fraction * 100, 1) }));
    }

    private static readonly ColorMap Greenness = new("greenness",
        [new(0, Rgba.FromHex("#2B5FA8")), new(0.2, Rgba.FromHex("#C9C2B4")), new(0.42, Rgba.FromHex("#E8E2B0")), new(0.7, Rgba.FromHex("#6FB04A")), new(1, Rgba.FromHex("#0F5132"))]);

    private static (RasterGrid Red, RasterGrid Nir) Bands(double town, double drought)
    {
        var dem = SyntheticTerrain.Generate(new SyntheticTerrainOptions(Columns: 300, Rows: 200, CellSize: 10, Seed: 21, Relief: 70, FeatureSize: 700, ValleyDepth: 40));
        var texture = SyntheticTerrain.Generate(new SyntheticTerrainOptions(Columns: 300, Rows: 200, CellSize: 10, Seed: 5, Relief: 1, FeatureSize: 60, ValleyDepth: 0, RegionalSlope: 0, BaseElevation: 0));
        var t = texture.Statistics();
        double river = dem.Data.Order().ElementAt(dem.Data.Length / 28);
        RasterGrid red = dem.CreateLike(), nir = dem.CreateLike();
        for (int r = 0; r < dem.Rows; r++)
            for (int c = 0; c < dem.Columns; c++)
            {
                double noise = (texture[c, r] - t.Min) / (t.Max - t.Min);                       // 0…1
                double dx = (c - 105) * 10, dy = (r - 110) * 10, d = Math.Sqrt(dx * dx + dy * dy);
                double green = Math.Clamp(0.45 + (dem[c, r] - river) / 110, 0, 1) * (0.75 + 0.35 * noise) * (1 - drought);
                bool built = d < town * (0.75 + 0.5 * noise);
                (double vr, double vn) = dem[c, r] < river ? (0.05, 0.025) : built ? (0.2 + 0.1 * noise, 0.24 + 0.1 * noise) : (0.16 - 0.12 * green, 0.22 + 0.28 * green);
                red[c, r] = (float)vr;
                nir[c, r] = (float)vn;
            }
        return (red, nir);
    }
}
