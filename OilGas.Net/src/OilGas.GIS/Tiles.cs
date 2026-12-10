using System.Globalization;
using System.Text;

namespace OilGas.GIS;

/// <summary>Slippy-map tile address (Web Mercator, EPSG:3857, XYZ scheme).</summary>
public readonly record struct TileXyz(int X, int Y, int Z)
{
    /// <summary>Bing-style quadkey.</summary>
    public string QuadKey
    {
        get
        {
            var sb = new StringBuilder(Z);
            for (int i = Z; i > 0; i--)
            {
                int d = 0, mask = 1 << (i - 1);
                if ((X & mask) != 0) d += 1;
                if ((Y & mask) != 0) d += 2;
                sb.Append((char)('0' + d));
            }
            return sb.ToString();
        }
    }

    /// <summary>TMS row (Y flipped).</summary>
    public int TmsY => (1 << Z) - 1 - Y;
}

/// <summary>Web map tile maths (OpenStreetMap slippy-map conventions).</summary>
public static class WebTiles
{
    /// <summary>Maximum latitude representable in Web Mercator.</summary>
    public const double MaxLatitude = 85.05112878;

    /// <summary>Tile containing a position at a zoom level.</summary>
    public static TileXyz FromGeo(GeoPoint p, int zoom)
    {
        double lat = Math.Clamp(p.Lat, -MaxLatitude, MaxLatitude) * Geodesy.D2R;
        int n = 1 << zoom;
        int x = (int)Math.Floor((p.Lon + 180.0) / 360.0 * n);
        int y = (int)Math.Floor((1 - Math.Log(Math.Tan(lat) + 1 / Math.Cos(lat)) / Math.PI) / 2 * n);
        return new TileXyz(Math.Clamp(x, 0, n - 1), Math.Clamp(y, 0, n - 1), zoom);
    }

    /// <summary>North-west corner of a tile.</summary>
    public static GeoPoint NorthWest(TileXyz t)
    {
        double n = 1 << t.Z;
        double lon = t.X / n * 360.0 - 180.0;
        double lat = Math.Atan(Math.Sinh(Math.PI * (1 - 2 * t.Y / n))) * Geodesy.R2D;
        return new GeoPoint(lat, lon);
    }

    /// <summary>Geographic bounds of a tile.</summary>
    public static BoundingBox Bounds(TileXyz t)
    {
        var nw = NorthWest(t);
        var se = NorthWest(new TileXyz(t.X + 1, t.Y + 1, t.Z));
        return new BoundingBox(se.Lat, nw.Lon, nw.Lat, se.Lon);
    }

    /// <summary>Global pixel coordinates of a position (256-px tiles).</summary>
    public static (double X, double Y) ToPixel(GeoPoint p, int zoom, int tileSize = 256)
    {
        double lat = Math.Clamp(p.Lat, -MaxLatitude, MaxLatitude) * Geodesy.D2R;
        double scale = tileSize * Math.Pow(2, zoom);
        return ((p.Lon + 180) / 360 * scale, (1 - Math.Log(Math.Tan(lat) + 1 / Math.Cos(lat)) / Math.PI) / 2 * scale);
    }

    /// <summary>Position from global pixel coordinates.</summary>
    public static GeoPoint FromPixel(double px, double py, int zoom, int tileSize = 256)
    {
        double scale = tileSize * Math.Pow(2, zoom);
        double lon = px / scale * 360 - 180;
        double lat = Math.Atan(Math.Sinh(Math.PI * (1 - 2 * py / scale))) * Geodesy.R2D;
        return new GeoPoint(lat, lon);
    }

    /// <summary>Ground resolution, m/pixel, at a latitude and zoom.</summary>
    public static double GroundResolution(double lat, int zoom, int tileSize = 256) =>
        Math.Cos(lat * Geodesy.D2R) * 2 * Math.PI * 6378137 / (tileSize * Math.Pow(2, zoom));

    /// <summary>All tiles covering a bounding box at a zoom level.</summary>
    public static List<TileXyz> TilesCovering(BoundingBox b, int zoom)
    {
        var a = FromGeo(new GeoPoint(b.MaxLat, b.MinLon), zoom);
        var c = FromGeo(new GeoPoint(b.MinLat, b.MaxLon), zoom);
        var r = new List<TileXyz>();
        for (int y = a.Y; y <= c.Y; y++)
            for (int x = a.X; x <= c.X; x++) r.Add(new TileXyz(x, y, zoom));
        return r;
    }

    /// <summary>Largest zoom at which a bounding box fits in a viewport of the given pixel size.</summary>
    public static int ZoomToFit(BoundingBox b, int widthPx, int heightPx, int maxZoom = 19)
    {
        for (int z = maxZoom; z >= 0; z--)
        {
            var (x1, y1) = ToPixel(new GeoPoint(b.MaxLat, b.MinLon), z);
            var (x2, y2) = ToPixel(new GeoPoint(b.MinLat, b.MaxLon), z);
            if (x2 - x1 <= widthPx && y2 - y1 <= heightPx) return z;
        }
        return 0;
    }
}

/// <summary>
/// Raster tile layer descriptor with URL template placeholders {x}, {y}, {z}, {s} (subdomain), {q} (quadkey) and {-y} (TMS row).
/// Respect each provider's terms of use and attribution requirements.
/// </summary>
public sealed record TileLayer(string Name, string UrlTemplate, string Attribution, int MinZoom = 0, int MaxZoom = 19, string[]? Subdomains = null,
    bool IsSatellite = false)
{
    /// <summary>OpenStreetMap standard tiles.</summary>
    public static TileLayer OpenStreetMap { get; } = new("OpenStreetMap", "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
        "© OpenStreetMap contributors", 0, 19);
    /// <summary>Esri World Imagery (satellite).</summary>
    public static TileLayer EsriWorldImagery { get; } = new("Esri World Imagery",
        "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}",
        "Tiles © Esri — Source: Esri, Maxar, Earthstar Geographics, and the GIS User Community", 0, 19, null, true);
    /// <summary>Esri World Topographic map.</summary>
    public static TileLayer EsriWorldTopo { get; } = new("Esri World Topo",
        "https://server.arcgisonline.com/ArcGIS/rest/services/World_Topo_Map/MapServer/tile/{z}/{y}/{x}", "Tiles © Esri", 0, 19);
    /// <summary>Esri Ocean basemap (bathymetry) — useful offshore.</summary>
    public static TileLayer EsriOcean { get; } = new("Esri Ocean",
        "https://server.arcgisonline.com/ArcGIS/rest/services/Ocean/World_Ocean_Base/MapServer/tile/{z}/{y}/{x}", "Tiles © Esri — GEBCO, NOAA", 0, 13);
    /// <summary>OpenTopoMap.</summary>
    public static TileLayer OpenTopoMap { get; } = new("OpenTopoMap", "https://{s}.tile.opentopomap.org/{z}/{x}/{y}.png",
        "© OpenStreetMap contributors, SRTM | © OpenTopoMap (CC-BY-SA)", 0, 17, ["a", "b", "c"]);

    /// <summary>All presets.</summary>
    public static IReadOnlyList<TileLayer> Presets { get; } = [OpenStreetMap, EsriWorldImagery, EsriWorldTopo, EsriOcean, OpenTopoMap];

    /// <summary>Resolve the URL of a tile.</summary>
    public string GetUrl(TileXyz t)
    {
        string s = Subdomains is { Length: > 0 } ? Subdomains[Math.Abs(t.X + t.Y) % Subdomains.Length] : "";
        return UrlTemplate.Replace("{z}", t.Z.ToString(CultureInfo.InvariantCulture))
            .Replace("{x}", t.X.ToString(CultureInfo.InvariantCulture))
            .Replace("{-y}", t.TmsY.ToString(CultureInfo.InvariantCulture))
            .Replace("{y}", t.Y.ToString(CultureInfo.InvariantCulture))
            .Replace("{s}", s)
            .Replace("{q}", t.QuadKey);
    }

    /// <summary>Resolve the URL of the tile containing a position.</summary>
    public string GetUrl(GeoPoint p, int zoom) => GetUrl(WebTiles.FromGeo(p, Math.Clamp(zoom, MinZoom, MaxZoom)));
}
