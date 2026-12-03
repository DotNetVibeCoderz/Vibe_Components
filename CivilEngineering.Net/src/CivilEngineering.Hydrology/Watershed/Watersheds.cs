using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;
using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;

namespace CivilEngineering.Hydrology.Watershed;

/// <summary>A delineated catchment.</summary>
/// <param name="Mask">1 inside the catchment, NoData elsewhere (same geometry as the DEM).</param>
/// <param name="CellCount">Number of cells.</param>
/// <param name="AreaKm2">Catchment area, km² (cell area assumed in m²).</param>
/// <param name="Outlet">Outlet cell centre (after snapping).</param>
/// <param name="OutletColumn">Outlet column.</param>
/// <param name="OutletRow">Outlet row.</param>
/// <param name="Boundary">Catchment boundary traced along cell edges' midlines (largest ring), for maps.</param>
/// <param name="LongestFlowPath">Cell centres of the longest flow path, from the most remote cell to the outlet.</param>
/// <param name="LongestFlowPathLength">Length of the longest flow path, metres (D8 steps).</param>
/// <param name="MaxElevation">Highest elevation in the catchment, metres.</param>
/// <param name="OutletElevation">Elevation at the outlet, metres.</param>
/// <param name="LongestFlowPathSlope">Average slope of the longest flow path (drop / length), m/m — input for Kirpich t_c.</param>
public sealed record WatershedResult(
    RasterGrid Mask, int CellCount, double AreaKm2, Vec2 Outlet, int OutletColumn, int OutletRow,
    GeoPolygon? Boundary, IReadOnlyList<Vec2> LongestFlowPath, double LongestFlowPathLength,
    double MaxElevation, double OutletElevation, double LongestFlowPathSlope);

/// <summary>A stream link between two junctions (or a source and a junction / outlet).</summary>
/// <param name="Order">Strahler order.</param>
/// <param name="Points">Cell centres from upstream to downstream.</param>
/// <param name="Length">Length, CRS units (m).</param>
/// <param name="UpstreamCells">Flow accumulation (cells) at the downstream end.</param>
public sealed record StreamLink(int Order, IReadOnlyList<Vec2> Points, double Length, double UpstreamCells);

/// <summary>An extracted stream network.</summary>
/// <param name="OrderGrid">Strahler order on stream cells, NoData elsewhere.</param>
/// <param name="Links">Stream links.</param>
/// <param name="MaxOrder">Highest Strahler order.</param>
public sealed record StreamNetworkResult(RasterGrid OrderGrid, IReadOnlyList<StreamLink> Links, int MaxOrder)
{
    /// <summary>Total channel length, m.</summary>
    public double TotalLength => Links.Sum(l => l.Length);

    /// <summary>Number of links per Strahler order (index = order).</summary>
    public int[] LinkCountByOrder()
    {
        var r = new int[MaxOrder + 1];
        foreach (var l in Links) r[l.Order]++;
        return r;
    }

    /// <summary>Links as LineString features with "order", "length" and "upstream_cells" properties.</summary>
    public FeatureCollection ToFeatures(int? epsg = null)
    {
        var fc = new FeatureCollection(epsg ?? OrderGrid.Epsg);
        foreach (var l in Links)
            if (l.Points.Count >= 2)
                fc.Add(new GeoLineString(l.Points), new Dictionary<string, object?> { ["order"] = (double)l.Order, ["length"] = l.Length, ["upstream_cells"] = l.UpstreamCells });
        return fc;
    }
}

/// <summary>Catchment delineation and stream networks from D8 flow directions.</summary>
public static class Watersheds
{
    /// <summary>
    /// Delineates the catchment draining to a pour point. The pour point is snapped to the cell of maximum flow accumulation
    /// within <paramref name="snapRadius"/> (CRS units) when <paramref name="accumulation"/> is given.
    /// </summary>
    /// <param name="directions">D8 directions (its <see cref="FlowDirectionGrid.Dem"/> supplies elevations).</param>
    /// <param name="pourX">Pour point X.</param>
    /// <param name="pourY">Pour point Y.</param>
    /// <param name="accumulation">Optional flow accumulation for snapping.</param>
    /// <param name="snapRadius">Snap search radius, CRS units.</param>
    public static WatershedResult Delineate(FlowDirectionGrid directions, double pourX, double pourY, RasterGrid? accumulation = null, double snapRadius = 0)
    {
        ArgumentNullException.ThrowIfNull(directions);
        var dem = directions.Dem;
        if (!dem.TryGetCell(pourX, pourY, out int oc, out int or)) throw new ArgumentException("Pour point lies outside the grid.", nameof(pourX));
        if (accumulation is not null && snapRadius > 0)
        {
            int rad = (int)Math.Ceiling(snapRadius / dem.CellSize);
            double best = -1;
            int bc = oc, br = or;
            for (int r = Math.Max(0, or - rad); r <= Math.Min(dem.Rows - 1, or + rad); r++)
                for (int c = Math.Max(0, oc - rad); c <= Math.Min(dem.Columns - 1, oc + rad); c++)
                {
                    var p = dem.CellCenter(c, r);
                    if ((p.X - pourX) * (p.X - pourX) + (p.Y - pourY) * (p.Y - pourY) > snapRadius * snapRadius) continue;
                    float a = accumulation[c, r];
                    if (!accumulation.IsNoData(a) && a > best) { best = a; bc = c; br = r; }
                }
            oc = bc; or = br;
        }
        int outlet = or * dem.Columns + oc;
        if (!directions.Valid(outlet)) throw new ArgumentException("Pour point is on a NoData cell.", nameof(pourX));

        int cols = dem.Columns, rows = dem.Rows, n = dem.Length;
        var inside = new bool[n];
        var dist = new double[n];
        var next = new int[n];
        var queue = new Queue<int>();
        inside[outlet] = true;
        next[outlet] = -1;
        queue.Enqueue(outlet);
        int count = 0, far = outlet;
        double maxZ = double.NegativeInfinity;
        while (queue.Count > 0)
        {
            int p = queue.Dequeue();
            count++;
            if (dist[p] > dist[far]) far = p;
            if (dem.Data[p] > maxZ) maxZ = dem.Data[p];
            int pc = p % cols, pr = p / cols;
            for (int k = 0; k < 8; k++)
            {
                int nc = pc + FlowDirectionGrid.Dc[k], nr = pr + FlowDirectionGrid.Dr[k];
                if ((uint)nc >= (uint)cols || (uint)nr >= (uint)rows) continue;
                int q = nr * cols + nc;
                if (inside[q] || directions.Downstream[q] != p) continue;
                inside[q] = true;
                dist[q] = dist[p] + directions.StepLength(q);
                next[q] = p;
                queue.Enqueue(q);
            }
        }
        var mask = dem.CreateLike(noData: -9999f);
        for (int i = 0; i < n; i++) if (inside[i]) mask.Data[i] = 1;

        var path = new List<Vec2>();
        for (int c = far; c >= 0; c = next[c]) path.Add(dem.CellCenter(c % cols, c / cols));
        double len = dist[far];
        double zOut = dem.Data[outlet], zTop = dem.Data[far];
        double slope = len > 0 ? (zTop - zOut) / len : 0;

        return new WatershedResult(mask, count, count * dem.CellArea / 1e6, dem.CellCenter(oc, or), oc, or,
            TraceBoundary(mask), path, len, maxZ, zOut, slope);
    }

    private static GeoPolygon? TraceBoundary(RasterGrid mask)
    {
        // Pad by one cell of zeros so the 0.5 contour always closes.
        int cols = mask.Columns + 2, rows = mask.Rows + 2;
        var pad = new RasterGrid(cols, rows, mask.OriginX - mask.CellSize, mask.OriginY - mask.CellSize, mask.CellSize, -9999f, new float[cols * rows]);
        for (int r = 0; r < mask.Rows; r++)
            for (int c = 0; c < mask.Columns; c++)
                if (!mask.IsNoData(mask[c, r])) pad[c + 1, r + 1] = 1;
        var rings = Contours.Generate(pad, new[] { 0.5 });
        ContourLine? best = null;
        double bestArea = 0;
        foreach (var ring in rings)
        {
            if (!ring.IsClosed || ring.Points.Count < 3) continue;
            double a = Math.Abs(CivilEngineering.Geometry.Primitives.Polygon2.SignedArea(ring.Points));
            if (a > bestArea) { bestArea = a; best = ring; }
        }
        return best is null ? null : new GeoPolygon(best.Points);
    }

    /// <summary>
    /// Extracts streams as cells whose accumulation ≥ <paramref name="thresholdCells"/>, assigns Strahler (1957) orders
    /// (order increases by one only where two or more tributaries of the highest order meet) and splits the network into links
    /// at sources and junctions.
    /// </summary>
    public static StreamNetworkResult ExtractStreams(FlowDirectionGrid directions, RasterGrid accumulation, double thresholdCells)
    {
        ArgumentNullException.ThrowIfNull(directions);
        ArgumentNullException.ThrowIfNull(accumulation);
        if (!(thresholdCells > 0)) throw new ArgumentException("Threshold must be positive.", nameof(thresholdCells));
        int n = directions.Directions.Length, cols = directions.Columns;
        var isStream = new bool[n];
        for (int i = 0; i < n; i++)
        {
            float a = accumulation.Data[i];
            isStream[i] = directions.Valid(i) && !accumulation.IsNoData(a) && a >= thresholdCells;
        }
        var order = new int[n];
        var maxIn = new int[n];
        var countMax = new int[n];
        var upCount = new int[n];
        for (int i = 0; i < n; i++)
        {
            if (!isStream[i]) continue;
            int d = directions.Downstream[i];
            if (d >= 0 && isStream[d]) upCount[d]++;
        }
        int maxOrder = 0;
        foreach (int c in directions.TopologicalOrder(i => isStream[i]))
        {
            int o = countMax[c] == 0 ? 1 : countMax[c] >= 2 ? maxIn[c] + 1 : maxIn[c];
            order[c] = o;
            if (o > maxOrder) maxOrder = o;
            int d = directions.Downstream[c];
            if (d < 0 || !isStream[d]) continue;
            if (o > maxIn[d]) { maxIn[d] = o; countMax[d] = 1; }
            else if (o == maxIn[d]) countMax[d]++;
        }
        var grid = directions.Dem.CreateLike(noData: -9999f);
        for (int i = 0; i < n; i++) if (isStream[i]) grid.Data[i] = order[i];

        var links = new List<StreamLink>();
        var dem = directions.Dem;
        for (int s = 0; s < n; s++)
        {
            if (!isStream[s] || upCount[s] == 1) continue; // link starts at sources (0) and junctions (≥ 2)
            var pts = new List<Vec2> { dem.CellCenter(s % cols, s / cols) };
            double len = 0;
            int cur = s;
            while (true)
            {
                int d = directions.Downstream[cur];
                if (d < 0 || !isStream[d]) break;
                len += directions.StepLength(cur);
                pts.Add(dem.CellCenter(d % cols, d / cols));
                cur = d;
                if (upCount[d] != 1) break; // reached the next junction
            }
            links.Add(new StreamLink(order[s], pts, len, accumulation.Data[cur]));
        }
        return new StreamNetworkResult(grid, links, maxOrder);
    }
}
