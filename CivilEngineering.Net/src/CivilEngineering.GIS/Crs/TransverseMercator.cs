using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.GIS.Crs;

/// <summary>
/// Transverse Mercator projection using the Krüger series to sixth order in the third flattening n
/// (Karney 2011, "Transverse Mercator with an accuracy of a few nanometers", J. Geodesy 85:475–485,
/// eqs. 7–11 and 35–36). Accuracy is far better than 1 mm within the ±3° width of a UTM zone and
/// remains sub-millimetre to several tens of degrees from the central meridian.
/// This is the formulation adopted by EPSG for method 9807 (IOGP Guidance Note 7-2, §3.5.3).
/// </summary>
public sealed class TransverseMercator
{
    private readonly double _e, _e2, _k0A, _northingOffset, _lon0;
    private readonly double[] _alpha = new double[7];
    private readonly double[] _beta = new double[7];

    /// <summary>Ellipsoid of the projection.</summary>
    public Ellipsoid Ellipsoid { get; }
    /// <summary>Central meridian, degrees east.</summary>
    public double CentralMeridian { get; }
    /// <summary>Latitude of natural origin, degrees.</summary>
    public double LatitudeOfOrigin { get; }
    /// <summary>Scale factor on the central meridian k₀.</summary>
    public double ScaleFactor { get; }
    /// <summary>False easting, metres.</summary>
    public double FalseEasting { get; }
    /// <summary>False northing, metres.</summary>
    public double FalseNorthing { get; }

    /// <summary>Creates a Transverse Mercator projection.</summary>
    /// <param name="ellipsoid">Reference ellipsoid.</param>
    /// <param name="centralMeridian">Longitude of natural origin, degrees.</param>
    /// <param name="scaleFactor">k₀ (0.9996 for UTM, 0.9999 for Indonesian TM-3).</param>
    /// <param name="falseEasting">False easting in metres.</param>
    /// <param name="falseNorthing">False northing in metres.</param>
    /// <param name="latitudeOfOrigin">Latitude of natural origin in degrees (0 for UTM).</param>
    public TransverseMercator(Ellipsoid ellipsoid, double centralMeridian, double scaleFactor,
        double falseEasting, double falseNorthing, double latitudeOfOrigin = 0)
    {
        ArgumentNullException.ThrowIfNull(ellipsoid);
        if (!(scaleFactor > 0)) throw new ArgumentException("Scale factor must be positive.", nameof(scaleFactor));
        if (Math.Abs(latitudeOfOrigin) >= 90) throw new ArgumentException("Latitude of origin must lie strictly between -90 and 90 degrees.", nameof(latitudeOfOrigin));
        Ellipsoid = ellipsoid;
        CentralMeridian = centralMeridian;
        LatitudeOfOrigin = latitudeOfOrigin;
        ScaleFactor = scaleFactor;
        FalseEasting = falseEasting;
        FalseNorthing = falseNorthing;

        double n = ellipsoid.ThirdFlattening;
        double n2 = n * n, n3 = n2 * n, n4 = n3 * n, n5 = n4 * n, n6 = n5 * n;
        _e2 = ellipsoid.EccentricitySquared;
        _e = Math.Sqrt(_e2);
        double a = ellipsoid.SemiMajorAxis / (1 + n) * (1 + n2 / 4 + n4 / 64 + n6 / 256);
        _k0A = scaleFactor * a;
        _lon0 = centralMeridian.ToRadians();

        _alpha[1] = n / 2 - 2 * n2 / 3 + 5 * n3 / 16 + 41 * n4 / 180 - 127 * n5 / 288 + 7891 * n6 / 37800;
        _alpha[2] = 13 * n2 / 48 - 3 * n3 / 5 + 557 * n4 / 1440 + 281 * n5 / 630 - 1983433 * n6 / 1935360;
        _alpha[3] = 61 * n3 / 240 - 103 * n4 / 140 + 15061 * n5 / 26880 + 167603 * n6 / 181440;
        _alpha[4] = 49561 * n4 / 161280 - 179 * n5 / 168 + 6601661 * n6 / 7257600;
        _alpha[5] = 34729 * n5 / 80640 - 3418889 * n6 / 1995840;
        _alpha[6] = 212378941 * n6 / 319334400;

        _beta[1] = n / 2 - 2 * n2 / 3 + 37 * n3 / 96 - n4 / 360 - 81 * n5 / 512 + 96199 * n6 / 604800;
        _beta[2] = n2 / 48 + n3 / 15 - 437 * n4 / 1440 + 46 * n5 / 105 - 1118711 * n6 / 3870720;
        _beta[3] = 17 * n3 / 480 - 37 * n4 / 840 - 209 * n5 / 4480 + 5569 * n6 / 90720;
        _beta[4] = 4397 * n4 / 161280 - 11 * n5 / 504 - 830251 * n6 / 7257600;
        _beta[5] = 4583 * n5 / 161280 - 108847 * n6 / 3991680;
        _beta[6] = 20648693 * n6 / 638668800;

        // Northing of the latitude of origin on the central meridian (k0 · rectifying arc).
        _northingOffset = falseNorthing - RawNorthingOnMeridian(latitudeOfOrigin.ToRadians());
    }

    private double RawNorthingOnMeridian(double phi)
    {
        double xi = Math.Atan(ConformalTau(Math.Tan(phi)));
        double s = xi;
        for (int j = 1; j <= 6; j++) s += _alpha[j] * Math.Sin(2 * j * xi);
        return _k0A * s;
    }

    private double ConformalTau(double tau)
    {
        double tau1 = Math.Sqrt(1 + tau * tau);
        double sig = Math.Sinh(_e * Math.Atanh(_e * tau / tau1));
        return tau * Math.Sqrt(1 + sig * sig) - sig * tau1;
    }

    /// <summary>Projects geographic coordinates (on this projection's ellipsoid) to easting/northing.</summary>
    /// <param name="longitude">Longitude in degrees.</param>
    /// <param name="latitude">Latitude in degrees, within [-90, 90].</param>
    /// <returns>(Easting, Northing) in metres.</returns>
    public (double Easting, double Northing) Forward(double longitude, double latitude)
    {
        if (!(Math.Abs(latitude) <= 90)) throw new ArgumentException("Latitude must be within [-90, 90] degrees.", nameof(latitude));
        double lam = NormalizeLon(longitude.ToRadians() - _lon0);
        double xip, etap;
        if (Math.Abs(latitude) == 90)
        {
            xip = Math.Sign(latitude) * Math.PI / 2;
            etap = 0;
        }
        else
        {
            double taup = ConformalTau(Math.Tan(latitude.ToRadians()));
            double cosLam = Math.Cos(lam), sinLam = Math.Sin(lam);
            xip = Math.Atan2(taup, cosLam);
            etap = Math.Asinh(sinLam / Math.Sqrt(taup * taup + cosLam * cosLam));
        }
        double xi = xip, eta = etap;
        for (int j = 1; j <= 6; j++)
        {
            double a = 2 * j * xip, b = 2 * j * etap;
            xi += _alpha[j] * Math.Sin(a) * Math.Cosh(b);
            eta += _alpha[j] * Math.Cos(a) * Math.Sinh(b);
        }
        return (FalseEasting + _k0A * eta, _northingOffset + _k0A * xi);
    }

    /// <summary>Inverse projection: easting/northing (m) to geographic coordinates.</summary>
    /// <returns>(Longitude, Latitude) in degrees.</returns>
    public (double Longitude, double Latitude) Inverse(double easting, double northing)
    {
        double eta = (easting - FalseEasting) / _k0A;
        double xi = (northing - _northingOffset) / _k0A;
        double xip = xi, etap = eta;
        for (int j = 1; j <= 6; j++)
        {
            double a = 2 * j * xi, b = 2 * j * eta;
            xip -= _beta[j] * Math.Sin(a) * Math.Cosh(b);
            etap -= _beta[j] * Math.Cos(a) * Math.Sinh(b);
        }
        double sinhEtap = Math.Sinh(etap), cosXip = Math.Cos(xip);
        double taup = Math.Sin(xip) / Math.Sqrt(sinhEtap * sinhEtap + cosXip * cosXip);
        double lam = Math.Atan2(sinhEtap, cosXip);

        // Newton iteration for tau = tan(phi) from tau' (Karney 2011, eqs. 19–21).
        double tau = taup;
        for (int i = 0; i < 10; i++)
        {
            double taupi = ConformalTau(tau);
            double dtau = (taup - taupi) * (1 + (1 - _e2) * tau * tau)
                          / ((1 - _e2) * Math.Sqrt(1 + tau * tau) * Math.Sqrt(1 + taupi * taupi));
            tau += dtau;
            if (Math.Abs(dtau) < 1e-15 * Math.Max(1, Math.Abs(tau))) break;
        }
        double lat = Math.Atan(tau).ToDegrees();
        double lon = NormalizeLonDeg((lam + _lon0).ToDegrees());
        return (lon, lat);
    }

    /// <summary>
    /// Point scale factor k (dimensionless) at a geographic position, from the ratio of projected to
    /// ellipsoidal length of a short east–west step.
    /// </summary>
    public double PointScaleFactor(double longitude, double latitude)
    {
        double phi = latitude.ToRadians();
        double sin = Math.Sin(phi);
        double nu = Ellipsoid.SemiMajorAxis / Math.Sqrt(1 - _e2 * sin * sin);
        double stepM = 1.0;
        double dLonDeg = (stepM / (nu * Math.Cos(phi))).ToDegrees();
        var (e1, n1) = Forward(longitude - dLonDeg / 2, latitude);
        var (e2, n2) = Forward(longitude + dLonDeg / 2, latitude);
        return Math.Sqrt((e2 - e1) * (e2 - e1) + (n2 - n1) * (n2 - n1)) / stepM;
    }

    private static double NormalizeLon(double rad)
    {
        rad %= 2 * Math.PI;
        if (rad > Math.PI) rad -= 2 * Math.PI;
        else if (rad < -Math.PI) rad += 2 * Math.PI;
        return rad;
    }

    internal static double NormalizeLonDeg(double deg)
    {
        deg %= 360;
        if (deg > 180) deg -= 360;
        else if (deg <= -180) deg += 360;
        return deg;
    }
}
