namespace OilGas.Thermo;

/// <summary>Formation water (brine) PVT correlations, McCain (1990/1991), field units.</summary>
public static class WaterPvt
{
    /// <summary>
    /// McCain (1990) water FVF, rb/STB: Bw = (1 + ΔVwp)(1 + ΔVwT) with
    /// ΔVwT = −1.0001e-2 + 1.33391e-4·T + 5.50654e-7·T²,
    /// ΔVwp = −1.95301e-9·p·T − 1.72834e-13·p²·T − 3.58922e-7·p − 2.25341e-10·p².
    /// </summary>
    public static double Fvf(double pressurePsia, double temperatureF)
    {
        double t = temperatureF, p = pressurePsia;
        double dvt = -1.0001e-2 + 1.33391e-4 * t + 5.50654e-7 * t * t;
        double dvp = -1.95301e-9 * p * t - 1.72834e-13 * p * p * t - 3.58922e-7 * p - 2.25341e-10 * p * p;
        return (1 + dvp) * (1 + dvt);
    }

    /// <summary>
    /// McCain (1990) gas solubility in water, scf/STB: pure-water Rswp = A + B·p + C·p² (cubic/quartic in T),
    /// corrected for salinity by log10(Rsw/Rswp) = −0.0840655·S·T^−0.285854.
    /// </summary>
    public static double SolutionGas(double pressurePsia, double temperatureF, double salinityWtPct = 0)
    {
        double t = temperatureF, p = pressurePsia;
        double a = 8.15839 - 6.12265e-2 * t + 1.91663e-4 * t * t - 2.1654e-7 * t * t * t;
        double b = 1.01021e-2 - 7.44241e-5 * t + 3.05553e-7 * t * t - 2.94883e-10 * t * t * t;
        double c = -1e-7 * (9.02505 - 0.130237 * t + 8.53425e-4 * t * t - 2.34122e-6 * t * t * t + 2.37049e-9 * t * t * t * t);
        double rswp = Math.Max(0, a + b * p + c * p * p);
        if (salinityWtPct <= 0) return rswp;
        return rswp * Math.Pow(10, -0.0840655 * salinityWtPct * Math.Pow(t, -0.285854));
    }

    /// <summary>
    /// McCain (1991) brine viscosity, cP: μ1 = A·T^−B (salinity-dependent A, B) × (0.9994 + 4.0295e-5·p + 3.1062e-9·p²).
    /// </summary>
    public static double Viscosity(double pressurePsia, double temperatureF, double salinityWtPct = 0)
    {
        double s = salinityWtPct;
        double a = 109.574 - 8.40564 * s + 0.313314 * s * s + 8.72213e-3 * s * s * s;
        double b = 1.12166 - 2.63951e-2 * s + 6.79461e-4 * s * s + 5.47119e-5 * s * s * s - 1.55586e-6 * s * s * s * s;
        return a * Math.Pow(temperatureF, -b) * (0.9994 + 4.0295e-5 * pressurePsia + 3.1062e-9 * pressurePsia * pressurePsia);
    }

    /// <summary>Brine density at standard conditions, lbm/ft³ (McCain 1991): 62.368 + 0.438603·S + 1.60074e-3·S².</summary>
    public static double StandardDensityLbmFt3(double salinityWtPct = 0) =>
        62.368 + 0.438603 * salinityWtPct + 1.60074e-3 * salinityWtPct * salinityWtPct;

    /// <summary>In-situ brine density ρw = ρw,std/Bw, lbm/ft³ (dissolved gas mass neglected).</summary>
    public static double DensityLbmFt3(double pressurePsia, double temperatureF, double salinityWtPct = 0) =>
        StandardDensityLbmFt3(salinityWtPct) / Fvf(pressurePsia, temperatureF);

    /// <summary>
    /// Osif (1988) brine compressibility (above bubble point), 1/psi: cw = 1/(7.033p + 541.5·C − 537·T + 403300), C = NaCl g/L.
    /// </summary>
    public static double Compressibility(double pressurePsia, double temperatureF, double salinityWtPct = 0)
    {
        double cNaCl = salinityWtPct * 10 * StandardDensityLbmFt3(salinityWtPct) / 62.368;
        return 1.0 / (7.033 * pressurePsia + 541.5 * cNaCl - 537.0 * temperatureF + 403300);
    }

    /// <summary>
    /// Gas-water interfacial tension, dyn/cm (Jennings-Newman 1971 as presented by Ahmed): linear interpolation in T between
    /// σ74 = 75 − 1.108·p^0.349 and σ280 = 53 − 0.1048·p^0.637.
    /// </summary>
    public static double SurfaceTension(double pressurePsia, double temperatureF)
    {
        double s74 = 75 - 1.108 * Math.Pow(pressurePsia, 0.349);
        double s280 = 53 - 0.1048 * Math.Pow(pressurePsia, 0.637);
        double s = s74 + (temperatureF - 74) * (s280 - s74) / 206.0;
        return Math.Max(1.0, s);
    }
}
