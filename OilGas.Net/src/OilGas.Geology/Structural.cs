namespace OilGas.Geology;

/// <summary>Gridding algorithm for building surfaces from scattered points.</summary>
public enum GriddingMethod { InverseDistance, OrdinaryKriging }

/// <summary>A straight fault trace from (X1, Y1) to (X2, Y2).</summary>
public sealed record FaultLine(double X1, double Y1, double X2, double Y2)
{
    public double Length => System.Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));

    /// <summary>Signed side (+1 left, −1 right of the direction 1→2) and the along-strike fraction s ∈ ℝ (0 at point 1, 1 at point 2).</summary>
    public (int Side, double AlongStrike, double Distance) Locate(double x, double y)
    {
        double ux = X2 - X1, uy = Y2 - Y1, l2 = ux * ux + uy * uy;
        double cross = ux * (y - Y1) - uy * (x - X1);
        double s = ((x - X1) * ux + (y - Y1) * uy) / l2;
        return (cross >= 0 ? 1 : -1, s, System.Math.Abs(cross) / System.Math.Sqrt(l2));
    }
}

/// <summary>Structural modelling utilities: surfaces from points, isochore/isopach, fault offsets, conformable surfaces.</summary>
public static class StructuralModeling
{
    /// <summary>
    /// Grid scattered points (well tops, interpreted horizon points) into a surface. For kriging, when no model is given,
    /// an experimental variogram is computed and the best-fitting model is used.
    /// </summary>
    public static SurfaceGrid SurfaceFromPoints(IReadOnlyList<DataPoint> points, GridSpec spec, GriddingMethod method = GriddingMethod.OrdinaryKriging,
        VariogramModel? model = null, int maxNeighbors = 16, double idwPower = 2, string name = "")
    {
        if (method == GriddingMethod.InverseDistance) return new IdwInterpolator(points, idwPower, maxNeighbors).ToSurface(spec, name);
        model ??= AutoVariogram(points);
        return new OrdinaryKriging(points, model, maxNeighbors).ToSurface(spec, name).Estimate;
    }

    /// <summary>Automatic variogram: lag = (bounding-box diagonal / 2) / 12, best fit of the three model types.</summary>
    public static VariogramModel AutoVariogram(IReadOnlyList<DataPoint> points)
    {
        double w = points.Max(p => p.X) - points.Min(p => p.X), h = points.Max(p => p.Y) - points.Min(p => p.Y);
        double diag = System.Math.Sqrt(w * w + h * h);
        var exp = ExperimentalVariogram.Compute(points, diag / 2 / 12, 12);
        if (exp.Lag.Length < 3)
        {
            double var = OilGas.Numerics.Stats.Variance(points.Select(p => p.Value).ToArray());
            return new VariogramModel(VariogramType.Spherical, 0, System.Math.Max(var, 1e-9), System.Math.Max(diag / 3, 1e-9));
        }
        return exp.FitBest();
    }

    /// <summary>Isochore (true vertical thickness) = base − top, clamped at 0.</summary>
    public static SurfaceGrid Isochore(SurfaceGrid top, SurfaceGrid bottom, string name = "Isochore") =>
        SurfaceGrid.Subtract(bottom, top, name).Map(v => System.Math.Max(0, v));

    /// <summary>
    /// Isopach (true stratigraphic thickness) ≈ isochore · cos(dip), with dip the mean of the top and base dips at each node.
    /// </summary>
    public static SurfaceGrid Isopach(SurfaceGrid top, SurfaceGrid bottom, string name = "Isopach")
    {
        var iso = Isochore(top, bottom, name);
        for (int j = 0; j < iso.Ny; j++)
            for (int i = 0; i < iso.Nx; i++)
            {
                double dip = 0.5 * (top.DipDeg(i, j) + bottom.DipDeg(i, j)) * System.Math.PI / 180;
                iso[i, j] *= System.Math.Cos(dip);
            }
        return iso;
    }

    /// <summary>Conformable surface at a constant isochore below (positive) or above (negative) a reference.</summary>
    public static SurfaceGrid Conformable(SurfaceGrid reference, double offset, string name = "") => reference.Map(v => v + offset, name);

    /// <summary>Proportional surface between two horizons (fraction 0 = top, 1 = base).</summary>
    public static SurfaceGrid Proportional(SurfaceGrid top, SurfaceGrid bottom, double fraction, string name = "")
    {
        var r = new double[top.Values.Length];
        for (int k = 0; k < r.Length; k++) r[k] = top.Values[k] + fraction * (bottom.Values[k] - top.Values[k]);
        return new SurfaceGrid(top.Spec, r, name);
    }

    /// <summary>
    /// Offset a surface across a vertical fault (simplified). Nodes on the <paramref name="downthrownSide"/> (+1 = left,
    /// −1 = right of the fault direction) are moved down by the throw. With <paramref name="ellipticalProfile"/> the throw
    /// follows an elliptical displacement profile d(s) = T·√(1 − (2s − 1)²) along strike (zero at the fault tips; no
    /// displacement beyond them); otherwise the full throw applies along the infinite line. Displacement decays linearly to
    /// zero at <paramref name="influenceDistance"/> from the fault plane (∞ = no decay).
    /// </summary>
    public static SurfaceGrid ApplyFaultThrow(SurfaceGrid surface, FaultLine fault, double throwM, int downthrownSide = 1,
        bool ellipticalProfile = true, double influenceDistance = double.PositiveInfinity)
    {
        var r = surface.Clone(surface.Name);
        for (int j = 0; j < r.Ny; j++)
            for (int i = 0; i < r.Nx; i++)
            {
                var (side, s, dist) = fault.Locate(r.X(i), r.Y(j));
                if (side != downthrownSide) continue;
                double d = throwM;
                if (ellipticalProfile)
                {
                    if (s <= 0 || s >= 1) continue;
                    double u = 2 * s - 1;
                    d *= System.Math.Sqrt(1 - u * u);
                }
                if (double.IsFinite(influenceDistance)) d *= System.Math.Max(0, 1 - dist / influenceDistance);
                r[i, j] += d;
            }
        return r;
    }

    /// <summary>Clip a surface so it never rises above a reference (erosional truncation): z = max(z, reference).</summary>
    public static SurfaceGrid TruncateBelow(SurfaceGrid surface, SurfaceGrid reference)
    {
        var r = surface.Clone();
        for (int k = 0; k < r.Values.Length; k++) r.Values[k] = System.Math.Max(r.Values[k], reference.Values[k]);
        return r;
    }

    /// <summary>Residual-corrected surface: shift a seismic-derived surface to tie well tops by kriging/IDW the residuals.</summary>
    public static SurfaceGrid TieToWells(SurfaceGrid surface, IReadOnlyList<DataPoint> wellTops, GriddingMethod method = GriddingMethod.InverseDistance)
    {
        var residuals = wellTops.Select(p => new DataPoint(p.X, p.Y, p.Value - surface.Sample(p.X, p.Y))).Where(p => double.IsFinite(p.Value)).ToList();
        if (residuals.Count == 0) return surface.Clone();
        var corr = residuals.Count < 3 ? new SurfaceGrid(surface.Spec, Enumerable.Repeat(residuals.Average(r => r.Value), surface.Values.Length).ToArray())
            : SurfaceFromPoints(residuals, surface.Spec, method);
        var r = surface.Clone();
        for (int k = 0; k < r.Values.Length; k++) r.Values[k] += corr.Values[k];
        return r;
    }
}

/// <summary>Volumetric result. Volumes in cubic map units (e.g. m³).</summary>
public sealed record VolumetricResult(double GrossRockVolume, double NetRockVolume, double PoreVolume, double HydrocarbonPoreVolume,
    double InPlaceReservoirVolume, double InPlaceSurfaceVolume, double AreaAboveContact)
{
    /// <summary>In-place volume at surface conditions in barrels (from m³).</summary>
    public double InPlaceSurfaceBarrels => InPlaceSurfaceVolume * 6.289811;
}

/// <summary>Deterministic volumetrics (GRV → NRV → PV → HCPV → STOIIP/GIIP).</summary>
public static class Volumetrics
{
    /// <summary>
    /// Gross rock volume between a top surface and an optional base surface above a fluid contact (depth positive down):
    /// per node column, h = max(0, min(base, contact) − top) × cell area.
    /// </summary>
    public static double BulkRockVolumeAboveContact(SurfaceGrid top, double contactDepth, SurfaceGrid? bottom = null)
    {
        double grv = 0;
        for (int k = 0; k < top.Values.Length; k++)
        {
            double t = top.Values[k];
            if (double.IsNaN(t)) continue;
            double b = bottom == null ? contactDepth : System.Math.Min(bottom.Values[k], contactDepth);
            grv += System.Math.Max(0, b - t) * top.CellArea;
        }
        return grv;
    }

    /// <summary>Surface-based volumetrics with constant N/G, φ, Sw and formation volume factor (rm³/sm³).</summary>
    public static VolumetricResult FromSurfaces(SurfaceGrid top, SurfaceGrid bottom, double contactDepth, double netToGross, double porosity, double sw, double formationVolumeFactor)
    {
        double grv = BulkRockVolumeAboveContact(top, contactDepth, bottom);
        double area = 0;
        for (int k = 0; k < top.Values.Length; k++) if (top.Values[k] < System.Math.Min(contactDepth, bottom.Values[k])) area += top.CellArea;
        double nrv = grv * netToGross, pv = nrv * porosity, hcpv = pv * (1 - sw);
        return new VolumetricResult(grv, nrv, pv, hcpv, hcpv, hcpv / formationVolumeFactor, area);
    }

    /// <summary>
    /// Cell-by-cell grid volumetrics above a contact (partial cells pro-rated by the fraction above the contact).
    /// Properties are optional: missing NTG = 1, PORO = <paramref name="defaultPorosity"/>, SW = <paramref name="defaultSw"/>.
    /// </summary>
    public static VolumetricResult FromGrid(GeoGrid3D grid, double contactDepth, double formationVolumeFactor = 1.0,
        string poroProperty = "PORO", string ntgProperty = "NTG", string swProperty = "SW", double defaultPorosity = 0.2, double defaultSw = 0.3)
    {
        grid.Properties.TryGetValue(poroProperty, out var poro);
        grid.Properties.TryGetValue(ntgProperty, out var ntg);
        grid.Properties.TryGetValue(swProperty, out var swp);
        double grv = 0, nrv = 0, pv = 0, hcpv = 0;
        var areaFlag = new bool[grid.Nx * grid.Ny];
        for (int k = 0; k < grid.Nz; k++)
            for (int j = 0; j < grid.Ny; j++)
                for (int i = 0; i < grid.Nx; i++)
                {
                    int c = grid.CellIndex(i, j, k);
                    if (!grid.Active[c]) continue;
                    double top = grid.TopDepth(i, j, k), bot = grid.BottomDepth(i, j, k);
                    double h = System.Math.Max(0, System.Math.Min(bot, contactDepth) - top);
                    if (h <= 0) continue;
                    areaFlag[j * grid.Nx + i] = true;
                    double v = h * grid.Dx * grid.Dy;
                    double n = ntg?[c] ?? 1, p = poro?[c] ?? defaultPorosity, s = swp?[c] ?? defaultSw;
                    grv += v; nrv += v * n; pv += v * n * p; hcpv += v * n * p * (1 - s);
                }
        double area = areaFlag.Count(f => f) * grid.Dx * grid.Dy;
        return new VolumetricResult(grv, nrv, pv, hcpv, hcpv, hcpv / formationVolumeFactor, area);
    }
}
