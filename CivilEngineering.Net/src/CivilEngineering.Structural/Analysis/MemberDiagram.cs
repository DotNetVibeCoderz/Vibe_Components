using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Analysis;

/// <summary>Internal force component of a member diagram.</summary>
public enum ForceComponent
{
    /// <summary>Axial force N (N), tension positive.</summary>
    N,
    /// <summary>Shear along local y (N).</summary>
    Vy,
    /// <summary>Shear along local z (N).</summary>
    Vz,
    /// <summary>Torsion T (N·m).</summary>
    T,
    /// <summary>Bending moment about local y (N·m).</summary>
    My,
    /// <summary>Bending moment about local z (N·m), the major-axis moment of beams.</summary>
    Mz,
}

/// <summary>
/// Internal forces and deflections sampled along a member (local axes, SI units).
/// <para>
/// Sign convention: stress resultants on the positive (+x) face of a cut. N &gt; 0 is tension; Mz &gt; 0
/// compresses the +y fibre (sagging for a beam whose local y points up); dMz/dx = −Vy and dMy/dx = Vz.
/// Uy/Uz are total local displacements (including the end-node translations); deflections relative to the
/// chord are available through <see cref="MaxDeflection"/>.
/// </para>
/// </summary>
public sealed record MemberDiagram(string Member, double Length, Vec3 Start, LocalAxes Axes,
    double[] X, double[] N, double[] Vy, double[] Vz, double[] T, double[] My, double[] Mz,
    double[] Ux, double[] Uy, double[] Uz)
{
    /// <summary>Values of one component.</summary>
    public double[] Values(ForceComponent c) => c switch
    {
        ForceComponent.N => N, ForceComponent.Vy => Vy, ForceComponent.Vz => Vz,
        ForceComponent.T => T, ForceComponent.My => My, _ => Mz,
    };

    /// <summary>Maximum and minimum of a component with their positions (m from node I).</summary>
    public (double Max, double XMax, double Min, double XMin) Extremes(ForceComponent c)
    {
        var v = Values(c);
        int iMax = 0, iMin = 0;
        for (int i = 1; i < v.Length; i++)
        {
            if (v[i] > v[iMax]) iMax = i;
            if (v[i] < v[iMin]) iMin = i;
        }
        return (v[iMax], X[iMax], v[iMin], X[iMin]);
    }

    /// <summary>Largest absolute value of a component.</summary>
    public double MaxAbs(ForceComponent c)
    {
        double m = 0;
        foreach (double x in Values(c)) m = Math.Max(m, Math.Abs(x));
        return m;
    }

    /// <summary>
    /// Largest transverse deflection relative to the chord joining the displaced ends (m) and its position:
    /// the quantity compared with span/360 style limits.
    /// </summary>
    public (double Value, double X) MaxDeflection()
    {
        double best = 0, xb = 0;
        int last = X.Length - 1;
        for (int i = 0; i <= last; i++)
        {
            double t = X[i] / Length;
            double dy = Uy[i] - (Uy[0] + (Uy[last] - Uy[0]) * t);
            double dz = Uz[i] - (Uz[0] + (Uz[last] - Uz[0]) * t);
            double d = Math.Sqrt(dy * dy + dz * dz);
            if (d > best) { best = d; xb = X[i]; }
        }
        return (best, xb);
    }

    /// <summary>Deflected shape in global coordinates with displacements amplified by <paramref name="scale"/>.</summary>
    public Vec3[] DeflectedShape(double scale)
    {
        var p = new Vec3[X.Length];
        for (int i = 0; i < p.Length; i++)
            p[i] = Start + Axes.X * X[i] + Axes.ToGlobal(new Vec3(Ux[i], Uy[i], Uz[i])) * scale;
        return p;
    }

    /// <summary>Global points of the member axis at the stations.</summary>
    public Vec3[] StationPoints()
    {
        var p = new Vec3[X.Length];
        for (int i = 0; i < p.Length; i++) p[i] = Start + Axes.X * X[i];
        return p;
    }
}

internal static class MemberDiagramBuilder
{
    public static MemberDiagram Build(StaticResult result, int m, int stations, bool includeLoadPoints)
    {
        if (stations < 2) throw new ArgumentOutOfRangeException(nameof(stations), "At least 2 stations are required.");
        var cm = result.Compiled;
        var mem = cm.Members[m];
        double l = mem.Length;
        var loads = result.MemberSpanLoads(m);
        var end = result.MemberEndForceSpan(m);

        // Stations: uniform plus both sides of concentrated loads.
        var xs = new List<(double X, bool Include)>(stations + 8);
        for (int i = 0; i < stations; i++) xs.Add((l * i / (stations - 1), true));
        if (includeLoadPoints && loads is not null)
            foreach (var s in loads)
                if (s.IsPoint && s.A > 1e-9 && s.A < l - 1e-9)
                {
                    xs.RemoveAll(p => Math.Abs(p.X - s.A) < 1e-9);
                    xs.Add((s.A, false));
                    xs.Add((s.A, true));
                }
        xs.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Include.CompareTo(b.Include));
        int n = xs.Count;
        var x = new double[n];
        var fN = new double[n]; var fVy = new double[n]; var fVz = new double[n];
        var fT = new double[n]; var fMy = new double[n]; var fMz = new double[n];
        Span<double> f = stackalloc double[3];
        Span<double> mm = stackalloc double[3];
        for (int k = 0; k < n; k++)
        {
            var (xk, inc) = xs[k];
            x[k] = xk;
            Resultants(end, loads, xk, inc, f, mm);
            fN[k] = -f[0]; fVy[k] = -f[1]; fVz[k] = -f[2];
            fT[k] = -mm[0]; fMy[k] = -mm[1]; fMz[k] = -mm[2];
        }

        // Deflections: integrate curvature on a fine grid, anchored at end I and corrected to end J.
        // Integration grid: uniform points plus every station and every load discontinuity, so that the
        // piecewise-polynomial curvature is smooth inside each interval and Simpson's rule is (nearly) exact.
        var ul = result.MemberLocalDisplacement(m);
        int nf = Math.Max(100, 4 * stations);
        var grid = new List<double>(nf + n + 8);
        for (int i = 0; i <= nf; i++) grid.Add(l * i / nf);
        foreach (var p in xs) grid.Add(p.X);
        if (loads is not null)
            foreach (var s in loads) { grid.Add(Math.Clamp(s.A, 0, l)); grid.Add(Math.Clamp(s.B, 0, l)); }
        grid.Sort();
        var gx = new List<double>(grid.Count);
        foreach (double g in grid) if (gx.Count == 0 || g - gx[^1] > 1e-9 * l) gx.Add(g);
        gx[^1] = l;
        int ng = gx.Count;
        var gu = new double[ng]; var gv = new double[ng]; var gw = new double[ng];
        var e = mem.Material.E; var sec = mem.Section;
        if (mem.IsTruss)
        {
            for (int i = 0; i < ng; i++)
            {
                double t = gx[i] / l;
                gu[i] = ul[0] + (ul[6] - ul[0]) * t;
                gv[i] = ul[1] + (ul[7] - ul[1]) * t;
                gw[i] = ul[2] + (ul[8] - ul[2]) * t;
            }
        }
        else
        {
            double v = ul[1], th = ul[5], w = ul[2], ph = -ul[4], u = ul[0];
            double eiz = e * sec.Iz, eiy = e * sec.Iy, ea = e * sec.A;
            // v'' = Mz/EIz, w'' = −My/EIy, u' = N/EA (with Mz = −m[2], My = −m[1], N = −f[0]).
            static (double Kz, double Ky, double Ax) Curv(ReadOnlySpan<double> end, List<LocalSpanLoad>? loads, double at, bool inc,
                Span<double> ff, Span<double> mo, double eiz, double eiy, double ea)
            {
                Resultants(end, loads, at, inc, ff, mo);
                return (-mo[2] / eiz, mo[1] / eiy, -ff[0] / ea);
            }
            gu[0] = u; gv[0] = v; gw[0] = w;
            for (int i = 1; i < ng; i++)
            {
                double x0 = gx[i - 1], x1 = gx[i], h = x1 - x0;
                // Values just right of x0 and just left of x1 (point loads sit on grid points).
                var c0 = Curv(end, loads, x0, true, f, mm, eiz, eiy, ea);
                var cmid = Curv(end, loads, 0.5 * (x0 + x1), true, f, mm, eiz, eiy, ea);
                var c1 = Curv(end, loads, x1, false, f, mm, eiz, eiy, ea);
                v += th * h + h * h * (c0.Kz + 2 * cmid.Kz) / 6;
                th += h * (c0.Kz + 4 * cmid.Kz + c1.Kz) / 6;
                w += ph * h + h * h * (c0.Ky + 2 * cmid.Ky) / 6;
                ph += h * (c0.Ky + 4 * cmid.Ky + c1.Ky) / 6;
                u += h * (c0.Ax + 4 * cmid.Ax + c1.Ax) / 6;
                gu[i] = u; gv[i] = v; gw[i] = w;
            }
            // Remove the (round-off level) drift so the curve ends exactly at node J.
            double cu = ul[6] - gu[ng - 1], cv = ul[7] - gv[ng - 1], cw = ul[8] - gw[ng - 1];
            for (int i = 0; i < ng; i++)
            {
                double t = gx[i] / l;
                gu[i] += cu * t; gv[i] += cv * t; gw[i] += cw * t;
            }
        }
        var dx = new double[n]; var dy = new double[n]; var dz = new double[n];
        for (int k = 0; k < n; k++)
        {
            int i = gx.BinarySearch(x[k]);
            if (i < 0)
            {
                // Station not on the grid (cannot normally happen): interpolate.
                int hi = Math.Clamp(~i, 1, ng - 1), lo = hi - 1;
                double t = (x[k] - gx[lo]) / (gx[hi] - gx[lo]);
                dx[k] = gu[lo] + (gu[hi] - gu[lo]) * t; dy[k] = gv[lo] + (gv[hi] - gv[lo]) * t; dz[k] = gw[lo] + (gw[hi] - gw[lo]) * t;
                continue;
            }
            dx[k] = gu[i]; dy[k] = gv[i]; dz[k] = gw[i];
        }
        return new MemberDiagram(mem.Name, l, cm.Positions[mem.I], mem.Axes, x, fN, fVy, fVz, fT, fMy, fMz, dx, dy, dz);
    }

    /// <summary>Resultant (force, moment about the cut) of end-I forces and span loads on [0, x].</summary>
    private static void Resultants(ReadOnlySpan<double> end, List<LocalSpanLoad>? loads, double x, bool includeAtX, Span<double> f, Span<double> m)
    {
        f[0] = end[0]; f[1] = end[1]; f[2] = end[2];
        // M + (0 − x)·eₓ × F = (Mx, My + x·Fz, Mz − x·Fy)
        m[0] = end[3]; m[1] = end[4] + x * end[2]; m[2] = end[5] - x * end[1];
        if (loads is null) return;
        foreach (var s in loads) SpanLoadMath.AddLeftResultant(s, x, includeAtX, f, m);
    }
}
