using GDAL.Net;
using GDAL.Net.Srs;
using OilGas.Geology;
using OilGas.Visualization;
using GdalApi = GDAL.Net.Gdal;

namespace OilGas.Integrations.Gdal;

/// <summary>Thrown when the GDAL native libraries cannot be loaded on this machine.</summary>
public sealed class GdalUnavailableException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public GdalUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Options for <see cref="GdalRasterIO.ReadRaster"/>.</summary>
public sealed record RasterReadOptions
{
    /// <summary>1-based band index.</summary>
    public int Band { get; init; } = 1;

    /// <summary>Multiplier applied to every value, e.g. −1 to turn bathymetric elevation (negative below sea) into depth.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Offset added after scaling.</summary>
    public double Offset { get; init; }

    /// <summary>Optional maximum width/height: larger rasters are resampled (averaged) down, keeping the extent.</summary>
    public int? MaxSize { get; init; }
}

/// <summary>A raster surface read by GDAL: the grid plus its coordinate reference system.</summary>
/// <param name="Grid">Surface grid (node-centred, Y increasing northwards, NaN where the raster had no data).</param>
/// <param name="ProjectionWkt">CRS as WKT (empty when the raster has none).</param>
/// <param name="Epsg">EPSG code when identifiable.</param>
/// <param name="NoDataValue">The raster's no-data value, if any.</param>
public sealed record RasterSurface(SurfaceGrid Grid, string ProjectionWkt, int? Epsg, double? NoDataValue);

/// <summary>
/// GDAL-backed raster I/O for OilGas surfaces: reads bathymetry/DEM rasters (GeoTIFF, NetCDF, ESRI ASCII, ERDAS, ... any
/// GDAL raster format) into <see cref="SurfaceGrid"/> and <see cref="SurfaceObject"/>, and writes a SurfaceGrid to
/// GeoTIFF. Pixel centres map to grid nodes, so a raster with origin (x0, y0) and pixel size (dx, −dy) becomes a grid
/// with OriginX = x0 + dx/2 and OriginY = y0 − (rows − ½)·dy. When the native GDAL libraries are missing every call
/// throws <see cref="GdalUnavailableException"/>; check <see cref="IsAvailable"/> first to degrade gracefully.
/// </summary>
public static class GdalRasterIO
{
    private static readonly Lazy<(bool Ok, string? Reason)> Probe = new(() =>
    {
        try
        {
            GdalApi.Initialize();
            return GdalApi.TryGetDriver("GTiff") is null ? (false, "GDAL loaded but the GTiff driver is missing.") : (true, null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException or EntryPointNotFoundException or GdalException or InvalidOperationException)
        {
            return (false, $"GDAL native libraries are unavailable: {ex.GetBaseException().Message}");
        }
    });

    /// <summary>True when GDAL natives load and the GTiff driver is present.</summary>
    public static bool IsAvailable => Probe.Value.Ok;

    /// <summary>Why GDAL is unavailable (null when available).</summary>
    public static string? UnavailableReason => Probe.Value.Reason;

    /// <summary>GDAL version string (null when unavailable).</summary>
    public static string? Version => IsAvailable ? GdalApi.Version : null;

    /// <summary>Throws <see cref="GdalUnavailableException"/> when GDAL cannot be used.</summary>
    public static void EnsureAvailable()
    {
        if (!IsAvailable) throw new GdalUnavailableException(UnavailableReason ?? "GDAL is unavailable.");
    }

    /// <summary>Reads one raster band into a <see cref="SurfaceGrid"/> with its CRS.</summary>
    /// <exception cref="NotSupportedException">The raster is rotated (not north-up).</exception>
    public static RasterSurface ReadRaster(string path, RasterReadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureAvailable();
        options ??= new RasterReadOptions();
        using var ds = GdalApi.OpenRaster(path);
        if (options.Band < 1 || options.Band > ds.RasterCount) throw new ArgumentOutOfRangeException(nameof(options), $"Band {options.Band} not in 1..{ds.RasterCount}.");
        var gt = ds.HasGeoTransform ? ds.GeoTransform : GeoTransform.FromOrigin(0, ds.RasterHeight, 1, -1);
        if (gt.RotationX != 0 || gt.RotationY != 0) throw new NotSupportedException("Rotated rasters are not supported; warp to a north-up grid first (GdalUtils.Warp).");

        var band = ds.GetBand(options.Band); // owned by the dataset
        int w = ds.RasterWidth, h = ds.RasterHeight;
        double[] raw;
        double pixelW = gt.PixelWidth, pixelH = gt.PixelHeight;
        if (options.MaxSize is { } max && (w > max || h > max))
        {
            double f = Math.Min((double)max / w, (double)max / h);
            int nw = Math.Max(2, (int)Math.Round(w * f)), nh = Math.Max(2, (int)Math.Round(h * f));
            raw = band.ReadResampled<double>(nw, nh, ResampleAlgorithm.Average);
            pixelW *= (double)w / nw; pixelH *= (double)h / nh; w = nw; h = nh;
        }
        else raw = band.ReadAll<double>();

        double? noData = band.NoDataValue;
        double scale = band.Scale == 0 ? 1 : band.Scale, offset = band.Offset;
        bool flip = pixelH < 0; // north-up: row 0 is the northern edge
        double dy = Math.Abs(pixelH), dx = Math.Abs(pixelW);
        double originX = gt.OriginX + (pixelW >= 0 ? 0.5 * pixelW : (w - 0.5) * pixelW);
        double originY = flip ? gt.OriginY + (h - 0.5) * pixelH : gt.OriginY + 0.5 * pixelH;
        var values = new double[w * h];
        for (int row = 0; row < h; row++)
        {
            int j = flip ? h - 1 - row : row;
            for (int col = 0; col < w; col++)
            {
                int i = pixelW >= 0 ? col : w - 1 - col;
                double v = raw[row * w + col];
                values[j * w + i] = (noData is { } nd && (v == nd || (double.IsNaN(nd) && double.IsNaN(v)))) || double.IsNaN(v)
                    ? double.NaN
                    : ((v * scale + offset) * options.Scale) + options.Offset;
            }
        }
        var grid = new SurfaceGrid(w, h, originX, originY, dx, dy, values, Path.GetFileNameWithoutExtension(path));
        string wkt = "";
        int? epsg = null;
        try
        {
            var srs = ds.SpatialReference;
            if (srs is not null) { wkt = ds.Projection ?? ""; epsg = srs.Epsg; }
        }
        catch (GdalException) { /* raster without a usable CRS */ }
        return new RasterSurface(grid, wkt, epsg, noData);
    }

    /// <summary>Reads one raster band into a <see cref="SurfaceGrid"/>.</summary>
    public static SurfaceGrid ReadSurface(string path, RasterReadOptions? options = null) => ReadRaster(path, options).Grid;

    /// <summary>
    /// Writes a surface to a single-band GeoTIFF (Float64 or Float32, DEFLATE-compressed, tiled). NaN nodes are written as
    /// <paramref name="noDataValue"/>. Give the CRS with <paramref name="epsg"/> (e.g. 32750) or <paramref name="projectionWkt"/>.
    /// </summary>
    public static void WriteGeoTiff(SurfaceGrid grid, string path, int? epsg = null, string? projectionWkt = null,
        double noDataValue = -9999, bool float32 = false)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureAvailable();
        var driver = GdalApi.GetDriver("GTiff");
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var opts = new Dictionary<string, string> { ["COMPRESS"] = "DEFLATE", ["TILED"] = grid.Nx >= 256 && grid.Ny >= 256 ? "YES" : "NO" };
        using var ds = driver.Create(path, grid.Nx, grid.Ny, 1, float32 ? DataType.Float32 : DataType.Float64, opts);
        ds.GeoTransform = GeoTransform.FromOrigin(grid.OriginX - grid.Dx / 2, grid.OriginY + (grid.Ny - 0.5) * grid.Dy, grid.Dx, -grid.Dy);
        if (epsg is { } code) ds.SpatialReference = SpatialReference.FromEpsg(code);
        else if (!string.IsNullOrWhiteSpace(projectionWkt)) ds.Projection = projectionWkt;
        var band = ds.GetBand(1);
        band.NoDataValue = noDataValue;
        var data = new double[grid.Nx * grid.Ny];
        for (int j = 0; j < grid.Ny; j++)
        {
            int row = grid.Ny - 1 - j;
            for (int i = 0; i < grid.Nx; i++)
            {
                double v = grid[i, j];
                data[row * grid.Nx + i] = double.IsNaN(v) ? noDataValue : v;
            }
        }
        band.WriteAll<double>(data);
        ds.FlushCache();
    }

    /// <summary>
    /// Converts a surface to a Scene3D <see cref="SurfaceObject"/> (Y-up: heights = value × <paramref name="heightScale"/>;
    /// pass −1 for depth grids). NaN nodes are filled with the minimum height so the mesh stays watertight. With
    /// <paramref name="relativeToOrigin"/> the lattice starts at (0, 0) to avoid large UTM coordinates in the viewer.
    /// </summary>
    public static SurfaceObject ToSceneSurface(SurfaceGrid grid, string? name = null, double heightScale = 1, bool relativeToOrigin = true, string colorMap = "terrain")
    {
        ArgumentNullException.ThrowIfNull(grid);
        var heights = new double[grid.Values.Length];
        double min = double.MaxValue;
        foreach (var v in grid.Values) if (!double.IsNaN(v)) min = Math.Min(min, v * heightScale);
        if (min == double.MaxValue) min = 0;
        for (int k = 0; k < heights.Length; k++) heights[k] = double.IsNaN(grid.Values[k]) ? min : grid.Values[k] * heightScale;
        return new SurfaceObject(name ?? (string.IsNullOrEmpty(grid.Name) ? "Surface" : grid.Name), grid.Nx, grid.Ny,
            relativeToOrigin ? 0 : grid.OriginX, relativeToOrigin ? 0 : grid.OriginY, grid.Dx, grid.Dy, heights)
        {
            ColorMap = colorMap,
            Tooltip = name ?? grid.Name,
        };
    }

    /// <summary>Reads a raster straight into a Scene3D surface (see <see cref="ToSceneSurface"/>).</summary>
    public static SurfaceObject ReadSceneSurface(string path, RasterReadOptions? options = null, double heightScale = 1, bool relativeToOrigin = true) =>
        ToSceneSurface(ReadSurface(path, options), null, heightScale, relativeToOrigin);
}
