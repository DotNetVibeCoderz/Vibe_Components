namespace CivilEngineering.Structural.Design.Concrete;

/// <summary>A layer of longitudinal bars at a depth from the extreme compression face.</summary>
/// <param name="Depth">Depth of the layer centroid (m).</param>
/// <param name="Area">Total bar area in the layer (m²).</param>
public readonly record struct RebarLayer(double Depth, double Area);

/// <summary>
/// Rectangular reinforced-concrete column bent about the axis parallel to <see cref="Width"/>
/// (<see cref="Depth"/> is the dimension in the bending direction).
/// </summary>
/// <param name="Width">Section width b (m).</param>
/// <param name="Depth">Section depth h in the bending direction (m).</param>
/// <param name="Fc">f'c (Pa).</param>
/// <param name="Fy">fy (Pa).</param>
/// <param name="Layers">Bar layers.</param>
/// <param name="Spiral">Spirally reinforced (φ = 0.75, Pn,max = 0.85P₀) instead of tied (0.65, 0.80P₀).</param>
public sealed record RectangularColumn(double Width, double Depth, double Fc, double Fy, IReadOnlyList<RebarLayer> Layers, bool Spiral = false)
{
    /// <summary>Total steel area Ast (m²).</summary>
    public double SteelArea => Layers.Sum(l => l.Area);

    /// <summary>Gross area Ag (m²).</summary>
    public double GrossArea => Width * Depth;

    /// <summary>
    /// Symmetric layout: <paramref name="barsPerFace"/> bars on each face perpendicular to the bending direction
    /// and <paramref name="intermediateLayers"/> pairs of side bars, with bar diameter <paramref name="barDiameter"/>
    /// and cover to the bar centres <paramref name="coverToCentre"/> (all m).
    /// </summary>
    public static RectangularColumn Symmetric(double width, double depth, double fc, double fy, double barDiameter, int barsPerFace,
        int intermediateLayers, double coverToCentre, bool spiral = false)
    {
        if (barsPerFace < 2) throw new ArgumentOutOfRangeException(nameof(barsPerFace), "At least two bars per face.");
        double ab = Math.PI * barDiameter * barDiameter / 4;
        var layers = new List<RebarLayer> { new(coverToCentre, barsPerFace * ab) };
        for (int i = 1; i <= intermediateLayers; i++)
            layers.Add(new(coverToCentre + (depth - 2 * coverToCentre) * i / (intermediateLayers + 1), 2 * ab));
        layers.Add(new(depth - coverToCentre, barsPerFace * ab));
        return new RectangularColumn(width, depth, fc, fy, layers, spiral);
    }
}

/// <summary>One point of a P–M interaction diagram (compression positive).</summary>
/// <param name="C">Neutral axis depth (m); +∞ for pure compression, 0 for pure tension.</param>
/// <param name="Pn">Nominal axial strength (N).</param>
/// <param name="Mn">Nominal moment about the section centroid (N·m).</param>
/// <param name="EpsilonT">Net tensile strain of the extreme tension layer.</param>
/// <param name="Phi">Strength reduction factor.</param>
/// <param name="PhiPn">Design axial strength, capped at φPn,max (N).</param>
/// <param name="PhiMn">Design moment (N·m).</param>
public readonly record struct InteractionPoint(double C, double Pn, double Mn, double EpsilonT, double Phi, double PhiPn, double PhiMn);

/// <summary>P–M interaction diagram of a rectangular column (SNI 2847:2019 / ACI 318-19 §22.4, §21.2.2).</summary>
public sealed class InteractionDiagram
{
    internal InteractionDiagram(RectangularColumn column, IReadOnlyList<InteractionPoint> points, double p0, double pnMax)
    {
        Column = column; Points = points; P0 = p0; PnMax = pnMax;
    }

    /// <summary>The column.</summary>
    public RectangularColumn Column { get; }

    /// <summary>Points from pure compression to pure tension.</summary>
    public IReadOnlyList<InteractionPoint> Points { get; }

    /// <summary>P₀ = 0.85f'c(Ag − Ast) + fy·Ast (§22.4.2.2) (N).</summary>
    public double P0 { get; }

    /// <summary>Pn,max = 0.80P₀ tied / 0.85P₀ spiral (Table 22.4.2.1) (N).</summary>
    public double PnMax { get; }

    /// <summary>Balanced point (εt = εty).</summary>
    public InteractionPoint Balanced => Points.MinBy(p => Math.Abs(p.EpsilonT - Column.Fy / ConcreteCode.Es));

    /// <summary>
    /// Checks a factored (Pu, Mu) pair (N, N·m; compression positive) by casting a ray from the origin
    /// through (|Mu|, Pu) to the design curve: ratio = |(Mu, Pu)| / |(φMn, φPn)| on that ray.
    /// </summary>
    public DesignCheck Check(double pu, double mu)
    {
        double m = Math.Abs(mu);
        double t = double.PositiveInfinity;
        var pts = Points;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            // Solve s·(m, pu) = A + u·(B − A)
            double ax = pts[i].PhiMn, ay = pts[i].PhiPn, bx = pts[i + 1].PhiMn, by = pts[i + 1].PhiPn;
            double dx = bx - ax, dy = by - ay;
            double det = m * (-dy) - pu * (-dx);
            if (Math.Abs(det) < 1e-30) continue;
            double s = (ax * (-dy) - ay * (-dx)) / det;
            double u = (m * ay - pu * ax) / det;
            if (u >= -1e-12 && u <= 1 + 1e-12 && s > 0) t = Math.Min(t, s);
        }
        // Close the curve along the P axis (M = 0) at both ends.
        var cb = new CheckBuilder("Column P–M interaction");
        var bal = Balanced;
        cb.Step("Squash load", "P₀", Disp.KN(P0), "kN", "22.4.2.2")
          .Step("Maximum axial strength", "φPn,max", Disp.KN(Points[0].PhiPn), "kN", "Table 22.4.2.1")
          .Step("Balanced point axial", "φPb", Disp.KN(bal.PhiPn), "kN")
          .Step("Balanced point moment", "φMb", Disp.KNm(bal.PhiMn), "kN·m")
          .Step("Factored axial", "Pu", Disp.KN(pu), "kN")
          .Step("Factored moment", "Mu", Disp.KNm(m), "kN·m");
        double rho = Column.SteelArea / Column.GrossArea;
        cb.Step("Reinforcement ratio", "ρg", rho, "-", "10.6.1.1");
        if (rho < 0.01 - 1e-12 || rho > 0.08 + 1e-12) cb.Fail($"ρg = {rho:0.0000} outside 0.01–0.08 (§10.6.1.1).");
        double demand = Math.Sqrt(m * m + pu * pu);
        double capacity = double.IsInfinity(t) ? 0 : demand * t;
        if (demand == 0) capacity = 1;
        return cb.Build("SNI 2847:2019 / ACI 318-19 §22.4, §21.2.2", demand, capacity, "-");
    }
}

/// <summary>Builds interaction diagrams by strain compatibility (εcu = 0.003, Whitney block, elastic–plastic steel).</summary>
public static class ColumnInteraction
{
    /// <summary>Computes the diagram with <paramref name="points"/> neutral-axis positions.</summary>
    public static InteractionDiagram Compute(RectangularColumn column, int points = 60)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (column.Layers.Count == 0) throw new ArgumentException("The column has no reinforcement.", nameof(column));
        double b = column.Width, h = column.Depth, fc = column.Fc, fy = column.Fy, beta1 = ConcreteCode.Beta1(fc);
        double ast = column.SteelArea;
        double p0 = 0.85 * fc * (b * h - ast) + fy * ast;
        double pnMax = (column.Spiral ? 0.85 : 0.80) * p0;
        double phiC = column.Spiral ? 0.75 : 0.65;
        double dt = column.Layers.Max(l => l.Depth);
        var list = new List<InteractionPoint>();
        // Pure compression (M = 0 for a symmetric layout; plastic centroid moment otherwise).
        double mp0 = column.Layers.Sum(l => (fy - 0.85 * fc) * l.Area * (h / 2 - l.Depth));
        list.Add(new InteractionPoint(double.PositiveInfinity, p0, mp0, -ConcreteCode.Ecu, phiC, phiC * pnMax, phiC * mp0));
        // Neutral axis from 3h down to a small fraction of the depth (geometric spacing for resolution).
        double cMax = 3 * h, cMin = 0.01 * h;
        for (int i = 0; i < points; i++)
        {
            double c = cMax * Math.Pow(cMin / cMax, (double)i / (points - 1));
            double a = Math.Min(beta1 * c, h);
            double pn = 0.85 * fc * a * b, mn = 0.85 * fc * a * b * (h / 2 - a / 2);
            foreach (var l in column.Layers)
            {
                double eps = ConcreteCode.Ecu * (c - l.Depth) / c;
                double fs = Math.Clamp(ConcreteCode.Es * eps, -fy, fy);
                if (l.Depth < a) fs -= 0.85 * fc;
                pn += fs * l.Area;
                mn += fs * l.Area * (h / 2 - l.Depth);
            }
            double et = ConcreteCode.Ecu * (dt - c) / c;
            double phi = ConcreteCode.Phi(et, fy, column.Spiral);
            list.Add(new InteractionPoint(c, pn, mn, et, phi, Math.Min(phi * pn, phiC * pnMax), phi * mn));
        }
        double pt = -fy * ast;
        list.Add(new InteractionPoint(0, pt, 0, double.PositiveInfinity, 0.9, 0.9 * pt, 0));
        // Start with the flat cap: (0, φPn,max) then the first point where the curve drops below the cap.
        list[0] = list[0] with { PhiMn = 0 };
        return new InteractionDiagram(column, list, p0, pnMax);
    }
}
