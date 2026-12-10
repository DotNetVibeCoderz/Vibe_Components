namespace OilGas.Geology;

/// <summary>A scattered data point (e.g. well top, sample). <paramref name="Z"/> is the elevation/depth of the sample for 3D work.</summary>
public readonly record struct DataPoint(double X, double Y, double Value, double Z = 0);

/// <summary>Regular 2D grid specification: nodes at (OriginX + i·Dx, OriginY + j·Dy).</summary>
public sealed record GridSpec(int Nx, int Ny, double OriginX, double OriginY, double Dx, double Dy)
{
    /// <summary>Grid covering a bounding box with the given node spacing (plus optional margin).</summary>
    public static GridSpec Covering(double minX, double minY, double maxX, double maxY, double spacing, double margin = 0)
    {
        minX -= margin; minY -= margin; maxX += margin; maxY += margin;
        int nx = (int)System.Math.Ceiling((maxX - minX) / spacing) + 1, ny = (int)System.Math.Ceiling((maxY - minY) / spacing) + 1;
        return new GridSpec(nx, ny, minX, minY, spacing, spacing);
    }

    public static GridSpec Covering(IEnumerable<DataPoint> points, double spacing, double margin = 0)
    {
        var p = points.ToList();
        return Covering(p.Min(q => q.X), p.Min(q => q.Y), p.Max(q => q.X), p.Max(q => q.Y), spacing, margin);
    }
}

/// <summary>
/// A regular 2D surface / horizon / property map stored row-major (index = j·Nx + i). NaN marks undefined nodes.
/// Depth convention throughout OilGas.Geology: positive downward (TVDSS).
/// </summary>
public sealed class SurfaceGrid
{
    public SurfaceGrid(GridSpec spec, double[]? values = null, string name = "")
    {
        Spec = spec;
        Values = values ?? new double[spec.Nx * spec.Ny];
        if (Values.Length != spec.Nx * spec.Ny) throw new ArgumentException("Values length must equal Nx·Ny.");
        Name = name;
    }

    public SurfaceGrid(int nx, int ny, double originX, double originY, double dx, double dy, double[]? values = null, string name = "")
        : this(new GridSpec(nx, ny, originX, originY, dx, dy), values, name) { }

    public GridSpec Spec { get; }
    public string Name { get; set; }
    public double[] Values { get; }
    public int Nx => Spec.Nx;
    public int Ny => Spec.Ny;
    public double Dx => Spec.Dx;
    public double Dy => Spec.Dy;
    public double OriginX => Spec.OriginX;
    public double OriginY => Spec.OriginY;
    public double X(int i) => OriginX + i * Dx;
    public double Y(int j) => OriginY + j * Dy;
    public double CellArea => Dx * Dy;

    public double this[int i, int j]
    {
        get => Values[j * Nx + i];
        set => Values[j * Nx + i] = value;
    }

    /// <summary>Bilinear interpolation at (x, y); NaN outside or next to undefined nodes.</summary>
    public double Sample(double x, double y)
    {
        double fx = (x - OriginX) / Dx, fy = (y - OriginY) / Dy;
        if (fx < 0 || fy < 0 || fx > Nx - 1 || fy > Ny - 1) return double.NaN;
        int i = System.Math.Min((int)fx, Nx - 2), j = System.Math.Min((int)fy, Ny - 2);
        if (Nx == 1 || Ny == 1) return this[System.Math.Min(i, Nx - 1), System.Math.Min(j, Ny - 1)];
        double tx = fx - i, ty = fy - j;
        double z00 = this[i, j], z10 = this[i + 1, j], z01 = this[i, j + 1], z11 = this[i + 1, j + 1];
        return (1 - ty) * ((1 - tx) * z00 + tx * z10) + ty * ((1 - tx) * z01 + tx * z11);
    }

    public SurfaceGrid Clone(string? name = null) => new(Spec, (double[])Values.Clone(), name ?? Name);

    /// <summary>Apply a function to every node (NaN preserved).</summary>
    public SurfaceGrid Map(Func<double, double> f, string? name = null)
    {
        var r = new double[Values.Length];
        for (int k = 0; k < r.Length; k++) r[k] = double.IsNaN(Values[k]) ? double.NaN : f(Values[k]);
        return new SurfaceGrid(Spec, r, name ?? Name);
    }

    /// <summary>Node-wise a − b (grids must share the same spec).</summary>
    public static SurfaceGrid Subtract(SurfaceGrid a, SurfaceGrid b, string name = "")
    {
        if (a.Spec != b.Spec) throw new ArgumentException("Surfaces must share the same grid.");
        var r = new double[a.Values.Length];
        for (int k = 0; k < r.Length; k++) r[k] = a.Values[k] - b.Values[k];
        return new SurfaceGrid(a.Spec, r, name);
    }

    public (double Min, double Max, double Mean, int Defined) Statistics()
    {
        double min = double.MaxValue, max = double.MinValue, s = 0; int n = 0;
        foreach (var v in Values) { if (double.IsNaN(v)) continue; min = System.Math.Min(min, v); max = System.Math.Max(max, v); s += v; n++; }
        return n == 0 ? (double.NaN, double.NaN, double.NaN, 0) : (min, max, s / n, n);
    }

    /// <summary>Central-difference gradient (∂z/∂x, ∂z/∂y) at node (i, j).</summary>
    public (double DzDx, double DzDy) Gradient(int i, int j)
    {
        int i0 = System.Math.Max(0, i - 1), i1 = System.Math.Min(Nx - 1, i + 1);
        int j0 = System.Math.Max(0, j - 1), j1 = System.Math.Min(Ny - 1, j + 1);
        double gx = i1 > i0 ? (this[i1, j] - this[i0, j]) / ((i1 - i0) * Dx) : 0;
        double gy = j1 > j0 ? (this[i, j1] - this[i, j0]) / ((j1 - j0) * Dy) : 0;
        return (gx, gy);
    }

    /// <summary>Dip angle (degrees) at node (i, j).</summary>
    public double DipDeg(int i, int j)
    {
        var (gx, gy) = Gradient(i, j);
        return System.Math.Atan(System.Math.Sqrt(gx * gx + gy * gy)) * 180 / System.Math.PI;
    }
}

/// <summary>How layers are distributed inside a zone.</summary>
public enum LayeringScheme
{
    /// <summary>Equal fractions of the zone thickness (proportional / "fractional" layering).</summary>
    Proportional,
    /// <summary>Constant cell thickness parallel to the top surface, truncated (erosion) by the base.</summary>
    FollowTop,
    /// <summary>Constant cell thickness parallel to the base surface, truncated (onlap) by the top.</summary>
    FollowBase,
}

/// <summary>
/// Structured 3D geocellular grid with vertical pillars: Nx × Ny columns of size Dx × Dy, each with Nz+1 layer boundary depths.
/// Cell (i, j, k) is ordered Eclipse-style (i fastest, then j, then k): index = k·Nx·Ny + j·Nx + i.
/// <see cref="OriginX"/>/<see cref="OriginY"/> are the corner of cell (0,0); depth positive downward.
/// </summary>
public sealed class GeoGrid3D
{
    public GeoGrid3D(int nx, int ny, int nz, double originX, double originY, double dx, double dy)
    {
        if (nx <= 0 || ny <= 0 || nz <= 0) throw new ArgumentOutOfRangeException(nameof(nx), "Grid dimensions must be positive.");
        Nx = nx; Ny = ny; Nz = nz; OriginX = originX; OriginY = originY; Dx = dx; Dy = dy;
        LayerDepths = new double[(nz + 1) * nx * ny];
        Active = new bool[nx * ny * nz];
        Array.Fill(Active, true);
    }

    public int Nx { get; }
    public int Ny { get; }
    public int Nz { get; }
    public double OriginX { get; }
    public double OriginY { get; }
    public double Dx { get; }
    public double Dy { get; }
    public int CellCount => Nx * Ny * Nz;
    /// <summary>Boundary depths: index = k·Nx·Ny + j·Nx + i for k in [0, Nz].</summary>
    public double[] LayerDepths { get; }
    /// <summary>Active-cell flags (ACTNUM).</summary>
    public bool[] Active { get; }
    public Dictionary<string, double[]> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int CellIndex(int i, int j, int k) => k * Nx * Ny + j * Nx + i;
    public (int I, int J, int K) CellIjk(int index) => (index % Nx, index / Nx % Ny, index / (Nx * Ny));
    public double TopDepth(int i, int j, int k) => LayerDepths[k * Nx * Ny + j * Nx + i];
    public double BottomDepth(int i, int j, int k) => LayerDepths[(k + 1) * Nx * Ny + j * Nx + i];
    public double Thickness(int i, int j, int k) => BottomDepth(i, j, k) - TopDepth(i, j, k);
    public double CellVolume(int i, int j, int k) => Dx * Dy * System.Math.Max(0, Thickness(i, j, k));
    public (double X, double Y, double Z) CellCenter(int i, int j, int k) =>
        (OriginX + (i + 0.5) * Dx, OriginY + (j + 0.5) * Dy, 0.5 * (TopDepth(i, j, k) + BottomDepth(i, j, k)));

    /// <summary>Add (or replace) a cell property of length CellCount.</summary>
    public double[] AddProperty(string name, double[]? values = null, double fill = 0)
    {
        values ??= Enumerable.Repeat(fill, CellCount).ToArray();
        if (values.Length != CellCount) throw new ArgumentException($"Property length must be {CellCount}.");
        Properties[name] = values;
        return values;
    }

    public double[] GetProperty(string name) => Properties.TryGetValue(name, out var p) ? p : throw new KeyNotFoundException($"Property '{name}' not found.");

    /// <summary>Cell-centre coordinates of all cells (useful as simulation targets).</summary>
    public (double X, double Y, double Z)[] CellCenters()
    {
        var r = new (double, double, double)[CellCount];
        for (int k = 0; k < Nz; k++) for (int j = 0; j < Ny; j++) for (int i = 0; i < Nx; i++) r[CellIndex(i, j, k)] = CellCenter(i, j, k);
        return r;
    }

    /// <summary>Layer boundary k as a surface (nodes at cell centres).</summary>
    public SurfaceGrid ExtractSurface(int k, string name = "")
    {
        var spec = new GridSpec(Nx, Ny, OriginX + Dx / 2, OriginY + Dy / 2, Dx, Dy);
        return new SurfaceGrid(spec, LayerDepths.AsSpan(k * Nx * Ny, Nx * Ny).ToArray(), name);
    }

    /// <summary>Build a single-zone grid between two surfaces (same spec; nodes become cell centres).</summary>
    public static GeoGrid3D FromSurfaces(SurfaceGrid top, SurfaceGrid bottom, int nz, LayeringScheme scheme = LayeringScheme.Proportional, double cellThickness = double.NaN) =>
        FromZones([top, bottom], [nz], scheme, cellThickness);

    /// <summary>
    /// Build a multi-zone grid from horizons ordered top → bottom with <paramref name="layersPerZone"/> layers each.
    /// A "ZONE" property (1-based) is added. Crossing horizons are truncated (base never above top). Zero-thickness cells are inactive.
    /// </summary>
    public static GeoGrid3D FromZones(IReadOnlyList<SurfaceGrid> horizons, IReadOnlyList<int> layersPerZone, LayeringScheme scheme = LayeringScheme.Proportional, double cellThickness = double.NaN)
    {
        if (horizons.Count != layersPerZone.Count + 1) throw new ArgumentException("Need one more horizon than zones.");
        var s = horizons[0].Spec;
        foreach (var h in horizons) if (h.Spec != s) throw new ArgumentException("All horizons must share the same grid.");
        int nz = layersPerZone.Sum(), nxy = s.Nx * s.Ny;
        var g = new GeoGrid3D(s.Nx, s.Ny, nz, s.OriginX - s.Dx / 2, s.OriginY - s.Dy / 2, s.Dx, s.Dy);
        var zone = g.AddProperty("ZONE");
        int k0 = 0;
        for (int z = 0; z < layersPerZone.Count; z++)
        {
            int nl = layersPerZone[z];
            double dzConst = cellThickness;
            if (double.IsNaN(dzConst) && scheme != LayeringScheme.Proportional)
            {
                double maxIso = 0;
                for (int c = 0; c < nxy; c++) maxIso = System.Math.Max(maxIso, horizons[z + 1].Values[c] - horizons[z].Values[c]);
                dzConst = maxIso / nl;
            }
            for (int c = 0; c < nxy; c++)
            {
                double top = horizons[z].Values[c];
                double bas = System.Math.Max(top, horizons[z + 1].Values[c]);
                for (int l = 0; l <= nl; l++)
                {
                    double d = l == 0 ? top : l == nl ? bas : scheme switch
                    {
                        LayeringScheme.FollowTop => System.Math.Min(bas, top + l * dzConst),
                        LayeringScheme.FollowBase => System.Math.Max(top, bas - (nl - l) * dzConst),
                        _ => top + (bas - top) * l / nl,
                    };
                    g.LayerDepths[(k0 + l) * nxy + c] = d;
                }
                for (int l = 0; l < nl; l++)
                {
                    int cell = (k0 + l) * nxy + c;
                    zone[cell] = z + 1;
                    double th = g.LayerDepths[(k0 + l + 1) * nxy + c] - g.LayerDepths[(k0 + l) * nxy + c];
                    g.Active[cell] = th > 1e-6 && !double.IsNaN(th);
                }
            }
            k0 += nl;
        }
        return g;
    }
}
