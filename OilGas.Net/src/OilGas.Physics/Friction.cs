namespace OilGas.Physics;

/// <summary>Turbulent friction factor correlation used by <see cref="Friction.DarcyFactor"/>.</summary>
public enum FrictionCorrelation
{
    /// <summary>Implicit Colebrook-White (1939), solved iteratively.</summary>
    Colebrook,
    /// <summary>Explicit Swamee-Jain (1976).</summary>
    SwameeJain,
    /// <summary>Explicit Chen (1979).</summary>
    Chen,
    /// <summary>Explicit Haaland (1983).</summary>
    Haaland,
}

/// <summary>Darcy (Moody) friction factor correlations. Fanning factor = Darcy / 4.</summary>
public static class Friction
{
    /// <summary>Reynolds number below which flow is treated as laminar.</summary>
    public const double LaminarLimit = 2000;

    /// <summary>Reynolds number above which flow is treated as fully turbulent.</summary>
    public const double TurbulentLimit = 4000;

    /// <summary>Laminar (Hagen-Poiseuille) Darcy friction factor f = 64/Re.</summary>
    public static double Laminar(double reynolds) => 64.0 / reynolds;

    /// <summary>
    /// Colebrook-White (1939) Darcy friction factor: 1/√f = −2·log10(ε/3.7 + 2.51/(Re·√f)).
    /// Solved by fixed-point iteration on 1/√f starting from Swamee-Jain (quadratic-like convergence in practice).
    /// </summary>
    /// <param name="reynolds">Reynolds number.</param>
    /// <param name="relativeRoughness">Relative roughness ε/D.</param>
    /// <param name="tolerance">Convergence tolerance on 1/√f.</param>
    public static double Colebrook(double reynolds, double relativeRoughness, double tolerance = 1e-12)
    {
        double x = 1.0 / Math.Sqrt(SwameeJain(reynolds, relativeRoughness));
        double a = relativeRoughness / 3.7, c = 2.51 / reynolds;
        for (int i = 0; i < 100; i++)
        {
            double xn = -2.0 * Math.Log10(a + c * x);
            if (Math.Abs(xn - x) < tolerance) { x = xn; break; }
            x = xn;
        }
        return 1.0 / (x * x);
    }

    /// <summary>Swamee-Jain (1976) explicit approximation: f = 0.25/[log10(ε/3.7 + 5.74/Re^0.9)]².</summary>
    public static double SwameeJain(double reynolds, double relativeRoughness)
    {
        double l = Math.Log10(relativeRoughness / 3.7 + 5.74 / Math.Pow(reynolds, 0.9));
        return 0.25 / (l * l);
    }

    /// <summary>Chen (1979) explicit friction factor, accurate to ~0.4 % of Colebrook.</summary>
    public static double Chen(double reynolds, double relativeRoughness)
    {
        double e = relativeRoughness;
        double inner = Math.Pow(e, 1.1098) / 2.8257 + 5.8506 / Math.Pow(reynolds, 0.8981);
        double x = -2.0 * Math.Log10(e / 3.7065 - 5.0452 / reynolds * Math.Log10(inner));
        return 1.0 / (x * x);
    }

    /// <summary>Haaland (1983) explicit friction factor: 1/√f = −1.8·log10[(ε/3.7)^1.11 + 6.9/Re].</summary>
    public static double Haaland(double reynolds, double relativeRoughness)
    {
        double x = -1.8 * Math.Log10(Math.Pow(relativeRoughness / 3.7, 1.11) + 6.9 / reynolds);
        return 1.0 / (x * x);
    }

    /// <summary>
    /// Darcy friction factor for any Reynolds number: laminar below 2000, the chosen turbulent correlation above 4000,
    /// and linear interpolation across the transition zone.
    /// </summary>
    public static double DarcyFactor(double reynolds, double relativeRoughness, FrictionCorrelation correlation = FrictionCorrelation.Colebrook)
    {
        if (reynolds <= 0) return 0;
        if (reynolds < LaminarLimit) return Laminar(reynolds);
        if (reynolds < TurbulentLimit)
        {
            double fl = Laminar(LaminarLimit), ft = Turbulent(TurbulentLimit, relativeRoughness, correlation);
            return fl + (ft - fl) * (reynolds - LaminarLimit) / (TurbulentLimit - LaminarLimit);
        }
        return Turbulent(reynolds, relativeRoughness, correlation);
    }

    private static double Turbulent(double re, double e, FrictionCorrelation c) => c switch
    {
        FrictionCorrelation.SwameeJain => SwameeJain(re, e),
        FrictionCorrelation.Chen => Chen(re, e),
        FrictionCorrelation.Haaland => Haaland(re, e),
        _ => Colebrook(re, e),
    };

    /// <summary>Converts a Darcy friction factor to the Fanning friction factor (f_F = f_D/4).</summary>
    public static double FanningFromDarcy(double darcy) => darcy / 4.0;

    /// <summary>Converts a Fanning friction factor to the Darcy friction factor (f_D = 4·f_F).</summary>
    public static double DarcyFromFanning(double fanning) => fanning * 4.0;

    /// <summary>
    /// Single-phase frictional pressure gradient in field units (Darcy-Weisbach): dp/dL = f·ρ·v²/(2·gc·D)/144, psi/ft.
    /// </summary>
    public static double PressureGradientPsiFt(double darcyFactor, double densityLbmFt3, double velocityFtS, double diameterIn) =>
        darcyFactor * densityLbmFt3 * velocityFtS * velocityFtS / (2.0 * 32.174 * (diameterIn / 12.0)) / 144.0;
}
