using CivilEngineering.GIS.Raster;

namespace CivilEngineering.Hydrology.Watershed;

/// <summary>
/// D8 flow directions in the ESRI encoding: 1 = E, 2 = SE, 4 = S, 8 = SW, 16 = W, 32 = NW, 64 = N, 128 = NE,
/// 0 = no downstream cell (outlet at the grid edge or next to NoData, or a NoData cell).
/// </summary>
public sealed class FlowDirectionGrid
{
    internal static readonly int[] Dc = [1, 1, 0, -1, -1, -1, 0, 1];
    internal static readonly int[] Dr = [0, 1, 1, 1, 0, -1, -1, -1];
    internal static readonly byte[] Codes = [1, 2, 4, 8, 16, 32, 64, 128];

    /// <summary>Direction code per cell, row-major, row 0 = top (same layout as <see cref="RasterGrid.Data"/>).</summary>
    public byte[] Directions { get; }

    /// <summary>Grid geometry (a copy of the DEM's geometry; values are the conditioned elevations used for routing).</summary>
    public RasterGrid Dem { get; }

    /// <summary>Number of columns.</summary>
    public int Columns => Dem.Columns;
    /// <summary>Number of rows.</summary>
    public int Rows => Dem.Rows;

    internal readonly int[] Downstream;

    internal FlowDirectionGrid(RasterGrid dem, byte[] dirs)
    {
        Dem = dem;
        Directions = dirs;
        Downstream = new int[dirs.Length];
        for (int i = 0; i < dirs.Length; i++)
        {
            int k = CodeIndex(dirs[i]);
            if (k < 0) { Downstream[i] = -1; continue; }
            int c = i % dem.Columns + Dc[k], r = i / dem.Columns + Dr[k];
            Downstream[i] = dem.InBounds(c, r) ? r * dem.Columns + c : -1;
        }
    }

    /// <summary>Linear index of the downstream cell, or −1.</summary>
    public int DownstreamOf(int index) => Downstream[index];

    /// <summary>Distance (CRS units) from a cell centre to its downstream neighbour (Δx or √2·Δx), 0 for outlets.</summary>
    public double StepLength(int index)
    {
        byte d = Directions[index];
        if (d == 0) return 0;
        return (d & (2 | 8 | 32 | 128)) != 0 ? Dem.CellSize * Math.Sqrt(2) : Dem.CellSize;
    }

    /// <summary>Direction codes as a raster (for display).</summary>
    public RasterGrid ToRaster()
    {
        var g = Dem.CreateLike(noData: 255);
        for (int i = 0; i < Directions.Length; i++) g.Data[i] = Dem.IsNoData(Dem.Data[i]) ? 255 : Directions[i];
        return g;
    }

    internal static int CodeIndex(byte code) => code switch
    {
        1 => 0, 2 => 1, 4 => 2, 8 => 3, 16 => 4, 32 => 5, 64 => 6, 128 => 7, _ => -1,
    };

    /// <summary>Upstream-to-downstream topological order of valid cells (Kahn's algorithm).</summary>
    internal int[] TopologicalOrder(Func<int, bool>? include = null)
    {
        int n = Directions.Length;
        var indeg = new int[n];
        for (int i = 0; i < n; i++)
        {
            if (!Valid(i) || (include is not null && !include(i))) continue;
            int d = Downstream[i];
            if (d >= 0 && (include is null || include(d))) indeg[d]++;
        }
        var order = new List<int>(n);
        var queue = new Queue<int>();
        for (int i = 0; i < n; i++)
            if (Valid(i) && (include is null || include(i)) && indeg[i] == 0) queue.Enqueue(i);
        while (queue.Count > 0)
        {
            int c = queue.Dequeue();
            order.Add(c);
            int d = Downstream[c];
            if (d >= 0 && (include is null || include(d)) && --indeg[d] == 0) queue.Enqueue(d);
        }
        return [.. order];
    }

    internal bool Valid(int i) => !Dem.IsNoData(Dem.Data[i]);
}

/// <summary>
/// DEM hydrological conditioning and D8 flow routing (O'Callaghan &amp; Mark 1984; Jenson &amp; Domingue 1988).
/// </summary>
public static class FlowRouting
{
    /// <summary>
    /// Fills depressions with the Priority-Flood algorithm (Barnes, Lehman &amp; Mulla 2014, Computers &amp; Geosciences 62:117–127).
    /// With <paramref name="epsilon"/> enabled (Priority-Flood+ε) every filled cell is raised by the smallest float increment above
    /// its spill neighbour, so flats keep a drainage gradient and D8 needs no flat resolution. Edge cells and cells next to NoData
    /// are outlets. O(n log n).
    /// </summary>
    /// <param name="dem">Elevation grid, metres.</param>
    /// <param name="epsilon">Impose a minimal gradient on filled areas (default true).</param>
    public static RasterGrid FillDepressions(RasterGrid dem, bool epsilon = true)
    {
        ArgumentNullException.ThrowIfNull(dem);
        var z = dem.Clone();
        var data = z.Data;
        int cols = dem.Columns, rows = dem.Rows, n = data.Length;
        var closed = new bool[n];
        var open = new PriorityQueue<int, float>(Math.Max(16, 2 * (cols + rows)));
        var pit = new Queue<int>();
        for (int i = 0; i < n; i++)
        {
            if (z.IsNoData(data[i])) { closed[i] = true; continue; }
            int c = i % cols, r = i / cols;
            bool seed = c == 0 || r == 0 || c == cols - 1 || r == rows - 1;
            if (!seed)
                for (int k = 0; k < 8 && !seed; k++)
                    if (z.IsNoData(data[(r + FlowDirectionGrid.Dr[k]) * cols + c + FlowDirectionGrid.Dc[k]])) seed = true;
            if (seed)
            {
                closed[i] = true;
                open.Enqueue(i, data[i]);
            }
        }
        while (open.Count > 0 || pit.Count > 0)
        {
            int c0 = pit.Count > 0 ? pit.Dequeue() : open.Dequeue();
            float zc = data[c0];
            int cc = c0 % cols, rr = c0 / cols;
            for (int k = 0; k < 8; k++)
            {
                int nc = cc + FlowDirectionGrid.Dc[k], nr = rr + FlowDirectionGrid.Dr[k];
                if ((uint)nc >= (uint)cols || (uint)nr >= (uint)rows) continue;
                int ni = nr * cols + nc;
                if (closed[ni]) continue;
                closed[ni] = true;
                float spill = epsilon ? MathF.BitIncrement(zc) : zc;
                if (data[ni] <= spill)
                {
                    data[ni] = spill;
                    pit.Enqueue(ni);
                }
                else open.Enqueue(ni, data[ni]);
            }
        }
        return z;
    }

    /// <summary>Depth of each filled depression (filled − original), metres; 0 outside depressions.</summary>
    public static RasterGrid DepressionDepth(RasterGrid dem, RasterGrid filled) =>
        RasterGrid.Combine(filled, dem, static (f, o) => Math.Max(0, f - o));

    /// <summary>
    /// D8 flow direction: each cell drains to the neighbour with the steepest descent (drop / distance, diagonals √2·Δx).
    /// Cells without a lower neighbour inside flats are routed towards draining cells of equal elevation (breadth-first,
    /// Jenson &amp; Domingue 1988); cells on the grid edge or next to NoData without a lower neighbour become outlets (code 0).
    /// Run <see cref="FillDepressions"/> first.
    /// </summary>
    public static FlowDirectionGrid D8(RasterGrid filledDem)
    {
        ArgumentNullException.ThrowIfNull(filledDem);
        var dem = filledDem;
        int cols = dem.Columns, rows = dem.Rows, n = dem.Length;
        var dirs = new byte[n];
        var data = dem.Data;
        double diag = Math.Sqrt(2);
        Parallel.For(0, rows, r =>
        {
            for (int c = 0; c < cols; c++)
            {
                int i = r * cols + c;
                float zc = data[i];
                if (dem.IsNoData(zc)) continue;
                double best = 0;
                int bestK = -1;
                for (int k = 0; k < 8; k++)
                {
                    int nc = c + FlowDirectionGrid.Dc[k], nr = r + FlowDirectionGrid.Dr[k];
                    if ((uint)nc >= (uint)cols || (uint)nr >= (uint)rows) continue;
                    float zn = data[nr * cols + nc];
                    if (dem.IsNoData(zn)) continue;
                    double slope = (zc - zn) / ((k & 1) == 1 ? diag : 1.0);
                    if (slope > best) { best = slope; bestK = k; }
                }
                if (bestK >= 0) dirs[i] = FlowDirectionGrid.Codes[bestK];
            }
        });

        // Flat resolution: breadth-first from draining cells into undrained interior cells of equal elevation.
        var queue = new Queue<int>();
        var isOutlet = new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (dem.IsNoData(data[i])) continue;
            if (dirs[i] != 0) { queue.Enqueue(i); continue; }
            int c = i % cols, r = i / cols;
            bool border = c == 0 || r == 0 || c == cols - 1 || r == rows - 1;
            for (int k = 0; k < 8 && !border; k++)
                if (dem.IsNoData(data[(r + FlowDirectionGrid.Dr[k]) * cols + c + FlowDirectionGrid.Dc[k]])) border = true;
            if (border) { isOutlet[i] = true; queue.Enqueue(i); }
        }
        while (queue.Count > 0)
        {
            int p = queue.Dequeue();
            int pc = p % cols, pr = p / cols;
            for (int k = 0; k < 8; k++)
            {
                int nc = pc + FlowDirectionGrid.Dc[k], nr = pr + FlowDirectionGrid.Dr[k];
                if ((uint)nc >= (uint)cols || (uint)nr >= (uint)rows) continue;
                int q = nr * cols + nc;
                if (dirs[q] != 0 || isOutlet[q] || dem.IsNoData(data[q]) || data[q] != data[p]) continue;
                // q drains to p: direction from q to p is the opposite of k.
                dirs[q] = FlowDirectionGrid.Codes[(k + 4) % 8];
                queue.Enqueue(q);
            }
        }
        return new FlowDirectionGrid(dem.Clone(), dirs);
    }

    /// <summary>
    /// Flow accumulation: number of cells (including itself) draining through each cell, or the sum of
    /// <paramref name="weights"/> (e.g. runoff depth) when given. Computed in topological order, O(n).
    /// </summary>
    public static RasterGrid Accumulation(FlowDirectionGrid directions, RasterGrid? weights = null)
    {
        ArgumentNullException.ThrowIfNull(directions);
        if (weights is not null && !weights.SameGeometry(directions.Dem)) throw new ArgumentException("Weights must share the DEM geometry.", nameof(weights));
        var acc = new double[directions.Directions.Length];
        foreach (int i in directions.TopologicalOrder())
        {
            double w = 1;
            if (weights is not null)
            {
                float v = weights.Data[i];
                w = weights.IsNoData(v) ? 0 : v;
            }
            acc[i] += w;
            int d = directions.Downstream[i];
            if (d >= 0) acc[d] += acc[i];
        }
        var g = directions.Dem.CreateLike();
        for (int i = 0; i < acc.Length; i++) if (directions.Valid(i)) g.Data[i] = (float)acc[i];
        return g;
    }
}
