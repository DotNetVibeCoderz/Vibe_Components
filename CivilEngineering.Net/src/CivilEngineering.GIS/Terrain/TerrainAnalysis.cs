using System.Runtime.CompilerServices;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Raster;

namespace CivilEngineering.GIS.Terrain;

/// <summary>Units for slope output.</summary>
public enum SlopeUnit
{
    /// <summary>Degrees from horizontal (0–90).</summary>
    Degrees,
    /// <summary>Percent rise (100 · tan θ).</summary>
    Percent,
}

/// <summary>Zevenbergen–Thorne curvature grids in ESRI convention (units: 1/100 z-units, i.e. ×100 m⁻¹ for metric DEMs).</summary>
/// <param name="Total">Total curvature −2(D+E)·100: positive where the surface is upwardly convex (ridges), negative where concave (valleys).</param>
/// <param name="Profile">Curvature in the steepest-slope direction: negative = convex (flow accelerates), positive = concave (flow decelerates).</param>
/// <param name="Plan">Curvature perpendicular to the slope: positive = laterally convex (divergent flow), negative = concave (convergent flow).</param>
public sealed record CurvatureResult(RasterGrid Total, RasterGrid Profile, RasterGrid Plan);

/// <summary>Cut / fill comparison of two surfaces.</summary>
/// <param name="CutVolume">Volume to excavate where the existing surface is above the design, m³.</param>
/// <param name="FillVolume">Volume to place where the design is above the existing surface, m³.</param>
/// <param name="CutArea">Plan area in cut, m².</param>
/// <param name="FillArea">Plan area in fill, m².</param>
/// <param name="Difference">Design minus existing per cell (positive = fill, negative = cut), metres.</param>
public sealed record CutFillResult(double CutVolume, double FillVolume, double CutArea, double FillArea, RasterGrid Difference)
{
    /// <summary>Net volume FillVolume − CutVolume (positive means import material), m³.</summary>
    public double NetVolume => FillVolume - CutVolume;
}

/// <summary>
/// Terrain derivatives of a DEM (<see cref="RasterGrid"/> in metres with a projected CRS). 3×3 window operators
/// replace out-of-grid and NoData neighbours by the centre value; NoData centres stay NoData. All operators are
/// parallelised over rows.
/// </summary>
public static class TerrainAnalysis
{
    /// <summary>
    /// Slope by Horn's (1981) third-order finite difference, as used by ArcGIS and GDAL:
    /// dz/dx = ((c + 2f + i) − (a + 2d + g)) / 8Δ, dz/dy = ((a + 2b + c) − (g + 2h + i)) / 8Δ.
    /// </summary>
    /// <param name="dem">Elevation grid.</param>
    /// <param name="unit">Output unit.</param>
    /// <param name="zFactor">Multiplier converting z units to xy units (1 for metres on metres).</param>
    public static RasterGrid Slope(RasterGrid dem, SlopeUnit unit = SlopeUnit.Degrees, double zFactor = 1)
    {
        ArgumentNullException.ThrowIfNull(dem);
        var result = dem.CreateLike();
        Parallel.For(0, dem.Rows, r =>
        {
            for (int c = 0; c < dem.Columns; c++)
            {
                if (!Gradient(dem, c, r, zFactor, out double gx, out double gy)) continue;
                double tan = Math.Sqrt(gx * gx + gy * gy);
                result.Data[r * dem.Columns + c] = (float)(unit == SlopeUnit.Percent ? 100 * tan : Math.Atan(tan).ToDegrees());
            }
        });
        return result;
    }

    /// <summary>
    /// Aspect: compass direction (degrees clockwise from north, 0–360) the downslope faces, from Horn's gradient.
    /// Flat cells (zero gradient) get −1, as in ArcGIS.
    /// </summary>
    public static RasterGrid Aspect(RasterGrid dem)
    {
        ArgumentNullException.ThrowIfNull(dem);
        var result = dem.CreateLike();
        Parallel.For(0, dem.Rows, r =>
        {
            for (int c = 0; c < dem.Columns; c++)
            {
                if (!Gradient(dem, c, r, 1, out double gx, out double gy)) continue;
                result.Data[r * dem.Columns + c] = (float)AspectDegrees(gx, gy);
            }
        });
        return result;
    }

    private static double AspectDegrees(double gx, double gy)
    {
        if (gx == 0 && gy == 0) return -1;
        double a = Math.Atan2(-gx, -gy).ToDegrees();
        return a < 0 ? a + 360 : a;
    }

    /// <summary>
    /// Analytical hillshade (Burrough &amp; McDonnell 1998; ArcGIS Hillshade):
    /// 255 · (cos Z · cos S + sin Z · sin S · cos(Az − A)), clamped at 0, where Z is the sun zenith angle.
    /// </summary>
    /// <param name="dem">Elevation grid.</param>
    /// <param name="azimuth">Sun azimuth, degrees clockwise from north (default 315 = north-west).</param>
    /// <param name="altitude">Sun altitude above the horizon, degrees (default 45).</param>
    /// <param name="zFactor">Vertical exaggeration / unit conversion.</param>
    public static RasterGrid Hillshade(RasterGrid dem, double azimuth = 315, double altitude = 45, double zFactor = 1)
    {
        ArgumentNullException.ThrowIfNull(dem);
        if (altitude is < 0 or > 90) throw new ArgumentException("Sun altitude must be within 0–90 degrees.", nameof(altitude));
        double zenith = (90 - altitude).ToRadians(), az = azimuth.ToRadians();
        double cz = Math.Cos(zenith), sz = Math.Sin(zenith);
        var res = new RasterGrid(dem.Columns, dem.Rows, dem.OriginX, dem.OriginY, dem.CellSize, -1, null, dem.Epsg);
        Parallel.For(0, dem.Rows, r =>
        {
            for (int c = 0; c < dem.Columns; c++)
            {
                if (!Gradient(dem, c, r, zFactor, out double gx, out double gy)) continue;
                double s = Math.Atan(Math.Sqrt(gx * gx + gy * gy));
                double shade;
                if (gx == 0 && gy == 0) shade = cz;
                else
                {
                    double a = Math.Atan2(-gx, -gy);
                    shade = cz * Math.Cos(s) + sz * Math.Sin(s) * Math.Cos(az - a);
                }
                res.Data[r * dem.Columns + c] = (float)Math.Round(255 * Math.Max(0, shade));
            }
        });
        return res;
    }

    /// <summary>
    /// Curvature by the Zevenbergen &amp; Thorne (1987) quadratic surface, using the ESRI sign conventions and ×100 scaling
    /// so values match ArcGIS Curvature (e.g. z = x² + y² gives total curvature −400 for metres).
    /// </summary>
    public static CurvatureResult Curvature(RasterGrid dem)
    {
        ArgumentNullException.ThrowIfNull(dem);
        var total = dem.CreateLike();
        var profile = dem.CreateLike();
        var plan = dem.CreateLike();
        double l = dem.CellSize, l2 = l * l;
        Parallel.For(0, dem.Rows, r =>
        {
            Span<double> z = stackalloc double[9];
            for (int c = 0; c < dem.Columns; c++)
            {
                if (!Window(dem, c, r, z)) continue;
                double d = ((z[3] + z[5]) / 2 - z[4]) / l2;
                double e = ((z[1] + z[7]) / 2 - z[4]) / l2;
                double f = (-z[0] + z[2] + z[6] - z[8]) / (4 * l2);
                double g = (-z[3] + z[5]) / (2 * l);
                double h = (z[1] - z[7]) / (2 * l);
                int i = r * dem.Columns + c;
                total.Data[i] = (float)(-2 * (d + e) * 100);
                double gh = g * g + h * h;
                if (gh > 1e-20)
                {
                    profile.Data[i] = (float)(-2 * (d * g * g + e * h * h + f * g * h) / gh * 100);
                    plan.Data[i] = (float)(2 * (d * h * h + e * g * g - f * g * h) / gh * 100);
                }
                else
                {
                    profile.Data[i] = 0;
                    plan.Data[i] = 0;
                }
            }
        });
        return new CurvatureResult(total, profile, plan);
    }

    /// <summary>Roughness: max − min elevation in the 3×3 window (Wilson et al. 2007), metres.</summary>
    public static RasterGrid Roughness(RasterGrid dem)
    {
        ArgumentNullException.ThrowIfNull(dem);
        var result = dem.CreateLike();
        Parallel.For(0, dem.Rows, r =>
        {
            Span<double> z = stackalloc double[9];
            for (int c = 0; c < dem.Columns; c++)
            {
                if (!Window(dem, c, r, z)) continue;
                double mn = z[0], mx = z[0];
                for (int k = 1; k < 9; k++) { if (z[k] < mn) mn = z[k]; if (z[k] > mx) mx = z[k]; }
                result.Data[r * dem.Columns + c] = (float)(mx - mn);
            }
        });
        return result;
    }

    /// <summary>Terrain Ruggedness Index (Riley et al. 1999): mean absolute difference between the centre and its 8 neighbours, metres.</summary>
    public static RasterGrid TerrainRuggednessIndex(RasterGrid dem)
    {
        ArgumentNullException.ThrowIfNull(dem);
        var result = dem.CreateLike();
        Parallel.For(0, dem.Rows, r =>
        {
            Span<double> z = stackalloc double[9];
            for (int c = 0; c < dem.Columns; c++)
            {
                if (!Window(dem, c, r, z)) continue;
                double s = 0;
                for (int k = 0; k < 9; k++) s += Math.Abs(z[k] - z[4]);
                result.Data[r * dem.Columns + c] = (float)(s / 8);
            }
        });
        return result;
    }

    /// <summary>
    /// Topographic Position Index (Weiss 2001): elevation minus the mean of the square neighbourhood of
    /// half-width <paramref name="radiusCells"/> (centre excluded, NoData ignored). Positive = ridges / hilltops,
    /// negative = valleys. Uses summed-area tables, O(cells) for any radius.
    /// </summary>
    public static RasterGrid TopographicPositionIndex(RasterGrid dem, int radiusCells = 3)
    {
        ArgumentNullException.ThrowIfNull(dem);
        if (radiusCells < 1) throw new ArgumentException("Radius must be at least one cell.", nameof(radiusCells));
        int cols = dem.Columns, rows = dem.Rows, w = cols + 1;
        var sum = new double[(rows + 1) * w];
        var cnt = new int[(rows + 1) * w];
        for (int r = 0; r < rows; r++)
        {
            double rs = 0; int rc = 0;
            for (int c = 0; c < cols; c++)
            {
                float v = dem.Data[r * cols + c];
                if (!dem.IsNoData(v)) { rs += v; rc++; }
                sum[(r + 1) * w + c + 1] = sum[r * w + c + 1] + rs;
                cnt[(r + 1) * w + c + 1] = cnt[r * w + c + 1] + rc;
            }
        }
        var result = dem.CreateLike();
        Parallel.For(0, rows, r =>
        {
            int r0 = Math.Max(0, r - radiusCells), r1 = Math.Min(rows - 1, r + radiusCells);
            for (int c = 0; c < cols; c++)
            {
                float v = dem.Data[r * cols + c];
                if (dem.IsNoData(v)) continue;
                int c0 = Math.Max(0, c - radiusCells), c1 = Math.Min(cols - 1, c + radiusCells);
                double s = sum[(r1 + 1) * w + c1 + 1] - sum[r0 * w + c1 + 1] - sum[(r1 + 1) * w + c0] + sum[r0 * w + c0];
                int n = cnt[(r1 + 1) * w + c1 + 1] - cnt[r0 * w + c1 + 1] - cnt[(r1 + 1) * w + c0] + cnt[r0 * w + c0];
                s -= v; n--;
                result.Data[r * cols + c] = n > 0 ? (float)(v - s / n) : 0f;
            }
        });
        return result;
    }

    /// <summary>
    /// Line-of-sight viewshed: a cell is visible (1) when no terrain between the observer and the cell's target point
    /// rises above the sight line, otherwise 0. Each line is marched in half-cell steps. Optional earth curvature and
    /// refraction correction z' = z − d²(1 − k)/(2R) with k = 0.13 (ArcGIS default).
    /// </summary>
    /// <param name="dem">Elevation grid (metres).</param>
    /// <param name="observerX">Observer X (CRS units).</param>
    /// <param name="observerY">Observer Y.</param>
    /// <param name="observerHeight">Eye height above ground, metres.</param>
    /// <param name="targetHeight">Height above ground of the target points, metres.</param>
    /// <param name="maxDistance">Maximum viewing distance (CRS units); cells beyond are NoData.</param>
    /// <param name="earthCurvature">Apply curvature/refraction correction.</param>
    public static RasterGrid Viewshed(RasterGrid dem, double observerX, double observerY, double observerHeight = 1.7,
        double targetHeight = 0, double maxDistance = double.PositiveInfinity, bool earthCurvature = false)
    {
        ArgumentNullException.ThrowIfNull(dem);
        if (!dem.TryGetCell(observerX, observerY, out int oc, out int or))
            throw new ArgumentException("Observer lies outside the DEM.", nameof(observerX));
        float zo = dem[oc, or];
        if (dem.IsNoData(zo)) throw new ArgumentException("Observer stands on a NoData cell.", nameof(observerX));
        double eye = zo + observerHeight;
        const double k = 0.13, earthR = 6371000;
        double curv = earthCurvature ? (1 - k) / (2 * earthR) : 0;
        var result = new RasterGrid(dem.Columns, dem.Rows, dem.OriginX, dem.OriginY, dem.CellSize, -1, null, dem.Epsg);
        double cs = dem.CellSize;
        Parallel.For(0, dem.Rows, r =>
        {
            for (int c = 0; c < dem.Columns; c++)
            {
                int idx = r * dem.Columns + c;
                float zt = dem.Data[idx];
                if (dem.IsNoData(zt)) continue;
                double tx = dem.ColumnCenterX(c), ty = dem.RowCenterY(r);
                double dx = tx - observerX, dy = ty - observerY;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > maxDistance) continue;
                if (dist < cs * 0.5) { result.Data[idx] = 1; continue; }
                double targetTan = (zt + targetHeight - curv * dist * dist - eye) / dist;
                int steps = (int)Math.Ceiling(dist / (cs * 0.5));
                bool visible = true;
                for (int s = 1; s < steps; s++)
                {
                    double t = (double)s / steps;
                    double x = observerX + dx * t, y = observerY + dy * t;
                    var (sc, sr) = dem.CellOf(x, y);
                    if (!dem.InBounds(sc, sr) || (sc == c && sr == r)) continue;
                    float z = dem.Data[sr * dem.Columns + sc];
                    if (dem.IsNoData(z)) continue;
                    double d = dist * t;
                    if ((z - curv * d * d - eye) / d > targetTan + 1e-12) { visible = false; break; }
                }
                result.Data[idx] = visible ? 1 : 0;
            }
        });
        return result;
    }

    /// <summary>
    /// Cut/fill volumes between an existing surface and a design surface of identical geometry
    /// (prismoidal cell method: Σ |Δz| · cell area). Cells where either surface is NoData are skipped.
    /// </summary>
    public static CutFillResult CutFill(RasterGrid existing, RasterGrid design)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(design);
        if (!existing.SameGeometry(design)) throw new ArgumentException("Surfaces must share the same raster geometry; resample one first.", nameof(design));
        var diff = RasterGrid.Combine(design, existing, static (d, e) => d - e);
        double a = existing.CellArea, cut = 0, fill = 0, cutA = 0, fillA = 0;
        foreach (float v in diff.Data)
        {
            if (diff.IsNoData(v)) continue;
            if (v > 0) { fill += v * a; fillA += a; }
            else if (v < 0) { cut -= v * a; cutA += a; }
        }
        return new CutFillResult(cut, fill, cutA, fillA, diff);
    }

    /// <summary>Cut/fill against a flat platform at <paramref name="designElevation"/> metres.</summary>
    public static CutFillResult CutFill(RasterGrid existing, double designElevation)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var design = existing.Map(_ => (float)designElevation);
        return CutFill(existing, design);
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    /// <summary>Fills the 3×3 window (row-major, z[4] = centre). Returns false if the centre is NoData.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Window(RasterGrid g, int c, int r, Span<double> z)
    {
        float centre = g.Data[r * g.Columns + c];
        if (g.IsNoData(centre)) return false;
        int k = 0;
        for (int dr = -1; dr <= 1; dr++)
        {
            int rr = r + dr;
            for (int dc = -1; dc <= 1; dc++, k++)
            {
                int cc = c + dc;
                if ((uint)rr >= (uint)g.Rows || (uint)cc >= (uint)g.Columns) { z[k] = centre; continue; }
                float v = g.Data[rr * g.Columns + cc];
                z[k] = g.IsNoData(v) ? centre : v;
            }
        }
        return true;
    }

    /// <summary>Horn gradient: gx = ∂z/∂x (east), gy = ∂z/∂y (north), both dimensionless.</summary>
    internal static bool Gradient(RasterGrid g, int c, int r, double zFactor, out double gx, out double gy)
    {
        Span<double> z = stackalloc double[9];
        if (!Window(g, c, r, z)) { gx = gy = 0; return false; }
        double cs8 = 8 * g.CellSize;
        gx = ((z[2] + 2 * z[5] + z[8]) - (z[0] + 2 * z[3] + z[6])) / cs8 * zFactor;
        gy = ((z[0] + 2 * z[1] + z[2]) - (z[6] + 2 * z[7] + z[8])) / cs8 * zFactor;
        return true;
    }
}
