using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Spatial;
using CivilEngineering.Geometry.Triangulation;

namespace CivilEngineering.GIS.Raster;

/// <summary>
/// Interpolation of scattered survey / spot-height points (X, Y, value as Z) onto a raster.
/// </summary>
public static class GridInterpolation
{
    /// <summary>
    /// Inverse distance weighting (Shepard 1968): z = Σ wᵢzᵢ / Σ wᵢ with wᵢ = 1/dᵢ^p over the
    /// <paramref name="neighbours"/> nearest points (KD-tree search), optionally limited to <paramref name="searchRadius"/>.
    /// A cell centre coinciding with a sample takes the sample's value. Cells with no sample in range are NoData.
    /// </summary>
    /// <param name="points">Samples: X, Y in grid CRS units, Z = value.</param>
    /// <param name="template">Grid geometry to fill (its values are ignored).</param>
    /// <param name="power">Distance exponent p (2 is customary).</param>
    /// <param name="neighbours">Number of nearest samples used per cell.</param>
    /// <param name="searchRadius">Maximum sample distance (CRS units); infinity for none.</param>
    public static RasterGrid Idw(IReadOnlyList<Vec3> points, RasterGrid template, double power = 2, int neighbours = 12, double searchRadius = double.PositiveInfinity)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(template);
        if (points.Count == 0) throw new ArgumentException("At least one sample point is required.", nameof(points));
        if (!(power > 0)) throw new ArgumentException("Power must be positive.", nameof(power));
        if (neighbours < 1) throw new ArgumentException("neighbours must be at least 1.", nameof(neighbours));
        var flat = new Vec3[points.Count];
        for (int i = 0; i < flat.Length; i++) flat[i] = new Vec3(points[i].X, points[i].Y, 0);
        var tree = new KdTree3(flat);
        int k = Math.Min(neighbours, points.Count);
        var result = template.CreateLike();
        double eps = template.CellSize * 1e-9;
        Parallel.For(0, result.Rows, r =>
        {
            double y = result.RowCenterY(r);
            for (int c = 0; c < result.Columns; c++)
            {
                var q = new Vec3(result.ColumnCenterX(c), y, 0);
                var nn = tree.KNearest(q, k);
                double sw = 0, sz = 0;
                bool exact = false;
                foreach (var (idx, d) in nn)
                {
                    if (d > searchRadius) continue;
                    if (d <= eps) { sz = points[idx].Z; sw = 1; exact = true; break; }
                    double w = power == 2 ? 1 / (d * d) : Math.Pow(d, -power);
                    sw += w;
                    sz += w * points[idx].Z;
                }
                result.Data[r * result.Columns + c] = sw > 0 ? (float)(exact ? sz : sz / sw) : result.NoData;
            }
        });
        return result;
    }

    /// <summary>IDW onto a new grid covering the samples' bounding box.</summary>
    public static RasterGrid Idw(IReadOnlyList<Vec3> points, double cellSize, double power = 2, int neighbours = 12, int? epsg = null) =>
        Idw(points, RasterGrid.Create(Extent(points), cellSize, epsg: epsg), power, neighbours);

    /// <summary>
    /// Linear interpolation on a Delaunay TIN (<see cref="DelaunayTriangulation"/>): each triangle is scan-rasterised
    /// and cell centres inside it get the barycentric blend of its vertex values. Cells outside the convex hull are NoData.
    /// Exact for planar data; the standard way to build a DEM from survey points or breaklines.
    /// </summary>
    public static RasterGrid Tin(IReadOnlyList<Vec3> points, RasterGrid template)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(template);
        var xy = new Vec2[points.Count];
        for (int i = 0; i < xy.Length; i++) xy[i] = points[i].XY;
        var tin = DelaunayTriangulation.Build(xy);
        var result = template.CreateLike();
        double cs = template.CellSize, top = template.TopY;
        foreach (var t in tin.Triangles)
        {
            Vec2 a = xy[t.A], b = xy[t.B], cpt = xy[t.C];
            double za = points[t.A].Z, zb = points[t.B].Z, zc = points[t.C].Z;
            double minX = Math.Min(a.X, Math.Min(b.X, cpt.X)), maxX = Math.Max(a.X, Math.Max(b.X, cpt.X));
            double minY = Math.Min(a.Y, Math.Min(b.Y, cpt.Y)), maxY = Math.Max(a.Y, Math.Max(b.Y, cpt.Y));
            int c0 = Math.Max(0, (int)Math.Ceiling((minX - template.OriginX) / cs - 0.5));
            int c1 = Math.Min(template.Columns - 1, (int)Math.Floor((maxX - template.OriginX) / cs - 0.5));
            int r0 = Math.Max(0, (int)Math.Ceiling((top - maxY) / cs - 0.5));
            int r1 = Math.Min(template.Rows - 1, (int)Math.Floor((top - minY) / cs - 0.5));
            double det = (b.Y - cpt.Y) * (a.X - cpt.X) + (cpt.X - b.X) * (a.Y - cpt.Y);
            if (Math.Abs(det) < 1e-300) continue;
            double inv = 1 / det;
            for (int r = r0; r <= r1; r++)
            {
                double y = template.RowCenterY(r);
                for (int c = c0; c <= c1; c++)
                {
                    double x = template.ColumnCenterX(c);
                    double u = ((b.Y - cpt.Y) * (x - cpt.X) + (cpt.X - b.X) * (y - cpt.Y)) * inv;
                    double v = ((cpt.Y - a.Y) * (x - cpt.X) + (a.X - cpt.X) * (y - cpt.Y)) * inv;
                    double w = 1 - u - v;
                    const double tol = -1e-10;
                    if (u < tol || v < tol || w < tol) continue;
                    result.Data[r * template.Columns + c] = (float)(u * za + v * zb + w * zc);
                }
            }
        }
        return result;
    }

    /// <summary>TIN interpolation onto a new grid covering the samples' bounding box.</summary>
    public static RasterGrid Tin(IReadOnlyList<Vec3> points, double cellSize, int? epsg = null) =>
        Tin(points, RasterGrid.Create(Extent(points), cellSize, epsg: epsg));

    private static BoundingBox2 Extent(IReadOnlyList<Vec3> points)
    {
        var b = BoundingBox2.Empty;
        foreach (var p in points) b = b.Include(p.XY);
        if (b.IsEmpty) throw new ArgumentException("At least one sample point is required.", nameof(points));
        return b;
    }
}
