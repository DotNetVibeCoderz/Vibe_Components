using OilGas.Numerics;

namespace OilGas.WellLog;

/// <summary>Net reservoir / net pay cutoffs (fractions).</summary>
public sealed record PayCutoffs(double MaxVsh = 0.4, double MinPorosity = 0.08, double MaxSw = 0.6);

/// <summary>Net pay summary over an interval. Thickness units follow the depth index.</summary>
/// <param name="Gross">Gross interval thickness.</param>
/// <param name="NetReservoir">Thickness passing Vsh and porosity cutoffs.</param>
/// <param name="NetPay">Thickness passing Vsh, porosity and Sw cutoffs.</param>
/// <param name="NetToGross">Net pay / gross.</param>
/// <param name="AvgPorosity">Thickness-weighted porosity over net pay.</param>
/// <param name="AvgSw">Pore-volume-weighted Sw over net pay.</param>
/// <param name="AvgVsh">Thickness-weighted Vsh over net pay.</param>
/// <param name="PhiH">Σ φ·h over net pay.</param>
/// <param name="Hcpv">Hydrocarbon pore thickness Σ φ (1 − Sw) h over net pay (HCPV per unit area).</param>
public sealed record PaySummary(double Top, double Base, double Gross, double NetReservoir, double NetPay, double NetToGross,
    double AvgPorosity, double AvgSw, double AvgVsh, double PhiH, double Hcpv);

/// <summary>Net reservoir / net pay flagging and summation.</summary>
public static class NetPay
{
    /// <summary>Flag net reservoir and net pay samples.</summary>
    public static (bool[] Reservoir, bool[] Pay) Flag(ReadOnlySpan<double> vsh, ReadOnlySpan<double> phi, ReadOnlySpan<double> sw, PayCutoffs cut)
    {
        var res = new bool[phi.Length];
        var pay = new bool[phi.Length];
        for (int i = 0; i < phi.Length; i++)
        {
            res[i] = vsh[i] <= cut.MaxVsh && phi[i] >= cut.MinPorosity;
            pay[i] = res[i] && sw[i] <= cut.MaxSw;
        }
        return (res, pay);
    }

    /// <summary>
    /// Summarize net pay between <paramref name="top"/> and <paramref name="bottom"/> (inclusive). Each sample represents
    /// a thickness equal to half the distance to its neighbours (handles irregular sampling).
    /// </summary>
    public static PaySummary Summarize(ReadOnlySpan<double> depth, ReadOnlySpan<double> vsh, ReadOnlySpan<double> phi, ReadOnlySpan<double> sw,
        PayCutoffs cut, double top = double.NegativeInfinity, double bottom = double.PositiveInfinity)
    {
        double gross = 0, netRes = 0, netPay = 0, phiH = 0, hcpv = 0, vshH = 0, swPv = 0, first = double.NaN, last = double.NaN;
        int n = depth.Length;
        for (int i = 0; i < n; i++)
        {
            double d = depth[i];
            if (d < top || d > bottom) continue;
            double h = 0.5 * System.Math.Abs((i + 1 < n ? depth[i + 1] : d) - (i > 0 ? depth[i - 1] : d));
            if (n == 1) h = 0;
            if (double.IsNaN(first)) first = d;
            last = d;
            gross += h;
            bool res = vsh[i] <= cut.MaxVsh && phi[i] >= cut.MinPorosity;
            if (!res) continue;
            netRes += h;
            if (!(sw[i] <= cut.MaxSw)) continue;
            netPay += h;
            phiH += phi[i] * h;
            vshH += vsh[i] * h;
            swPv += sw[i] * phi[i] * h;
            hcpv += phi[i] * (1 - sw[i]) * h;
        }
        return new PaySummary(first, last, gross, netRes, netPay, gross > 0 ? netPay / gross : 0,
            netPay > 0 ? phiH / netPay : double.NaN, phiH > 0 ? swPv / phiH : double.NaN, netPay > 0 ? vshH / netPay : double.NaN, phiH, hcpv);
    }
}

/// <summary>Simple lithology classes from log responses.</summary>
public enum Lithology : byte { Unknown = 0, Shale = 1, Sand = 2, GasSand = 3, ShalySand = 4, Carbonate = 5, Coal = 6 }

/// <summary>Rule-based lithology flags (quick-look).</summary>
public static class LithologyClassifier
{
    /// <summary>
    /// Classify each sample: coal (ρb &lt; 1.9 g/cc), shale (Vsh ≥ shaleCutoff), carbonate (ρma-apparent &gt; 2.75 when φN≈φD),
    /// gas sand (neutron-density crossover φD − φN &gt; gasThreshold), shaly sand (Vsh ≥ shalySandCutoff), otherwise sand.
    /// </summary>
    public static Lithology[] Classify(ReadOnlySpan<double> vsh, ReadOnlySpan<double> rhobGcc, ReadOnlySpan<double> nphiFrac,
        double shaleCutoff = 0.5, double shalySandCutoff = 0.25, double gasThreshold = 0.03, double rhoMatrix = 2.65)
    {
        var r = new Lithology[vsh.Length];
        for (int i = 0; i < r.Length; i++)
        {
            double v = vsh[i], rho = rhobGcc.Length > i ? rhobGcc[i] : double.NaN, nphi = nphiFrac.Length > i ? nphiFrac[i] : double.NaN;
            if (double.IsNaN(v)) { r[i] = Lithology.Unknown; continue; }
            if (rho < 1.9) { r[i] = Lithology.Coal; continue; }
            if (v >= shaleCutoff) { r[i] = Lithology.Shale; continue; }
            double phiD = double.IsNaN(rho) ? double.NaN : Porosity.Density(rho, rhoMatrix);
            if (!double.IsNaN(phiD) && !double.IsNaN(nphi))
            {
                if (phiD - nphi > gasThreshold) { r[i] = Lithology.GasSand; continue; }
                // apparent matrix density assuming φ = φN: limestone/dolomite matrices are heavier than quartz
                double rhoMaApp = nphi < 0.99 ? (rho - nphi * 1.0) / (1 - nphi) : double.NaN;
                if (rhoMaApp > 2.75 && v < shalySandCutoff) { r[i] = Lithology.Carbonate; continue; }
            }
            r[i] = v >= shalySandCutoff ? Lithology.ShalySand : Lithology.Sand;
        }
        return r;
    }
}

/// <summary>A named depth interval.</summary>
public sealed record Zone(string Name, double Top, double Base)
{
    public double Thickness => Base - Top;
    public bool Contains(double depth) => depth >= Top && depth <= Base;
}

/// <summary>Descriptive statistics of a curve within a zone.</summary>
public sealed record ZoneStatistics(string Zone, string Curve, int Count, double Min, double Max, double Mean, double StdDev, double P10, double P50, double P90);

/// <summary>Zonation helpers: build zones from flags, compute per-zone statistics.</summary>
public static class Zonation
{
    /// <summary>Build contiguous zones where <paramref name="flags"/> is true (minimum thickness filter).</summary>
    public static List<Zone> FromFlags(ReadOnlySpan<double> depth, ReadOnlySpan<bool> flags, double minThickness = 0, string prefix = "Zone")
    {
        var zones = new List<Zone>();
        int start = -1;
        for (int i = 0; i <= depth.Length; i++)
        {
            bool f = i < depth.Length && flags[i];
            if (f && start < 0) start = i;
            else if (!f && start >= 0)
            {
                double top = depth[start], bas = depth[i - 1];
                if (bas - top >= minThickness) zones.Add(new Zone($"{prefix}-{zones.Count + 1}", top, bas));
                start = -1;
            }
        }
        return zones;
    }

    /// <summary>Zones from a lithology array (contiguous runs of the same class).</summary>
    public static List<(Zone Zone, Lithology Lithology)> FromLithology(ReadOnlySpan<double> depth, ReadOnlySpan<Lithology> lith, double minThickness = 0)
    {
        var r = new List<(Zone, Lithology)>();
        int s = 0;
        for (int i = 1; i <= depth.Length; i++)
        {
            if (i < depth.Length && lith[i] == lith[s]) continue;
            if (depth[i - 1] - depth[s] >= minThickness) r.Add((new Zone($"{lith[s]}-{r.Count + 1}", depth[s], depth[i - 1]), lith[s]));
            s = i;
        }
        return r;
    }

    /// <summary>Statistics of a curve inside a zone (NaN ignored). P10/P50/P90 are percentiles 10/50/90.</summary>
    public static ZoneStatistics Statistics(ReadOnlySpan<double> depth, ReadOnlySpan<double> values, Zone zone, string curveName = "")
    {
        var v = new List<double>();
        for (int i = 0; i < depth.Length; i++) if (zone.Contains(depth[i]) && !double.IsNaN(values[i])) v.Add(values[i]);
        if (v.Count == 0) return new ZoneStatistics(zone.Name, curveName, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
        var a = v.ToArray();
        return new ZoneStatistics(zone.Name, curveName, a.Length, Stats.Min(a), Stats.Max(a), Stats.Mean(a), Stats.StdDev(a),
            Stats.Percentile(a, 10), Stats.Percentile(a, 50), Stats.Percentile(a, 90));
    }
}
