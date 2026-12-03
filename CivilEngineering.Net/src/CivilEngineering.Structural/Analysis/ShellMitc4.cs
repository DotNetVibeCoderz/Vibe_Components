using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Analysis;

/// <summary>
/// Stress resultants of a shell at one point, in the shell local axes.
/// </summary>
/// <param name="Nx">Membrane force along local x (N/m, tension positive).</param>
/// <param name="Ny">Membrane force along local y (N/m).</param>
/// <param name="Nxy">In-plane shear force (N/m).</param>
/// <param name="Mx">Bending moment producing σx (N·m/m); positive when the −z face is in tension (sagging of a slab with z up).</param>
/// <param name="My">Bending moment producing σy (N·m/m), same sign rule.</param>
/// <param name="Mxy">Twisting moment (N·m/m), same sign rule.</param>
/// <param name="Qx">Transverse shear on faces normal to x (N/m).</param>
/// <param name="Qy">Transverse shear on faces normal to y (N/m).</param>
public readonly record struct ShellStressResultants(double Nx, double Ny, double Nxy, double Mx, double My, double Mxy, double Qx, double Qy)
{
    /// <summary>Component-wise sum.</summary>
    public static ShellStressResultants operator +(ShellStressResultants a, ShellStressResultants b) =>
        new(a.Nx + b.Nx, a.Ny + b.Ny, a.Nxy + b.Nxy, a.Mx + b.Mx, a.My + b.My, a.Mxy + b.Mxy, a.Qx + b.Qx, a.Qy + b.Qy);

    /// <summary>Scaling.</summary>
    public static ShellStressResultants operator *(ShellStressResultants a, double s) =>
        new(a.Nx * s, a.Ny * s, a.Nxy * s, a.Mx * s, a.My * s, a.Mxy * s, a.Qx * s, a.Qy * s);

    /// <summary>Principal bending moments (N·m/m): (M₁, M₂) with M₁ ≥ M₂.</summary>
    public (double M1, double M2) PrincipalMoments
    {
        get
        {
            double c = 0.5 * (Mx + My), r = Math.Sqrt(0.25 * (Mx - My) * (Mx - My) + Mxy * Mxy);
            return (c + r, c - r);
        }
    }

    /// <summary>Wood–Armer design moments for bottom reinforcement (sagging): (Mx + |Mxy|, My + |Mxy|) (Wood 1968, simple form).</summary>
    public (double Mx, double My) WoodArmerBottom => (Mx + Math.Abs(Mxy), My + Math.Abs(Mxy));
}

/// <summary>Forces of one shell element: values at the centre and at the four corner nodes (extrapolated from the 2×2 Gauss points).</summary>
/// <param name="Shell">Shell name.</param>
/// <param name="Axes">Local axes (X, Y in the mid-plane, Z the normal).</param>
/// <param name="Center">Resultants at the element centre.</param>
/// <param name="Corners">Resultants at nodes 1–4.</param>
public sealed record ShellForces(string Shell, LocalAxes Axes, ShellStressResultants Center, IReadOnlyList<ShellStressResultants> Corners);

/// <summary>
/// Flat four-node shell element in local axes (24 DOF: u, v, w, θx, θy, θz per node):
/// <list type="bullet">
/// <item>Membrane: bilinear quadrilateral with Wilson's incompatible modes 1−ξ², 1−η² in the corrected QM6 form
/// (Taylor, Beresford &amp; Wilson 1976), condensed statically; exact in pure in-plane bending of rectangles.</item>
/// <item>Drilling: θz tied to the in-plane rotation ω = ½(∂v/∂x − ∂u/∂y) by the penalty γ·t·∫(θz − ω)² dA with γ = G,
/// integrated at the 2×2 Gauss points (Hughes &amp; Brezzi 1989). θz matches ω at every Gauss point, so the
/// penalty adds no membrane stiffness and only removes the zero-energy drilling modes.</item>
/// <item>Plate: Mindlin–Reissner MITC4 (Bathe &amp; Dvorkin 1985) — bilinear w and rotations, bending by 2×2 Gauss
/// integration, transverse shear strains interpolated from the covariant strains at the edge mid-points
/// (ξ, η) = (0, ±1) and (±1, 0); free of shear locking down to thin plates. Shear correction κ = 5/6.</item>
/// </list>
/// </summary>
internal static class ShellMitc4
{
    public const int N = 24;
    private static readonly double G = 1 / Math.Sqrt(3);
    private static readonly double[] Xi = [-1, 1, 1, -1];
    private static readonly double[] Eta = [-1, -1, 1, 1];
    private static readonly (double Xi, double Eta)[] Gauss = [(-G, -G), (G, -G), (G, G), (-G, G)];

    private static void Shape(double xi, double eta, Span<double> n, Span<double> dxi, Span<double> deta)
    {
        for (int i = 0; i < 4; i++)
        {
            n[i] = 0.25 * (1 + Xi[i] * xi) * (1 + Eta[i] * eta);
            dxi[i] = 0.25 * Xi[i] * (1 + Eta[i] * eta);
            deta[i] = 0.25 * Eta[i] * (1 + Xi[i] * xi);
        }
    }

    /// <summary>Jacobian [[x,ξ  y,ξ],[x,η  y,η]] and its determinant.</summary>
    private static (double J11, double J12, double J21, double J22, double Det) Jacobian(ReadOnlySpan<double> x, ReadOnlySpan<double> y, ReadOnlySpan<double> dxi, ReadOnlySpan<double> deta)
    {
        double j11 = 0, j12 = 0, j21 = 0, j22 = 0;
        for (int i = 0; i < 4; i++)
        {
            j11 += dxi[i] * x[i]; j12 += dxi[i] * y[i];
            j21 += deta[i] * x[i]; j22 += deta[i] * y[i];
        }
        return (j11, j12, j21, j22, j11 * j22 - j12 * j21);
    }

    internal sealed class Point
    {
        public readonly double[] Nv = new double[4], Dx = new double[4], Dy = new double[4];
        public double DetJ;
        public double[] Bm = [];    // 3 × 8 compatible membrane (u1 v1 u2 v2 …)
        public double[] Bi = [];    // 3 × 4 incompatible (a1u a2u a1v a2v)
        public double[] Bb = [];    // 3 × 12 bending (w θx θy per node)
        public double[] Bs = [];    // 2 × 12 MITC4 shear
        public double[] Bd = [];    // 1 × 12 drilling (u v θz per node)
    }

    private static Point Evaluate(ReadOnlySpan<double> x, ReadOnlySpan<double> y, double xi, double eta)
    {
        var p = new Point();
        Span<double> dxi = stackalloc double[4], deta = stackalloc double[4];
        Shape(xi, eta, p.Nv, dxi, deta);
        var (j11, j12, j21, j22, det) = Jacobian(x, y, dxi, deta);
        if (!(det > 0)) throw new ArgumentException("Shell element is degenerate or its nodes are not ordered counter-clockwise.");
        p.DetJ = det;
        for (int i = 0; i < 4; i++)
        {
            p.Dx[i] = (j22 * dxi[i] - j12 * deta[i]) / det;
            p.Dy[i] = (-j21 * dxi[i] + j11 * deta[i]) / det;
        }

        // Membrane, compatible part.
        p.Bm = new double[3 * 8];
        for (int i = 0; i < 4; i++)
        {
            p.Bm[0 * 8 + 2 * i] = p.Dx[i];
            p.Bm[1 * 8 + 2 * i + 1] = p.Dy[i];
            p.Bm[2 * 8 + 2 * i] = p.Dy[i];
            p.Bm[2 * 8 + 2 * i + 1] = p.Dx[i];
        }

        // Incompatible modes with the centre Jacobian and detJ0/detJ scaling (QM6).
        Span<double> n0 = stackalloc double[4], dxi0 = stackalloc double[4], deta0 = stackalloc double[4];
        Shape(0, 0, n0, dxi0, deta0);
        var (a11, a12, a21, a22, det0) = Jacobian(x, y, dxi0, deta0);
        double s = det0 / det;
        // dP1/dξ = −2ξ, dP1/dη = 0; dP2/dξ = 0, dP2/dη = −2η.
        double p1x = s * (a22 * (-2 * xi)) / det0, p1y = s * (-a21 * (-2 * xi)) / det0;
        double p2x = s * (-a12 * (-2 * eta)) / det0, p2y = s * (a11 * (-2 * eta)) / det0;
        p.Bi = new double[3 * 4];
        p.Bi[0 * 4 + 0] = p1x; p.Bi[0 * 4 + 1] = p2x;
        p.Bi[1 * 4 + 2] = p1y; p.Bi[1 * 4 + 3] = p2y;
        p.Bi[2 * 4 + 0] = p1y; p.Bi[2 * 4 + 1] = p2y; p.Bi[2 * 4 + 2] = p1x; p.Bi[2 * 4 + 3] = p2x;

        // Bending: β = (θy, −θx); κx = βx,x, κy = βy,y, κxy = βx,y + βy,x.
        p.Bb = new double[3 * 12];
        for (int i = 0; i < 4; i++)
        {
            p.Bb[0 * 12 + 3 * i + 2] = p.Dx[i];
            p.Bb[1 * 12 + 3 * i + 1] = -p.Dy[i];
            p.Bb[2 * 12 + 3 * i + 1] = -p.Dx[i];
            p.Bb[2 * 12 + 3 * i + 2] = p.Dy[i];
        }

        // MITC4 transverse shear: covariant strains at the tying points, then γ = J⁻¹·γ̃.
        Span<double> ga = stackalloc double[12], gc = stackalloc double[12], gb = stackalloc double[12], gd = stackalloc double[12];
        Covariant(x, y, 0, 1, xiDirection: true, ga);
        Covariant(x, y, 0, -1, xiDirection: true, gc);
        Covariant(x, y, -1, 0, xiDirection: false, gb);
        Covariant(x, y, 1, 0, xiDirection: false, gd);
        Span<double> gxi = stackalloc double[12], geta = stackalloc double[12];
        for (int k = 0; k < 12; k++)
        {
            gxi[k] = 0.5 * (1 + eta) * ga[k] + 0.5 * (1 - eta) * gc[k];
            geta[k] = 0.5 * (1 + xi) * gd[k] + 0.5 * (1 - xi) * gb[k];
        }
        p.Bs = new double[2 * 12];
        for (int k = 0; k < 12; k++)
        {
            p.Bs[k] = (j22 * gxi[k] - j12 * geta[k]) / det;
            p.Bs[12 + k] = (-j21 * gxi[k] + j11 * geta[k]) / det;
        }

        // Drilling: θz − ½(v,x − u,y).
        p.Bd = new double[12];
        for (int i = 0; i < 4; i++)
        {
            p.Bd[3 * i] = 0.5 * p.Dy[i];
            p.Bd[3 * i + 1] = -0.5 * p.Dx[i];
            p.Bd[3 * i + 2] = p.Nv[i];
        }
        return p;
    }

    /// <summary>Row of the covariant transverse shear strain γ̃ξ (or γ̃η) at (ξ, η) over (w, θx, θy) per node.</summary>
    private static void Covariant(ReadOnlySpan<double> x, ReadOnlySpan<double> y, double xi, double eta, bool xiDirection, Span<double> row)
    {
        Span<double> n = stackalloc double[4], dxi = stackalloc double[4], deta = stackalloc double[4];
        Shape(xi, eta, n, dxi, deta);
        var (j11, j12, j21, j22, _) = Jacobian(x, y, dxi, deta);
        double xd = xiDirection ? j11 : j21, yd = xiDirection ? j12 : j22;
        for (int i = 0; i < 4; i++)
        {
            row[3 * i] = xiDirection ? dxi[i] : deta[i];   // ∂w/∂ξ
            row[3 * i + 1] = -n[i] * yd;                     // βy = −θx
            row[3 * i + 2] = n[i] * xd;                      // βx = θy
        }
    }

    private static double[] Constitutive(double c, double nu) =>
        [c, c * nu, 0, c * nu, c, 0, 0, 0, c * (1 - nu) / 2];

    // Local DOF index helpers: node i, component k (0 u, 1 v, 2 w, 3 θx, 4 θy, 5 θz).
    private static int Mem(int j) => (j / 2) * 6 + j % 2;       // membrane compatible index j (u1 v1 u2 v2 …)
    private static int Plate(int j) => (j / 3) * 6 + 2 + j % 3;  // plate index j (w θx θy per node)
    private static int Drill(int j) => (j / 3) * 6 + (j % 3 == 2 ? 5 : j % 3); // drilling index j (u v θz per node)

    /// <summary>Element data reused by stiffness and recovery.</summary>
    internal sealed class Element
    {
        public required double[] X { get; init; }
        public required double[] Y { get; init; }
        public required double E { get; init; }
        public required double Nu { get; init; }
        public required double T { get; init; }
        public required double[] K { get; init; }             // 24 × 24 local
        public required double[] KiiInvKic { get; init; }     // 4 × 8: a = −(this)·u_membrane
        public required Point[] Points { get; init; }
        public required double Area { get; init; }
        public required double[] NodalAreas { get; init; }    // ∫Nᵢ dA
    }

    public static Element Create(double[] x, double[] y, double e, double nu, double t)
    {
        double g = e / (2 * (1 + nu));
        var dm = Constitutive(e * t / (1 - nu * nu), nu);
        var db = Constitutive(e * t * t * t / (12 * (1 - nu * nu)), nu);
        double ds = 5.0 / 6 * g * t;
        double gamma = g * t;

        var k = new double[N * N];
        var kcc = new double[8 * 8];
        var kci = new double[8 * 4];
        var kii = new double[4 * 4];
        var pts = new Point[4];
        var nodal = new double[4];
        double area = 0;
        for (int q = 0; q < 4; q++)
        {
            var p = pts[q] = Evaluate(x, y, Gauss[q].Xi, Gauss[q].Eta);
            double w = p.DetJ; // Gauss weights are 1
            area += w;
            for (int i = 0; i < 4; i++) nodal[i] += p.Nv[i] * w;
            AddBtDB(kcc, p.Bm, dm, p.Bm, 3, 8, 8, w);
            AddBtDB(kci, p.Bm, dm, p.Bi, 3, 8, 4, w);
            AddBtDB(kii, p.Bi, dm, p.Bi, 3, 4, 4, w);

            var kb = new double[144];
            AddBtDB(kb, p.Bb, db, p.Bb, 3, 12, 12, w);
            AddBtDB(kb, p.Bs, [ds, 0, 0, ds], p.Bs, 2, 12, 12, w);
            for (int a = 0; a < 12; a++)
                for (int b = 0; b < 12; b++) k[Plate(a) * N + Plate(b)] += kb[a * 12 + b];

            for (int a = 0; a < 12; a++)
                for (int b = 0; b < 12; b++) k[Drill(a) * N + Drill(b)] += gamma * p.Bd[a] * p.Bd[b] * w;
        }

        var kiiInv = Invert4(kii);
        var t4 = new double[4 * 8]; // Kii⁻¹·Kic
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 8; j++)
            {
                double s = 0;
                for (int m = 0; m < 4; m++) s += kiiInv[i * 4 + m] * kci[j * 4 + m];
                t4[i * 8 + j] = s;
            }
        for (int a = 0; a < 8; a++)
            for (int b = 0; b < 8; b++)
            {
                double s = kcc[a * 8 + b];
                for (int m = 0; m < 4; m++) s -= kci[a * 4 + m] * t4[m * 8 + b];
                k[Mem(a) * N + Mem(b)] += s;
            }
        // Symmetrise round-off.
        for (int a = 0; a < N; a++)
            for (int b = a + 1; b < N; b++)
            {
                double v = 0.5 * (k[a * N + b] + k[b * N + a]);
                k[a * N + b] = v; k[b * N + a] = v;
            }
        return new Element { X = x, Y = y, E = e, Nu = nu, T = t, K = k, KiiInvKic = t4, Points = pts, Area = area, NodalAreas = nodal };
    }

    private static void AddBtDB(double[] k, double[] b1, double[] d, double[] b2, int rows, int c1, int c2, double w)
    {
        // k (c1 × c2) += b1ᵀ (rows × c1) · d (rows × rows) · b2 (rows × c2) · w
        Span<double> db = stackalloc double[rows * c2];
        for (int r = 0; r < rows; r++)
            for (int j = 0; j < c2; j++)
            {
                double s = 0;
                for (int m = 0; m < rows; m++) s += d[r * rows + m] * b2[m * c2 + j];
                db[r * c2 + j] = s;
            }
        for (int i = 0; i < c1; i++)
            for (int j = 0; j < c2; j++)
            {
                double s = 0;
                for (int r = 0; r < rows; r++) s += b1[r * c1 + i] * db[r * c2 + j];
                k[i * c2 + j] += s * w;
            }
    }

    private static double[] Invert4(double[] a)
    {
        var m = (double[])a.Clone();
        var inv = new double[16];
        for (int i = 0; i < 4; i++) inv[i * 4 + i] = 1;
        for (int c = 0; c < 4; c++)
        {
            int p = c;
            for (int r = c + 1; r < 4; r++) if (Math.Abs(m[r * 4 + c]) > Math.Abs(m[p * 4 + c])) p = r;
            if (Math.Abs(m[p * 4 + c]) < 1e-300) throw new ArgumentException("Degenerate shell element (incompatible modes).");
            for (int j = 0; j < 4; j++)
            {
                (m[c * 4 + j], m[p * 4 + j]) = (m[p * 4 + j], m[c * 4 + j]);
                (inv[c * 4 + j], inv[p * 4 + j]) = (inv[p * 4 + j], inv[c * 4 + j]);
            }
            double d = m[c * 4 + c];
            for (int j = 0; j < 4; j++) { m[c * 4 + j] /= d; inv[c * 4 + j] /= d; }
            for (int r = 0; r < 4; r++)
            {
                if (r == c) continue;
                double f = m[r * 4 + c];
                for (int j = 0; j < 4; j++) { m[r * 4 + j] -= f * m[c * 4 + j]; inv[r * 4 + j] -= f * inv[c * 4 + j]; }
            }
        }
        return inv;
    }

    /// <summary>Stress resultants at the four Gauss points (order of <see cref="Gauss"/>) and the centre.</summary>
    public static (ShellStressResultants Center, ShellStressResultants[] Corners) Recover(Element el, ReadOnlySpan<double> u)
    {
        double g = el.E / (2 * (1 + el.Nu));
        var dm = Constitutive(el.E * el.T / (1 - el.Nu * el.Nu), el.Nu);
        var db = Constitutive(el.E * el.T * el.T * el.T / (12 * (1 - el.Nu * el.Nu)), el.Nu);
        double ds = 5.0 / 6 * g * el.T;
        var um = new double[8]; var up = new double[12]; var a = new double[4];
        for (int j = 0; j < 8; j++) um[j] = u[Mem(j)];
        for (int j = 0; j < 12; j++) up[j] = u[Plate(j)];
        for (int i = 0; i < 4; i++)
        {
            double s = 0;
            for (int j = 0; j < 8; j++) s += el.KiiInvKic[i * 8 + j] * um[j];
            a[i] = -s;
        }

        ShellStressResultants At(Point p)
        {
            Span<double> eps = stackalloc double[3], kap = stackalloc double[3], gam = stackalloc double[2];
            for (int r = 0; r < 3; r++)
            {
                double s = 0;
                for (int j = 0; j < 8; j++) s += p.Bm[r * 8 + j] * um[j];
                for (int j = 0; j < 4; j++) s += p.Bi[r * 4 + j] * a[j];
                eps[r] = s;
                double kk = 0;
                for (int j = 0; j < 12; j++) kk += p.Bb[r * 12 + j] * up[j];
                kap[r] = kk;
            }
            for (int r = 0; r < 2; r++)
            {
                double s = 0;
                for (int j = 0; j < 12; j++) s += p.Bs[r * 12 + j] * up[j];
                gam[r] = s;
            }
            double nx = dm[0] * eps[0] + dm[1] * eps[1], ny = dm[3] * eps[0] + dm[4] * eps[1], nxy = dm[8] * eps[2];
            double mx = db[0] * kap[0] + db[1] * kap[1], my = db[3] * kap[0] + db[4] * kap[1], mxy = db[8] * kap[2];
            return new ShellStressResultants(nx, ny, nxy, -mx, -my, -mxy, ds * gam[0], ds * gam[1]);
        }

        var gp = new ShellStressResultants[4];
        for (int q = 0; q < 4; q++) gp[q] = At(el.Points[q]);
        var center = At(Evaluate(el.X, el.Y, 0, 0));
        // Extrapolate the bilinear Gauss-point field to the corners (corner i at ξ = √3·ξᵢ of the Gauss frame).
        var corners = new ShellStressResultants[4];
        Span<double> n = stackalloc double[4], d1 = stackalloc double[4], d2 = stackalloc double[4];
        for (int c = 0; c < 4; c++)
        {
            Shape(Xi[c] * Math.Sqrt(3), Eta[c] * Math.Sqrt(3), n, d1, d2);
            var v = default(ShellStressResultants);
            for (int q = 0; q < 4; q++) v += gp[q] * n[q];
            corners[c] = v;
        }
        return (center, corners);
    }
}

/// <summary>Shell element prepared for the solver.</summary>
internal sealed class CompiledShell
{
    public required int Index { get; init; }
    public required string Name { get; init; }
    public required int[] Nodes { get; init; }
    public required LocalAxes Axes { get; init; }
    /// <summary>Rows = local axes in global components.</summary>
    public required double[] R { get; init; }
    public required Material Material { get; init; }
    public required double Thickness { get; init; }
    public required ShellMitc4.Element Element { get; init; }
    public required double[] KGlobal { get; init; }

    public static CompiledShell Create(int index, ShellElement s, int[] nodes, Vec3[] positions, Material mat)
    {
        Vec3 p1 = positions[nodes[0]], p2 = positions[nodes[1]], p3 = positions[nodes[2]], p4 = positions[nodes[3]];
        var z = Vec3.Cross(p3 - p1, p4 - p2);
        if (z.Length < 1e-12) throw new ArgumentException($"Shell '{s.Name}' has zero area.");
        z = z.Normalized();
        var c = (p1 + p2 + p3 + p4) / 4;
        var x = p2 - p1;
        x = (x - z * Vec3.Dot(x, z));
        if (x.Length < 1e-12) throw new ArgumentException($"Shell '{s.Name}' has coincident first and second nodes.");
        x = x.Normalized();
        var y = Vec3.Cross(z, x);
        var lx = new double[4]; var ly = new double[4];
        for (int i = 0; i < 4; i++)
        {
            var d = positions[nodes[i]] - c;
            lx[i] = Vec3.Dot(d, x); ly[i] = Vec3.Dot(d, y);
        }
        double nu = mat.PoissonRatio;
        if (!(mat.E > 0) || !(nu > -1 && nu < 0.5)) throw new ArgumentException($"Shell '{s.Name}' needs E > 0 and 0 ≤ ν < 0.5 (from E and G).");
        ShellMitc4.Element el;
        try { el = ShellMitc4.Create(lx, ly, mat.E, nu, s.Thickness); }
        catch (ArgumentException ex) { throw new ArgumentException($"Shell '{s.Name}': {ex.Message}", ex); }
        double[] r = [x.X, x.Y, x.Z, y.X, y.Y, y.Z, z.X, z.Y, z.Z];
        return new CompiledShell
        {
            Index = index, Name = s.Name, Nodes = nodes, Axes = new LocalAxes(x, y, z), R = r, Material = mat, Thickness = s.Thickness,
            Element = el, KGlobal = ToGlobal(el.K, r),
        };
    }

    /// <summary>Tᵀ·k·T for 8 blocks of 3.</summary>
    private static double[] ToGlobal(double[] k, double[] r)
    {
        const int n = ShellMitc4.N;
        var tmp = new double[n * n];
        var kg = new double[n * n];
        // tmp = k·T
        for (int i = 0; i < n; i++)
            for (int bj = 0; bj < 8; bj++)
                for (int j = 0; j < 3; j++)
                {
                    double s = 0;
                    for (int m = 0; m < 3; m++) s += k[i * n + bj * 3 + m] * r[m * 3 + j];
                    tmp[i * n + bj * 3 + j] = s;
                }
        // kg = Tᵀ·tmp
        for (int bi = 0; bi < 8; bi++)
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < n; j++)
                {
                    double s = 0;
                    for (int m = 0; m < 3; m++) s += r[m * 3 + i] * tmp[(bi * 3 + m) * n + j];
                    kg[(bi * 3 + i) * n + j] = s;
                }
        return kg;
    }

    /// <summary>Global DOF of local element DOF a (0–23).</summary>
    public int GlobalDof(int a) => Nodes[a / 6] * 6 + a % 6;

    /// <summary>Element displacement vector in local axes.</summary>
    public void LocalDisplacements(ReadOnlySpan<double> u, Span<double> ul)
    {
        for (int b = 0; b < 8; b++)
        {
            int g = Nodes[b / 2] * 6 + (b % 2) * 3;
            for (int i = 0; i < 3; i++)
                ul[b * 3 + i] = R[i * 3] * u[g] + R[i * 3 + 1] * u[g + 1] + R[i * 3 + 2] * u[g + 2];
        }
    }

    /// <summary>Adds K·u (global nodal forces the element exerts) to <paramref name="nodeForce"/>.</summary>
    public void AddNodalForces(ReadOnlySpan<double> u, double[] nodeForce)
    {
        const int n = ShellMitc4.N;
        Span<double> ue = stackalloc double[n];
        for (int a = 0; a < n; a++) ue[a] = u[GlobalDof(a)];
        for (int a = 0; a < n; a++)
        {
            double s = 0;
            for (int b = 0; b < n; b++) s += KGlobal[a * n + b] * ue[b];
            nodeForce[GlobalDof(a)] += s;
        }
    }

    public ShellForces Forces(ReadOnlySpan<double> u)
    {
        Span<double> ul = stackalloc double[ShellMitc4.N];
        LocalDisplacements(u, ul);
        var (center, corners) = ShellMitc4.Recover(Element, ul);
        return new ShellForces(Name, Axes, center, corners);
    }
}
