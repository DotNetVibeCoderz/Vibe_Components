namespace CivilEngineering.GIS.Crs;

/// <summary>
/// Reference ellipsoid of revolution defined by its semi-major axis (m) and inverse flattening.
/// </summary>
/// <param name="Name">Display name.</param>
/// <param name="SemiMajorAxis">Equatorial radius a in metres.</param>
/// <param name="InverseFlattening">1/f (dimensionless).</param>
public sealed record Ellipsoid(string Name, double SemiMajorAxis, double InverseFlattening)
{
    /// <summary>WGS 84 (EPSG:7030): a = 6 378 137 m, 1/f = 298.257223563.</summary>
    public static readonly Ellipsoid Wgs84 = new("WGS 84", 6378137.0, 298.257223563);

    /// <summary>GRS 1980 (EPSG:7019), the ellipsoid of SRGI2013 / ITRF; differs from WGS 84 by 0.1 mm in b.</summary>
    public static readonly Ellipsoid Grs80 = new("GRS 1980", 6378137.0, 298.257222101);

    /// <summary>Airy 1830 (EPSG:7001), used by OSGB 1936; handy for checking against EPSG Guidance Note 7-2 examples.</summary>
    public static readonly Ellipsoid Airy1830 = new("Airy 1830", 6377563.396, 299.3249646);

    /// <summary>Flattening f = 1 / InverseFlattening.</summary>
    public double Flattening => 1.0 / InverseFlattening;

    /// <summary>Semi-minor (polar) axis b = a(1 − f), metres.</summary>
    public double SemiMinorAxis => SemiMajorAxis * (1 - Flattening);

    /// <summary>First eccentricity squared e² = f(2 − f).</summary>
    public double EccentricitySquared => Flattening * (2 - Flattening);

    /// <summary>Third flattening n = f / (2 − f).</summary>
    public double ThirdFlattening => Flattening / (2 - Flattening);

    /// <summary>
    /// Authalic radius R_q (m): radius of the sphere with the same surface area as the ellipsoid
    /// (Snyder 1987, USGS PP 1395, eqs. 3-12 and 3-13). Used for geodesic polygon areas.
    /// </summary>
    public double AuthalicRadius => SemiMajorAxis * Math.Sqrt(AuthalicQ(Math.PI / 2) / 2);

    /// <summary>Mean radius R₁ = (2a + b)/3 in metres (IUGG), used by the spherical haversine formula.</summary>
    public double MeanRadius => (2 * SemiMajorAxis + SemiMinorAxis) / 3;

    /// <summary>Snyder's q(φ) (eq. 3-12) for latitude φ in radians.</summary>
    internal double AuthalicQ(double phi)
    {
        double e2 = EccentricitySquared, e = Math.Sqrt(e2);
        double s = Math.Sin(phi);
        return (1 - e2) * (s / (1 - e2 * s * s) - 1 / (2 * e) * Math.Log((1 - e * s) / (1 + e * s)));
    }

    /// <summary>Authalic latitude β (radians) for geodetic latitude φ (radians), Snyder eq. 3-11.</summary>
    internal double AuthalicLatitude(double phi)
    {
        double ratio = AuthalicQ(phi) / AuthalicQ(Math.PI / 2);
        return Math.Asin(Math.Clamp(ratio, -1, 1));
    }
}
