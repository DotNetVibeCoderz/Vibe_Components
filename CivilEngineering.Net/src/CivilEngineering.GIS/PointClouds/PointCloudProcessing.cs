using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Raster;

namespace CivilEngineering.GIS.PointClouds;

/// <summary>How point values are aggregated into raster cells.</summary>
public enum CellAggregation
{
    /// <summary>Lowest Z (bare-earth estimate).</summary>
    Min,
    /// <summary>Highest Z (surface / canopy top).</summary>
    Max,
    /// <summary>Mean Z.</summary>
    Mean,
    /// <summary>Number of points per cell (density).</summary>
    Count,
    /// <summary>Mean intensity.</summary>
    MeanIntensity,
}

/// <summary>Parameters of the progressive morphological filter (Zhang et al. 2003).</summary>
/// <param name="CellSize">Grid cell size of the minimum surface, metres.</param>
/// <param name="MaxWindowSize">Largest opening window, metres (≈ size of the largest building).</param>
/// <param name="Slope">Terrain slope parameter s (m/m) used to grow the elevation threshold.</param>
/// <param name="InitialDistance">Initial elevation difference threshold dh₀, metres.</param>
/// <param name="MaxDistance">Maximum elevation difference threshold dh_max, metres.</param>
/// <param name="ExponentialWindows">True for window sizes w_k = 2bᵏ + 1 (b = 2), false for linear 2kb + 1 (b = 1).</param>
public sealed record PmfOptions(double CellSize = 1.0, double MaxWindowSize = 20, double Slope = 0.3,
    double InitialDistance = 0.3, double MaxDistance = 3.0, bool ExponentialWindows = true);

/// <summary>LiDAR processing: downsampling, ground filtering and rasterisation to DSM / DTM.</summary>
public static class PointCloudProcessing
{
    /// <summary>
    /// Voxel-grid downsampling: points are bucketed into cubes of edge <paramref name="voxelSize"/> and each occupied
    /// voxel is replaced by the centroid of its points (mean intensity, most frequent class).
    /// </summary>
    public static PointCloud VoxelDownsample(PointCloud cloud, double voxelSize)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        if (!(voxelSize > 0)) throw new ArgumentException("Voxel size must be positive.", nameof(voxelSize));
        if (cloud.Count == 0) return cloud;
        var b = cloud.Bounds;
        var map = new Dictionary<(int, int, int), int>();
        var sx = new List<double>(); var sy = new List<double>(); var sz = new List<double>();
        var si = new List<double>(); var cnt = new List<int>();
        var clsCounts = new List<Dictionary<byte, int>>();
        for (int i = 0; i < cloud.Count; i++)
        {
            var p = cloud.Positions[i];
            var key = ((int)Math.Floor((p.X - b.Min.X) / voxelSize), (int)Math.Floor((p.Y - b.Min.Y) / voxelSize), (int)Math.Floor((p.Z - b.Min.Z) / voxelSize));
            if (!map.TryGetValue(key, out int v))
            {
                v = cnt.Count;
                map[key] = v;
                sx.Add(0); sy.Add(0); sz.Add(0); si.Add(0); cnt.Add(0); clsCounts.Add([]);
            }
            sx[v] += p.X; sy[v] += p.Y; sz[v] += p.Z; si[v] += cloud.Intensity[i]; cnt[v]++;
            var cc = clsCounts[v];
            cc[cloud.Classification[i]] = cc.GetValueOrDefault(cloud.Classification[i]) + 1;
        }
        int n = cnt.Count;
        var pos = new Vec3[n];
        var inten = new ushort[n];
        var cls = new byte[n];
        for (int v = 0; v < n; v++)
        {
            pos[v] = new Vec3(sx[v] / cnt[v], sy[v] / cnt[v], sz[v] / cnt[v]);
            inten[v] = (ushort)Math.Round(si[v] / cnt[v]);
            cls[v] = clsCounts[v].MaxBy(kv => kv.Value).Key;
        }
        return new PointCloud(pos, inten, cls) { Epsg = cloud.Epsg };
    }

    /// <summary>
    /// Simple grid-minimum ground filter: a point is ground (class 2) when it lies within
    /// <paramref name="heightThreshold"/> of the lowest point of its <paramref name="cellSize"/> cell; others become class 1.
    /// Works for gentle terrain and small objects; use <see cref="ClassifyGroundPmf"/> for buildings and slopes.
    /// </summary>
    public static PointCloud ClassifyGroundGridMinimum(PointCloud cloud, double cellSize = 2.0, double heightThreshold = 0.3)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        if (!(cellSize > 0)) throw new ArgumentException("Cell size must be positive.", nameof(cellSize));
        var surface = MinimumSurface(cloud, cellSize, out var cellOf);
        var cls = new byte[cloud.Count];
        for (int i = 0; i < cloud.Count; i++)
            cls[i] = cloud.Positions[i].Z - surface.Data[cellOf[i]] <= heightThreshold ? LasClass.Ground : LasClass.Unclassified;
        return cloud.WithClassification(cls);
    }

    /// <summary>
    /// Progressive morphological filter (Zhang, Chen, Whitman et al. 2003, IEEE TGRS 41(4):872–882).
    /// A minimum-elevation surface is opened (erosion then dilation) with growing square windows w_k; the
    /// elevation threshold grows as dh_k = s·(w_k − w_{k−1})·c + dh₀, capped at dh_max. Points rising more than dh_k
    /// above the opened surface at any step are non-ground (class 1); the rest are ground (class 2).
    /// </summary>
    public static PointCloud ClassifyGroundPmf(PointCloud cloud, PmfOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        var o = options ?? new PmfOptions();
        if (!(o.CellSize > 0) || !(o.MaxWindowSize > 0)) throw new ArgumentException("Cell size and window size must be positive.", nameof(options));
        var surface = MinimumSurface(cloud, o.CellSize, out var cellOf);
        var cur = surface.Data;
        int cols = surface.Columns, rows = surface.Rows;
        var nonGround = new bool[cloud.Count];
        double prevW = 0; // in cells
        for (int step = 0; ; step++)
        {
            double wCells = o.ExponentialWindows ? 2 * Math.Pow(2, step) + 1 : 2 * (step + 1) + 1;
            if (step > 0 && wCells * o.CellSize > o.MaxWindowSize + 1e-9) break;
            int half = (int)(wCells / 2);
            var opened = Dilate(Erode(cur, cols, rows, half), cols, rows, half);
            double dh = step == 0 ? o.InitialDistance : Math.Min(o.Slope * (wCells - prevW) * o.CellSize + o.InitialDistance, o.MaxDistance);
            for (int i = 0; i < cloud.Count; i++)
                if (!nonGround[i] && cloud.Positions[i].Z - opened[cellOf[i]] > dh) nonGround[i] = true;
            cur = opened;
            prevW = wCells;
        }
        var cls = new byte[cloud.Count];
        for (int i = 0; i < cls.Length; i++) cls[i] = nonGround[i] ? LasClass.Unclassified : LasClass.Ground;
        return cloud.WithClassification(cls);
    }

    /// <summary>
    /// Rasterises points to a grid aligned on <paramref name="cellSize"/> covering the cloud's XY extent.
    /// Empty cells are NoData (call <see cref="RasterGrid.FillGaps"/> to interpolate them).
    /// </summary>
    /// <param name="cloud">Input points.</param>
    /// <param name="cellSize">Cell size, CRS units.</param>
    /// <param name="aggregation">Aggregation of points per cell.</param>
    /// <param name="classes">When given, only points of these classes are used.</param>
    public static RasterGrid Rasterize(PointCloud cloud, double cellSize, CellAggregation aggregation = CellAggregation.Max, params byte[] classes)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        if (!(cellSize > 0)) throw new ArgumentException("Cell size must be positive.", nameof(cellSize));
        if (cloud.Count == 0) throw new ArgumentException("Point cloud is empty.", nameof(cloud));
        var grid = GridFor(cloud, cellSize);
        bool[]? keep = null;
        if (classes is { Length: > 0 })
        {
            keep = new bool[256];
            foreach (byte c in classes) keep[c] = true;
        }
        int n = grid.Length;
        var acc = new double[n];
        var count = new int[n];
        bool isMin = aggregation == CellAggregation.Min, isMax = aggregation == CellAggregation.Max;
        if (isMin) Array.Fill(acc, double.PositiveInfinity);
        if (isMax) Array.Fill(acc, double.NegativeInfinity);
        for (int i = 0; i < cloud.Count; i++)
        {
            if (keep is not null && !keep[cloud.Classification[i]]) continue;
            var p = cloud.Positions[i];
            int idx = CellIndex(grid, p);
            count[idx]++;
            switch (aggregation)
            {
                case CellAggregation.Min: if (p.Z < acc[idx]) acc[idx] = p.Z; break;
                case CellAggregation.Max: if (p.Z > acc[idx]) acc[idx] = p.Z; break;
                case CellAggregation.Mean: acc[idx] += p.Z; break;
                case CellAggregation.MeanIntensity: acc[idx] += cloud.Intensity[i]; break;
            }
        }
        for (int i = 0; i < n; i++)
        {
            if (aggregation == CellAggregation.Count) { grid.Data[i] = count[i]; continue; }
            if (count[i] == 0) continue;
            grid.Data[i] = (float)(aggregation is CellAggregation.Mean or CellAggregation.MeanIntensity ? acc[i] / count[i] : acc[i]);
        }
        return grid;
    }

    /// <summary>Digital Surface Model: highest return per cell, gaps filled by neighbour averaging.</summary>
    public static RasterGrid ToDsm(PointCloud cloud, double cellSize) =>
        Rasterize(cloud, cellSize, CellAggregation.Max).FillGaps();

    /// <summary>
    /// Digital Terrain Model: mean elevation of ground-class points per cell (class 2), gaps under buildings and
    /// vegetation filled by neighbour averaging. Classify the cloud first (e.g. <see cref="ClassifyGroundPmf"/>).
    /// </summary>
    /// <exception cref="ArgumentException">The cloud has no ground points.</exception>
    public static RasterGrid ToDtm(PointCloud cloud, double cellSize)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        bool anyGround = false;
        foreach (byte c in cloud.Classification) if (c == LasClass.Ground) { anyGround = true; break; }
        if (!anyGround) throw new ArgumentException("Point cloud has no ground points (class 2); run a ground filter first.", nameof(cloud));
        return Rasterize(cloud, cellSize, CellAggregation.Mean, LasClass.Ground).FillGaps();
    }

    /// <summary>Canopy / normalised height model nDSM = DSM − DTM (negative values clamped to 0), metres.</summary>
    public static RasterGrid HeightAboveGround(PointCloud classifiedCloud, double cellSize)
    {
        var dsm = ToDsm(classifiedCloud, cellSize);
        var dtm = ToDtm(classifiedCloud, cellSize);
        return RasterGrid.Combine(dsm, dtm, static (s, t) => Math.Max(0, s - t));
    }

    // ---- helpers --------------------------------------------------------------------------------------

    private static RasterGrid GridFor(PointCloud cloud, double cellSize)
    {
        var b = cloud.Bounds;
        double ox = Math.Floor(b.Min.X / cellSize) * cellSize, oy = Math.Floor(b.Min.Y / cellSize) * cellSize;
        int cols = (int)Math.Floor((b.Max.X - ox) / cellSize) + 1;
        int rows = (int)Math.Floor((b.Max.Y - oy) / cellSize) + 1;
        return new RasterGrid(cols, rows, ox, oy, cellSize, -9999f, null, cloud.Epsg);
    }

    private static int CellIndex(RasterGrid g, Vec3 p)
    {
        var (c, r) = g.CellOf(p.X, p.Y);
        c = Math.Clamp(c, 0, g.Columns - 1);
        r = Math.Clamp(r, 0, g.Rows - 1);
        return r * g.Columns + c;
    }

    private static RasterGrid MinimumSurface(PointCloud cloud, double cellSize, out int[] cellOf)
    {
        if (cloud.Count == 0) throw new ArgumentException("Point cloud is empty.", nameof(cloud));
        var g = GridFor(cloud, cellSize);
        cellOf = new int[cloud.Count];
        var min = new float[g.Length];
        Array.Fill(min, float.PositiveInfinity);
        for (int i = 0; i < cloud.Count; i++)
        {
            int idx = CellIndex(g, cloud.Positions[i]);
            cellOf[i] = idx;
            float z = (float)cloud.Positions[i].Z;
            if (z < min[idx]) min[idx] = z;
        }
        for (int i = 0; i < min.Length; i++) g.Data[i] = float.IsPositiveInfinity(min[i]) ? g.NoData : min[i];
        return g.FillGaps();
    }

    /// <summary>Separable square min filter (half-width h cells).</summary>
    internal static float[] Erode(float[] src, int cols, int rows, int h) => Filter(src, cols, rows, h, true);

    /// <summary>Separable square max filter (half-width h cells).</summary>
    internal static float[] Dilate(float[] src, int cols, int rows, int h) => Filter(src, cols, rows, h, false);

    private static float[] Filter(float[] src, int cols, int rows, int h, bool min)
    {
        var tmp = new float[src.Length];
        var dst = new float[src.Length];
        Parallel.For(0, rows, r =>
        {
            int o = r * cols;
            for (int c = 0; c < cols; c++)
            {
                int c0 = Math.Max(0, c - h), c1 = Math.Min(cols - 1, c + h);
                float v = src[o + c0];
                for (int k = c0 + 1; k <= c1; k++) v = min ? Math.Min(v, src[o + k]) : Math.Max(v, src[o + k]);
                tmp[o + c] = v;
            }
        });
        Parallel.For(0, rows, r =>
        {
            int r0 = Math.Max(0, r - h), r1 = Math.Min(rows - 1, r + h);
            for (int c = 0; c < cols; c++)
            {
                float v = tmp[r0 * cols + c];
                for (int k = r0 + 1; k <= r1; k++) v = min ? Math.Min(v, tmp[k * cols + c]) : Math.Max(v, tmp[k * cols + c]);
                dst[r * cols + c] = v;
            }
        });
        return dst;
    }
}
