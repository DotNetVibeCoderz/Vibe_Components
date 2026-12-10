namespace OilGas.GIS;

/// <summary>A geographic position (decimal degrees, WGS84 unless stated otherwise).</summary>
public readonly record struct GeoPoint(double Lat, double Lon)
{
    /// <summary>Format as "lat, lon" with 6 decimals.</summary>
    public override string ToString() => FormattableString.Invariant($"{Lat:0.000000}, {Lon:0.000000}");

    /// <summary>Degrees-minutes-seconds formatting, e.g. 0°57'00.0"S 117°46'48.0"E.</summary>
    public string ToDms()
    {
        static string F(double v, char pos, char neg)
        {
            double a = Math.Abs(v);
            int d = (int)a; double mf = (a - d) * 60; int m = (int)mf; double s = (mf - m) * 60;
            if (s >= 59.95) { s = 0; m++; }
            if (m == 60) { m = 0; d++; }
            return FormattableString.Invariant($"{d}°{m:00}'{s:00.0}\"{(v >= 0 ? pos : neg)}");
        }
        return F(Lat, 'N', 'S') + " " + F(Lon, 'E', 'W');
    }
}

/// <summary>Reference ellipsoid (semi-major axis a in metres and inverse flattening).</summary>
public sealed record Ellipsoid(string Name, double SemiMajorAxisM, double InverseFlattening)
{
    /// <summary>Flattening f.</summary>
    public double Flattening => 1 / InverseFlattening;
    /// <summary>Semi-minor axis b.</summary>
    public double SemiMinorAxisM => SemiMajorAxisM * (1 - Flattening);
    /// <summary>First eccentricity squared e².</summary>
    public double E2 => Flattening * (2 - Flattening);

    /// <summary>WGS 84.</summary>
    public static Ellipsoid Wgs84 { get; } = new("WGS 84", 6378137.0, 298.257223563);
    /// <summary>GRS 1980.</summary>
    public static Ellipsoid Grs80 { get; } = new("GRS 1980", 6378137.0, 298.257222101);
    /// <summary>Bessel 1841 (Batavia datum).</summary>
    public static Ellipsoid Bessel1841 { get; } = new("Bessel 1841", 6377397.155, 299.1528128);
    /// <summary>Indonesian 1974 (ID74 datum).</summary>
    public static Ellipsoid Indonesian1974 { get; } = new("Indonesian 1974", 6378160.0, 298.247);
    /// <summary>International 1924 (ED50).</summary>
    public static Ellipsoid International1924 { get; } = new("International 1924", 6378388.0, 297.0);
}

/// <summary>Result of a geodesic inverse computation.</summary>
public readonly record struct GeodesicInverse(double DistanceM, double InitialBearingDeg, double FinalBearingDeg, bool Converged);

/// <summary>
/// Geodesy on the sphere and ellipsoid: Haversine great-circle distance, Vincenty (1975) inverse and direct formulae,
/// bearings, destination point and midpoint.
/// </summary>
public static class Geodesy
{
    /// <summary>Mean Earth radius (IUGG), m.</summary>
    public const double EarthRadiusM = 6371008.8;
    internal const double D2R = Math.PI / 180, R2D = 180 / Math.PI;

    /// <summary>Haversine great-circle distance, m.</summary>
    public static double Haversine(GeoPoint a, GeoPoint b, double radiusM = EarthRadiusM)
    {
        double dLat = (b.Lat - a.Lat) * D2R, dLon = (b.Lon - a.Lon) * D2R;
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(a.Lat * D2R) * Math.Cos(b.Lat * D2R) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * radiusM * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>Initial great-circle bearing from a to b, degrees [0, 360).</summary>
    public static double Bearing(GeoPoint a, GeoPoint b)
    {
        double p1 = a.Lat * D2R, p2 = b.Lat * D2R, dl = (b.Lon - a.Lon) * D2R;
        double y = Math.Sin(dl) * Math.Cos(p2), x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
        return (Math.Atan2(y, x) * R2D + 360) % 360;
    }

    /// <summary>Destination on the sphere given start, bearing (deg) and distance (m).</summary>
    public static GeoPoint Destination(GeoPoint start, double bearingDeg, double distanceM, double radiusM = EarthRadiusM)
    {
        double d = distanceM / radiusM, th = bearingDeg * D2R, p1 = start.Lat * D2R, l1 = start.Lon * D2R;
        double p2 = Math.Asin(Math.Sin(p1) * Math.Cos(d) + Math.Cos(p1) * Math.Sin(d) * Math.Cos(th));
        double l2 = l1 + Math.Atan2(Math.Sin(th) * Math.Sin(d) * Math.Cos(p1), Math.Cos(d) - Math.Sin(p1) * Math.Sin(p2));
        return new GeoPoint(p2 * R2D, NormalizeLon(l2 * R2D));
    }

    /// <summary>Great-circle midpoint.</summary>
    public static GeoPoint Midpoint(GeoPoint a, GeoPoint b) => Intermediate(a, b, 0.5);

    /// <summary>Point at fraction f along the great circle from a to b.</summary>
    public static GeoPoint Intermediate(GeoPoint a, GeoPoint b, double f)
    {
        double p1 = a.Lat * D2R, l1 = a.Lon * D2R, p2 = b.Lat * D2R, l2 = b.Lon * D2R;
        double d = Haversine(a, b, 1);
        if (d < 1e-12) return a;
        double A = Math.Sin((1 - f) * d) / Math.Sin(d), B = Math.Sin(f * d) / Math.Sin(d);
        double x = A * Math.Cos(p1) * Math.Cos(l1) + B * Math.Cos(p2) * Math.Cos(l2);
        double y = A * Math.Cos(p1) * Math.Sin(l1) + B * Math.Cos(p2) * Math.Sin(l2);
        double z = A * Math.Sin(p1) + B * Math.Sin(p2);
        return new GeoPoint(Math.Atan2(z, Math.Sqrt(x * x + y * y)) * R2D, Math.Atan2(y, x) * R2D);
    }

    /// <summary>Normalize longitude to [−180, 180).</summary>
    public static double NormalizeLon(double lon) => ((lon + 540) % 360) - 180;

    /// <summary>Vincenty inverse: ellipsoidal distance and azimuths (accurate to ~0.5 mm). Falls back to Haversine if not converged (near-antipodal).</summary>
    public static GeodesicInverse VincentyInverse(GeoPoint p1, GeoPoint p2, Ellipsoid? ellipsoid = null)
    {
        var e = ellipsoid ?? Ellipsoid.Wgs84;
        double a = e.SemiMajorAxisM, f = e.Flattening, b = e.SemiMinorAxisM;
        double L = (p2.Lon - p1.Lon) * D2R;
        double U1 = Math.Atan((1 - f) * Math.Tan(p1.Lat * D2R)), U2 = Math.Atan((1 - f) * Math.Tan(p2.Lat * D2R));
        double sinU1 = Math.Sin(U1), cosU1 = Math.Cos(U1), sinU2 = Math.Sin(U2), cosU2 = Math.Cos(U2);
        double lambda = L, lambdaP, sinSigma, cosSigma, sigma, cosSqAlpha, cos2SigmaM, sinLambda, cosLambda;
        int iter = 0;
        do
        {
            sinLambda = Math.Sin(lambda); cosLambda = Math.Cos(lambda);
            sinSigma = Math.Sqrt((cosU2 * sinLambda) * (cosU2 * sinLambda) + (cosU1 * sinU2 - sinU1 * cosU2 * cosLambda) * (cosU1 * sinU2 - sinU1 * cosU2 * cosLambda));
            if (sinSigma == 0) return new GeodesicInverse(0, 0, 0, true);
            cosSigma = sinU1 * sinU2 + cosU1 * cosU2 * cosLambda;
            sigma = Math.Atan2(sinSigma, cosSigma);
            double sinAlpha = cosU1 * cosU2 * sinLambda / sinSigma;
            cosSqAlpha = 1 - sinAlpha * sinAlpha;
            cos2SigmaM = cosSqAlpha != 0 ? cosSigma - 2 * sinU1 * sinU2 / cosSqAlpha : 0;
            double C = f / 16 * cosSqAlpha * (4 + f * (4 - 3 * cosSqAlpha));
            lambdaP = lambda;
            lambda = L + (1 - C) * f * sinAlpha * (sigma + C * sinSigma * (cos2SigmaM + C * cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM)));
        } while (Math.Abs(lambda - lambdaP) > 1e-12 && ++iter < 200);
        if (iter >= 200)
        {
            double h = Haversine(p1, p2);
            return new GeodesicInverse(h, Bearing(p1, p2), (Bearing(p2, p1) + 180) % 360, false);
        }
        double uSq = cosSqAlpha * (a * a - b * b) / (b * b);
        double A = 1 + uSq / 16384 * (4096 + uSq * (-768 + uSq * (320 - 175 * uSq)));
        double B = uSq / 1024 * (256 + uSq * (-128 + uSq * (74 - 47 * uSq)));
        double dSigma = B * sinSigma * (cos2SigmaM + B / 4 * (cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM) -
                        B / 6 * cos2SigmaM * (-3 + 4 * sinSigma * sinSigma) * (-3 + 4 * cos2SigmaM * cos2SigmaM)));
        double s = b * A * (sigma - dSigma);
        double a1 = Math.Atan2(cosU2 * sinLambda, cosU1 * sinU2 - sinU1 * cosU2 * cosLambda);
        double a2 = Math.Atan2(cosU1 * sinLambda, -sinU1 * cosU2 + cosU1 * sinU2 * cosLambda);
        return new GeodesicInverse(s, (a1 * R2D + 360) % 360, (a2 * R2D + 360) % 360, true);
    }

    /// <summary>Vincenty ellipsoidal distance, m.</summary>
    public static double VincentyDistance(GeoPoint a, GeoPoint b) => VincentyInverse(a, b).DistanceM;

    /// <summary>Vincenty direct: destination and final bearing from start, initial azimuth (deg) and distance (m) on the ellipsoid.</summary>
    public static (GeoPoint Destination, double FinalBearingDeg) VincentyDirect(GeoPoint start, double bearingDeg, double distanceM, Ellipsoid? ellipsoid = null)
    {
        var e = ellipsoid ?? Ellipsoid.Wgs84;
        double a = e.SemiMajorAxisM, f = e.Flattening, b = e.SemiMinorAxisM;
        double alpha1 = bearingDeg * D2R, sinAlpha1 = Math.Sin(alpha1), cosAlpha1 = Math.Cos(alpha1);
        double tanU1 = (1 - f) * Math.Tan(start.Lat * D2R), cosU1 = 1 / Math.Sqrt(1 + tanU1 * tanU1), sinU1 = tanU1 * cosU1;
        double sigma1 = Math.Atan2(tanU1, cosAlpha1);
        double sinAlpha = cosU1 * sinAlpha1, cosSqAlpha = 1 - sinAlpha * sinAlpha;
        double uSq = cosSqAlpha * (a * a - b * b) / (b * b);
        double A = 1 + uSq / 16384 * (4096 + uSq * (-768 + uSq * (320 - 175 * uSq)));
        double B = uSq / 1024 * (256 + uSq * (-128 + uSq * (74 - 47 * uSq)));
        double sigma = distanceM / (b * A), sigmaP, cos2SigmaM, sinSigma, cosSigma;
        int iter = 0;
        do
        {
            cos2SigmaM = Math.Cos(2 * sigma1 + sigma);
            sinSigma = Math.Sin(sigma); cosSigma = Math.Cos(sigma);
            double dSigma = B * sinSigma * (cos2SigmaM + B / 4 * (cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM) -
                            B / 6 * cos2SigmaM * (-3 + 4 * sinSigma * sinSigma) * (-3 + 4 * cos2SigmaM * cos2SigmaM)));
            sigmaP = sigma;
            sigma = distanceM / (b * A) + dSigma;
        } while (Math.Abs(sigma - sigmaP) > 1e-12 && ++iter < 200);
        sinSigma = Math.Sin(sigma); cosSigma = Math.Cos(sigma); cos2SigmaM = Math.Cos(2 * sigma1 + sigma);
        double tmp = sinU1 * sinSigma - cosU1 * cosSigma * cosAlpha1;
        double lat2 = Math.Atan2(sinU1 * cosSigma + cosU1 * sinSigma * cosAlpha1, (1 - f) * Math.Sqrt(sinAlpha * sinAlpha + tmp * tmp));
        double lambda = Math.Atan2(sinSigma * sinAlpha1, cosU1 * cosSigma - sinU1 * sinSigma * cosAlpha1);
        double C = f / 16 * cosSqAlpha * (4 + f * (4 - 3 * cosSqAlpha));
        double L = lambda - (1 - C) * f * sinAlpha * (sigma + C * sinSigma * (cos2SigmaM + C * cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM)));
        double lon2 = start.Lon * D2R + L;
        double rev = Math.Atan2(sinAlpha, -tmp);
        return (new GeoPoint(lat2 * R2D, NormalizeLon(lon2 * R2D)), (rev * R2D + 360) % 360);
    }
}
