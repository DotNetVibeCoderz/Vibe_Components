using OilGas.Numerics;

namespace OilGas.Geology;

/// <summary>
/// Uniform-bucket spatial index over X/Y with dynamic insertion and k-nearest-neighbour queries.
/// Distances may include a scaled Z component (lower-bounded by the XY distance, so the ring search stays exact).
/// </summary>
public sealed class SpatialIndex
{
    private readonly List<int>[] _cells;
    private readonly List<(double X, double Y, double Z)> _pts = new();
    private readonly double _minX, _minY, _cell;
    private readonly int _nx, _ny;

    public SpatialIndex(double minX, double minY, double maxX, double maxY, int expectedCount, double zScale = 1)
    {
        ZScale = zScale;
        double w = System.Math.Max(maxX - minX, 1e-9), h = System.Math.Max(maxY - minY, 1e-9);
        _cell = System.Math.Max(System.Math.Sqrt(w * h / System.Math.Max(1, expectedCount / 4.0)), 1e-9);
        _nx = System.Math.Clamp((int)(w / _cell) + 1, 1, 4096);
        _ny = System.Math.Clamp((int)(h / _cell) + 1, 1, 4096);
        _cell = System.Math.Max(w / _nx, h / _ny) * 1.000001;
        _minX = minX; _minY = minY;
        _cells = new List<int>[_nx * _ny];
    }

    public double ZScale { get; }
    public int Count => _pts.Count;

    private (int, int) CellOf(double x, double y) =>
        (System.Math.Clamp((int)((x - _minX) / _cell), 0, _nx - 1), System.Math.Clamp((int)((y - _minY) / _cell), 0, _ny - 1));

    /// <summary>Insert a point; returns its id (insertion order).</summary>
    public int Add(double x, double y, double z = 0)
    {
        int id = _pts.Count;
        _pts.Add((x, y, z));
        var (cx, cy) = CellOf(x, y);
        (_cells[cy * _nx + cx] ??= new List<int>()).Add(id);
        return id;
    }

    /// <summary>Ids of the k nearest points (sorted by distance) within maxDistance.</summary>
    public List<(int Id, double Distance)> Nearest(double x, double y, double z, int k, double maxDistance = double.PositiveInfinity)
    {
        var best = new List<(int Id, double D)>(k + 1);
        var (cx, cy) = CellOf(x, y);
        int maxRing = System.Math.Max(_nx, _ny);
        for (int ring = 0; ring <= maxRing; ring++)
        {
            // lower bound of distance to any cell in this ring
            double ringDist = (ring - 1) * _cell;
            if (ring > 0 && ((best.Count >= k && ringDist > best[^1].D) || ringDist > maxDistance)) break;
            for (int j = cy - ring; j <= cy + ring; j++)
            {
                if (j < 0 || j >= _ny) continue;
                for (int i = cx - ring; i <= cx + ring; i++)
                {
                    if (i < 0 || i >= _nx) continue;
                    if (System.Math.Max(System.Math.Abs(i - cx), System.Math.Abs(j - cy)) != ring) continue;
                    var list = _cells[j * _nx + i];
                    if (list == null) continue;
                    foreach (int id in list)
                    {
                        var p = _pts[id];
                        double dx = p.X - x, dy = p.Y - y, dz = (p.Z - z) * ZScale;
                        double d = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (d > maxDistance) continue;
                        if (best.Count < k) { Insert(best, (id, d)); }
                        else if (d < best[^1].D) { best.RemoveAt(best.Count - 1); Insert(best, (id, d)); }
                    }
                }
            }
        }
        return best;
    }

    private static void Insert(List<(int, double D)> list, (int, double D) item)
    {
        int pos = list.Count;
        while (pos > 0 && list[pos - 1].D > item.D) pos--;
        list.Insert(pos, item);
    }

    internal static SpatialIndex Build(IReadOnlyList<DataPoint> data, double extraMinX = double.MaxValue, double extraMinY = double.MaxValue,
        double extraMaxX = double.MinValue, double extraMaxY = double.MinValue, int extraCount = 0, double zScale = 1)
    {
        double minX = extraMinX, minY = extraMinY, maxX = extraMaxX, maxY = extraMaxY;
        foreach (var p in data) { minX = System.Math.Min(minX, p.X); minY = System.Math.Min(minY, p.Y); maxX = System.Math.Max(maxX, p.X); maxY = System.Math.Max(maxY, p.Y); }
        var idx = new SpatialIndex(minX, minY, maxX, maxY, data.Count + extraCount, zScale);
        foreach (var p in data) idx.Add(p.X, p.Y, p.Z);
        return idx;
    }
}

/// <summary>Inverse-distance-weighted interpolation (Shepard 1968) with k-nearest neighbour search.</summary>
public sealed class IdwInterpolator
{
    private readonly IReadOnlyList<DataPoint> _data;
    private readonly SpatialIndex _index;

    public IdwInterpolator(IReadOnlyList<DataPoint> data, double power = 2, int maxNeighbors = 12, double searchRadius = double.PositiveInfinity)
    {
        if (data.Count == 0) throw new ArgumentException("No data points.");
        _data = data; Power = power; MaxNeighbors = maxNeighbors; SearchRadius = searchRadius;
        _index = SpatialIndex.Build(data);
    }

    public double Power { get; }
    public int MaxNeighbors { get; }
    public double SearchRadius { get; }

    public double Estimate(double x, double y, double z = 0)
    {
        var nb = _index.Nearest(x, y, z, MaxNeighbors, SearchRadius);
        if (nb.Count == 0) return double.NaN;
        if (nb[0].Distance < 1e-10) return _data[nb[0].Id].Value;
        double sw = 0, s = 0;
        foreach (var (id, d) in nb) { double w = 1 / System.Math.Pow(d, Power); sw += w; s += w * _data[id].Value; }
        return s / sw;
    }

    /// <summary>Interpolate onto a grid (parallel over rows).</summary>
    public SurfaceGrid ToSurface(GridSpec spec, string name = "")
    {
        var g = new SurfaceGrid(spec, null, name);
        Parallel.For(0, spec.Ny, j => { for (int i = 0; i < spec.Nx; i++) g[i, j] = Estimate(g.X(i), g.Y(j)); });
        return g;
    }
}

/// <summary>Kriging estimate and kriging variance.</summary>
public readonly record struct KrigingEstimate(double Value, double Variance);

/// <summary>
/// Ordinary kriging (Matheron 1963; Isaaks &amp; Srivastava 1989) with a moving neighbourhood: solves
/// [C 1; 1ᵀ 0][λ; μ] = [c₀; 1] per estimate. Kriging variance σ² = C(0) − λᵀc₀ − μ. Exact at data locations.
/// </summary>
public sealed class OrdinaryKriging
{
    private readonly IReadOnlyList<DataPoint> _data;
    private readonly SpatialIndex _index;

    public OrdinaryKriging(IReadOnlyList<DataPoint> data, VariogramModel model, int maxNeighbors = 16, double searchRadius = double.PositiveInfinity)
    {
        if (data.Count == 0) throw new ArgumentException("No data points.");
        _data = data; Model = model; MaxNeighbors = maxNeighbors; SearchRadius = searchRadius;
        _index = SpatialIndex.Build(data);
    }

    public VariogramModel Model { get; }
    public int MaxNeighbors { get; }
    public double SearchRadius { get; }

    public KrigingEstimate Estimate(double x, double y, double z = 0)
    {
        var nb = _index.Nearest(x, y, z, MaxNeighbors, SearchRadius);
        if (nb.Count == 0) return new KrigingEstimate(double.NaN, double.NaN);
        if (nb[0].Distance < 1e-10) return new KrigingEstimate(_data[nb[0].Id].Value, 0);
        if (nb.Count == 1) return new KrigingEstimate(_data[nb[0].Id].Value, Model.TotalSill);
        int n = nb.Count;
        var a = new Matrix(n + 1, n + 1);
        var b = new double[n + 1];
        for (int i = 0; i < n; i++)
        {
            var pi = _data[nb[i].Id];
            for (int j = i; j < n; j++)
            {
                var pj = _data[nb[j].Id];
                double c = Model.Covariance(pi.X - pj.X, pi.Y - pj.Y, pi.Z - pj.Z);
                a[i, j] = c; a[j, i] = c;
            }
            a[i, i] += 1e-10 * Model.TotalSill;
            a[i, n] = 1; a[n, i] = 1;
            b[i] = Model.Covariance(pi.X - x, pi.Y - y, pi.Z - z);
        }
        b[n] = 1;
        var w = Solvers.Solve(a, b);
        double est = 0, var = Model.TotalSill;
        for (int i = 0; i < n; i++) { est += w[i] * _data[nb[i].Id].Value; var -= w[i] * b[i]; }
        var -= w[n];
        return new KrigingEstimate(est, System.Math.Max(0, var));
    }

    /// <summary>Krige onto a grid; returns (estimate, variance) surfaces.</summary>
    public (SurfaceGrid Estimate, SurfaceGrid Variance) ToSurface(GridSpec spec, string name = "")
    {
        var e = new SurfaceGrid(spec, null, name);
        var v = new SurfaceGrid(spec, null, name + "_var");
        Parallel.For(0, spec.Ny, j =>
        {
            for (int i = 0; i < spec.Nx; i++)
            {
                var k = Estimate(e.X(i), e.Y(j));
                e[i, j] = k.Value; v[i, j] = k.Variance;
            }
        });
        return (e, v);
    }

    /// <summary>Leave-one-out cross-validation RMSE.</summary>
    public static double CrossValidate(IReadOnlyList<DataPoint> data, VariogramModel model, int maxNeighbors = 16)
    {
        double s = 0;
        for (int i = 0; i < data.Count; i++)
        {
            var rest = data.Where((_, k) => k != i).ToList();
            var ok = new OrdinaryKriging(rest, model, maxNeighbors);
            double e = ok.Estimate(data[i].X, data[i].Y, data[i].Z).Value - data[i].Value;
            s += e * e;
        }
        return System.Math.Sqrt(s / data.Count);
    }
}
