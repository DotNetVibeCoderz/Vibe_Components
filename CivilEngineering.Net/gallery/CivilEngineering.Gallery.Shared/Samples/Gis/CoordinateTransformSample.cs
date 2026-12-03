using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Crs;
using CivilEngineering.GIS.Features;
using CivilEngineering.GIS.Geodesy;

namespace CivilEngineering.Gallery.Shared.Samples.Gis;

public sealed class CoordinateTransformSample : Sample
{
    public override string Id => "coordinate-transform";
    public override SampleCategory Category => SampleCategory.Gis;
    public override LocalizedText Title => "Convert coordinates and measure distance | Konversi koordinat dan ukur jarak";
    public override LocalizedText Summary =>
        "Project a point to UTM, TM-3 and Web Mercator, and measure geodesic distances to Indonesian cities. | " +
        "Proyeksikan titik ke UTM, TM-3, dan Web Mercator, lalu ukur jarak geodesik ke kota-kota Indonesia.";
    public override LocalizedText About => new(
        "Transverse Mercator uses the Krüger series to sub-millimetre accuracy. TM-3 is the 3° zone system of the Indonesian land agency (BPN) with scale 0.9999. Distances are geodesics on the WGS 84 ellipsoid (Vincenty); the great circle on a sphere differs by up to 0.5 %.\n\nPlane distance in Web Mercator is wrong by 1/cos(latitude), which is why it should not be used for measurement.",
        "Transverse Mercator memakai deret Krüger dengan ketelitian di bawah milimeter. TM-3 adalah sistem zona 3° BPN dengan skala 0,9999. Jarak dihitung sebagai geodesik pada elipsoid WGS 84 (Vincenty); lingkaran besar pada bola berbeda hingga 0,5 %.\n\nJarak bidang pada Web Mercator salah sebesar 1/cos(lintang), sehingga tidak layak untuk pengukuran.");
    public override IReadOnlyList<string> Tags => ["EPSG", "UTM", "TM-3", "GeoJSON"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("lon", "Longitude | Bujur", 106.8272, 95, 141, 0.0001, "°"),
        new NumberParameter("lat", "Latitude | Lintang", -6.1754, -11, 6, 0.0001, "°"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var point = new Vec2(p.Number("lon"), p.Number("lat"));                // x = longitude, y = latitude
        var zone = UtmZone.FromLonLat(point.X, point.Y);
        double meridian = Math.Min(Math.Floor((point.X - 93) / 3) * 3 + 94.5, 139.5);           // central meridian of the 3° zone
        CoordinateReferenceSystem[] systems =
            [CoordinateReferenceSystem.Wgs84, CoordinateReferenceSystem.UtmFor(point.X, point.Y), CoordinateReferenceSystem.IndonesiaTm3(meridian), CoordinateReferenceSystem.WebMercator];

        var rows = systems.Select(target =>
        {
            var to = new CoordinateTransformer(CoordinateReferenceSystem.Wgs84, target);
            Vec2 q = to.Transform(point), back = to.Inverse().Transform(q);
            double closure = Geodesic.VincentyInverse(point.X, point.Y, back.X, back.Y).Distance * 1000;
            int d = target.IsGeographic ? 7 : 3;
            return new LocalizedText[] { target.Name, target.Epsg == 0 ? "–" : target.Epsg.ToString(), Format.Number(q.X, d), Format.Number(q.Y, d), Format.Number(closure, 3) };
        }).ToList();

        (string Name, double Lon, double Lat)[] cities =
        [
            ("Medan", 98.6722, 3.5952), ("Padang", 100.3543, -0.9471), ("Palembang", 104.7458, -2.9761), ("Semarang", 110.4203, -6.9667), ("Surabaya", 112.7521, -7.2575),
            ("Pontianak", 109.3333, -0.0263), ("Nusantara", 116.70, -0.97), ("Makassar", 119.4327, -5.1477), ("Manado", 124.8421, 1.4748), ("Denpasar", 115.2167, -8.65),
            ("Kupang", 123.6070, -10.1772), ("Ambon", 128.1908, -3.6554), ("Jayapura", 140.7181, -2.5916),
        ];
        var legs = cities.Select(c => (c.Name, c.Lon, c.Lat, Line: Geodesic.VincentyInverse(point.X, point.Y, c.Lon, c.Lat))).OrderBy(c => c.Line.Distance).ToList();

        var features = new FeatureCollection(4326);
        foreach (var c in legs)
        {
            // Points along the geodesic, so the line curves as it should on the map.
            var path = Enumerable.Range(0, 25).Select(i => Geodesic.VincentyDirect(point.X, point.Y, c.Line.InitialAzimuth, c.Line.Distance * i / 24)).Select(d => new Vec2(d.Longitude, d.Latitude));
            features.Add(new GeoLineString(path), new Dictionary<string, object?> { ["color"] = "#3D4BD8", ["km"] = Math.Round(c.Line.Distance / 1000) });
        }
        foreach (var c in cities) features.Add(new GeoPoint(c.Lon, c.Lat), new Dictionary<string, object?> { ["name"] = c.Name, ["color"] = "#0C9A8C" });
        features.Add(new GeoPoint(point), new Dictionary<string, object?> { ["name"] = "Your point / Titik Anda", ["color"] = "#D9327C" });

        return new SampleResult()
            .Metrics(
                new("UTM zone | Zona UTM", $"{zone.Number}{zone.LatitudeBand}", "", Status.None, $"EPSG:{zone.Epsg}"),
                new("TM-3 central meridian | Meridian sentral TM-3", meridian, 1, "°"),
                new("Nearest city | Kota terdekat", legs[0].Name, "", Status.None, $"{Format.Number(legs[0].Line.Distance / 1000, 1)} km"))
            .Table("Coordinates | Koordinat", ["System | Sistem", "EPSG", "X / Easting | X / Timur", "Y / Northing | Y / Utara", "Round trip (mm) | Bolak-balik (mm)"], rows)
            .Map("Geodesics from your point | Geodesik dari titik Anda", features, geographic: true)
            .Table("Distance and bearing | Jarak dan arah", ["City | Kota", "Distance (km) | Jarak (km)", "Bearing (°) | Azimut (°)"],
                legs.Select(c => new LocalizedText[] { c.Name, Format.Number(c.Line.Distance / 1000, 1), Format.Number((c.Line.InitialAzimuth + 360) % 360, 1) }))
            .File("geodesics.geojson", "application/geo+json", GeoJson.Write(features, indented: true), "Points and geodesic lines | Titik dan garis geodesik");
    }
}
