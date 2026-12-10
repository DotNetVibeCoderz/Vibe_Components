namespace OilGas.GIS;

/// <summary>
/// Sample datasets for demos and the Gallery. All names, coordinates and attributes are fictional and for illustration only.
/// </summary>
public static class SampleData
{
    /// <summary>Platform location of the fictional "Makassar Timur" field, offshore East Kalimantan.</summary>
    public static GeoPoint PlatformLocation { get; } = new(-0.950, 117.800);

    /// <summary>Onshore receiving terminal location (fictional).</summary>
    public static GeoPoint TerminalLocation { get; } = new(-1.056, 117.138);

    /// <summary>Export pipeline route vertices from platform to the onshore terminal.</summary>
    public static GeoPoint[] ExportPipelineRoute { get; } =
    [
        PlatformLocation, new(-0.985, 117.650), new(-1.020, 117.450), new(-1.045, 117.250), new(-1.052, 117.160), TerminalLocation,
    ];

    /// <summary>
    /// Build a fictional offshore East Kalimantan (Makassar Strait) oilfield: a production sharing block, a wellhead/processing platform,
    /// an onshore terminal, ten wells, in-field flowlines and a 16-inch export pipeline to shore.
    /// </summary>
    public static GeoProject EastKalimantanOffshore()
    {
        var proj = new GeoProject("Makassar Timur Block (fictional) - East Kalimantan Offshore");
        var leases = proj.GetOrAddLayer(LayerKind.Leases, "Blocks", "#f59e0b");
        var pipes = proj.GetOrAddLayer(LayerKind.Pipelines, "Pipelines", "#ef4444");
        var fac = proj.GetOrAddLayer(LayerKind.Facilities, "Facilities", "#8b5cf6");
        var wells = proj.GetOrAddLayer(LayerKind.Wells, "Wells", "#10b981");

        leases.Add(GeoFeature.Polygon("BLK-MKT", [new(-0.80, 117.65), new(-0.80, 117.95), new(-1.10, 117.95), new(-1.10, 117.65)],
            ("name", "Makassar Timur Block"), ("operator", "Contoh Energi Nusantara (fictional)"), ("contract", "PSC Gross Split"),
            ("awardYear", 2019), ("waterDepthM", 65.0)));

        fac.Add(GeoFeature.Point("FAC-MKT-A", PlatformLocation, ("name", "MKT-A Platform"), ("type", "Wellhead & processing platform"),
            ("capacityBopd", 25000.0), ("installed", 2022), ("waterDepthM", 62.0)));
        fac.Add(GeoFeature.Point("FAC-TRM", TerminalLocation, ("name", "Tanjung Contoh Terminal"), ("type", "Onshore receiving terminal"),
            ("storageBbl", 600000.0)));

        pipes.Add(GeoFeature.Line("PL-EXP-16", ExportPipelineRoute, ("name", "16in Oil Export Pipeline"), ("diameterIn", 16.0),
            ("service", "Stabilized crude"), ("designPressurePsi", 1440.0), ("from", "MKT-A Platform"), ("to", "Tanjung Contoh Terminal")));

        // Ten wells around the platform (bearing deg, distance m, type, status, TD ft MD)
        (double brg, double dist, string type, string status, double td, int spud)[] defs =
        [
            (15, 900, "Producer", "Producing", 9850, 2022), (52, 1600, "Producer", "Producing", 10420, 2022),
            (95, 2300, "Producer", "Producing", 11100, 2023), (130, 1200, "Water Injector", "Injecting", 9600, 2023),
            (170, 2800, "Producer", "Producing", 11850, 2023), (205, 1900, "Producer", "Shut-in", 10200, 2023),
            (240, 3300, "Water Injector", "Injecting", 12050, 2024), (280, 1400, "Producer", "Producing", 9900, 2024),
            (315, 2600, "Producer", "Drilling", 11300, 2025), (345, 4200, "Exploration", "Plugged & abandoned", 12900, 2020),
        ];
        for (int i = 0; i < defs.Length; i++)
        {
            var d = defs[i];
            var loc = Geodesy.Destination(PlatformLocation, d.brg, d.dist);
            var utm = Utm.FromGeo(loc);
            string name = $"MKT-{i + 1:00}";
            wells.Add(GeoFeature.Point(name, loc, ("name", name), ("type", d.type), ("status", d.status), ("tdMdFt", d.td), ("spudYear", d.spud),
                ("utmZone", utm.ZoneLabel), ("easting", Math.Round(utm.EastingM, 1)), ("northing", Math.Round(utm.NorthingM, 1))));
            if (d.type != "Exploration")
                pipes.Add(GeoFeature.Line($"FL-{name}", [loc, PlatformLocation], ("name", $"Flowline {name}"), ("diameterIn", d.type == "Water Injector" ? 8.0 : 6.0),
                    ("service", d.type == "Water Injector" ? "Injection water" : "Multiphase")));
        }
        return proj;
    }
}
