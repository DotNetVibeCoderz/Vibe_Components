using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Crs;
using CivilEngineering.GIS.Geodesy;

namespace CivilEngineering.GIS.Tests;

public class GeodesyTests
{
    private static double Dms(int d, int m, double s) => Math.Sign(d) * (Math.Abs(d) + m / 60.0 + s / 3600.0);

    // Flinders Peak -> Buninyong, the classic Vincenty test line (Geoscience Australia, GDA technical manual; GRS80):
    // s = 54 972.271 m, α12 = 306°52'05.37", α21 = 127°10'25.07".
    private static readonly double Lat1 = Dms(-37, 57, 3.72030), Lon1 = Dms(144, 25, 29.52440);
    private static readonly double Lat2 = Dms(-37, 39, 10.15610), Lon2 = Dms(143, 55, 35.38390);

    [Fact]
    public void VincentyInverse_FlindersPeakToBuninyong()
    {
        var r = Geodesic.VincentyInverse(Lon1, Lat1, Lon2, Lat2, Ellipsoid.Grs80);
        Assert.True(r.Converged);
        Assert.Equal(54972.271, r.Distance, 0.001);
        Assert.Equal(Dms(306, 52, 5.37), r.InitialAzimuth, 0.5 / 3600);
        // Reverse azimuth α21 = final forward azimuth − 180°.
        Assert.Equal(Dms(127, 10, 25.07), r.FinalAzimuth - 180, 0.5 / 3600);
    }

    [Fact]
    public void VincentyDirect_FlindersPeakToBuninyong()
    {
        var r = Geodesic.VincentyDirect(Lon1, Lat1, Dms(306, 52, 5.37), 54972.271, Ellipsoid.Grs80);
        Assert.Equal(Lat2, r.Latitude, 1e-7);
        Assert.Equal(Lon2, r.Longitude, 1e-7);
    }

    [Fact]
    public void VincentyInverse_CoincidentPoints()
    {
        var r = Geodesic.VincentyInverse(106.8, -6.2, 106.8, -6.2);
        Assert.Equal(0, r.Distance);
    }

    [Fact]
    public void VincentyInverse_QuarterMeridian()
    {
        // Equator to pole along a meridian on WGS 84: 10 001 965.729 m (quarter meridian length).
        var r = Geodesic.VincentyInverse(0, 0, 0, 90);
        Assert.Equal(10001965.729, r.Distance, 0.001);
    }

    [Fact]
    public void Haversine_OneDegreeOfLatitudeOnMeanSphere()
    {
        double r = Ellipsoid.Wgs84.MeanRadius; // 6 371 008.771 m
        Assert.Equal(6371008.771, r, 0.001);
        Assert.Equal(r * Math.PI / 180, Geodesic.Haversine(0, 0, 0, 1), 1e-6);
        // Jakarta–Bandung ≈ 119 km great-circle.
        double d = Geodesic.Haversine(new Vec2(106.8272, -6.1754), new Vec2(107.6098, -6.9147));
        Assert.InRange(d, 117_000, 121_000);
    }

    [Theory]
    [InlineData(0, 0, 0, 1, 0)]
    [InlineData(0, 0, 1, 0, 90)]
    [InlineData(0, 0, 0, -1, 180)]
    [InlineData(0, 0, -1, 0, 270)]
    public void InitialBearing_CardinalDirections(double lon1, double lat1, double lon2, double lat2, double expected) =>
        Assert.Equal(expected, Geodesic.InitialBearing(lon1, lat1, lon2, lat2), 1e-9);

    [Fact]
    public void PolygonArea_OneDegreeCellAtEquator_MatchesEllipsoidIntegral()
    {
        // Reference: dA = M(φ)·N(φ)·cosφ dφ dλ integrated numerically over 0..1° x 0..1° on WGS 84 (≈ 1.2309e10 m²).
        var ell = Ellipsoid.Wgs84;
        double a = ell.SemiMajorAxis, e2 = ell.EccentricitySquared;
        int n = 1000;
        double h = Math.PI / 180 / n, integral = 0;
        for (int i = 0; i <= n; i++)
        {
            double phi = i * h, s = Math.Sin(phi), w2 = 1 - e2 * s * s;
            double f = a * (1 - e2) / Math.Pow(w2, 1.5) * (a / Math.Sqrt(w2)) * Math.Cos(phi);
            integral += f * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        }
        double expected = integral * h / 3 * (Math.PI / 180);
        double area = Geodesic.PolygonArea([new Vec2(0, 0), new Vec2(1, 0), new Vec2(1, 1), new Vec2(0, 1)]);
        Assert.Equal(expected, area, expected * 1e-4);
    }

    [Fact]
    public void PolygonArea_AgreesWithUtmPlanarArea()
    {
        // A 1 km x 1 km UTM square near Jakarta: geodesic area = planar area / k² (k ≈ 0.99961 for a square near the CM... use local scale).
        var toGeo = CoordinateTransformer.Create(32748, 4326);
        double e0 = 500000, n0 = 9300000;
        var ring = new[] { new Vec2(e0, n0), new Vec2(e0 + 1000, n0), new Vec2(e0 + 1000, n0 + 1000), new Vec2(e0, n0 + 1000) }
            .Select(toGeo.Transform).ToArray();
        double area = Geodesic.PolygonArea(ring);
        double k = 0.9996;
        Assert.Equal(1e6 / (k * k), area, 1e6 * 2e-4);
    }
}
