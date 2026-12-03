using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Crs;

namespace CivilEngineering.GIS.Tests;

public class CrsTests
{
    private static double Dms(int d, int m, double s) => Math.Sign(d == 0 ? 1 : d) * (Math.Abs(d) + m / 60.0 + s / 3600.0);

    [Fact]
    public void WebMercator_MatchesEpsgGuidanceNote7_2Example()
    {
        // IOGP Guidance Note 7-2, §3.5.1 (Popular Visualisation Pseudo-Mercator) example:
        // φ = 24°22'54.433"N, λ = 100°20'00.000"W  ->  E = -11 169 055.58 m, N = 2 800 000.00 m.
        var crs = CoordinateReferenceSystem.WebMercator;
        var en = crs.FromGeographic(new Vec2(-Dms(100, 20, 0), Dms(24, 22, 54.433)));
        Assert.Equal(-11169055.58, en.X, 0.01);
        Assert.Equal(2800000.00, en.Y, 0.01);
        var back = crs.ToGeographic(en);
        Assert.Equal(Dms(24, 22, 54.433), back.Y, 1e-9);
    }

    [Fact]
    public void TransverseMercator_MatchesEpsgOsgbExample()
    {
        // IOGP Guidance Note 7-2, §3.5.3.1 example (OSGB 1936 / British National Grid, Airy 1830):
        // φ = 50°30'N, λ = 0°30'E  ->  E = 577 274.99 m, N = 69 740.50 m.
        var tm = new TransverseMercator(Ellipsoid.Airy1830, -2, 0.9996012717, 400000, -100000, 49);
        var (e, n) = tm.Forward(0.5, 50.5);
        Assert.Equal(577274.99, e, 0.01);
        Assert.Equal(69740.50, n, 0.01);
        var (lon, lat) = tm.Inverse(e, n);
        Assert.Equal(0.5, lon, 1e-9);
        Assert.Equal(50.5, lat, 1e-9);
    }

    [Fact]
    public void Utm_CentralMeridianNorthing_EqualsScaledMeridianArc()
    {
        // Independent check: meridian arc by Simpson integration of M(φ) = a(1−e²)/(1−e² sin²φ)^1.5.
        var ell = Ellipsoid.Wgs84;
        double a = ell.SemiMajorAxis, e2 = ell.EccentricitySquared;
        double phi = 45.0 * Math.PI / 180, arc = 0;
        int n = 2000;
        double h = phi / n;
        for (int i = 0; i <= n; i++)
        {
            double s = Math.Sin(i * h);
            double m = a * (1 - e2) / Math.Pow(1 - e2 * s * s, 1.5);
            arc += m * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        }
        arc *= h / 3; // ≈ 4 984 944.378 m
        var utm = CoordinateReferenceSystem.Utm(31, true);
        var en = utm.FromGeographic(new Vec2(3, 45));
        Assert.Equal(500000, en.X, 1e-6);
        Assert.Equal(0.9996 * arc, en.Y, 0.001);
        Assert.Equal(4984944.378, arc, 0.01);
    }

    [Fact]
    public void Utm_AgreesWithRedfearnSeriesWithinZone()
    {
        // Independent algorithm: Snyder (1987) USGS PP 1395 eqs. 8-9/8-10 (Redfearn series), accurate to ~mm within a zone.
        var ell = Ellipsoid.Wgs84;
        double a = ell.SemiMajorAxis, e2 = ell.EccentricitySquared, ep2 = e2 / (1 - e2), k0 = 0.9996;
        double lat = -6.1754, lon = 106.8272, lon0 = 105;
        double phi = lat * Math.PI / 180;
        double nn = a / Math.Sqrt(1 - e2 * Math.Sin(phi) * Math.Sin(phi));
        double t = Math.Tan(phi) * Math.Tan(phi), c = ep2 * Math.Cos(phi) * Math.Cos(phi);
        double A = (lon - lon0) * Math.PI / 180 * Math.Cos(phi);
        double e4 = e2 * e2, e6 = e4 * e2;
        double m = a * ((1 - e2 / 4 - 3 * e4 / 64 - 5 * e6 / 256) * phi - (3 * e2 / 8 + 3 * e4 / 32 + 45 * e6 / 1024) * Math.Sin(2 * phi)
                        + (15 * e4 / 256 + 45 * e6 / 1024) * Math.Sin(4 * phi) - 35 * e6 / 3072 * Math.Sin(6 * phi));
        double x = k0 * nn * (A + (1 - t + c) * Math.Pow(A, 3) / 6 + (5 - 18 * t + t * t + 72 * c - 58 * ep2) * Math.Pow(A, 5) / 120);
        double y = k0 * (m + nn * Math.Tan(phi) * (A * A / 2 + (5 - t + 9 * c + 4 * c * c) * Math.Pow(A, 4) / 24
                         + (61 - 58 * t + t * t + 600 * c - 330 * ep2) * Math.Pow(A, 6) / 720));
        var en = CoordinateTransformer.Create(4326, 32748).Transform(new Vec2(lon, lat));
        Assert.Equal(500000 + x, en.X, 0.005);
        Assert.Equal(10000000 + y, en.Y, 0.005);
    }

    [Theory]
    [InlineData(106.8272, -6.1754, 48, false, 32748)] // Jakarta (Monas)
    [InlineData(95.3238, 5.5483, 46, true, 32646)]    // Banda Aceh
    [InlineData(140.7181, -2.5337, 54, false, 32754)] // Jayapura
    [InlineData(112.7521, -7.2575, 49, false, 32749)] // Surabaya
    [InlineData(5.0, 60.0, 32, true, 32632)]          // Norway exception
    public void UtmZone_FromLonLat(double lon, double lat, int zone, bool north, int epsg)
    {
        var z = UtmZone.FromLonLat(lon, lat);
        Assert.Equal(zone, z.Number);
        Assert.Equal(north, z.IsNorth);
        Assert.Equal(epsg, z.Epsg);
    }

    [Fact]
    public void Utm_RoundTripIsSubMillimetre()
    {
        var t = CoordinateTransformer.Create(4326, 32748);
        var inv = t.Inverse();
        for (double lon = 102.0; lon <= 108.0; lon += 0.75)
            for (double lat = -10; lat <= 5; lat += 2.5)
            {
                var p = new Vec2(lon, lat);
                var en = t.Transform(p);
                var back = inv.Transform(en);
                // 1e-9 degree ≈ 0.1 mm
                Assert.Equal(lon, back.X, 1e-9);
                Assert.Equal(lat, back.Y, 1e-9);
            }
    }

    [Fact]
    public void Utm_ScaleFactorOnCentralMeridianIsK0()
    {
        var tm = ((UtmCrs)CoordinateReferenceSystem.FromEpsg(32748)).Projection;
        Assert.Equal(0.9996, tm.PointScaleFactor(105, 0), 1e-7);
        // Away from the CM the scale grows ≈ k0(1 + (x/k0R)²/2): ~1.0004 at 180 km.
        Assert.True(tm.PointScaleFactor(106.8, 0) > 1.0);
    }

    [Fact]
    public void Transformer_UtmToWebMercator_ViaGeographic()
    {
        var t = CoordinateTransformer.Create(32748, 3857);
        var utm = CoordinateTransformer.Create(4326, 32748).Transform(new Vec2(106.8272, -6.1754));
        var wm = t.Transform(utm);
        var expected = CoordinateReferenceSystem.WebMercator.FromGeographic(new Vec2(106.8272, -6.1754));
        Assert.Equal(expected.X, wm.X, 1e-4);
        Assert.Equal(expected.Y, wm.Y, 1e-4);
    }

    [Fact]
    public void Transformer_ArraysInPlace()
    {
        var t = CoordinateTransformer.Create(4326, 3857);
        double[] x = [0, 10, 106.8], y = [0, 20, -6.2];
        t.TransformInPlace(x, y);
        Assert.Equal(0, x[0], 1e-9);
        Assert.Equal(WebMercatorCrs.Radius * 10 * Math.PI / 180, x[1], 1e-6);
    }

    [Fact]
    public void IndonesiaTm3_Zone48_2()
    {
        // EPSG:23836 = DGN95 / Indonesia TM-3 zone 48.2 (CM 112.5°E): a point on the CM at the equator maps to (FE, FN).
        var crs = CoordinateReferenceSystem.FromEpsg(23836);
        var en = crs.FromGeographic(new Vec2(112.5, 0));
        Assert.Equal(200000, en.X, 1e-6);
        Assert.Equal(1500000, en.Y, 1e-6);
    }

    [Fact]
    public void UnsupportedEpsg_Throws()
    {
        Assert.Throws<ArgumentException>(() => CoordinateReferenceSystem.FromEpsg(2193));
        Assert.False(CoordinateReferenceSystem.TryFromEpsg(1234, out _));
    }
}
