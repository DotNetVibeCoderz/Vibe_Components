using OilGas.Numerics;

namespace OilGas.Reservoir;

/// <summary>Production/PVT data at one pressure for oil material balance (field units; Bg in rb/scf).</summary>
public readonly record struct MbalPoint(double PressurePsia, double NpStb, double GpScf, double WpStb, double Bo, double RsScfPerStb, double BgRbPerScf,
    double Bw = 1.0, double WinjStb = 0, double GinjScf = 0);

/// <summary>Initial reservoir conditions for oil material balance.</summary>
public sealed record MbalInitial(double PressurePsia, double Boi, double RsiScfPerStb, double BgiRbPerScf, double Swi = 0.2,
    double WaterCompressibilityPerPsi = 3e-6, double FormationCompressibilityPerPsi = 4e-6);

/// <summary>Havlena-Odeh solution: OOIP N (STB), gas-cap ratio m, aquifer constant and plot data.</summary>
public sealed record HavlenaOdehResult(string Method, double OoipStb, double GasCapRatio, double AquiferConstant, double RSquared,
    double[] PlotX, double[] PlotY, double[] F, double[] Eo, double[] Eg, double[] Efw);

/// <summary>
/// Havlena-Odeh (1963) straight-line material balance for oil reservoirs:
/// F = N·(Eo + m·Eg + Efw) + We, with F = Np[Bo + (Rp − Rs)Bg] + Wp·Bw − Winj·Bw − Ginj·Bg.
/// </summary>
public static class HavlenaOdeh
{
    /// <summary>Compute underground withdrawal F and expansion terms Eo, Eg, Efw for each point.</summary>
    public static (double[] F, double[] Eo, double[] Eg, double[] Efw) Terms(ReadOnlySpan<MbalPoint> pts, MbalInitial ini, double gasCapRatio = 0)
    {
        int n = pts.Length;
        var f = new double[n]; var eo = new double[n]; var eg = new double[n]; var efw = new double[n];
        for (int i = 0; i < n; i++)
        {
            var p = pts[i];
            double rp = p.NpStb > 0 ? p.GpScf / p.NpStb : 0;
            f[i] = p.NpStb * (p.Bo + (rp - p.RsScfPerStb) * p.BgRbPerScf) + p.WpStb * p.Bw - p.WinjStb * p.Bw - p.GinjScf * p.BgRbPerScf;
            eo[i] = (p.Bo - ini.Boi) + (ini.RsiScfPerStb - p.RsScfPerStb) * p.BgRbPerScf;
            eg[i] = ini.Boi * (p.BgRbPerScf / ini.BgiRbPerScf - 1);
            efw[i] = (1 + gasCapRatio) * ini.Boi * (ini.WaterCompressibilityPerPsi * ini.Swi + ini.FormationCompressibilityPerPsi) / (1 - ini.Swi)
                     * (ini.PressurePsia - p.PressurePsia);
        }
        return (f, eo, eg, efw);
    }

    /// <summary>Volumetric (no aquifer) reservoir with known gas-cap ratio m: N = ΣF·Et/ΣEt² (line through origin of F vs Et).</summary>
    public static HavlenaOdehResult SolveKnownGasCap(ReadOnlySpan<MbalPoint> pts, MbalInitial ini, double gasCapRatio = 0)
    {
        var (f, eo, eg, efw) = Terms(pts, ini, gasCapRatio);
        int n = f.Length;
        var et = new double[n];
        double sxy = 0, sxx = 0;
        for (int i = 0; i < n; i++) { et[i] = eo[i] + gasCapRatio * eg[i] + efw[i]; sxy += et[i] * f[i]; sxx += et[i] * et[i]; }
        double N = sxy / sxx;
        var pred = new double[n];
        for (int i = 0; i < n; i++) pred[i] = N * et[i];
        return new HavlenaOdehResult("F vs Et (through origin)", N, gasCapRatio, 0, Stats.RSquared(f, pred), et, f, f, eo, eg, efw);
    }

    /// <summary>Unknown gas cap: F/Eo vs Eg/Eo straight line → intercept N, slope m·N.</summary>
    public static HavlenaOdehResult SolveUnknownGasCap(ReadOnlySpan<MbalPoint> pts, MbalInitial ini)
    {
        var (f, eo, eg, efw) = Terms(pts, ini, 0);
        var list = new List<int>();
        for (int i = 0; i < f.Length; i++) if (eo[i] + efw[i] > 1e-12) list.Add(i);
        var x = new double[list.Count]; var y = new double[list.Count];
        for (int k = 0; k < list.Count; k++) { int i = list[k]; double e = eo[i] + efw[i]; x[k] = eg[i] / e; y[k] = f[i] / e; }
        var fit = Stats.LinearRegression(x, y);
        double N = fit.Intercept;
        return new HavlenaOdehResult("F/Eo vs Eg/Eo", N, fit.Slope / N, 0, fit.RSquared, x, y, f, eo, eg, efw);
    }

    /// <summary>
    /// Water drive with an aquifer model: F/Et vs We/Et → intercept N, slope = aquifer constant multiplier C (≈1 when the unit influx is exact).
    /// </summary>
    /// <param name="pts">Data points.</param>
    /// <param name="ini">Initial conditions.</param>
    /// <param name="cumulativeInfluxRb">Aquifer influx (rb) for each point, computed with an aquifer model (possibly with unit constant).</param>
    /// <param name="gasCapRatio">Known gas cap ratio m.</param>
    public static HavlenaOdehResult SolveWithWaterInflux(ReadOnlySpan<MbalPoint> pts, MbalInitial ini, ReadOnlySpan<double> cumulativeInfluxRb, double gasCapRatio = 0)
    {
        var (f, eo, eg, efw) = Terms(pts, ini, gasCapRatio);
        var xs = new List<double>(); var ys = new List<double>();
        for (int i = 0; i < f.Length; i++)
        {
            double et = eo[i] + gasCapRatio * eg[i] + efw[i];
            if (et <= 1e-12) continue;
            xs.Add(cumulativeInfluxRb[i] / et); ys.Add(f[i] / et);
        }
        var x = xs.ToArray(); var y = ys.ToArray();
        var fit = Stats.LinearRegression(x, y);
        return new HavlenaOdehResult("F/Et vs We/Et", fit.Intercept, gasCapRatio, fit.Slope, fit.RSquared, x, y, f, eo, eg, efw);
    }

    /// <summary>Drive indices (depletion, gas cap, water, compaction) at each point for a solved N, m and influx.</summary>
    public static (double[] Depletion, double[] GasCap, double[] Water, double[] Compaction) DriveIndices(ReadOnlySpan<MbalPoint> pts, MbalInitial ini,
        double ooipStb, double gasCapRatio, ReadOnlySpan<double> cumulativeInfluxRb)
    {
        var (f, eo, eg, efw) = Terms(pts, ini, gasCapRatio);
        int n = f.Length;
        var di = new double[n]; var gi = new double[n]; var wi = new double[n]; var ci = new double[n];
        for (int i = 0; i < n; i++)
        {
            double we = cumulativeInfluxRb.Length > i ? cumulativeInfluxRb[i] - pts[i].WpStb * pts[i].Bw : 0;
            double tot = ooipStb * (eo[i] + gasCapRatio * eg[i] + efw[i]) + we;
            if (tot <= 0) continue;
            di[i] = ooipStb * eo[i] / tot; gi[i] = ooipStb * gasCapRatio * eg[i] / tot; ci[i] = ooipStb * efw[i] / tot; wi[i] = we / tot;
        }
        return (di, gi, wi, ci);
    }
}

/// <summary>Gas p/z material balance result.</summary>
public sealed record PzResult(double OgipScf, double InitialPzPsia, double SlopePsiPerScf, double RSquared, double[] PzPsia, double[] GpScf)
{
    /// <summary>Cumulative gas at an abandonment p/z, scf.</summary>
    public double GpAtPz(double pzAbandonPsia) => (pzAbandonPsia - InitialPzPsia) / SlopePsiPerScf;
    /// <summary>Recovery factor at an abandonment p/z.</summary>
    public double RecoveryFactorAt(double pzAbandonPsia) => GpAtPz(pzAbandonPsia) / OgipScf;
}

/// <summary>Gas reservoir material balance: p/z vs Gp straight line (volumetric depletion) and Cole plot diagnostics.</summary>
public static class GasMaterialBalance
{
    /// <summary>Fit p/z = (p/z)i·(1 − Gp/G) → G = −intercept/slope.</summary>
    public static PzResult PzPlot(ReadOnlySpan<double> pressurePsia, ReadOnlySpan<double> z, ReadOnlySpan<double> gpScf)
    {
        var pz = new double[pressurePsia.Length];
        for (int i = 0; i < pz.Length; i++) pz[i] = pressurePsia[i] / z[i];
        var fit = Stats.LinearRegression(gpScf, pz);
        return new PzResult(-fit.Intercept / fit.Slope, fit.Intercept, fit.Slope, fit.RSquared, pz, gpScf.ToArray());
    }

    /// <summary>Cole plot: F/Eg vs Gp (horizontal for volumetric, rising for water drive). Bg in rcf/scf.</summary>
    public static (double[] GpScf, double[] FOverEg) ColePlot(ReadOnlySpan<double> gpScf, ReadOnlySpan<double> bg, double bgi, ReadOnlySpan<double> wpStb = default)
    {
        var y = new double[gpScf.Length];
        for (int i = 0; i < y.Length; i++)
        {
            double f = gpScf[i] * bg[i] + (wpStb.Length > i ? wpStb[i] * 5.614583 : 0);
            double eg = bg[i] - bgi;
            y[i] = eg > 0 ? f / eg : double.NaN;
        }
        return (gpScf.ToArray(), y);
    }
}

/// <summary>Aquifer influx model interface: cumulative influx (rb) for a boundary pressure history.</summary>
public interface IAquiferModel
{
    /// <summary>Cumulative water influx (rb) at each time (days) for the reservoir/aquifer boundary pressure (psia). times[0] is the initial state.</summary>
    double[] CumulativeInflux(ReadOnlySpan<double> timeDays, ReadOnlySpan<double> boundaryPressurePsia);
}

/// <summary>
/// Fetkovich (1971) pseudo-steady-state finite aquifer: Wei = ct·Wi·pi, ΔWe_n = Wei/pi·(p̄a,n−1 − p̄n)·[1 − exp(−J·pi·Δt/Wei)].
/// </summary>
/// <param name="InitialPressurePsia">Initial aquifer pressure.</param>
/// <param name="AquiferWaterVolumeBbl">Initial aquifer water volume Wi, bbl.</param>
/// <param name="TotalCompressibilityPerPsi">ct = cw + cf.</param>
/// <param name="ProductivityIndexBblPerDayPsi">Aquifer productivity index J, bbl/d/psi.</param>
public sealed record FetkovichAquifer(double InitialPressurePsia, double AquiferWaterVolumeBbl, double TotalCompressibilityPerPsi, double ProductivityIndexBblPerDayPsi)
    : IAquiferModel
{
    /// <summary>Maximum encroachable water Wei, bbl.</summary>
    public double MaxInfluxBbl => TotalCompressibilityPerPsi * AquiferWaterVolumeBbl * InitialPressurePsia;

    /// <inheritdoc />
    public double[] CumulativeInflux(ReadOnlySpan<double> timeDays, ReadOnlySpan<double> p)
    {
        var we = new double[timeDays.Length];
        double wei = MaxInfluxBbl, pi = InitialPressurePsia, pa = pi, cum = 0;
        for (int n = 1; n < we.Length; n++)
        {
            double dt = timeDays[n] - timeDays[n - 1];
            double pbar = 0.5 * (p[n] + p[n - 1]);
            double dwe = wei / pi * (pa - pbar) * (1 - Math.Exp(-ProductivityIndexBblPerDayPsi * pi * dt / wei));
            cum += dwe;
            pa = pi * (1 - cum / wei);
            we[n] = cum;
        }
        return we;
    }
}

/// <summary>
/// Carter-Tracy (1960) infinite-acting radial aquifer with Edwards (1972) dimensionless pressure approximations:
/// We_n = We_n−1 + (tD_n − tD_n−1)·[B·Δp_n − We_n−1·pD′_n]/[pD_n − tD_n−1·pD′_n].
/// </summary>
/// <param name="InitialPressurePsia">Initial pressure.</param>
/// <param name="Porosity">Aquifer porosity.</param>
/// <param name="TotalCompressibilityPerPsi">Aquifer total compressibility.</param>
/// <param name="ThicknessFt">Aquifer thickness.</param>
/// <param name="ReservoirRadiusFt">Reservoir (inner aquifer) radius.</param>
/// <param name="PermeabilityMd">Aquifer permeability.</param>
/// <param name="WaterViscosityCp">Water viscosity.</param>
/// <param name="EncroachmentAngleDeg">Encroachment angle (360 = full radial).</param>
public sealed record CarterTracyAquifer(double InitialPressurePsia, double Porosity, double TotalCompressibilityPerPsi, double ThicknessFt,
    double ReservoirRadiusFt, double PermeabilityMd, double WaterViscosityCp = 0.5, double EncroachmentAngleDeg = 360) : IAquiferModel
{
    /// <summary>Aquifer constant B = 1.119·φ·ct·h·ro²·(θ/360), bbl/psi.</summary>
    public double AquiferConstant => 1.119 * Porosity * TotalCompressibilityPerPsi * ThicknessFt * ReservoirRadiusFt * ReservoirRadiusFt * EncroachmentAngleDeg / 360.0;

    /// <summary>Dimensionless time tD = 0.0063283·k·t/(φ·μ·ct·ro²), t in days.</summary>
    public double DimensionlessTime(double days) =>
        0.0063283 * PermeabilityMd * days / (Porosity * WaterViscosityCp * TotalCompressibilityPerPsi * ReservoirRadiusFt * ReservoirRadiusFt);

    /// <summary>Edwards infinite-acting dimensionless pressure pD(tD) and derivative.</summary>
    public static (double pD, double dpD) Edwards(double tD)
    {
        if (tD <= 0) return (0, 0);
        if (tD < 0.01) return (2 * Math.Sqrt(tD / Math.PI), 1 / Math.Sqrt(Math.PI * tD));
        if (tD <= 500)
        {
            double s = Math.Sqrt(tD);
            double pd = (370.529 * s + 137.582 * tD + 5.69549 * tD * s) / (328.834 + 265.488 * s + 45.2157 * tD + tD * s);
            double dpd = (716.441 + 46.7984 * s + 270.038 * tD + 71.0098 * tD * s) /
                         (1296.86 * s + 1204.73 * tD + 618.618 * tD * s + 538.072 * tD * tD + 142.41 * tD * tD * s);
            return (pd, dpd);
        }
        return (0.5 * (Math.Log(tD) + 0.80907), 0.5 / tD);
    }

    /// <inheritdoc />
    public double[] CumulativeInflux(ReadOnlySpan<double> timeDays, ReadOnlySpan<double> p)
    {
        var we = new double[timeDays.Length];
        double b = AquiferConstant;
        for (int n = 1; n < we.Length; n++)
        {
            double tdn = DimensionlessTime(timeDays[n] - timeDays[0]), tdp = DimensionlessTime(timeDays[n - 1] - timeDays[0]);
            var (pd, dpd) = Edwards(tdn);
            double dp = InitialPressurePsia - p[n];
            we[n] = we[n - 1] + (tdn - tdp) * (b * dp - we[n - 1] * dpd) / (pd - tdp * dpd);
        }
        return we;
    }
}
