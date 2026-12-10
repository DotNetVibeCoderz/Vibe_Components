using OilGas.GIS;

namespace OilGas.Engineering.Tests;

public class GisTests
{
    private static double Dms(int d, int m, double s) => Math.Sign(d) * (Math.Abs(d) + m / 60.0 + s / 3600.0);

    [Fact]
    public void Vincenty_FlindersPeakToBuninyong()
    {
        // Geoscience Australia reference example (GRS80 ≈ WGS84 to sub-mm here)
        var a = new GeoPoint(Dms(-37, 57, 3.72030), Dms(144, 25, 29.52440));
        var b = new GeoPoint(Dms(-37, 39, 10.15610), Dms(143, 55, 35.38390));
        var inv = Geodesy.VincentyInverse(a, b, Ellipsoid.Grs80);
        Assert.Equal(54972.271, inv.DistanceM, 3);
        Assert.Equal(Dms(306, 52, 5.37), inv.InitialBearingDeg, 5);
        var (dest, _) = Geodesy.VincentyDirect(a, inv.InitialBearingDeg, inv.DistanceM, Ellipsoid.Grs80);
        Assert.Equal(b.Lat, dest.Lat, 8);
        Assert.Equal(b.Lon, dest.Lon, 8);
        Assert.Equal(54972, Geodesy.Haversine(a, b), 300.0); // within ~0.5%
    }

    [Fact]
    public void Haversine_BearingAndDestination()
    {
        var p = new GeoPoint(-6.2, 106.8);
        var d = Geodesy.Destination(p, 45, 10000);
        Assert.Equal(10000, Geodesy.Haversine(p, d), 6);
        Assert.Equal(45, Geodesy.Bearing(p, d), 2);
        Assert.Equal(Math.PI * Geodesy.EarthRadiusM / 2, Geodesy.Haversine(new GeoPoint(0, 0), new GeoPoint(90, 0)), 3);
    }

    [Fact]
    public void Utm_RoundTripAcrossIndonesianZones()
    {
        foreach (int zone in Utm.IndonesianZones)
        {
            double cm = Utm.CentralMeridian(zone);
            foreach (double lat in new[] { -10.5, -6.2, -0.5, 0.5, 3.6, 5.8 })
            {
                var g = new GeoPoint(lat, cm + 2.3);
                var u = Utm.FromGeo(g);
                Assert.Equal(zone, u.Zone);
                Assert.Equal(lat >= 0, u.IsNorthernHemisphere);
                var back = Utm.ToGeo(u);
                Assert.Equal(g.Lat, back.Lat, 8);
                Assert.Equal(g.Lon, back.Lon, 8);
            }
        }
        var eq = Utm.FromGeo(new GeoPoint(0, 117));
        Assert.Equal(50, eq.Zone);
        Assert.Equal(500000, eq.EastingM, 6);
        Assert.Equal(0, eq.NorthingM, 6);
        var jkt = Utm.FromGeo(new GeoPoint(-6.2, 106.816667));
        Assert.Equal("48S", jkt.ZoneLabel);
        Assert.Equal(32748, jkt.EpsgCode);
        Assert.InRange(jkt.EastingM, 700000, 702500);
        Assert.InRange(jkt.NorthingM, 9313500, 9315500);
        // forcing the neighbouring zone still round-trips
        var forced = Utm.FromGeo(new GeoPoint(-6.2, 106.816667), forceZone: 49);
        var fb = Utm.ToGeo(forced);
        Assert.Equal(106.816667, fb.Lon, 6);
    }

    [Fact]
    public void Helmert_DatumShiftRoundTrip()
    {
        var p = new GeoPoint(-1.25, 116.85);
        var (w, h) = HelmertTransform.Id74ToWgs84.Transform(p, 10);
        Assert.True(Math.Abs(w.Lat - p.Lat) < 0.01 && Math.Abs(w.Lon - p.Lon) < 0.01);
        Assert.True(Math.Abs(w.Lat - p.Lat) + Math.Abs(w.Lon - p.Lon) > 1e-6);
        var (back, h2) = HelmertTransform.Id74ToWgs84.Inverse().Transform(w, h);
        Assert.Equal(p.Lat, back.Lat, 9);
        Assert.Equal(p.Lon, back.Lon, 9);
        Assert.Equal(10, h2, 4);
        var ecef = Datum.ToEcef(p, 100, Ellipsoid.Wgs84);
        var (g, hh) = Datum.FromEcef(ecef, Ellipsoid.Wgs84);
        Assert.Equal(p.Lat, g.Lat, 10);
        Assert.Equal(100, hh, 5);
        Assert.Equal(4, HelmertTransform.Presets.Count);
    }

    [Fact]
    public void Polygon_ContainsWithHoleAndArea()
    {
        var outer = new GeoPoint[] { new(0, 0), new(0, 1), new(1, 1), new(1, 0) };
        var hole = new GeoPoint[] { new(0.4, 0.4), new(0.4, 0.6), new(0.6, 0.6), new(0.6, 0.4) };
        var poly = new PolygonGeometry([outer, hole]);
        Assert.True(Spatial.Contains(poly, new GeoPoint(0.2, 0.2)));
        Assert.False(Spatial.Contains(poly, new GeoPoint(0.5, 0.5)));
        Assert.False(Spatial.Contains(poly, new GeoPoint(1.5, 0.5)));
        double a1 = Spatial.RingAreaM2(outer) / 1e6;
        double expected = Spatial.AuthalicRadiusM * Spatial.AuthalicRadiusM * (Math.PI / 180) * Math.Sin(Math.PI / 180) / 1e6;
        Assert.Equal(expected, a1, 1);
        Assert.InRange(a1, 12300, 12400);
        Assert.True(Spatial.AreaKm2(poly) < a1);
        Assert.Equal(0, Spatial.DistanceM(new GeoPoint(0.2, 0.2), poly));
        Assert.Equal(111195, Spatial.DistanceM(new GeoPoint(0.5, 2), new LineStringGeometry([new(0, 1), new(1, 1)])), 100.0);
    }

    [Fact]
    public void GeoJson_RoundTripSampleProject()
    {
        var proj = SampleData.EastKalimantanOffshore();
        string json = GeoJson.Write(proj, indented: true);
        Assert.Contains("\"FeatureCollection\"", json);
        var back = GeoJson.ReadProject(json);
        Assert.Equal(proj.Layers.Count, back.Layers.Count);
        Assert.Equal(proj.AllFeatures.Count(), back.AllFeatures.Count());
        var w1 = proj.Layer(LayerKind.Wells)!.Find("MKT-03")!;
        var w2 = back.Layer(LayerKind.Wells)!.Find("MKT-03")!;
        var p1 = ((PointGeometry)w1.Geometry).Coordinate; var p2 = ((PointGeometry)w2.Geometry).Coordinate;
        Assert.Equal(p1.Lat, p2.Lat, 7);
        Assert.Equal(w1.GetDouble("tdMdFt"), w2.GetDouble("tdMdFt"));
        Assert.Equal("Producer", w2.GetString("type"));
        var single = GeoJson.Read(GeoJson.Write([GeoFeature.Polygon("x", [new(0, 0), new(0, 1), new(1, 1)], ("name", "tri"))]));
        Assert.Equal(4, ((PolygonGeometry)single[0].Geometry).Exterior.Length); // closed on write
    }

    [Fact]
    public void Kml_ExportsAllPlacemarks()
    {
        var proj = SampleData.EastKalimantanOffshore();
        string kml = Kml.Write(proj);
        int count = kml.Split("<Placemark").Length - 1;
        Assert.Equal(proj.AllFeatures.Count(), count);
        Assert.Contains("http://www.opengis.net/kml/2.2", kml);
        Assert.Equal("ff0b9ef5", Kml.ToKmlColor("#f59e0b"));
    }

    [Fact]
    public void WebTiles_ConversionsAndUrls()
    {
        Assert.Equal(new TileXyz(1, 1, 1), WebTiles.FromGeo(new GeoPoint(-1, 1), 1));
        Assert.Equal("213", new TileXyz(3, 5, 3).QuadKey);
        var p = new GeoPoint(-0.95, 117.8);
        var t = WebTiles.FromGeo(p, 12);
        var b = WebTiles.Bounds(t);
        Assert.True(b.Contains(p));
        var (px, py) = WebTiles.ToPixel(p, 10);
        var back = WebTiles.FromPixel(px, py, 10);
        Assert.Equal(p.Lat, back.Lat, 9);
        Assert.Equal("https://tile.openstreetmap.org/12/" + t.X + "/" + t.Y + ".png", TileLayer.OpenStreetMap.GetUrl(t));
        Assert.EndsWith($"/tile/12/{t.Y}/{t.X}", TileLayer.EsriWorldImagery.GetUrl(t));
        Assert.True(TileLayer.EsriWorldImagery.IsSatellite);
        Assert.Equal(156543.03, WebTiles.GroundResolution(0, 0), 1);
        var z = WebTiles.ZoomToFit(SampleData.EastKalimantanOffshore().Bounds, 1024, 768);
        Assert.InRange(z, 8, 11);
        Assert.NotEmpty(WebTiles.TilesCovering(b, 12));
    }

    [Fact]
    public void PipelineChainage_PointAtKpAndProjection()
    {
        var route = new PipelineRoute(SampleData.ExportPipelineRoute);
        Assert.Equal(Spatial.LengthM(SampleData.ExportPipelineRoute) / 1000, route.LengthKm, 9);
        Assert.InRange(route.LengthKm, 65, 85);
        double half = route.LengthKm / 2;
        var mid = route.PointAtChainage(half);
        var proj = route.Project(mid);
        Assert.Equal(half, proj.ChainageKm, 2);
        Assert.True(proj.OffsetM < 5);
        var offPoint = Geodesy.Destination(mid, 0, 300);
        var p2 = route.Project(offPoint);
        Assert.InRange(p2.OffsetM, 200, 310);
        var markers = route.Markers(10);
        Assert.Equal((int)(route.LengthKm / 10) + 1, markers.Count);
    }

    [Fact]
    public void SpatialIndex_NearestMatchesBruteForce()
    {
        var proj = SampleData.EastKalimantanOffshore();
        var wells = proj.Layer(LayerKind.Wells)!.Features;
        var idx = new GridSpatialIndex(proj.AllFeatures, 0.01);
        var rng = new Random(7);
        for (int i = 0; i < 25; i++)
        {
            var q = new GeoPoint(-0.95 + (rng.NextDouble() - 0.5) * 0.2, 117.8 + (rng.NextDouble() - 0.5) * 0.2);
            var n = idx.Nearest(q, 1, f => f.Geometry is PointGeometry && wells.Contains(f));
            var brute = wells.MinBy(w => Spatial.DistanceM(q, w.Geometry))!;
            Assert.Same(brute, n[0].Feature);
        }
        var within = idx.WithinRadius(SampleData.PlatformLocation, 1500);
        Assert.Contains(within, r => r.Feature.Id == "MKT-01");
        Assert.DoesNotContain(within, r => r.Feature.Id == "MKT-10");
    }

    [Fact]
    public void SampleDataset_IsConsistent()
    {
        var proj = SampleData.EastKalimantanOffshore();
        var block = (PolygonGeometry)proj.Layer(LayerKind.Leases)!.Features[0].Geometry;
        var wells = proj.Layer(LayerKind.Wells)!.Features;
        Assert.Equal(10, wells.Count);
        Assert.All(wells, w => Assert.True(Spatial.Contains(block, ((PointGeometry)w.Geometry).Coordinate)));
        Assert.All(wells, w => Assert.Equal("50S", w.GetString("utmZone")));
        Assert.Equal(2, proj.Layer(LayerKind.Facilities)!.Features.Count);
        var near = Spatial.WithinBuffer(wells, proj.Layer(LayerKind.Pipelines)!.Find("PL-EXP-16")!.Geometry, 1000);
        Assert.NotNull(near);
        Assert.InRange(Spatial.AreaKm2(block), 1000, 1200);
    }
}
