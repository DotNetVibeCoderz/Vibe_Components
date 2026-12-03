using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared.Samples.Gis;

public sealed class SiteGradingSample : Sample
{
    public override string Id => "site-grading";
    public override SampleCategory Category => SampleCategory.Gis;
    public override LocalizedText Title => "Balance cut and fill on a building pad | Seimbangkan galian dan timbunan lahan";
    public override LocalizedText Summary =>
        "Find the pad elevation that moves the least soil, with side slopes back to existing ground. | " +
        "Temukan elevasi lahan yang memindahkan tanah paling sedikit, lengkap dengan lereng samping ke tanah asli.";
    public override LocalizedText About => new(
        "The design surface is a level pad that meets the ground with constant side slopes, in cut or in fill. For every candidate elevation the volumes are the sum of cell differences between the design and the existing grid. The balanced elevation is where cut equals fill multiplied by the compaction factor.\n\nA compaction factor of 1.15 means that 1.15 m³ of excavated soil is needed for 1 m³ of compacted fill.",
        "Permukaan rencana adalah lahan datar yang bertemu tanah asli dengan lereng samping tetap, baik galian maupun timbunan. Untuk setiap elevasi, volume dihitung dari jumlah selisih sel antara grid rencana dan grid asli. Elevasi seimbang terjadi saat galian sama dengan timbunan dikali faktor pemadatan.\n\nFaktor pemadatan 1,15 berarti 1,15 m³ tanah galian diperlukan untuk 1 m³ timbunan padat.");
    public override IReadOnlyList<string> Tags => ["DEM", "earthwork", "cut and fill"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("width", "Pad width | Lebar lahan", 160, 60, 260, 10, "m"),
        new NumberParameter("length", "Pad length | Panjang lahan", 110, 50, 200, 10, "m"),
        new NumberParameter("slope", "Side slope, H per 1 V | Lereng samping, H per 1 V", 2, 1, 4, 0.25),
        new NumberParameter("compaction", "Compaction factor | Faktor pemadatan", 1.15, 1, 1.4, 0.05),
        new NumberParameter("offset", "Raise above balance | Naikkan dari seimbang", 0, -5, 5, 0.5, "m"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        RasterGrid existing = SyntheticTerrain.Generate(new SyntheticTerrainOptions(Columns: 200, Rows: 150, CellSize: 2, Seed: 12, Relief: 22, FeatureSize: 320, ValleyDepth: 0, RegionalSlope: 0.03));
        double cx = existing.Width / 2, cy = existing.Height / 2, factor = p.Number("compaction");

        // Pad with side slopes: the design surface stays within ± distance / slope of the pad elevation.
        RasterGrid Design(double elevation)
        {
            var g = existing.Clone();
            for (int r = 0; r < g.Rows; r++)
                for (int c = 0; c < g.Columns; c++)
                {
                    var q = g.CellCenter(c, r);
                    double dx = Math.Max(Math.Abs(q.X - cx) - p.Number("width") / 2, 0), dy = Math.Max(Math.Abs(q.Y - cy) - p.Number("length") / 2, 0);
                    double reach = Math.Sqrt(dx * dx + dy * dy) / p.Number("slope");
                    g[c, r] = (float)Math.Clamp(existing[c, r], elevation - reach, elevation + reach);
                }
            return g;
        }

        double Surplus(double elevation) { var v = TerrainAnalysis.CutFill(existing, Design(elevation)); return v.CutVolume - factor * v.FillVolume; }

        // Surplus soil falls as the pad rises, so bisection finds the balance.
        double lo = existing.Statistics().Min, hi = existing.Statistics().Max;
        for (int i = 0; i < 24; i++) { double mid = (lo + hi) / 2; if (Surplus(mid) > 0) lo = mid; else hi = mid; }
        double balance = (lo + hi) / 2, elevation = balance + p.Number("offset");

        RasterGrid design = Design(elevation);
        CutFillResult volume = TerrainAnalysis.CutFill(existing, design);
        double[] levels = [.. Enumerable.Range(-12, 25).Select(i => balance + i * 0.5)];
        var sweep = levels.Select(l => TerrainAnalysis.CutFill(existing, Design(l))).ToArray();

        double surplus = volume.CutVolume - factor * volume.FillVolume;
        double peak = Math.Max(0.5, design.Data.Select((v, i) => Math.Abs(v - existing.Data[i])).Max());
        var scene = new Scene("Graded site");
        Draw.Surface(scene, "Fill (+) or cut (−), m", design, (c, r) => design[c, r], (c, r) => design[c, r] - existing[c, r], CutAndFill, -peak, peak, bands: 17);

        return new SampleResult()
            .Metrics(
                new("Pad elevation | Elevasi lahan", elevation, 2, "m", detail: new LocalizedText($"Balance at {balance:0.00} m", $"Seimbang pada {balance:0.00} m")),
                new("Cut | Galian", volume.CutVolume, 0, "m³"), new("Fill | Timbunan", volume.FillVolume, 0, "m³"),
                new(surplus >= 0 ? "Soil to haul away | Tanah dibuang" : "Soil to bring in | Tanah didatangkan", Math.Abs(surplus), 0, "m³", Math.Abs(surplus) < 0.03 * volume.CutVolume ? Status.Good : Status.Warning))
            .Model("Graded site | Lahan terbentuk", scene, new CameraHint(205, 38, 1.4), scale: Draw.Scale(CutAndFill, "Cut (−) and fill (+) | Galian (−) dan timbunan (+)", "m", -peak, peak))
            .Chart("Volume against pad elevation | Volume terhadap elevasi lahan", "Pad elevation (m) | Elevasi lahan (m)", "Volume (m³)",
                [
                    new("Cut | Galian", levels, [.. sweep.Select(s => s.CutVolume)], Slot: SeriesPalette.Pink),
                    new(new LocalizedText($"Fill × {factor:0.00}", $"Timbunan × {factor:0.00}"), levels, [.. sweep.Select(s => factor * s.FillVolume)], Slot: SeriesPalette.Indigo),
                ], [new ReferenceMark(elevation, "Your pad | Lahan Anda", Vertical: true)]);
    }

    // Pink where soil is removed, indigo where it is placed, ground colour where nothing changes.
    private static readonly ColorMap CutAndFill = new("cut-fill",
        [new(0, Rgba.FromHex("#B01E60")), new(0.44, Rgba.FromHex("#EFA9C6")), new(0.5, Rgba.FromHex("#C9CDA6")), new(0.56, Rgba.FromHex("#AEB4F0")), new(1, Rgba.FromHex("#2C38B4"))]);
}
