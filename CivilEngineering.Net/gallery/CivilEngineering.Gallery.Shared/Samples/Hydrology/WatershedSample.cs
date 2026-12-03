using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;
using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;
using CivilEngineering.Hydrology.Rainfall;
using CivilEngineering.Hydrology.Runoff;
using CivilEngineering.Hydrology.Watershed;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.Gallery.Shared.Samples.Hydrology;

public sealed class WatershedSample : Sample
{
    public override string Id => "watershed";
    public override SampleCategory Category => SampleCategory.Hydrology;
    public override LocalizedText Title => "Delineate a watershed and its streams | Delineasi DAS dan sungainya";
    public override LocalizedText Summary =>
        "Route flow over a terrain model, trace the catchment above an outlet and estimate its peak discharge. | " +
        "Alirkan air di atas model medan, telusuri daerah tangkapan di atas titik outlet, dan perkirakan debit puncaknya.";
    public override LocalizedText About => new(
        "Depressions are filled with a small gradient (Priority-Flood), then each cell drains to its steepest neighbour (D8). Flow accumulation above a threshold makes the stream network, ordered by Strahler. The catchment is every cell that drains to the outlet.\n\nTime of concentration is Kirpich's formula on the longest flow path; peak discharge is the rational method Q = 0.278·C·I·A with Mononobe intensity. The rational method suits small catchments; use a unit hydrograph for larger ones.",
        "Cekungan diisi dengan gradien kecil (Priority-Flood), lalu setiap sel mengalir ke tetangga tercuram (D8). Akumulasi aliran di atas ambang membentuk jaringan sungai dengan orde Strahler. Daerah tangkapan adalah semua sel yang mengalir ke outlet.\n\nWaktu konsentrasi memakai rumus Kirpich pada lintasan aliran terpanjang; debit puncak memakai metode rasional Q = 0,278·C·I·A dengan intensitas Mononobe. Metode rasional cocok untuk DAS kecil; gunakan hidrograf satuan untuk yang lebih besar.");
    public override IReadOnlyList<string> Tags => ["D8", "Strahler", "Kirpich", "rational method"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("seed", "Terrain number | Nomor medan", 4, 1, 60),
        new NumberParameter("threshold", "Stream threshold | Ambang sungai", 250, 50, 1500, 50, "cells | sel"),
        new NumberParameter("rain", "Daily design rainfall R24 | Hujan rencana harian R24", 120, 40, 300, 5, "mm"),
        new NumberParameter("c", "Runoff coefficient C | Koefisien limpasan C", 0.45, 0.1, 0.95, 0.05),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        RasterGrid dem = SyntheticTerrain.Generate(new SyntheticTerrainOptions(Columns: 260, Rows: 180, CellSize: 20, Seed: p.Integer("seed"), Relief: 160, FeatureSize: 1600, ValleyDepth: 50));

        RasterGrid filled = FlowRouting.FillDepressions(dem);
        FlowDirectionGrid directions = FlowRouting.D8(filled);
        RasterGrid accumulation = FlowRouting.Accumulation(directions);
        StreamNetworkResult streams = Watersheds.ExtractStreams(directions, accumulation, p.Number("threshold"));

        // Outlet: the cell that collects the most water.
        int outlet = Array.IndexOf(accumulation.Data, accumulation.Data.Max());
        Vec2 pour = dem.CellCenter(outlet % dem.Columns, outlet / dem.Columns);
        WatershedResult basin = Watersheds.Delineate(directions, pour.X, pour.Y, accumulation);

        double tc = TimeOfConcentration.Kirpich(basin.LongestFlowPathLength, Math.Max(basin.LongestFlowPathSlope, 1e-4)) / 60;   // hours
        double intensity = Idf.Mononobe(p.Number("rain"), tc);
        double peak = RationalMethod.PeakDischarge(p.Number("c"), intensity, basin.AreaKm2);

        string[] blues = ["#7FB2E8", "#4A8FDB", "#2566C0", "#173F93", "#0E2766"];
        var features = new FeatureCollection();
        if (basin.Boundary is { } boundary) features.Add(boundary, new Dictionary<string, object?> { ["color"] = "#D9327C" });
        foreach (var s in streams.Links.Where(l => l.Points.Count > 1))
            features.Add(new GeoLineString(s.Points), new Dictionary<string, object?> { ["color"] = blues[Math.Min(s.Order, 5) - 1], ["order"] = s.Order, ["length"] = Math.Round(s.Length) });
        features.Add(new GeoPoint(basin.Outlet), new Dictionary<string, object?> { ["name"] = "Outlet", ["color"] = "#D9327C" });

        var orders = Enumerable.Range(1, streams.MaxOrder).ToList();
        var box = dem.Extent;
        return new SampleResult()
            .Metrics(
                new("Catchment area | Luas DAS", basin.AreaKm2, 2, "km²"),
                new("Longest flow path | Lintasan terpanjang", basin.LongestFlowPathLength / 1000, 2, "km"),
                new("Time of concentration | Waktu konsentrasi", tc * 60, 0, "min | menit", detail: "Kirpich"),
                new("Peak discharge | Debit puncak", peak, 1, "m³/s", detail: new LocalizedText($"I = {intensity:0.0} mm/h", $"I = {intensity:0.0} mm/jam")))
            .Map("Catchment and stream order | DAS dan orde sungai", features, geographic: false,
                [new("Catchment | DAS", "#D9327C"), .. orders.Select(o => new LegendItem(new LocalizedText($"Stream order {o}", $"Sungai orde {o}"), blues[Math.Min(o, 5) - 1]))],
                Draw.Relief(dem, TerrainAnalysis.Hillshade(dem), Muted, 0.7), [box.Min.X, box.Min.Y, box.Max.X, box.Max.Y])
            .Bars("Stream links by order | Ruas sungai per orde", "Links | Ruas", orders.Select(o => (LocalizedText)$"{o}"),
                [new("Links | Ruas", [.. orders.Select(o => (double)streams.Links.Count(l => l.Order == o))], SeriesPalette.Sky)], half: true)
            .Bars("Stream length by order | Panjang sungai per orde", "km", orders.Select(o => (LocalizedText)$"{o}"),
                [new("Length | Panjang", [.. orders.Select(o => streams.Links.Where(l => l.Order == o).Sum(l => l.Length) / 1000)], SeriesPalette.Teal)], half: true)
            .File("streams.geojson", "application/geo+json", GeoJson.Write(streams.ToFeatures(), indented: true), "Stream network with order and length | Jaringan sungai dengan orde dan panjang");
    }

    private static readonly ColorMap Muted = new("muted", [new(0, Rgba.FromHex("#DDE4D6")), new(0.5, Rgba.FromHex("#EFE9D8")), new(1, Rgba.FromHex("#D9C8B4"))]);
}
