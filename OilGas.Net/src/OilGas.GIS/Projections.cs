namespace OilGas.GIS;

/// <summary>UTM coordinate: zone (1–60), hemisphere, easting and northing in metres.</summary>
public readonly record struct UtmCoordinate(int Zone, bool IsNorthernHemisphere, double EastingM, double NorthingM)
{
    /// <summary>EPSG code for WGS 84 / UTM (326zz north, 327zz south).</summary>
    public int EpsgCode => (IsNorthernHemisphere ? 32600 : 32700) + Zone;

    /// <summary>Zone label, e.g. "50S" (hemisphere letter N/S).</summary>
    public string ZoneLabel => $"{Zone}{(IsNorthernHemisphere ? 'N' : 'S')}";

    /// <summary>Formatted string.</summary>
    public override string ToString() => FormattableString.Invariant($"{ZoneLabel} {EastingM:0.00}E {NorthingM:0.00}N");
}

/// <summary>
/// Universal Transverse Mercator projection (Snyder 1987, USGS PP 1395, eqs. 8-9 … 8-25), k0 = 0.9996, false easting 500 km,
/// false northing 10 000 km in the southern hemisphere. Indonesia spans zones 46–54 in both hemispheres.
/// </summary>
public static class Utm
{
    private const double K0 = 0.9996;

    /// <summary>Indonesian UTM zones (46–54).</summary>
    public static IReadOnlyList<int> IndonesianZones { get; } = [46, 47, 48, 49, 50, 51, 52, 53, 54];

    /// <summary>Standard UTM zone for a longitude (with the Norway/Svalbard exceptions).</summary>
    public static int ZoneFor(double lat, double lon)
    {
        int zone = (int)Math.Floor((Geodesy.NormalizeLon(lon) + 180) / 6) + 1;
        if (zone > 60) zone = 60;
        if (lat >= 56 && lat < 64 && lon >= 3 && lon < 12) zone = 32;
        if (lat >= 72 && lat < 84)
        {
            if (lon >= 0 && lon < 9) zone = 31;
            else if (lon >= 9 && lon < 21) zone = 33;
            else if (lon >= 21 && lon < 33) zone = 35;
            else if (lon >= 33 && lon < 42) zone = 37;
        }
        return zone;
    }

    /// <summary>Central meridian of a zone, deg.</summary>
    public static double CentralMeridian(int zone) => (zone - 1) * 6 - 180 + 3;

    /// <summary>Forward projection geographic → UTM (optionally forcing a zone / hemisphere).</summary>
    public static UtmCoordinate FromGeo(GeoPoint p, int? forceZone = null, bool? forceNorth = null, Ellipsoid? ellipsoid = null)
    {
        var el = ellipsoid ?? Ellipsoid.Wgs84;
        int zone = forceZone ?? ZoneFor(p.Lat, p.Lon);
        bool north = forceNorth ?? p.Lat >= 0;
        double a = el.SemiMajorAxisM, e2 = el.E2, ep2 = e2 / (1 - e2);
        double phi = p.Lat * Geodesy.D2R;
        double dl = Geodesy.NormalizeLon(p.Lon - CentralMeridian(zone)) * Geodesy.D2R;
        double sin = Math.Sin(phi), cos = Math.Cos(phi), tan = Math.Tan(phi);
        double N = a / Math.Sqrt(1 - e2 * sin * sin);
        double T = tan * tan, C = ep2 * cos * cos, A = dl * cos;
        double M = MeridianArc(phi, a, e2);
        double x = K0 * N * (A + (1 - T + C) * Math.Pow(A, 3) / 6 + (5 - 18 * T + T * T + 72 * C - 58 * ep2) * Math.Pow(A, 5) / 120) + 500000.0;
        double y = K0 * (M + N * tan * (A * A / 2 + (5 - T + 9 * C + 4 * C * C) * Math.Pow(A, 4) / 24 +
                                        (61 - 58 * T + T * T + 600 * C - 330 * ep2) * Math.Pow(A, 6) / 720));
        if (!north) y += 10000000.0;
        return new UtmCoordinate(zone, north, x, y);
    }

    /// <summary>Inverse projection UTM → geographic.</summary>
    public static GeoPoint ToGeo(UtmCoordinate u, Ellipsoid? ellipsoid = null)
    {
        var el = ellipsoid ?? Ellipsoid.Wgs84;
        double a = el.SemiMajorAxisM, e2 = el.E2, ep2 = e2 / (1 - e2);
        double x = u.EastingM - 500000.0, y = u.IsNorthernHemisphere ? u.NorthingM : u.NorthingM - 10000000.0;
        double M = y / K0;
        double mu = M / (a * (1 - e2 / 4 - 3 * e2 * e2 / 64 - 5 * e2 * e2 * e2 / 256));
        double e1 = (1 - Math.Sqrt(1 - e2)) / (1 + Math.Sqrt(1 - e2));
        double phi1 = mu + (3 * e1 / 2 - 27 * Math.Pow(e1, 3) / 32) * Math.Sin(2 * mu)
                         + (21 * e1 * e1 / 16 - 55 * Math.Pow(e1, 4) / 32) * Math.Sin(4 * mu)
                         + (151 * Math.Pow(e1, 3) / 96) * Math.Sin(6 * mu)
                         + (1097 * Math.Pow(e1, 4) / 512) * Math.Sin(8 * mu);
        double sin1 = Math.Sin(phi1), cos1 = Math.Cos(phi1), tan1 = Math.Tan(phi1);
        double C1 = ep2 * cos1 * cos1, T1 = tan1 * tan1;
        double N1 = a / Math.Sqrt(1 - e2 * sin1 * sin1);
        double R1 = a * (1 - e2) / Math.Pow(1 - e2 * sin1 * sin1, 1.5);
        double D = x / (N1 * K0);
        double lat = phi1 - N1 * tan1 / R1 * (D * D / 2 - (5 + 3 * T1 + 10 * C1 - 4 * C1 * C1 - 9 * ep2) * Math.Pow(D, 4) / 24
                     + (61 + 90 * T1 + 298 * C1 + 45 * T1 * T1 - 252 * ep2 - 3 * C1 * C1) * Math.Pow(D, 6) / 720);
        double lon = (D - (1 + 2 * T1 + C1) * Math.Pow(D, 3) / 6 + (5 - 2 * C1 + 28 * T1 - 3 * C1 * C1 + 8 * ep2 + 24 * T1 * T1) * Math.Pow(D, 5) / 120) / cos1;
        return new GeoPoint(lat * Geodesy.R2D, Geodesy.NormalizeLon(CentralMeridian(u.Zone) + lon * Geodesy.R2D));
    }

    /// <summary>Point scale factor k at a geographic position in its zone.</summary>
    public static double ScaleFactor(GeoPoint p, int? zone = null)
    {
        int z = zone ?? ZoneFor(p.Lat, p.Lon);
        double dl = Geodesy.NormalizeLon(p.Lon - CentralMeridian(z)) * Geodesy.D2R;
        double B = Math.Cos(p.Lat * Geodesy.D2R) * Math.Sin(dl);
        return K0 / Math.Sqrt(1 - B * B);
    }

    internal static double MeridianArc(double phi, double a, double e2)
    {
        double e4 = e2 * e2, e6 = e4 * e2;
        return a * ((1 - e2 / 4 - 3 * e4 / 64 - 5 * e6 / 256) * phi
                    - (3 * e2 / 8 + 3 * e4 / 32 + 45 * e6 / 1024) * Math.Sin(2 * phi)
                    + (15 * e4 / 256 + 45 * e6 / 1024) * Math.Sin(4 * phi)
                    - (35 * e6 / 3072) * Math.Sin(6 * phi));
    }
}

/// <summary>Earth-centred, Earth-fixed Cartesian coordinates, m.</summary>
public readonly record struct Ecef(double X, double Y, double Z);

/// <summary>
/// 7-parameter Helmert (Bursa-Wolf) datum transformation, position-vector convention (EPSG 9606):
/// X' = T + (1 + s)·R·X with small-angle rotation matrix; rotations in arc-seconds, scale in ppm.
/// </summary>
public sealed record HelmertTransform(string Name, Ellipsoid Source, Ellipsoid Target, double TxM, double TyM, double TzM,
    double RxArcSec = 0, double RyArcSec = 0, double RzArcSec = 0, double ScalePpm = 0)
{
    private const double AsecToRad = Math.PI / (180 * 3600);

    /// <summary>Batavia (Bessel 1841) → WGS 84, EPSG:1123 (3-parameter).</summary>
    public static HelmertTransform BataviaToWgs84 { get; } = new("Batavia to WGS 84", Ellipsoid.Bessel1841, Ellipsoid.Wgs84, -377, 681, -50);
    /// <summary>ID74 (Indonesian 1974) → WGS 84, EPSG:1248 (3-parameter).</summary>
    public static HelmertTransform Id74ToWgs84 { get; } = new("ID74 to WGS 84", Ellipsoid.Indonesian1974, Ellipsoid.Wgs84, -24, -15, 5);
    /// <summary>DGN95 → WGS 84 (identity; DGN95 is ITRF-aligned on GRS80/WGS84).</summary>
    public static HelmertTransform Dgn95ToWgs84 { get; } = new("DGN95 to WGS 84", Ellipsoid.Wgs84, Ellipsoid.Wgs84, 0, 0, 0);
    /// <summary>ED50 → WGS 84, EPSG:1133 (3-parameter, mean).</summary>
    public static HelmertTransform Ed50ToWgs84 { get; } = new("ED50 to WGS 84", Ellipsoid.International1924, Ellipsoid.Wgs84, -87, -98, -121);

    /// <summary>All presets.</summary>
    public static IReadOnlyList<HelmertTransform> Presets { get; } = [BataviaToWgs84, Id74ToWgs84, Dgn95ToWgs84, Ed50ToWgs84];

    /// <summary>Inverse transform (Target → Source), first-order exact for small rotations.</summary>
    public HelmertTransform Inverse() => new(Name + " (inverse)", Target, Source, -TxM, -TyM, -TzM, -RxArcSec, -RyArcSec, -RzArcSec, -ScalePpm);

    /// <summary>Apply to ECEF coordinates.</summary>
    public Ecef Apply(Ecef p)
    {
        double rx = RxArcSec * AsecToRad, ry = RyArcSec * AsecToRad, rz = RzArcSec * AsecToRad, s = 1 + ScalePpm * 1e-6;
        return new Ecef(TxM + s * (p.X - rz * p.Y + ry * p.Z),
                        TyM + s * (rz * p.X + p.Y - rx * p.Z),
                        TzM + s * (-ry * p.X + rx * p.Y + p.Z));
    }

    /// <summary>Transform a geographic position (with ellipsoidal height, m) from the source to the target datum.</summary>
    public (GeoPoint Point, double HeightM) Transform(GeoPoint p, double heightM = 0)
    {
        var ecef = Datum.ToEcef(p, heightM, Source);
        return Datum.FromEcef(Apply(ecef), Target);
    }
}

/// <summary>Geodetic ↔ ECEF conversions.</summary>
public static class Datum
{
    /// <summary>Geodetic → ECEF.</summary>
    public static Ecef ToEcef(GeoPoint p, double heightM, Ellipsoid e)
    {
        double phi = p.Lat * Geodesy.D2R, lam = p.Lon * Geodesy.D2R;
        double N = e.SemiMajorAxisM / Math.Sqrt(1 - e.E2 * Math.Sin(phi) * Math.Sin(phi));
        return new Ecef((N + heightM) * Math.Cos(phi) * Math.Cos(lam), (N + heightM) * Math.Cos(phi) * Math.Sin(lam), (N * (1 - e.E2) + heightM) * Math.Sin(phi));
    }

    /// <summary>ECEF → geodetic (iterative, converges to sub-mm in a few iterations).</summary>
    public static (GeoPoint Point, double HeightM) FromEcef(Ecef c, Ellipsoid e)
    {
        double a = e.SemiMajorAxisM, e2 = e.E2;
        double p = Math.Sqrt(c.X * c.X + c.Y * c.Y);
        double lon = Math.Atan2(c.Y, c.X);
        double lat = Math.Atan2(c.Z, p * (1 - e2)), h = 0;
        for (int i = 0; i < 10; i++)
        {
            double N = a / Math.Sqrt(1 - e2 * Math.Sin(lat) * Math.Sin(lat));
            h = p / Math.Cos(lat) - N;
            double nl = Math.Atan2(c.Z, p * (1 - e2 * N / (N + h)));
            if (Math.Abs(nl - lat) < 1e-13) { lat = nl; break; }
            lat = nl;
        }
        return (new GeoPoint(lat * Geodesy.R2D, lon * Geodesy.R2D), h);
    }
}
