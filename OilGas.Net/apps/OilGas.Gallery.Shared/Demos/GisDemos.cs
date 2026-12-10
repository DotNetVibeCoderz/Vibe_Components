using OilGas.GIS;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>A fictional offshore East Kalimantan field: UTM map, pipeline chainage and GeoJSON export.</summary>
public sealed class FieldMapDemo : Demo
{
    public override string Tag => "MS-310";
    public override string Title => "Field map & pipeline route";
    public override string Module => "OilGas.GIS";
    public override Stratum Stratum => Stratum.Midstream;
    public override string Summary => "An offshore East Kalimantan field (fictional) in UTM 50S: wells, platform, export line KP markers, nearest-well search and GeoJSON/KML export.";
    public override string SummaryId => "Lapangan lepas pantai Kalimantan Timur (fiktif) di UTM 50S: sumur, platform, penanda KP pipa ekspor, pencarian sumur terdekat, dan ekspor GeoJSON/KML.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("kp", "Chainage of interest", 30, "km", 0, 80),
        new("radius", "Search radius around platform", 6, "km", 0.5, 50),
        new("marker", "KP marker interval", 10, "km", 1, 50),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var project = SampleData.EastKalimantanOffshore();
        var route = new PipelineRoute(SampleData.ExportPipelineRoute);
        double kp = Math.Clamp(p.Get("kp", 30), 0, route.LengthKm);
        var atKp = route.PointAtChainage(kp);
        var index = new GridSpatialIndex(project.AllFeatures);
        var wells = project.Layer(LayerKind.Wells)!.Features;
        var near = index.WithinRadius(SampleData.PlatformLocation, p.Get("radius", 6) * 1000).Where(x => wells.Contains(x.Feature)).ToList();
        var utmKp = Utm.FromGeo(atKp);

        var r = new DemoResult()
            .Read("Export line length", route.LengthKm, "km", "N2")
            .Read("Wells in field", wells.Count, "", "N0")
            .Read($"Wells within {p.Get("radius", 6):0.#} km", near.Count, "", "N0")
            .ReadText("Point at KP", $"{atKp.Lat:F4}, {atKp.Lon:F4}")
            .ReadText("UTM at KP", $"{utmKp.ZoneLabel} {utmKp.EastingM:N0} E {utmKp.NorthingM:N0} N")
            .Read("Platform → terminal", Geodesy.VincentyDistance(SampleData.PlatformLocation, SampleData.TerminalLocation) / 1000, "km", "N2");

        // map in UTM km
        static (double E, double N) U(GeoPoint g) { var u = Utm.FromGeo(g, 50, false); return (u.EastingM / 1000, u.NorthingM / 1000); }
        var chart = new Chart { Title = "Field layout · UTM zone 50S", Width = 860, Height = 520, XAxis = new Axis("Easting (km)"), YAxis = new Axis("Northing (km)") };
        foreach (var f in project.Layer(LayerKind.Pipelines)!.Features)
            if (f.Geometry is LineStringGeometry ls)
            {
                var pts = ls.Coordinates.Select(U).ToArray();
                chart.Add(new Series(f.Name, pts.Select(x => x.E).ToArray(), pts.Select(x => x.N).ToArray()) { Color = "#3D5D6C", StrokeWidth = f.Id.Contains("EXP") ? 3 : 1.5 });
            }
        var wp = wells.Select(w => U(((PointGeometry)w.Geometry).Coordinate)).ToArray();
        chart.Add(new Series("Wells", wp.Select(x => x.E).ToArray(), wp.Select(x => x.N).ToArray(), SeriesKind.Scatter) { Color = "#E39B12", MarkerSize = 4 });
        var markers = route.Markers(p.Get("marker", 10)).Select(m => U(m.Point)).ToArray();
        chart.Add(new Series("KP markers", markers.Select(x => x.E).ToArray(), markers.Select(x => x.N).ToArray(), SeriesKind.Scatter) { Color = "#1D2326", MarkerSize = 3 });
        var (ke, kn) = U(atKp);
        chart.Annotate(new Annotation($"KP {kp:0.#}", ke, kn));
        chart.Legend = false;
        r.Charts.Add(chart);

        r.Tables.Add(new ResultTable("Wells nearest to the platform", ["Well", "Distance km", "Lat", "Lon"],
            index.Nearest(SampleData.PlatformLocation, 6, f => wells.Contains(f))
                .Select(n => { var g = ((PointGeometry)n.Feature.Geometry).Coordinate; return new[] { n.Feature.Name, Fmt.N(n.DistanceM / 1000, 2), g.Lat.ToString("F4"), g.Lon.ToString("F4") }; }).ToList()));
        r.Notes.Add($"GeoJSON export: {GeoJson.Write(project).Length:N0} bytes · KML export: {Kml.Write(project).Length:N0} bytes. Tile at zoom 10: {WebTiles.FromGeo(SampleData.PlatformLocation, 10)}.");
        return r;
    }

    public override string Code => """
        using OilGas.GIS;

        var field = SampleData.EastKalimantanOffshore();
        var route = new PipelineRoute(SampleData.ExportPipelineRoute);
        var kp30 = route.PointAtChainage(30);
        var utm = Utm.FromGeo(kp30);                                  // zone 50S
        var nearest = new GridSpatialIndex(field.AllFeatures).Nearest(SampleData.PlatformLocation, k: 3);
        File.WriteAllText("field.geojson", GeoJson.Write(field, indented: true));
        File.WriteAllText("field.kml", Kml.Write(field));
        """;
}
