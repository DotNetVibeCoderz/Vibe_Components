using System.Runtime.CompilerServices;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Features;

namespace CivilEngineering.GIS.Raster;

/// <summary>Resampling kernels.</summary>
public enum ResampleMethod
{
    /// <summary>Value of the source cell containing the target cell centre (categorical data).</summary>
    Nearest,
    /// <summary>Bilinear interpolation between the four nearest source cell centres (continuous data).</summary>
    Bilinear,
    /// <summary>Mean of the source cells whose centres fall in the target cell (aggregation when coarsening).</summary>
    Average,
}

/// <summary>Summary statistics of the valid (non-NoData) cells of a raster.</summary>
/// <param name="Count">Number of valid cells.</param>
/// <param name="NoDataCount">Number of NoData cells.</param>
/// <param name="Min">Minimum value.</param>
/// <param name="Max">Maximum value.</param>
/// <param name="Mean">Arithmetic mean.</param>
/// <param name="StandardDeviation">Population standard deviation.</param>
/// <param name="Sum">Sum of values.</param>
public sealed record RasterStatistics(long Count, long NoDataCount, double Min, double Max, double Mean, double StandardDeviation, double Sum);

/// <summary>A histogram of raster values.</summary>
/// <param name="BinEdges">Bin edges (length = bins + 1).</param>
/// <param name="Counts">Cell count per bin.</param>
public sealed record RasterHistogram(double[] BinEdges, long[] Counts);

/// <summary>
/// A single-band, north-up raster with square cells (the in-memory model of a DEM, DSM, DTM, NDVI image or
/// any gridded field). Values are <see cref="float"/> stored row-major with row 0 at the <b>top (north)</b>
/// edge, matching ESRI ASCII Grid and GeoTIFF order. The origin (<see cref="OriginX"/>, <see cref="OriginY"/>)
/// is the <b>lower-left corner</b> of the grid (ESRI <c>xllcorner/yllcorner</c>). Coordinates and
/// <see cref="CellSize"/> are in CRS units (metres for projected grids).
/// </summary>
public sealed class RasterGrid
{
    /// <summary>Number of columns (x direction).</summary>
    public int Columns { get; }
    /// <summary>Number of rows (y direction).</summary>
    public int Rows { get; }
    /// <summary>X of the lower-left corner.</summary>
    public double OriginX { get; }
    /// <summary>Y of the lower-left corner.</summary>
    public double OriginY { get; }
    /// <summary>Cell edge length (CRS units, usually metres).</summary>
    public double CellSize { get; }
    /// <summary>Sentinel value for missing cells. NaN is also always treated as NoData.</summary>
    public float NoData { get; }
    /// <summary>Optional EPSG code of the grid coordinates.</summary>
    public int? Epsg { get; init; }
    /// <summary>Cell values, row-major, row 0 at the top. Length = Columns × Rows.</summary>
    public float[] Data { get; }

    /// <summary>Creates a raster. When <paramref name="data"/> is null the grid is filled with <paramref name="noData"/>.</summary>
    /// <exception cref="ArgumentException">Non-positive dimensions or cell size, or data of the wrong length.</exception>
    public RasterGrid(int columns, int rows, double originX, double originY, double cellSize, float noData = -9999f, float[]? data = null, int? epsg = null)
    {
        if (columns <= 0 || rows <= 0) throw new ArgumentException("Raster must have at least one column and one row.", nameof(columns));
        if (!(cellSize > 0) || !double.IsFinite(cellSize)) throw new ArgumentException("Cell size must be a positive finite number.", nameof(cellSize));
        if ((long)columns * rows > Array.MaxLength) throw new ArgumentException("Raster is too large for a single array.", nameof(columns));
        Columns = columns;
        Rows = rows;
        OriginX = originX;
        OriginY = originY;
        CellSize = cellSize;
        NoData = noData;
        Epsg = epsg;
        if (data is null)
        {
            Data = new float[columns * rows];
            Array.Fill(Data, noData);
        }
        else
        {
            if (data.Length != columns * rows) throw new ArgumentException($"Data length {data.Length} does not match {columns}×{rows}.", nameof(data));
            Data = data;
        }
    }

    /// <summary>Creates a raster covering <paramref name="extent"/> (expanded to whole cells) with the given cell size.</summary>
    public static RasterGrid Create(BoundingBox2 extent, double cellSize, float fill = -9999f, float noData = -9999f, int? epsg = null)
    {
        if (extent.IsEmpty) throw new ArgumentException("Extent is empty.", nameof(extent));
        if (!(cellSize > 0)) throw new ArgumentException("Cell size must be positive.", nameof(cellSize));
        int cols = Math.Max(1, (int)Math.Ceiling(extent.Width / cellSize - 1e-9));
        int rows = Math.Max(1, (int)Math.Ceiling(extent.Height / cellSize - 1e-9));
        var g = new RasterGrid(cols, rows, extent.Min.X, extent.Min.Y, cellSize, noData, null, epsg);
        if (fill != noData) Array.Fill(g.Data, fill);
        return g;
    }

    /// <summary>Creates a raster by evaluating f(x, y) at every cell centre (parallel over rows).</summary>
    public static RasterGrid FromFunction(int columns, int rows, double originX, double originY, double cellSize, Func<double, double, double> f, int? epsg = null)
    {
        ArgumentNullException.ThrowIfNull(f);
        var g = new RasterGrid(columns, rows, originX, originY, cellSize, -9999f, new float[columns * rows], epsg);
        Parallel.For(0, rows, r =>
        {
            double y = g.RowCenterY(r);
            int o = r * columns;
            for (int c = 0; c < columns; c++) g.Data[o + c] = (float)f(g.ColumnCenterX(c), y);
        });
        return g;
    }

    /// <summary>Total cell count.</summary>
    public int Length => Data.Length;
    /// <summary>Grid width in CRS units.</summary>
    public double Width => Columns * CellSize;
    /// <summary>Grid height in CRS units.</summary>
    public double Height => Rows * CellSize;
    /// <summary>Area of one cell (CRS units², m² for projected grids).</summary>
    public double CellArea => CellSize * CellSize;
    /// <summary>Bounding box of the grid.</summary>
    public BoundingBox2 Extent => new(new Vec2(OriginX, OriginY), new Vec2(OriginX + Width, OriginY + Height));
    /// <summary>Y of the top edge.</summary>
    public double TopY => OriginY + Rows * CellSize;

    /// <summary>Value at a column/row (row 0 = top).</summary>
    public float this[int column, int row]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Data[row * Columns + column];
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Data[row * Columns + column] = value;
    }

    /// <summary>Linear index of a column/row.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Index(int column, int row) => row * Columns + column;

    /// <summary>True if (column, row) is inside the grid.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool InBounds(int column, int row) => (uint)column < (uint)Columns && (uint)row < (uint)Rows;

    /// <summary>True if the value is the NoData sentinel or NaN.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsNoData(float value) => value == NoData || float.IsNaN(value);

    /// <summary>True if the cell holds a valid value.</summary>
    public bool HasValue(int column, int row) => !IsNoData(this[column, row]);

    /// <summary>X of the centre of a column.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ColumnCenterX(int column) => OriginX + (column + 0.5) * CellSize;

    /// <summary>Y of the centre of a row (row 0 = top).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double RowCenterY(int row) => OriginY + (Rows - row - 0.5) * CellSize;

    /// <summary>World coordinate of a cell centre.</summary>
    public Vec2 CellCenter(int column, int row) => new(ColumnCenterX(column), RowCenterY(row));

    /// <summary>Cell containing a world position (may be out of bounds; check with <see cref="InBounds"/>).</summary>
    public (int Column, int Row) CellOf(double x, double y) =>
        ((int)Math.Floor((x - OriginX) / CellSize), (int)Math.Floor((TopY - y) / CellSize));

    /// <summary>Cell containing a world position, if inside the grid.</summary>
    public bool TryGetCell(double x, double y, out int column, out int row)
    {
        (column, row) = CellOf(x, y);
        return InBounds(column, row);
    }

    /// <summary>Value of the cell containing (x, y), or null when outside or NoData.</summary>
    public double? Sample(double x, double y)
    {
        if (!TryGetCell(x, y, out int c, out int r)) return null;
        float v = this[c, r];
        return IsNoData(v) ? null : v;
    }

    /// <summary>
    /// Bilinear interpolation between the four surrounding cell centres. Near the border the nearest
    /// centres are clamped; NoData neighbours are dropped and the remaining weights renormalised.
    /// Returns null outside the grid or when all four neighbours are NoData.
    /// </summary>
    public double? SampleBilinear(double x, double y)
    {
        if (x < OriginX || x > OriginX + Width || y < OriginY || y > TopY) return null;
        double fx = (x - OriginX) / CellSize - 0.5;
        double fy = (TopY - y) / CellSize - 0.5;
        int c0 = (int)Math.Floor(fx), r0 = (int)Math.Floor(fy);
        double tx = fx - c0, ty = fy - r0;
        int c1 = Math.Min(c0 + 1, Columns - 1), r1 = Math.Min(r0 + 1, Rows - 1);
        c0 = Math.Max(c0, 0); r0 = Math.Max(r0, 0);
        if (fx < 0) tx = 0;
        if (fy < 0) ty = 0;
        double sum = 0, w = 0;
        Acc(c0, r0, (1 - tx) * (1 - ty));
        Acc(c1, r0, tx * (1 - ty));
        Acc(c0, r1, (1 - tx) * ty);
        Acc(c1, r1, tx * ty);
        return w > 1e-12 ? sum / w : null;

        void Acc(int c, int r, double wt)
        {
            if (wt <= 0) return;
            float v = this[c, r];
            if (IsNoData(v)) return;
            sum += v * wt;
            w += wt;
        }
    }

    /// <summary>Deep copy.</summary>
    public RasterGrid Clone() => new(Columns, Rows, OriginX, OriginY, CellSize, NoData, (float[])Data.Clone(), Epsg);

    /// <summary>A grid with the same geometry, filled with <paramref name="fill"/> (default NoData).</summary>
    public RasterGrid CreateLike(float? fill = null, float? noData = null)
    {
        float nd = noData ?? NoData;
        var g = new RasterGrid(Columns, Rows, OriginX, OriginY, CellSize, nd, null, Epsg);
        if (fill is float f && f != nd) Array.Fill(g.Data, f);
        return g;
    }

    /// <summary>True if both grids have identical dimensions, origin and cell size.</summary>
    public bool SameGeometry(RasterGrid other) =>
        other.Columns == Columns && other.Rows == Rows && other.CellSize == CellSize &&
        Math.Abs(other.OriginX - OriginX) < 1e-9 * Math.Max(1, CellSize) && Math.Abs(other.OriginY - OriginY) < 1e-9 * Math.Max(1, CellSize);

    /// <summary>Copies the row as a new array (row 0 = top).</summary>
    public float[] GetRow(int row) => Data.AsSpan(row * Columns, Columns).ToArray();

    /// <summary>Values as [row, column] (row 0 = top) with NoData mapped to NaN — convenient for heat maps.</summary>
    public double[,] ToArray2D()
    {
        var a = new double[Rows, Columns];
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Columns; c++)
            {
                float v = Data[r * Columns + c];
                a[r, c] = IsNoData(v) ? double.NaN : v;
            }
        return a;
    }

    /// <summary>Statistics of the valid cells.</summary>
    public RasterStatistics Statistics()
    {
        long n = 0, nd = 0;
        double sum = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (float v in Data)
        {
            if (IsNoData(v)) { nd++; continue; }
            n++; sum += v;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        if (n == 0) return new RasterStatistics(0, nd, double.NaN, double.NaN, double.NaN, double.NaN, 0);
        double mean = sum / n, ss = 0;
        foreach (float v in Data) if (!IsNoData(v)) ss += (v - mean) * (v - mean);
        return new RasterStatistics(n, nd, min, max, mean, Math.Sqrt(ss / n), sum);
    }

    /// <summary>Histogram of the valid cells with equal-width bins between min and max.</summary>
    public RasterHistogram Histogram(int bins = 20)
    {
        if (bins < 1) throw new ArgumentException("bins must be at least 1.", nameof(bins));
        var s = Statistics();
        var edges = new double[bins + 1];
        var counts = new long[bins];
        if (s.Count == 0) return new RasterHistogram(edges, counts);
        double width = (s.Max - s.Min) / bins;
        for (int i = 0; i <= bins; i++) edges[i] = s.Min + i * width;
        foreach (float v in Data)
        {
            if (IsNoData(v)) continue;
            int b = width > 0 ? (int)((v - s.Min) / width) : 0;
            counts[Math.Clamp(b, 0, bins - 1)]++;
        }
        return new RasterHistogram(edges, counts);
    }

    /// <summary>Resamples to a new cell size covering the same extent.</summary>
    public RasterGrid Resample(double newCellSize, ResampleMethod method = ResampleMethod.Bilinear)
    {
        if (!(newCellSize > 0)) throw new ArgumentException("Cell size must be positive.", nameof(newCellSize));
        int cols = Math.Max(1, (int)Math.Round(Width / newCellSize));
        int rows = Math.Max(1, (int)Math.Round(Height / newCellSize));
        var target = new RasterGrid(cols, rows, OriginX, OriginY, newCellSize, NoData, null, Epsg);
        return ResampleTo(target, method);
    }

    /// <summary>Resamples this grid onto the geometry of <paramref name="template"/> (values of the template are ignored).</summary>
    public RasterGrid ResampleTo(RasterGrid template, ResampleMethod method = ResampleMethod.Bilinear)
    {
        ArgumentNullException.ThrowIfNull(template);
        var t = new RasterGrid(template.Columns, template.Rows, template.OriginX, template.OriginY, template.CellSize, NoData, null, Epsg);
        if (method == ResampleMethod.Average)
        {
            var sum = new double[t.Length];
            var cnt = new int[t.Length];
            for (int r = 0; r < Rows; r++)
            {
                double y = RowCenterY(r);
                for (int c = 0; c < Columns; c++)
                {
                    float v = Data[r * Columns + c];
                    if (IsNoData(v)) continue;
                    if (!t.TryGetCell(ColumnCenterX(c), y, out int tc, out int tr)) continue;
                    int i = tr * t.Columns + tc;
                    sum[i] += v; cnt[i]++;
                }
            }
            for (int i = 0; i < t.Length; i++)
            {
                if (cnt[i] > 0) t.Data[i] = (float)(sum[i] / cnt[i]);
                else
                {
                    // Finer target than source: fall back to the containing cell.
                    var p = t.CellCenter(i % t.Columns, i / t.Columns);
                    t.Data[i] = Sample(p.X, p.Y) is double d ? (float)d : NoData;
                }
            }
            return t;
        }
        Parallel.For(0, t.Rows, r =>
        {
            double y = t.RowCenterY(r);
            for (int c = 0; c < t.Columns; c++)
            {
                double x = t.ColumnCenterX(c);
                double? v = method == ResampleMethod.Nearest ? Sample(x, y) : SampleBilinear(x, y);
                t.Data[r * t.Columns + c] = v is double d ? (float)d : NoData;
            }
        });
        return t;
    }

    /// <summary>
    /// Extracts the cells whose centres fall inside <paramref name="box"/> (snapped to this grid, so no resampling).
    /// </summary>
    /// <exception cref="ArgumentException">The box does not overlap the grid.</exception>
    public RasterGrid Clip(BoundingBox2 box)
    {
        int c0 = Math.Max(0, (int)Math.Ceiling((box.Min.X - OriginX) / CellSize - 0.5));
        int c1 = Math.Min(Columns - 1, (int)Math.Floor((box.Max.X - OriginX) / CellSize - 0.5));
        int r0 = Math.Max(0, (int)Math.Ceiling((TopY - box.Max.Y) / CellSize - 0.5));
        int r1 = Math.Min(Rows - 1, (int)Math.Floor((TopY - box.Min.Y) / CellSize - 0.5));
        if (c1 < c0 || r1 < r0) throw new ArgumentException("Clip box does not contain any cell centre of the raster.", nameof(box));
        int cols = c1 - c0 + 1, rows = r1 - r0 + 1;
        var data = new float[cols * rows];
        for (int r = 0; r < rows; r++) Array.Copy(Data, (r0 + r) * Columns + c0, data, r * cols, cols);
        return new RasterGrid(cols, rows, OriginX + c0 * CellSize, TopY - (r1 + 1) * CellSize, CellSize, NoData, data, Epsg);
    }

    /// <summary>Clips to the polygon's bounding box and sets cells whose centres lie outside the polygon to NoData.</summary>
    public RasterGrid Clip(GeoGeometry polygon)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        var g = Clip(polygon.Bounds);
        Parallel.For(0, g.Rows, r =>
        {
            double y = g.RowCenterY(r);
            for (int c = 0; c < g.Columns; c++)
                if (!polygon.Contains(new Vec2(g.ColumnCenterX(c), y))) g.Data[r * g.Columns + c] = g.NoData;
        });
        return g;
    }

    /// <summary>Applies f to every valid cell (NoData stays NoData). Map algebra "local" operation.</summary>
    public RasterGrid Map(Func<float, float> f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var r = CreateLike();
        var src = Data;
        var dst = r.Data;
        for (int i = 0; i < src.Length; i++)
        {
            float v = src[i];
            dst[i] = IsNoData(v) ? NoData : f(v);
        }
        return r;
    }

    /// <summary>Combines two grids of identical geometry cell by cell; NoData in either input yields NoData.</summary>
    /// <exception cref="ArgumentException">The grids differ in geometry.</exception>
    public static RasterGrid Combine(RasterGrid a, RasterGrid b, Func<float, float, float> f)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ArgumentNullException.ThrowIfNull(f);
        if (!a.SameGeometry(b)) throw new ArgumentException("Rasters must have the same dimensions, origin and cell size.", nameof(b));
        var r = a.CreateLike();
        for (int i = 0; i < a.Data.Length; i++)
        {
            float va = a.Data[i], vb = b.Data[i];
            r.Data[i] = a.IsNoData(va) || b.IsNoData(vb) ? a.NoData : f(va, vb);
        }
        return r;
    }

    /// <summary>Cell-wise sum.</summary>
    public static RasterGrid operator +(RasterGrid a, RasterGrid b) => Combine(a, b, static (x, y) => x + y);
    /// <summary>Cell-wise difference.</summary>
    public static RasterGrid operator -(RasterGrid a, RasterGrid b) => Combine(a, b, static (x, y) => x - y);
    /// <summary>Cell-wise product.</summary>
    public static RasterGrid operator *(RasterGrid a, RasterGrid b) => Combine(a, b, static (x, y) => x * y);
    /// <summary>Cell-wise quotient (division by zero gives NoData).</summary>
    public static RasterGrid operator /(RasterGrid a, RasterGrid b)
    {
        float nd = a.NoData;
        return Combine(a, b, (x, y) => y == 0 ? nd : x / y);
    }
    /// <summary>Adds a scalar to every valid cell.</summary>
    public static RasterGrid operator +(RasterGrid a, float s) => a.Map(v => v + s);
    /// <summary>Subtracts a scalar from every valid cell.</summary>
    public static RasterGrid operator -(RasterGrid a, float s) => a.Map(v => v - s);
    /// <summary>Multiplies every valid cell by a scalar.</summary>
    public static RasterGrid operator *(RasterGrid a, float s) => a.Map(v => v * s);
    /// <summary>Divides every valid cell by a scalar.</summary>
    public static RasterGrid operator /(RasterGrid a, float s) => a.Map(v => v / s);

    /// <summary>
    /// Conditional map algebra (like <c>Con</c> in ArcGIS): where <paramref name="condition"/> holds take
    /// <paramref name="ifTrue"/>, else <paramref name="ifFalse"/> (NoData when null).
    /// </summary>
    public RasterGrid Where(Func<float, bool> condition, float ifTrue, float? ifFalse = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        float nd = NoData;
        return Map(v => condition(v) ? ifTrue : ifFalse ?? nd);
    }

    /// <summary>Replaces NoData cells by a constant.</summary>
    public RasterGrid FillNoData(float value)
    {
        var r = Clone();
        for (int i = 0; i < r.Data.Length; i++) if (IsNoData(r.Data[i])) r.Data[i] = value;
        return r;
    }

    /// <summary>
    /// Fills NoData holes by repeated 8-neighbour averaging from the hole boundary inwards (a simple
    /// "nearest-ring" inpainting). Each pass fills every NoData cell that has at least one valid neighbour.
    /// </summary>
    /// <param name="maxPasses">Maximum number of passes (each pass grows fills by one cell).</param>
    public RasterGrid FillGaps(int maxPasses = int.MaxValue)
    {
        var cur = Clone();
        var next = (float[])cur.Data.Clone();
        var frontier = new List<int>();
        for (int i = 0; i < cur.Data.Length; i++) if (IsNoData(cur.Data[i])) frontier.Add(i);
        if (frontier.Count == cur.Data.Length) return cur;
        var remaining = new List<int>();
        for (int pass = 0; pass < maxPasses && frontier.Count > 0; pass++)
        {
            remaining.Clear();
            bool any = false;
            foreach (int i in frontier)
            {
                int c = i % Columns, r = i / Columns;
                double s = 0; int n = 0;
                for (int dr = -1; dr <= 1; dr++)
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0) continue;
                        int cc = c + dc, rr = r + dr;
                        if (!InBounds(cc, rr)) continue;
                        float v = cur.Data[rr * Columns + cc];
                        if (IsNoData(v)) continue;
                        s += v; n++;
                    }
                if (n > 0) { next[i] = (float)(s / n); any = true; }
                else remaining.Add(i);
            }
            Array.Copy(next, cur.Data, next.Length);
            (frontier, remaining) = (remaining, frontier);
            if (!any) break;
        }
        return cur;
    }

    /// <summary>Number of valid cells times cell area (CRS units²).</summary>
    public double ValidArea() => Statistics().Count * CellArea;

    /// <inheritdoc />
    public override string ToString() => $"RasterGrid {Columns}×{Rows} @ {CellSize} (origin {OriginX}, {OriginY}){(Epsg is int e ? $" EPSG:{e}" : "")}";
}
