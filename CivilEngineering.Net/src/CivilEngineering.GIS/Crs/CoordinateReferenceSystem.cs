using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.GIS.Crs;

/// <summary>
/// A coordinate reference system identified by an EPSG code. Every CRS converts to and from WGS 84
/// geographic coordinates (longitude, latitude in degrees), which is the pivot used by
/// <see cref="CoordinateTransformer"/>. Supported codes: 4326 (WGS 84), 3857 (Web Mercator),
/// 32601–32660 / 32701–32760 (WGS 84 / UTM north / south) and 23830–23845 (DGN95 / Indonesia TM-3).
/// No datum shifts are applied: all supported systems are WGS 84–compatible at the metre level or better.
/// </summary>
public abstract class CoordinateReferenceSystem
{
    /// <summary>EPSG code, or 0 for a custom system.</summary>
    public int Epsg { get; }

    /// <summary>Human readable name (EPSG naming).</summary>
    public string Name { get; }

    /// <summary>True when coordinates are (longitude, latitude) in degrees; false when projected in metres.</summary>
    public abstract bool IsGeographic { get; }

    /// <summary>Creates the base descriptor.</summary>
    protected CoordinateReferenceSystem(int epsg, string name)
    {
        Epsg = epsg;
        Name = name;
    }

    /// <summary>Converts a coordinate in this CRS to WGS 84 (X = longitude, Y = latitude, degrees).</summary>
    public abstract Vec2 ToGeographic(Vec2 coordinate);

    /// <summary>Converts WGS 84 (X = longitude, Y = latitude, degrees) to a coordinate in this CRS.</summary>
    public abstract Vec2 FromGeographic(Vec2 lonLat);

    /// <summary>WGS 84 geographic, EPSG:4326 (axis order used here: longitude, latitude).</summary>
    public static CoordinateReferenceSystem Wgs84 { get; } = new GeographicCrs();

    /// <summary>WGS 84 / Pseudo-Mercator, EPSG:3857 (web map tiles).</summary>
    public static CoordinateReferenceSystem WebMercator { get; } = new WebMercatorCrs();

    /// <summary>WGS 84 / UTM zone, EPSG 326zz (north) or 327zz (south).</summary>
    /// <param name="zone">UTM zone number 1–60.</param>
    /// <param name="north">True for the northern hemisphere (false northing 0), false for south (10 000 000 m).</param>
    public static CoordinateReferenceSystem Utm(int zone, bool north) => new UtmCrs(zone, north);

    /// <summary>The UTM CRS whose zone contains the given WGS 84 position.</summary>
    public static CoordinateReferenceSystem UtmFor(double longitude, double latitude)
    {
        var z = UtmZone.FromLonLat(longitude, latitude);
        return new UtmCrs(z.Number, z.IsNorth);
    }

    /// <summary>
    /// DGN95 / Indonesia TM-3 zone (EPSG 23830 = zone 46.2 … 23845 = zone 54.1): 3°-wide Transverse
    /// Mercator zones used by BPN for cadastral mapping; k₀ = 0.9999, FE = 200 000 m, FN = 1 500 000 m.
    /// </summary>
    /// <param name="centralMeridian">Zone central meridian in degrees: 94.5, 97.5, …, 139.5.</param>
    public static CoordinateReferenceSystem IndonesiaTm3(double centralMeridian)
    {
        double idx = (centralMeridian - 94.5) / 3;
        if (idx < -1e-9 || idx > 15 + 1e-9 || Math.Abs(idx - Math.Round(idx)) > 1e-9)
            throw new ArgumentException("TM-3 central meridians are 94.5, 97.5, …, 139.5 degrees east.", nameof(centralMeridian));
        return new TransverseMercatorCrs(23830 + (int)Math.Round(idx), $"DGN95 / Indonesia TM-3 CM {centralMeridian:0.0}",
            new TransverseMercator(Ellipsoid.Wgs84, centralMeridian, 0.9999, 200000, 1500000));
    }

    /// <summary>Wraps a custom Transverse Mercator projection (ellipsoid coordinates treated as WGS 84, no datum shift).</summary>
    public static CoordinateReferenceSystem FromTransverseMercator(TransverseMercator projection, string name = "Custom Transverse Mercator", int epsg = 0) =>
        new TransverseMercatorCrs(epsg, name, projection);

    /// <summary>Looks up a supported EPSG code.</summary>
    /// <exception cref="ArgumentException">The code is not supported.</exception>
    public static CoordinateReferenceSystem FromEpsg(int epsg)
    {
        if (TryFromEpsg(epsg, out var crs)) return crs;
        throw new ArgumentException($"EPSG:{epsg} is not supported. Supported: 4326, 3857, 32601–32660, 32701–32760, 23830–23845.", nameof(epsg));
    }

    /// <summary>Looks up a supported EPSG code without throwing.</summary>
    public static bool TryFromEpsg(int epsg, out CoordinateReferenceSystem crs)
    {
        switch (epsg)
        {
            case 4326: crs = Wgs84; return true;
            case 3857:
            case 900913: crs = WebMercator; return true;
        }
        if (epsg is >= 32601 and <= 32660) { crs = new UtmCrs(epsg - 32600, true); return true; }
        if (epsg is >= 32701 and <= 32760) { crs = new UtmCrs(epsg - 32700, false); return true; }
        if (epsg is >= 23830 and <= 23845) { crs = IndonesiaTm3(94.5 + 3 * (epsg - 23830)); return true; }
        crs = null!;
        return false;
    }

    /// <inheritdoc />
    public override string ToString() => Epsg != 0 ? $"EPSG:{Epsg} {Name}" : Name;
}

/// <summary>WGS 84 geographic coordinates (longitude, latitude) in degrees, EPSG:4326.</summary>
public sealed class GeographicCrs : CoordinateReferenceSystem
{
    internal GeographicCrs() : base(4326, "WGS 84") { }

    /// <inheritdoc />
    public override bool IsGeographic => true;
    /// <inheritdoc />
    public override Vec2 ToGeographic(Vec2 coordinate) => coordinate;
    /// <inheritdoc />
    public override Vec2 FromGeographic(Vec2 lonLat) => lonLat;
}

/// <summary>
/// WGS 84 / Pseudo-Mercator (EPSG:3857): spherical Mercator on R = 6 378 137 m applied to WGS 84
/// coordinates (IOGP Guidance Note 7-2, method 1024). Latitudes are clamped to ±85.0511287798°.
/// </summary>
public sealed class WebMercatorCrs : CoordinateReferenceSystem
{
    /// <summary>Sphere radius used by the projection, metres.</summary>
    public const double Radius = 6378137.0;
    /// <summary>Latitude limit (degrees) at which the square world map ends.</summary>
    public const double MaxLatitude = 85.0511287798066;

    internal WebMercatorCrs() : base(3857, "WGS 84 / Pseudo-Mercator") { }

    /// <inheritdoc />
    public override bool IsGeographic => false;

    /// <inheritdoc />
    public override Vec2 FromGeographic(Vec2 lonLat)
    {
        double lat = Math.Clamp(lonLat.Y, -MaxLatitude, MaxLatitude).ToRadians();
        return new Vec2(Radius * lonLat.X.ToRadians(), Radius * Math.Log(Math.Tan(Math.PI / 4 + lat / 2)));
    }

    /// <inheritdoc />
    public override Vec2 ToGeographic(Vec2 coordinate) =>
        new((coordinate.X / Radius).ToDegrees(), (Math.PI / 2 - 2 * Math.Atan(Math.Exp(-coordinate.Y / Radius))).ToDegrees());
}

/// <summary>A projected CRS based on a <see cref="CivilEngineering.GIS.Crs.TransverseMercator"/> projection.</summary>
public class TransverseMercatorCrs : CoordinateReferenceSystem
{
    /// <summary>The underlying projection.</summary>
    public TransverseMercator Projection { get; }

    internal TransverseMercatorCrs(int epsg, string name, TransverseMercator projection) : base(epsg, name) =>
        Projection = projection;

    /// <inheritdoc />
    public override bool IsGeographic => false;

    /// <inheritdoc />
    public override Vec2 FromGeographic(Vec2 lonLat)
    {
        var (e, n) = Projection.Forward(lonLat.X, lonLat.Y);
        return new Vec2(e, n);
    }

    /// <inheritdoc />
    public override Vec2 ToGeographic(Vec2 coordinate)
    {
        var (lon, lat) = Projection.Inverse(coordinate.X, coordinate.Y);
        return new Vec2(lon, lat);
    }
}

/// <summary>WGS 84 / UTM zone (EPSG 326zz north, 327zz south): k₀ = 0.9996, FE = 500 000 m, FN = 0 or 10 000 000 m.</summary>
public sealed class UtmCrs : TransverseMercatorCrs
{
    /// <summary>Zone number 1–60.</summary>
    public int Zone { get; }
    /// <summary>True for the northern hemisphere variant.</summary>
    public bool IsNorth { get; }

    internal UtmCrs(int zone, bool north)
        : base(Check(zone) + (north ? 32600 : 32700), $"WGS 84 / UTM zone {zone}{(north ? 'N' : 'S')}",
              new TransverseMercator(Ellipsoid.Wgs84, UtmZone.CentralMeridianOf(zone), 0.9996, 500000, north ? 0 : 10000000))
    {
        Zone = zone;
        IsNorth = north;
    }

    private static int Check(int zone) =>
        zone is >= 1 and <= 60 ? zone : throw new ArgumentException("UTM zone must be between 1 and 60.", nameof(zone));
}

/// <summary>A UTM zone designation.</summary>
/// <param name="Number">Zone number 1–60.</param>
/// <param name="IsNorth">True for the northern hemisphere.</param>
/// <param name="LatitudeBand">MGRS latitude band letter (C–X), or 'Z' outside 80°S–84°N.</param>
public readonly record struct UtmZone(int Number, bool IsNorth, char LatitudeBand)
{
    /// <summary>EPSG code of the WGS 84 / UTM CRS for this zone.</summary>
    public int Epsg => (IsNorth ? 32600 : 32700) + Number;

    /// <summary>Central meridian of the zone in degrees.</summary>
    public double CentralMeridian => CentralMeridianOf(Number);

    /// <summary>Central meridian (degrees) of zone <paramref name="zone"/>: −183 + 6·zone.</summary>
    public static double CentralMeridianOf(int zone) => -183.0 + 6.0 * zone;

    /// <summary>
    /// UTM zone containing a WGS 84 position, including the Norway (32V) and Svalbard (31X–37X)
    /// exceptions. Indonesia spans zones 46–54, north and south of the equator.
    /// </summary>
    /// <param name="longitude">Longitude in degrees.</param>
    /// <param name="latitude">Latitude in degrees.</param>
    public static UtmZone FromLonLat(double longitude, double latitude)
    {
        if (!(Math.Abs(latitude) <= 90)) throw new ArgumentException("Latitude must be within [-90, 90] degrees.", nameof(latitude));
        double lon = TransverseMercator.NormalizeLonDeg(longitude);
        if (lon == 180) lon = -180;
        int zone = (int)Math.Floor((lon + 180) / 6) + 1;
        if (zone > 60) zone = 60;
        if (latitude is >= 56 and < 64 && lon is >= 3 and < 12) zone = 32;
        if (latitude is >= 72 and < 84)
        {
            if (lon is >= 0 and < 9) zone = 31;
            else if (lon is >= 9 and < 21) zone = 33;
            else if (lon is >= 21 and < 33) zone = 35;
            else if (lon is >= 33 and < 42) zone = 37;
        }
        const string bands = "CDEFGHJKLMNPQRSTUVWXX";
        char band = latitude < -80 || latitude > 84 ? 'Z' : bands[(int)Math.Floor((latitude + 80) / 8)];
        return new UtmZone(zone, latitude >= 0, band);
    }

    /// <inheritdoc />
    public override string ToString() => $"{Number}{LatitudeBand} ({(IsNorth ? "N" : "S")}, EPSG:{Epsg})";
}
