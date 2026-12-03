using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Crs;

namespace CivilEngineering.GIS.Geodesy;

/// <summary>Result of an inverse geodesic problem.</summary>
/// <param name="Distance">Ellipsoidal distance in metres.</param>
/// <param name="InitialAzimuth">Forward azimuth at the first point, degrees clockwise from north [0, 360).</param>
/// <param name="FinalAzimuth">Forward azimuth at the second point, degrees [0, 360).</param>
/// <param name="Iterations">Iterations used by the λ loop.</param>
/// <param name="Converged">False for nearly antipodal points where Vincenty fails to converge; the distance then comes from a spherical fallback.</param>
public sealed record GeodesicInverseResult(double Distance, double InitialAzimuth, double FinalAzimuth, int Iterations, bool Converged);

/// <summary>Result of a direct geodesic problem.</summary>
/// <param name="Longitude">Destination longitude, degrees.</param>
/// <param name="Latitude">Destination latitude, degrees.</param>
/// <param name="FinalAzimuth">Forward azimuth at the destination, degrees [0, 360).</param>
public sealed record GeodesicDirectResult(double Longitude, double Latitude, double FinalAzimuth);

/// <summary>
/// Distances, azimuths and areas on the WGS 84 ellipsoid (or a sphere). All angles in degrees,
/// distances in metres, areas in square metres; positions are (longitude, latitude).
/// </summary>
public static class Geodesic
{
    /// <summary>
    /// Great-circle distance by the haversine formula (Sinnott 1984) on a sphere of radius
    /// <paramref name="radius"/> (default: WGS 84 mean radius R₁ = 6 371 008.8 m). Error versus the
    /// ellipsoid is up to ~0.5 %.
    /// </summary>
    public static double Haversine(double lon1, double lat1, double lon2, double lat2, double? radius = null)
    {
        double r = radius ?? Ellipsoid.Wgs84.MeanRadius;
        double p1 = lat1.ToRadians(), p2 = lat2.ToRadians();
        double dp = p2 - p1, dl = (lon2 - lon1).ToRadians();
        double h = Math.Sin(dp / 2) * Math.Sin(dp / 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
        return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>Haversine distance between two (lon, lat) points in degrees, metres.</summary>
    public static double Haversine(Vec2 a, Vec2 b) => Haversine(a.X, a.Y, b.X, b.Y);

    /// <summary>Initial great-circle bearing from point 1 to point 2, degrees clockwise from north [0, 360).</summary>
    public static double InitialBearing(double lon1, double lat1, double lon2, double lat2)
    {
        double p1 = lat1.ToRadians(), p2 = lat2.ToRadians(), dl = (lon2 - lon1).ToRadians();
        double y = Math.Sin(dl) * Math.Cos(p2);
        double x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
        return Normalize360(Math.Atan2(y, x).ToDegrees());
    }

    /// <summary>
    /// Vincenty's inverse formula (Vincenty 1975, Survey Review 23(176):88–93) for the ellipsoidal
    /// distance and azimuths between two points. Accuracy ~0.5 mm. Iterates to |Δλ| &lt; 1e-12.
    /// </summary>
    public static GeodesicInverseResult VincentyInverse(double lon1, double lat1, double lon2, double lat2, Ellipsoid? ellipsoid = null)
    {
        var ell = ellipsoid ?? Ellipsoid.Wgs84;
        double a = ell.SemiMajorAxis, f = ell.Flattening, b = ell.SemiMinorAxis;
        double L = (lon2 - lon1).ToRadians();
        double u1 = Math.Atan((1 - f) * Math.Tan(lat1.ToRadians()));
        double u2 = Math.Atan((1 - f) * Math.Tan(lat2.ToRadians()));
        double sinU1 = Math.Sin(u1), cosU1 = Math.Cos(u1), sinU2 = Math.Sin(u2), cosU2 = Math.Cos(u2);

        double lambda = L, lambdaPrev;
        double sinSigma = 0, cosSigma = 0, sigma = 0, cos2Alpha = 0, cos2SigmaM = 0, sinLambda = 0, cosLambda = 0;
        int iter = 0;
        bool converged = false;
        do
        {
            sinLambda = Math.Sin(lambda);
            cosLambda = Math.Cos(lambda);
            double t1 = cosU2 * sinLambda, t2 = cosU1 * sinU2 - sinU1 * cosU2 * cosLambda;
            sinSigma = Math.Sqrt(t1 * t1 + t2 * t2);
            if (sinSigma == 0) return new GeodesicInverseResult(0, 0, 0, iter, true); // coincident points
            cosSigma = sinU1 * sinU2 + cosU1 * cosU2 * cosLambda;
            sigma = Math.Atan2(sinSigma, cosSigma);
            double sinAlpha = cosU1 * cosU2 * sinLambda / sinSigma;
            cos2Alpha = 1 - sinAlpha * sinAlpha;
            cos2SigmaM = cos2Alpha != 0 ? cosSigma - 2 * sinU1 * sinU2 / cos2Alpha : 0; // equatorial line
            double c = f / 16 * cos2Alpha * (4 + f * (4 - 3 * cos2Alpha));
            lambdaPrev = lambda;
            lambda = L + (1 - c) * f * sinAlpha *
                     (sigma + c * sinSigma * (cos2SigmaM + c * cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM)));
            iter++;
            if (Math.Abs(lambda - lambdaPrev) < 1e-12) { converged = true; break; }
        } while (iter < 200);

        if (!converged)
        {
            double d = Haversine(lon1, lat1, lon2, lat2);
            return new GeodesicInverseResult(d, InitialBearing(lon1, lat1, lon2, lat2),
                Normalize360(InitialBearing(lon2, lat2, lon1, lat1) + 180), iter, false);
        }

        double uSq = cos2Alpha * (a * a - b * b) / (b * b);
        double A = 1 + uSq / 16384 * (4096 + uSq * (-768 + uSq * (320 - 175 * uSq)));
        double B = uSq / 1024 * (256 + uSq * (-128 + uSq * (74 - 47 * uSq)));
        double deltaSigma = B * sinSigma * (cos2SigmaM + B / 4 * (cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM)
                            - B / 6 * cos2SigmaM * (-3 + 4 * sinSigma * sinSigma) * (-3 + 4 * cos2SigmaM * cos2SigmaM)));
        double s = b * A * (sigma - deltaSigma);
        double az1 = Math.Atan2(cosU2 * sinLambda, cosU1 * sinU2 - sinU1 * cosU2 * cosLambda);
        double az2 = Math.Atan2(cosU1 * sinLambda, -sinU1 * cosU2 + cosU1 * sinU2 * cosLambda);
        return new GeodesicInverseResult(s, Normalize360(az1.ToDegrees()), Normalize360(az2.ToDegrees()), iter, true);
    }

    /// <summary>
    /// Vincenty's direct formula: destination reached by travelling <paramref name="distance"/> metres
    /// from (lon1, lat1) along the geodesic with initial azimuth <paramref name="azimuth"/> degrees.
    /// </summary>
    public static GeodesicDirectResult VincentyDirect(double lon1, double lat1, double azimuth, double distance, Ellipsoid? ellipsoid = null)
    {
        var ell = ellipsoid ?? Ellipsoid.Wgs84;
        double a = ell.SemiMajorAxis, f = ell.Flattening, b = ell.SemiMinorAxis;
        double alpha1 = azimuth.ToRadians();
        double sinAlpha1 = Math.Sin(alpha1), cosAlpha1 = Math.Cos(alpha1);
        double tanU1 = (1 - f) * Math.Tan(lat1.ToRadians());
        double cosU1 = 1 / Math.Sqrt(1 + tanU1 * tanU1), sinU1 = tanU1 * cosU1;
        double sigma1 = Math.Atan2(tanU1, cosAlpha1);
        double sinAlpha = cosU1 * sinAlpha1;
        double cos2Alpha = 1 - sinAlpha * sinAlpha;
        double uSq = cos2Alpha * (a * a - b * b) / (b * b);
        double A = 1 + uSq / 16384 * (4096 + uSq * (-768 + uSq * (320 - 175 * uSq)));
        double B = uSq / 1024 * (256 + uSq * (-128 + uSq * (74 - 47 * uSq)));

        double sigma = distance / (b * A), sigmaPrev;
        double cos2SigmaM, sinSigma, cosSigma;
        int iter = 0;
        do
        {
            cos2SigmaM = Math.Cos(2 * sigma1 + sigma);
            sinSigma = Math.Sin(sigma);
            cosSigma = Math.Cos(sigma);
            double deltaSigma = B * sinSigma * (cos2SigmaM + B / 4 * (cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM)
                                - B / 6 * cos2SigmaM * (-3 + 4 * sinSigma * sinSigma) * (-3 + 4 * cos2SigmaM * cos2SigmaM)));
            sigmaPrev = sigma;
            sigma = distance / (b * A) + deltaSigma;
        } while (Math.Abs(sigma - sigmaPrev) > 1e-12 && ++iter < 200);

        cos2SigmaM = Math.Cos(2 * sigma1 + sigma);
        sinSigma = Math.Sin(sigma);
        cosSigma = Math.Cos(sigma);
        double x = sinU1 * sinSigma - cosU1 * cosSigma * cosAlpha1;
        double lat2 = Math.Atan2(sinU1 * cosSigma + cosU1 * sinSigma * cosAlpha1, (1 - f) * Math.Sqrt(sinAlpha * sinAlpha + x * x));
        double lambda = Math.Atan2(sinSigma * sinAlpha1, cosU1 * cosSigma - sinU1 * sinSigma * cosAlpha1);
        double c = f / 16 * cos2Alpha * (4 + f * (4 - 3 * cos2Alpha));
        double L = lambda - (1 - c) * f * sinAlpha *
                   (sigma + c * sinSigma * (cos2SigmaM + c * cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM)));
        double lon2 = TransverseMercator.NormalizeLonDeg(lon1 + L.ToDegrees());
        double alpha2 = Math.Atan2(sinAlpha, -x);
        return new GeodesicDirectResult(lon2, lat2.ToDegrees(), Normalize360(alpha2.ToDegrees()));
    }

    /// <summary>Ellipsoidal (Vincenty) length of a polyline of (lon, lat) vertices, metres.</summary>
    public static double Length(IReadOnlyList<Vec2> lonLat, bool closed = false)
    {
        double s = 0;
        int n = lonLat.Count;
        for (int i = 1; i < n; i++) s += VincentyInverse(lonLat[i - 1].X, lonLat[i - 1].Y, lonLat[i].X, lonLat[i].Y).Distance;
        if (closed && n > 2) s += VincentyInverse(lonLat[n - 1].X, lonLat[n - 1].Y, lonLat[0].X, lonLat[0].Y).Distance;
        return s;
    }

    /// <summary>
    /// Area (m², always positive) of a polygon ring with (lon, lat) vertices on the ellipsoid. Latitudes are
    /// mapped to authalic latitudes, which is an equal-area mapping onto the sphere of radius R_q
    /// (Snyder 1987, eqs. 3-11 to 3-13), and the ring is integrated with the spherical-excess line integral
    /// (Chamberlain &amp; Duquette 2007, JPL Publ. 07-03). Edges are treated as great circles on that sphere;
    /// for polygons up to a few hundred km across the result agrees with true geodesic polygons to ~1e-5.
    /// </summary>
    public static double PolygonArea(IReadOnlyList<Vec2> lonLatRing, Ellipsoid? ellipsoid = null)
    {
        var ell = ellipsoid ?? Ellipsoid.Wgs84;
        int n = lonLatRing.Count;
        if (n > 1 && lonLatRing[0].ApproximatelyEquals(lonLatRing[n - 1], 1e-12)) n--;
        if (n < 3) return 0;
        double rq = ell.AuthalicRadius;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            Vec2 p1 = lonLatRing[i], p2 = lonLatRing[(i + 1) % n];
            double b1 = ell.AuthalicLatitude(p1.Y.ToRadians());
            double b2 = ell.AuthalicLatitude(p2.Y.ToRadians());
            double dl = TransverseMercator.NormalizeLonDeg(p2.X - p1.X).ToRadians();
            // Exact spherical-excess contribution of a great-circle edge: 2·atan(tan(Δλ/2)·(tan(β1/2)+tan(β2/2)) / (1 + tan(β1/2)·tan(β2/2))).
            double t1 = Math.Tan(b1 / 2), t2 = Math.Tan(b2 / 2);
            sum += 2 * Math.Atan2(Math.Tan(dl / 2) * (t1 + t2), 1 + t1 * t2);
        }
        double area = Math.Abs(sum) * rq * rq;
        double sphere = 4 * Math.PI * rq * rq;
        return Math.Min(area, sphere - area);
    }

    internal static double Normalize360(double deg)
    {
        deg %= 360;
        return deg < 0 ? deg + 360 : deg;
    }
}
