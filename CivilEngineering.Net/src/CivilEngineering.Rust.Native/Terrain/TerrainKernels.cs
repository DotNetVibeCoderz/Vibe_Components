using CivilEngineering.Rust.Native.Interop;

namespace CivilEngineering.Rust.Native.Terrain;

/// <summary>Illumination and scaling options for <see cref="TerrainKernels.SlopeHillshade"/>.</summary>
/// <param name="AzimuthDegrees">Sun azimuth, degrees clockwise from north (default 315°, north-west).</param>
/// <param name="AltitudeDegrees">Sun altitude above the horizon in degrees (default 45°).</param>
/// <param name="ZFactor">Vertical exaggeration / unit factor applied to elevations (1 when z and cells are both metres).</param>
/// <param name="NoData">Optional no-data elevation; NaN cells are always treated as no-data.</param>
public sealed record HillshadeOptions(double AzimuthDegrees = 315, double AltitudeDegrees = 45, double ZFactor = 1, double? NoData = null)
{
    /// <summary>ArcGIS / gdaldem defaults: azimuth 315°, altitude 45°, z-factor 1.</summary>
    public static HillshadeOptions Default { get; } = new();
}

/// <summary>Per-cell terrain derivatives of a DEM, row-major like the input grid.</summary>
/// <param name="Rows">Grid rows (row 0 = north).</param>
/// <param name="Columns">Grid columns (column 0 = west).</param>
/// <param name="SlopeDegrees">Slope in degrees (0 = flat); NaN at no-data cells.</param>
/// <param name="AspectDegrees">Downslope direction, compass degrees clockwise from north; −1 on flat cells; NaN at no-data.</param>
/// <param name="Hillshade">Shaded relief brightness 0–255; NaN at no-data.</param>
public sealed record TerrainDerivatives(int Rows, int Columns, double[] SlopeDegrees, double[] AspectDegrees, double[] Hillshade)
{
    /// <summary>Slope at (row, column) in degrees.</summary>
    public double SlopeAt(int row, int column) => SlopeDegrees[row * Columns + column];

    /// <summary>Hillshade converted to 8-bit grey levels (no-data → 0), ready for an image buffer.</summary>
    public byte[] HillshadeBytes()
    {
        var b = new byte[Hillshade.Length];
        for (int i = 0; i < b.Length; i++)
        {
            double v = Hillshade[i];
            b[i] = double.IsNaN(v) ? (byte)0 : (byte)Math.Clamp(Math.Round(v), 0, 255);
        }
        return b;
    }
}

/// <summary>
/// DEM terrain kernels: slope, aspect and hillshade with Horn's (1981) third-order finite difference
/// (the ArcGIS / gdaldem method). Runs row-parallel in Rust when available, otherwise in managed code
/// with <see cref="Parallel.For(int, int, Action{int})"/>; both produce the same values.
/// </summary>
public static class TerrainKernels
{
    /// <summary>
    /// Computes slope, aspect and hillshade for a row-major DEM.
    /// </summary>
    /// <param name="elevations">Elevations (m), <paramref name="rows"/> × <paramref name="columns"/>, row 0 = north.</param>
    /// <param name="rows">Number of rows.</param>
    /// <param name="columns">Number of columns.</param>
    /// <param name="cellSizeX">Cell width east–west (m).</param>
    /// <param name="cellSizeY">Cell height north–south (m).</param>
    /// <param name="options">Sun position, z-factor and no-data value.</param>
    /// <param name="backend">Implementation to use.</param>
    public static unsafe TerrainDerivatives SlopeHillshade(ReadOnlySpan<double> elevations, int rows, int columns, double cellSizeX, double cellSizeY,
        HillshadeOptions? options = null, SolverBackend backend = SolverBackend.Auto)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rows);
        ArgumentOutOfRangeException.ThrowIfNegative(columns);
        if (!(cellSizeX > 0) || !(cellSizeY > 0)) throw new ArgumentOutOfRangeException(nameof(cellSizeX), "Cell sizes must be positive.");
        int len = checked(rows * columns);
        if (elevations.Length < len) throw new ArgumentException($"Expected {len} elevations.", nameof(elevations));
        options ??= HillshadeOptions.Default;
        var slope = new double[len];
        var aspect = new double[len];
        var shade = new double[len];
        if (len == 0) return new TerrainDerivatives(rows, columns, slope, aspect, shade);

        if (NativeKernels.UseNative(backend))
        {
            fixed (double* pz = elevations)
            fixed (double* s = slope)
            fixed (double* a = aspect)
            fixed (double* h = shade)
            {
                int st = NativeMethods.DemSlopeHillshade(rows, columns, pz, cellSizeX, cellSizeY, options.ZFactor, options.AzimuthDegrees,
                    options.AltitudeDegrees, options.NoData.HasValue ? 1 : 0, options.NoData ?? 0, s, a, h);
                NativeKernels.ThrowOnStatus(st, "DEM slope/hillshade");
            }
            return new TerrainDerivatives(rows, columns, slope, aspect, shade);
        }

        var z = elevations[..len].ToArray();
        var p = new Params(rows, columns, cellSizeX, cellSizeY, options);
        if (len < 65_536)
        {
            for (int r = 0; r < rows; r++) Row(z, p, r, slope, aspect, shade);
        }
        else
        {
            Parallel.For(0, rows, r => Row(z, p, r, slope, aspect, shade));
        }
        return new TerrainDerivatives(rows, columns, slope, aspect, shade);
    }

    private sealed record Params(int Rows, int Cols, double CellX, double CellY, HillshadeOptions Options);

    private static void Row(double[] z, Params p, int r, double[] slope, double[] aspect, double[] shade)
    {
        for (int c = 0; c < p.Cols; c++)
        {
            var (s, a, h) = Cell(z, p, r, c);
            int k = r * p.Cols + c;
            slope[k] = s; aspect[k] = a; shade[k] = h;
        }
    }

    private static bool IsNoData(double v, double? nd) => double.IsNaN(v) || (nd.HasValue && v == nd.Value);

    private static (double Slope, double Aspect, double Hillshade) Cell(double[] z, Params p, int r, int c)
    {
        int cols = p.Cols;
        double? nd = p.Options.NoData;
        double e = z[r * cols + c];
        if (IsNoData(e, nd)) return (double.NaN, double.NaN, double.NaN);
        int rn = r > 0 ? r - 1 : r, rs = r + 1 < p.Rows ? r + 1 : r;
        int cw = c > 0 ? c - 1 : c, ce = c + 1 < cols ? c + 1 : c;
        double Get(int rr, int cc)
        {
            double v = z[rr * cols + cc];
            return IsNoData(v, nd) ? e : v;
        }
        double a = Get(rn, cw), b = Get(rn, c), cc_ = Get(rn, ce);
        double d = Get(r, cw), f = Get(r, ce);
        double g = Get(rs, cw), h = Get(rs, c), i = Get(rs, ce);

        double dzdx = ((cc_ + 2.0 * f + i) - (a + 2.0 * d + g)) / (8.0 * p.CellX);
        double dzdy = ((g + 2.0 * h + i) - (a + 2.0 * b + cc_)) / (8.0 * p.CellY);
        double slope = Math.Atan(p.Options.ZFactor * Math.Sqrt(dzdx * dzdx + dzdy * dzdy));

        double aspectDeg;
        if (dzdx == 0.0 && dzdy == 0.0) aspectDeg = -1.0;
        else
        {
            double ad = Math.Atan2(dzdy, -dzdx) * (180.0 / Math.PI);
            aspectDeg = ad < 0.0 ? 90.0 - ad : ad > 90.0 ? 360.0 - ad + 90.0 : 90.0 - ad;
        }

        double aspectRad;
        if (dzdx != 0.0)
        {
            aspectRad = Math.Atan2(dzdy, -dzdx);
            if (aspectRad < 0.0) aspectRad += 2.0 * Math.PI;
        }
        else if (dzdy > 0.0) aspectRad = Math.PI / 2.0;
        else if (dzdy < 0.0) aspectRad = 2.0 * Math.PI - Math.PI / 2.0;
        else aspectRad = 0.0;

        double zenith = (90.0 - p.Options.AltitudeDegrees) * (Math.PI / 180.0);
        double azMath = 360.0 - p.Options.AzimuthDegrees + 90.0;
        if (azMath >= 360.0) azMath -= 360.0;
        double az = azMath * (Math.PI / 180.0);
        double hs = 255.0 * (Math.Cos(zenith) * Math.Cos(slope) + Math.Sin(zenith) * Math.Sin(slope) * Math.Cos(az - aspectRad));
        if (hs < 0.0) hs = 0.0;
        return (slope * (180.0 / Math.PI), aspectDeg, hs);
    }
}
