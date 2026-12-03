using CivilEngineering.GIS.Raster;

namespace CivilEngineering.Hydrology.Flood;

/// <summary>A piecewise-linear time series (values held constant beyond the ends).</summary>
/// <param name="Times">Strictly increasing times, seconds.</param>
/// <param name="Values">Values at the times.</param>
public sealed record TimeSeries(double[] Times, double[] Values)
{
    /// <summary>A constant series.</summary>
    public static TimeSeries Constant(double value) => new([0], [value]);

    /// <summary>Value at time t (linear interpolation).</summary>
    public double ValueAt(double t)
    {
        if (Times.Length == 0) return 0;
        if (t <= Times[0]) return Values[0];
        if (t >= Times[^1]) return Values[^1];
        int i = Array.BinarySearch(Times, t);
        if (i >= 0) return Values[i];
        i = ~i;
        double f = (t - Times[i - 1]) / (Times[i] - Times[i - 1]);
        return Values[i - 1] + f * (Values[i] - Values[i - 1]);
    }

    internal void Validate(string name)
    {
        if (Times.Length != Values.Length || Times.Length == 0) throw new ArgumentException($"{name}: times and values must be non-empty and of equal length.", name);
        for (int i = 1; i < Times.Length; i++)
            if (!(Times[i] > Times[i - 1])) throw new ArgumentException($"{name}: times must be strictly increasing.", name);
    }
}

/// <summary>A point inflow (e.g. a river or culvert discharging onto the floodplain).</summary>
/// <param name="X">X of the inflow location (CRS units).</param>
/// <param name="Y">Y of the inflow location.</param>
/// <param name="Discharge">Inflow hydrograph, m³/s against time in seconds.</param>
public sealed record PointInflow(double X, double Y, TimeSeries Discharge);

/// <summary>Domain boundary treatment.</summary>
public enum FloodBoundary
{
    /// <summary>Reflective walls: no flow leaves the grid.</summary>
    Closed,
    /// <summary>Free outflow at normal depth q = h^(5/3)·√S_b / n across every edge face.</summary>
    FreeOutflow,
}

/// <summary>Options of the local-inertial flood model.</summary>
/// <param name="DurationSeconds">Simulated time, s.</param>
/// <param name="ManningN">Floodplain Manning n (0.03 short grass … 0.1 dense urban/forest).</param>
/// <param name="Rainfall">Rainfall intensity over the whole grid, mm/h against time in s (null = none).</param>
/// <param name="Inflows">Point inflows.</param>
/// <param name="SnapshotIntervalSeconds">Interval between stored depth snapshots, s (0 = final state only).</param>
/// <param name="Alpha">CFL coefficient α in Δt = α·Δx/√(g·h_max). Bates et al. allow 0.2–0.7, but shallow sloping (friction-dominated) flow oscillates above ~0.5, so the default is 0.4.</param>
/// <param name="Theta">de Almeida et al. (2012) flux weighting θ: q* = θ·q_f + (1 − θ)/2·(q_(f−1) + q_(f+1)); 1 reproduces Bates et al. (2010), 0.7 damps the checkerboard oscillations of shallow sloping flow.</param>
/// <param name="MaxTimeStepSeconds">Upper bound on Δt, s (used while the domain is nearly dry).</param>
/// <param name="Boundary">Edge boundary condition.</param>
/// <param name="BoundarySlope">Bed slope S_b for free outflow.</param>
/// <param name="InfiltrationMmPerHour">Constant infiltration loss rate, mm/h.</param>
/// <param name="InitialDepth">Optional initial water depth grid (m), same geometry as the DEM.</param>
/// <param name="DryDepth">Depth below which a face carries no flow, m.</param>
/// <param name="ArrivalDepth">Depth defining flood arrival for the arrival-time map, m.</param>
public sealed record FloodModelOptions(
    double DurationSeconds,
    double ManningN = 0.035,
    TimeSeries? Rainfall = null,
    IReadOnlyList<PointInflow>? Inflows = null,
    double SnapshotIntervalSeconds = 0,
    double Alpha = 0.4,
    double Theta = 0.7,
    double MaxTimeStepSeconds = 30,
    FloodBoundary Boundary = FloodBoundary.FreeOutflow,
    double BoundarySlope = 0.001,
    double InfiltrationMmPerHour = 0,
    RasterGrid? InitialDepth = null,
    double DryDepth = 1e-4,
    double ArrivalDepth = 0.05);

/// <summary>A stored depth field.</summary>
/// <param name="TimeSeconds">Simulation time, s.</param>
/// <param name="Depth">Water depth, m.</param>
public sealed record FloodSnapshot(double TimeSeconds, RasterGrid Depth);

/// <summary>Results of a flood simulation.</summary>
/// <param name="MaxDepth">Maximum depth reached in each cell, m.</param>
/// <param name="FinalDepth">Depth at the end, m.</param>
/// <param name="ArrivalTime">Time (s) at which depth first exceeded the arrival depth; NoData where never.</param>
/// <param name="Snapshots">Depth snapshots.</param>
/// <param name="Times">Time of each step, s (for charts).</param>
/// <param name="StoredVolume">Water volume on the grid after each step, m³.</param>
/// <param name="Outflow">Boundary outflow rate after each step, m³/s.</param>
/// <param name="RainfallVolume">Total rainfall volume, m³.</param>
/// <param name="InflowVolume">Total point-inflow volume, m³.</param>
/// <param name="OutflowVolume">Total volume leaving through the boundary, m³.</param>
/// <param name="InfiltrationVolume">Total infiltrated volume, m³.</param>
/// <param name="MassBalanceError">Initial + rain + inflow − outflow − infiltration − final volume, m³ (should be ~0).</param>
/// <param name="Steps">Number of time steps.</param>
public sealed record FloodSimulationResult(
    RasterGrid MaxDepth, RasterGrid FinalDepth, RasterGrid ArrivalTime, IReadOnlyList<FloodSnapshot> Snapshots,
    double[] Times, double[] StoredVolume, double[] Outflow,
    double RainfallVolume, double InflowVolume, double OutflowVolume, double InfiltrationVolume, double MassBalanceError, int Steps)
{
    /// <summary>Area with maximum depth above <paramref name="threshold"/> metres, m².</summary>
    public double FloodedArea(double threshold = 0.1)
    {
        long n = 0;
        foreach (float v in MaxDepth.Data) if (!MaxDepth.IsNoData(v) && v > threshold) n++;
        return n * MaxDepth.CellArea;
    }
}

/// <summary>Static (bathtub) inundation result.</summary>
/// <param name="Depth">Water depth, m (0 where dry, NoData outside the DEM).</param>
/// <param name="FloodedCells">Number of inundated cells.</param>
/// <param name="FloodedArea">Inundated area, m².</param>
/// <param name="Volume">Stored water volume, m³.</param>
/// <param name="MaxDepth">Largest depth, m.</param>
public sealed record InundationResult(RasterGrid Depth, long FloodedCells, double FloodedArea, double Volume, double MaxDepth);

/// <summary>Flood inundation models on a DEM (<see cref="RasterGrid"/> in metres, projected CRS).</summary>
public static class FloodModels
{
    private const double G = 9.80665;

    /// <summary>
    /// Bathtub inundation for a water level (e.g. design flood or sea level + surge). Without a seed every cell below the level
    /// is flooded; with a seed only cells hydraulically connected to it (4- or 8-neighbour flood fill over cells below the level)
    /// are flooded, which removes isolated low-lying pockets.
    /// </summary>
    /// <param name="dem">Ground elevation, m.</param>
    /// <param name="waterLevel">Water surface elevation, m.</param>
    /// <param name="seedX">Optional seed X (e.g. a point in the river or sea).</param>
    /// <param name="seedY">Optional seed Y.</param>
    /// <param name="eightConnected">Use 8-connectivity (diagonal leaks) instead of 4.</param>
    public static InundationResult Bathtub(RasterGrid dem, double waterLevel, double? seedX = null, double? seedY = null, bool eightConnected = false)
    {
        ArgumentNullException.ThrowIfNull(dem);
        var depth = dem.CreateLike(0f);
        for (int i = 0; i < dem.Length; i++) if (dem.IsNoData(dem.Data[i])) depth.Data[i] = depth.NoData;
        int cols = dem.Columns;
        if (seedX is double sx && seedY is double sy)
        {
            if (!dem.TryGetCell(sx, sy, out int c0, out int r0)) throw new ArgumentException("Seed lies outside the DEM.", nameof(seedX));
            int s = r0 * cols + c0;
            if (dem.IsNoData(dem.Data[s]) || dem.Data[s] >= waterLevel) return Summarize(depth);
            var seen = new bool[dem.Length];
            var stack = new Stack<int>();
            stack.Push(s);
            seen[s] = true;
            int nb = eightConnected ? 8 : 4;
            ReadOnlySpan<int> dcs = [1, 0, -1, 0, 1, -1, -1, 1];
            ReadOnlySpan<int> drs = [0, 1, 0, -1, 1, 1, -1, -1];
            while (stack.Count > 0)
            {
                int p = stack.Pop();
                depth.Data[p] = (float)(waterLevel - dem.Data[p]);
                int pc = p % cols, pr = p / cols;
                for (int k = 0; k < nb; k++)
                {
                    int nc = pc + dcs[k], nr = pr + drs[k];
                    if (!dem.InBounds(nc, nr)) continue;
                    int q = nr * cols + nc;
                    if (seen[q]) continue;
                    seen[q] = true;
                    float z = dem.Data[q];
                    if (!dem.IsNoData(z) && z < waterLevel) stack.Push(q);
                }
            }
        }
        else
        {
            for (int i = 0; i < dem.Length; i++)
            {
                float z = dem.Data[i];
                if (!dem.IsNoData(z) && z < waterLevel) depth.Data[i] = (float)(waterLevel - z);
            }
        }
        return Summarize(depth);
    }

    private static InundationResult Summarize(RasterGrid depth)
    {
        long n = 0;
        double vol = 0, max = 0;
        foreach (float v in depth.Data)
        {
            if (depth.IsNoData(v) || v <= 0) continue;
            n++; vol += v;
            if (v > max) max = v;
        }
        return new InundationResult(depth, n, n * depth.CellArea, vol * depth.CellArea, max);
    }

    /// <summary>
    /// Two-dimensional local-inertial (simplified shallow-water) flood model of Bates, Horritt &amp; Fewtrell (2010),
    /// J. Hydrology 387:33–45 (the LISFLOOD-FP "acceleration" solver), with the θ-weighted flux of de Almeida, Bates, Freer &amp; Souvignet (2012),
    /// Water Resources Research 48, W05528. Face unit discharges are updated by eq. 11
    /// q⁺ = (q − g·h_f·Δt·∂η/∂x) / (1 + g·Δt·n²·|q| / h_f^(7/3)), with h_f the flow depth between cells, and depths by
    /// mass conservation. Δt follows the CFL-type condition Δt = α·Δx/√(g·h_max) (eq. 12). A per-cell outflow limiter
    /// keeps depths non-negative so the scheme is exactly mass conservative. Rows are processed in parallel.
    /// </summary>
    /// <param name="dem">Ground elevation, m (NoData cells are walls).</param>
    /// <param name="options">Forcing and numerical options.</param>
    public static FloodSimulationResult LocalInertial(RasterGrid dem, FloodModelOptions options)
    {
        ArgumentNullException.ThrowIfNull(dem);
        ArgumentNullException.ThrowIfNull(options);
        var o = options;
        if (!(o.DurationSeconds > 0)) throw new ArgumentException("Duration must be positive.", nameof(options));
        if (!(o.ManningN > 0)) throw new ArgumentException("Manning n must be positive.", nameof(options));
        if (!(o.Alpha > 0 && o.Alpha <= 1)) throw new ArgumentException("Alpha must be in (0, 1].", nameof(options));
        if (!(o.MaxTimeStepSeconds > 0)) throw new ArgumentException("Maximum time step must be positive.", nameof(options));
        if (!(o.Theta > 0 && o.Theta <= 1)) throw new ArgumentException("Theta must be in (0, 1].", nameof(options));
        o.Rainfall?.Validate(nameof(o.Rainfall));
        if (o.InitialDepth is not null && !o.InitialDepth.SameGeometry(dem)) throw new ArgumentException("Initial depth grid must match the DEM geometry.", nameof(options));

        int cols = dem.Columns, rows = dem.Rows, n = dem.Length;
        double dx = dem.CellSize, cellArea = dx * dx, nn2 = o.ManningN * o.ManningN, dry = o.DryDepth;
        var z = new double[n];
        var valid = new bool[n];
        var h = new double[n];
        for (int i = 0; i < n; i++)
        {
            valid[i] = !dem.IsNoData(dem.Data[i]);
            z[i] = valid[i] ? dem.Data[i] : 0;
            if (valid[i] && o.InitialDepth is { } init && !init.IsNoData(init.Data[i])) h[i] = Math.Max(0, init.Data[i]);
        }
        var qx = new double[rows * (cols + 1)]; // face c of row r between cell c-1 and c; positive = +x (east)
        var qy = new double[(rows + 1) * cols]; // face r of column c between row r-1 and r; positive = +row (south)
        var qxOld = new double[qx.Length];
        var qyOld = new double[qy.Length];
        double theta = o.Theta;
        var scale = new double[n];
        var maxH = new double[n];
        var arrival = new double[n];
        Array.Fill(arrival, double.NaN);

        var inflowCells = new List<(int Cell, TimeSeries Q)>();
        foreach (var inf in o.Inflows ?? [])
        {
            inf.Discharge.Validate(nameof(o.Inflows));
            if (!dem.TryGetCell(inf.X, inf.Y, out int c, out int r) || !valid[r * cols + c]) throw new ArgumentException($"Inflow at ({inf.X}, {inf.Y}) is outside the valid DEM.", nameof(options));
            inflowCells.Add((r * cols + c, inf.Discharge));
        }

        double initialVolume = 0;
        for (int i = 0; i < n; i++) initialVolume += h[i];
        initialVolume *= cellArea;
        double rainVol = 0, inflowVol = 0, outVol = 0, infilVol = 0;
        var times = new List<double>();
        var stored = new List<double>();
        var outflows = new List<double>();
        var snaps = new List<FloodSnapshot>();
        double nextSnap = o.SnapshotIntervalSeconds > 0 ? o.SnapshotIntervalSeconds : double.PositiveInfinity;
        double sqrtSb = Math.Sqrt(Math.Max(o.BoundarySlope, 0));
        bool open = o.Boundary == FloodBoundary.FreeOutflow && sqrtSb > 0;
        double infilRate = o.InfiltrationMmPerHour / 1000 / 3600;
        var rowOut = new double[rows];
        var rowMax = new double[rows];
        var rowVol = new double[rows];
        var rowInfil = new double[rows];

        double t = 0, hmax = 0;
        for (int i = 0; i < n; i++) hmax = Math.Max(hmax, h[i]);
        int steps = 0;
        int validCount = 0;
        foreach (bool v in valid) if (v) validCount++;
        while (t < o.DurationSeconds - 1e-9)
        {
            double dt = hmax > dry ? o.Alpha * dx / Math.Sqrt(G * hmax) : o.MaxTimeStepSeconds;
            dt = Math.Min(dt, o.MaxTimeStepSeconds);
            dt = Math.Min(dt, o.DurationSeconds - t);
            if (nextSnap - t > 1e-9) dt = Math.Min(dt, nextSnap - t);

            Array.Copy(qx, qxOld, qx.Length);
            Array.Copy(qy, qyOld, qy.Length);
            // 1) Face fluxes in x.
            Parallel.For(0, rows, r =>
            {
                int baseF = r * (cols + 1), baseC = r * cols;
                for (int f = 0; f <= cols; f++)
                {
                    int idx = baseF + f;
                    if (f == 0 || f == cols)
                    {
                        int cell = baseC + (f == 0 ? 0 : cols - 1);
                        if (!open || !valid[cell] || h[cell] <= dry) { qx[idx] = 0; continue; }
                        double qo = Math.Pow(h[cell], 5.0 / 3.0) * sqrtSb / o.ManningN;
                        qx[idx] = f == 0 ? -qo : qo;
                        continue;
                    }
                    int a = baseC + f - 1, b = baseC + f;
                    qx[idx] = FaceFlux(Weighted(qxOld, idx, f, cols, 1), a, b, dt);
                }
            });
            // 2) Face fluxes in y (row direction).
            Parallel.For(0, rows + 1, r =>
            {
                int baseF = r * cols;
                for (int c = 0; c < cols; c++)
                {
                    int idx = baseF + c;
                    if (r == 0 || r == rows)
                    {
                        int cell = (r == 0 ? 0 : rows - 1) * cols + c;
                        if (!open || !valid[cell] || h[cell] <= dry) { qy[idx] = 0; continue; }
                        double qo = Math.Pow(h[cell], 5.0 / 3.0) * sqrtSb / o.ManningN;
                        qy[idx] = r == 0 ? -qo : qo;
                        continue;
                    }
                    int a = (r - 1) * cols + c, b = r * cols + c;
                    qy[idx] = FaceFlux(Weighted(qyOld, idx, r, rows, cols), a, b, dt);
                }
            });
            // 3) Positivity limiter: scale outgoing fluxes of cells that would be over-drained.
            Parallel.For(0, rows, r =>
            {
                for (int c = 0; c < cols; c++)
                {
                    int i = r * cols + c;
                    double outQ = Math.Max(qx[r * (cols + 1) + c + 1], 0) + Math.Max(-qx[r * (cols + 1) + c], 0)
                                + Math.Max(qy[(r + 1) * cols + c], 0) + Math.Max(-qy[r * cols + c], 0);
                    double outDepth = outQ * dt / dx;
                    scale[i] = outDepth > h[i] && outDepth > 0 ? h[i] / outDepth : 1;
                }
            });
            Parallel.For(0, rows, r =>
            {
                int baseF = r * (cols + 1);
                for (int f = 0; f <= cols; f++)
                {
                    double q = qx[baseF + f];
                    if (q > 0 && f > 0) qx[baseF + f] = q * scale[r * cols + f - 1];
                    else if (q < 0 && f < cols) qx[baseF + f] = q * scale[r * cols + f];
                }
            });
            Parallel.For(0, rows + 1, r =>
            {
                for (int c = 0; c < cols; c++)
                {
                    int idx = r * cols + c;
                    double q = qy[idx];
                    if (q > 0 && r > 0) qy[idx] = q * scale[(r - 1) * cols + c];
                    else if (q < 0 && r < rows) qy[idx] = q * scale[r * cols + c];
                }
            });

            // 4) Continuity, rainfall, infiltration.
            double rain = o.Rainfall is null ? 0 : Math.Max(0, o.Rainfall.ValueAt(t + dt / 2)) / 1000 / 3600 * dt;
            double tNew = t + dt;
            Parallel.For(0, rows, r =>
            {
                double rOut = 0, rMax = 0, rVol = 0, rInf = 0;
                for (int c = 0; c < cols; c++)
                {
                    int i = r * cols + c;
                    if (!valid[i]) continue;
                    double qw = qx[r * (cols + 1) + c], qe = qx[r * (cols + 1) + c + 1];
                    double qn = qy[r * cols + c], qs = qy[(r + 1) * cols + c];
                    double hn = h[i] + dt / dx * (qw - qe + qn - qs) + rain;
                    if (infilRate > 0)
                    {
                        double inf = Math.Min(hn, infilRate * dt);
                        hn -= inf;
                        rInf += inf;
                    }
                    if (hn < 0) hn = 0;
                    h[i] = hn;
                    if (hn > maxH[i]) maxH[i] = hn;
                    if (double.IsNaN(arrival[i]) && hn >= o.ArrivalDepth) arrival[i] = tNew;
                    if (hn > rMax) rMax = hn;
                    rVol += hn;
                    if (c == 0) rOut += Math.Max(-qw, 0);
                    if (c == cols - 1) rOut += Math.Max(qe, 0);
                    if (r == 0) rOut += Math.Max(-qn, 0);
                    if (r == rows - 1) rOut += Math.Max(qs, 0);
                }
                rowOut[r] = rOut; rowMax[r] = rMax; rowVol[r] = rVol; rowInfil[r] = rInf;
            });
            // 5) Point inflows.
            double inflowNow = 0;
            foreach (var (cell, series) in inflowCells)
            {
                double q = Math.Max(0, series.ValueAt(t + dt / 2));
                double dh = q * dt / cellArea;
                h[cell] += dh;
                if (h[cell] > maxH[cell]) maxH[cell] = h[cell];
                if (double.IsNaN(arrival[cell]) && h[cell] >= o.ArrivalDepth) arrival[cell] = tNew;
                inflowVol += q * dt;
                inflowNow += dh;
            }

            double outRate = 0, vol = 0;
            hmax = 0;
            for (int r = 0; r < rows; r++)
            {
                outRate += rowOut[r];
                vol += rowVol[r];
                infilVol += rowInfil[r] * cellArea;
                if (rowMax[r] > hmax) hmax = rowMax[r];
            }
            foreach (var (cell, _) in inflowCells) hmax = Math.Max(hmax, h[cell]);
            outRate *= dx; // unit discharge × face width
            outVol += outRate * dt;

            if (rain > 0) rainVol += rain * validCount * cellArea;
            t = tNew;
            steps++;
            times.Add(t);
            stored.Add((vol + inflowNow) * cellArea);
            outflows.Add(outRate);
            if (t >= nextSnap - 1e-9)
            {
                snaps.Add(new FloodSnapshot(t, ToGrid(dem, h, valid)));
                nextSnap += o.SnapshotIntervalSeconds;
            }
        }

        if (snaps.Count == 0 || snaps[^1].TimeSeconds < t - 1e-9) snaps.Add(new FloodSnapshot(t, ToGrid(dem, h, valid)));
        double finalVol = 0;
        for (int i = 0; i < n; i++) finalVol += h[i];
        finalVol *= cellArea;
        var arrivalGrid = dem.CreateLike(noData: -9999f);
        for (int i = 0; i < n; i++) if (valid[i] && !double.IsNaN(arrival[i])) arrivalGrid.Data[i] = (float)arrival[i];
        double err = initialVolume + rainVol + inflowVol - outVol - infilVol - finalVol;
        return new FloodSimulationResult(ToGrid(dem, maxH, valid), ToGrid(dem, h, valid), arrivalGrid, snaps,
            [.. times], [.. stored], [.. outflows], rainVol, inflowVol, outVol, infilVol, err, steps);

        // de Almeida et al. (2012) eq. 8: blend the face flux with its two neighbours along the flow direction.
        double Weighted(double[] q, int idx, int pos, int last, int stride)
        {
            if (theta >= 1 || pos <= 1 || pos >= last - 1) return q[idx];
            return theta * q[idx] + 0.5 * (1 - theta) * (q[idx - stride] + q[idx + stride]);
        }

        double FaceFlux(double q, int a, int b, double step)
        {
            if (!valid[a] || !valid[b]) return 0;
            double ea = z[a] + h[a], eb = z[b] + h[b];
            double hf = Math.Max(ea, eb) - Math.Max(z[a], z[b]);
            if (hf <= dry) return 0;
            double slope = (eb - ea) / dx;
            return (q - G * hf * step * slope) / (1 + G * step * nn2 * Math.Abs(q) / Math.Pow(hf, 7.0 / 3.0));
        }

    }

    private static RasterGrid ToGrid(RasterGrid dem, double[] values, bool[] valid)
    {
        var g = dem.CreateLike(noData: -9999f);
        for (int i = 0; i < values.Length; i++) g.Data[i] = valid[i] ? (float)values[i] : g.NoData;
        return g;
    }
}
