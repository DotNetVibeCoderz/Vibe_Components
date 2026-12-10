namespace OilGas.Physics;

/// <summary>A concentric cylindrical layer (steel wall, coating, insulation, concrete...) around a pipe.</summary>
/// <param name="ThicknessIn">Radial thickness, in.</param>
/// <param name="ConductivityBtuHrFtF">Thermal conductivity, Btu/(hr·ft·°F).</param>
/// <param name="Name">Optional label.</param>
public readonly record struct PipeLayer(double ThicknessIn, double ConductivityBtuHrFtF, string Name = "");

/// <summary>Overall heat-transfer result for a multi-layer pipe.</summary>
/// <param name="UoBtuHrFt2F">Overall coefficient referred to the outermost surface, Btu/(hr·ft²·°F).</param>
/// <param name="UiBtuHrFt2F">Overall coefficient referred to the inner (bore) surface, Btu/(hr·ft²·°F).</param>
/// <param name="OuterDiameterIn">Outermost diameter, in.</param>
/// <param name="ResistancePerFtHrFtFBtu">Total thermal resistance per unit length, hr·ft·°F/Btu.</param>
public readonly record struct OverallHeatTransfer(double UoBtuHrFt2F, double UiBtuHrFt2F, double OuterDiameterIn, double ResistancePerFtHrFtFBtu)
{
    /// <summary>Heat loss per foot of pipe for a fluid-to-ambient temperature difference, Btu/(hr·ft).</summary>
    public double HeatLossPerFtBtuHr(double deltaTF) => deltaTF / ResistancePerFtHrFtFBtu;
}

/// <summary>Convective correlations and conduction through cylindrical walls.</summary>
public static class HeatTransfer
{
    /// <summary>Fully developed laminar Nusselt number for constant wall temperature (3.66).</summary>
    public const double LaminarNusseltConstantWallT = 3.66;

    /// <summary>Dittus-Boelter (1930): Nu = 0.023·Re^0.8·Pr^n, n = 0.4 heating the fluid, 0.3 cooling. Re &gt; 10⁴, 0.6 &lt; Pr &lt; 160.</summary>
    public static double DittusBoelter(double reynolds, double prandtl, bool heating = true) =>
        0.023 * Math.Pow(reynolds, 0.8) * Math.Pow(prandtl, heating ? 0.4 : 0.3);

    /// <summary>
    /// Gnielinski (1976): Nu = (f/8)(Re−1000)Pr / [1 + 12.7√(f/8)(Pr^(2/3) − 1)], 3000 &lt; Re &lt; 5·10⁶.
    /// If no Darcy factor is supplied, Petukhov's smooth-pipe f = (0.790·ln Re − 1.64)^−2 is used.
    /// </summary>
    public static double Gnielinski(double reynolds, double prandtl, double? darcyFactor = null)
    {
        double f = darcyFactor ?? Math.Pow(0.790 * Math.Log(reynolds) - 1.64, -2);
        double f8 = f / 8.0;
        return f8 * (reynolds - 1000) * prandtl / (1 + 12.7 * Math.Sqrt(f8) * (Math.Pow(prandtl, 2.0 / 3.0) - 1));
    }

    /// <summary>Nusselt number for any Reynolds number: laminar constant below 2300, Gnielinski above (with smooth blend).</summary>
    public static double InternalNusselt(double reynolds, double prandtl, double? darcyFactor = null)
    {
        if (reynolds < 2300) return LaminarNusseltConstantWallT;
        double nuT = Gnielinski(Math.Max(reynolds, 3000), prandtl, darcyFactor);
        if (reynolds >= 3000) return nuT;
        double w = (reynolds - 2300) / 700.0;
        return LaminarNusseltConstantWallT * (1 - w) + nuT * w;
    }

    /// <summary>Film coefficient h = Nu·k/D.</summary>
    public static double FilmCoefficient(double nusselt, double conductivity, double diameter) => nusselt * conductivity / diameter;

    /// <summary>
    /// Churchill-Bernstein (1977) Nusselt number for cross-flow over a cylinder (e.g. seawater/air around a pipeline).
    /// </summary>
    public static double ChurchillBernstein(double reynolds, double prandtl)
    {
        double a = 0.62 * Math.Sqrt(reynolds) * Math.Cbrt(prandtl) / Math.Pow(1 + Math.Pow(0.4 / prandtl, 2.0 / 3.0), 0.25);
        return 0.3 + a * Math.Pow(1 + Math.Pow(reynolds / 282000.0, 5.0 / 8.0), 4.0 / 5.0);
    }

    /// <summary>
    /// Overall heat-transfer coefficient of a pipe with any number of concentric layers (steel, coating, insulation...):
    /// 1/(Uo) = ro/(ri·hi) + Σ ro·ln(r_k+1/r_k)/k_k + 1/ho.
    /// </summary>
    /// <param name="innerDiameterIn">Bore (flow) diameter, in.</param>
    /// <param name="layers">Layers from inside outward.</param>
    /// <param name="insideFilmBtuHrFt2F">Inside film coefficient hi, Btu/(hr·ft²·°F). Use +∞ to ignore.</param>
    /// <param name="outsideFilmBtuHrFt2F">Outside film coefficient ho, Btu/(hr·ft²·°F). Use +∞ to ignore (e.g. buried pipe handled separately).</param>
    public static OverallHeatTransfer OverallCoefficient(double innerDiameterIn, ReadOnlySpan<PipeLayer> layers,
        double insideFilmBtuHrFt2F, double outsideFilmBtuHrFt2F)
    {
        double ri = innerDiameterIn / 24.0; // ft
        double r = ri;
        double rPerLen = 0; // resistance per unit length, hr·ft·°F/Btu  (R' = 1/(2π r h) or ln/(2πk))
        if (double.IsFinite(insideFilmBtuHrFt2F)) rPerLen += 1.0 / (2 * Math.PI * ri * insideFilmBtuHrFt2F);
        foreach (var layer in layers)
        {
            double ro = r + layer.ThicknessIn / 12.0;
            rPerLen += Math.Log(ro / r) / (2 * Math.PI * layer.ConductivityBtuHrFtF);
            r = ro;
        }
        if (double.IsFinite(outsideFilmBtuHrFt2F)) rPerLen += 1.0 / (2 * Math.PI * r * outsideFilmBtuHrFt2F);
        double uo = 1.0 / (2 * Math.PI * r * rPerLen);
        double ui = 1.0 / (2 * Math.PI * ri * rPerLen);
        return new OverallHeatTransfer(uo, ui, r * 24.0, rPerLen);
    }

    /// <summary>
    /// Steady-state fluid temperature along a pipeline with constant ambient temperature (exponential decay):
    /// T(L) = Ta + (Tin − Ta)·exp(−Uo·π·Do·L/(ṁ·cp)).
    /// </summary>
    public static double PipelineOutletTemperatureF(double inletTemperatureF, double ambientTemperatureF, double uoBtuHrFt2F,
        double outerDiameterIn, double lengthFt, double massRateLbmHr, double heatCapacityBtuLbmF)
    {
        double k = uoBtuHrFt2F * Math.PI * (outerDiameterIn / 12.0) * lengthFt / (massRateLbmHr * heatCapacityBtuLbmF);
        return ambientTemperatureF + (inletTemperatureF - ambientTemperatureF) * Math.Exp(-k);
    }

    /// <summary>Log-mean temperature difference for a heat exchanger.</summary>
    public static double Lmtd(double deltaT1, double deltaT2) =>
        Math.Abs(deltaT1 - deltaT2) < 1e-12 ? deltaT1 : (deltaT1 - deltaT2) / Math.Log(deltaT1 / deltaT2);
}
