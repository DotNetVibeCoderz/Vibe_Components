using OilGas.Numerics;

namespace OilGas.Thermo;

/// <summary>Pseudo-critical properties of a natural gas.</summary>
/// <param name="TemperatureR">Pseudo-critical temperature, °R.</param>
/// <param name="PressurePsia">Pseudo-critical pressure, psia.</param>
public readonly record struct PseudoCritical(double TemperatureR, double PressurePsia);

/// <summary>Gas compressibility-factor correlation.</summary>
public enum ZFactorCorrelation
{
    /// <summary>Hall-Yarborough (1973), Starling-Carnahan based fit of the Standing-Katz chart.</summary>
    HallYarborough,
    /// <summary>Dranchuk-Abou-Kassem (1975), 11-constant Benedict-Webb-Rubin type fit.</summary>
    DranchukAbouKassem,
}

/// <summary>Natural gas PVT correlations (field units).</summary>
public static class GasPvt
{
    /// <summary>Sutton (1985) pseudo-critical properties: Tpc = 169.2 + 349.5γ − 74γ², Ppc = 756.8 − 131γ − 3.6γ².</summary>
    public static PseudoCritical SuttonPseudoCritical(double gasSpecificGravity)
    {
        double g = gasSpecificGravity;
        return new PseudoCritical(169.2 + 349.5 * g - 74.0 * g * g, 756.8 - 131.0 * g - 3.6 * g * g);
    }

    /// <summary>
    /// Standing (1977) pseudo-critical properties. Natural gas: Tpc = 168 + 325γ − 12.5γ², Ppc = 677 + 15γ − 37.5γ²;
    /// gas condensate: Tpc = 187 + 330γ − 71.5γ², Ppc = 706 − 51.7γ − 11.1γ².
    /// </summary>
    public static PseudoCritical StandingPseudoCritical(double gasSpecificGravity, bool condensate = false)
    {
        double g = gasSpecificGravity;
        return condensate
            ? new PseudoCritical(187 + 330 * g - 71.5 * g * g, 706 - 51.7 * g - 11.1 * g * g)
            : new PseudoCritical(168 + 325 * g - 12.5 * g * g, 677 + 15 * g - 37.5 * g * g);
    }

    /// <summary>
    /// Wichert-Aziz (1972) sour-gas correction: ε = 120(A^0.9 − A^1.6) + 15(B^0.5 − B^4), A = yCO2 + yH2S, B = yH2S;
    /// T'pc = Tpc − ε, P'pc = Ppc·T'pc/(Tpc + B(1 − B)ε).
    /// </summary>
    public static PseudoCritical WichertAziz(PseudoCritical pc, double co2MoleFraction, double h2sMoleFraction)
    {
        double a = co2MoleFraction + h2sMoleFraction, b = h2sMoleFraction;
        if (a <= 0) return pc;
        double eps = 120 * (Math.Pow(a, 0.9) - Math.Pow(a, 1.6)) + 15 * (Math.Sqrt(b) - Math.Pow(b, 4));
        double t = pc.TemperatureR - eps;
        double p = pc.PressurePsia * t / (pc.TemperatureR + b * (1 - b) * eps);
        return new PseudoCritical(t, p);
    }

    /// <summary>
    /// Hall-Yarborough (1973) Z-factor. Solves −A·Ppr + (y + y² + y³ − y⁴)/(1−y)³ − B·y² + C·y^D = 0 for reduced density y by Newton,
    /// Z = A·Ppr/y. Not recommended for Tpr &lt; 1.
    /// </summary>
    public static double HallYarborough(double tpr, double ppr)
    {
        if (ppr <= 0) return 1;
        double t = 1.0 / tpr;
        double a = 0.06125 * t * Math.Exp(-1.2 * (1 - t) * (1 - t));
        double b = t * (14.76 - 9.76 * t + 4.58 * t * t);
        double c = t * (90.7 - 242.2 * t + 42.4 * t * t);
        double d = 2.18 + 2.82 * t;
        double F(double y) => -a * ppr + (y + y * y + y * y * y - y * y * y * y) / Math.Pow(1 - y, 3) - b * y * y + c * Math.Pow(y, d);
        double y = a * ppr; // Z = 1 initial guess
        y = Math.Clamp(y, 1e-6, 0.9);
        bool ok = false;
        for (int i = 0; i < 100; i++)
        {
            double fy = F(y);
            double dfy = (1 + 4 * y + 4 * y * y - 4 * y * y * y + y * y * y * y) / Math.Pow(1 - y, 4) - 2 * b * y + c * d * Math.Pow(y, d - 1);
            double yn = y - fy / dfy;
            if (!(yn > 0 && yn < 1)) break;
            if (Math.Abs(yn - y) < 1e-13) { y = yn; ok = true; break; }
            y = yn;
        }
        if (!ok) y = Roots.Brent(F, 1e-10, 0.99999);
        return a * ppr / y;
    }

    /// <summary>
    /// Dranchuk-Abou-Kassem (1975) Z-factor (11 constants), solved for reduced density ρr = 0.27·Ppr/(Z·Tpr) by Newton with Brent fallback.
    /// Valid 1.0 &lt; Tpr ≤ 3.0, 0.2 ≤ Ppr &lt; 30.
    /// </summary>
    public static double DranchukAbouKassem(double tpr, double ppr)
    {
        if (ppr <= 0) return 1;
        const double a1 = 0.3265, a2 = -1.0700, a3 = -0.5339, a4 = 0.01569, a5 = -0.05165, a6 = 0.5475,
            a7 = -0.7361, a8 = 0.1844, a9 = 0.1056, a10 = 0.6134, a11 = 0.7210;
        double t = tpr;
        double c1 = a1 + a2 / t + a3 / (t * t * t) + a4 / (t * t * t * t) + a5 / Math.Pow(t, 5);
        double c2 = a6 + a7 / t + a8 / (t * t);
        double c3 = a9 * (a7 / t + a8 / (t * t));
        double Zr(double r) => 1 + c1 * r + c2 * r * r - c3 * Math.Pow(r, 5)
                               + a10 * (1 + a11 * r * r) * (r * r / (t * t * t)) * Math.Exp(-a11 * r * r);
        double F(double r) => Zr(r) - 0.27 * ppr / (r * t);
        double rho = 0.27 * ppr / t;
        bool ok = false;
        for (int i = 0; i < 100; i++)
        {
            double h = 1e-7 * Math.Max(1e-3, rho);
            double f = F(rho), df = (F(rho + h) - F(rho - h)) / (2 * h);
            if (df == 0) break;
            double rn = rho - f / df;
            if (!(rn > 0) || rn > 5) break;
            if (Math.Abs(rn - rho) < 1e-13) { rho = rn; ok = true; break; }
            rho = rn;
        }
        if (!ok)
        {
            double lo = 1e-8, hi = 3.0;
            Roots.TryBracket(F, ref lo, ref hi);
            rho = Roots.Brent(F, lo, hi);
        }
        return 0.27 * ppr / (rho * t);
    }

    /// <summary>Z-factor from pseudo-reduced properties with the chosen correlation.</summary>
    public static double ZFactor(double tpr, double ppr, ZFactorCorrelation correlation = ZFactorCorrelation.DranchukAbouKassem) =>
        correlation == ZFactorCorrelation.HallYarborough ? HallYarborough(tpr, ppr) : DranchukAbouKassem(tpr, ppr);

    /// <summary>
    /// Z-factor at p, T for a gas of given specific gravity using Sutton pseudo-criticals with Wichert-Aziz sour correction.
    /// </summary>
    public static double ZFactor(double pressurePsia, double temperatureF, double gasSpecificGravity,
        double co2MoleFraction = 0, double h2sMoleFraction = 0, ZFactorCorrelation correlation = ZFactorCorrelation.DranchukAbouKassem)
    {
        var pc = WichertAziz(SuttonPseudoCritical(gasSpecificGravity), co2MoleFraction, h2sMoleFraction);
        return ZFactor((temperatureF + 459.67) / pc.TemperatureR, pressurePsia / pc.PressurePsia, correlation);
    }

    /// <summary>Gas formation volume factor Bg = 0.02827·Z·T/p, ft³/scf (reservoir ft³ per standard ft³).</summary>
    public static double FvfFt3PerScf(double z, double pressurePsia, double temperatureF) =>
        0.0282793 * z * (temperatureF + 459.67) / pressurePsia;

    /// <summary>Gas formation volume factor Bg = 0.005035·Z·T/p, rb/scf.</summary>
    public static double FvfRbPerScf(double z, double pressurePsia, double temperatureF) =>
        FvfFt3PerScf(z, pressurePsia, temperatureF) / 5.614583;

    /// <summary>Gas density ρg = 28.9647·γg·p/(Z·10.7316·T), lbm/ft³.</summary>
    public static double DensityLbmFt3(double pressurePsia, double temperatureF, double gasSpecificGravity, double z) =>
        28.9647 * gasSpecificGravity * pressurePsia / (z * 10.7316 * (temperatureF + 459.67));

    /// <summary>
    /// Lee-Gonzalez-Eakin (1966) gas viscosity, cP: μg = 1e-4·K·exp(X·ρ^Y), ρ in g/cm³,
    /// K = (9.4 + 0.02M)T^1.5/(209 + 19M + T), X = 3.5 + 986/T + 0.01M, Y = 2.4 − 0.2X (T in °R).
    /// </summary>
    public static double LeeGonzalezEakinViscosity(double temperatureF, double densityLbmFt3, double molarMass)
    {
        double t = temperatureF + 459.67;
        double k = (9.4 + 0.02 * molarMass) * Math.Pow(t, 1.5) / (209 + 19 * molarMass + t);
        double x = 3.5 + 986 / t + 0.01 * molarMass;
        double y = 2.4 - 0.2 * x;
        double rho = densityLbmFt3 / 62.428;
        return 1e-4 * k * Math.Exp(x * Math.Pow(rho, y));
    }

    /// <summary>Gas viscosity at p, T for a given gas gravity (Lee-Gonzalez-Eakin with Z from <see cref="ZFactor(double,double,double,double,double,ZFactorCorrelation)"/>).</summary>
    public static double Viscosity(double pressurePsia, double temperatureF, double gasSpecificGravity,
        double co2MoleFraction = 0, double h2sMoleFraction = 0, ZFactorCorrelation correlation = ZFactorCorrelation.DranchukAbouKassem)
    {
        double z = ZFactor(pressurePsia, temperatureF, gasSpecificGravity, co2MoleFraction, h2sMoleFraction, correlation);
        return LeeGonzalezEakinViscosity(temperatureF, DensityLbmFt3(pressurePsia, temperatureF, gasSpecificGravity, z), 28.9647 * gasSpecificGravity);
    }

    /// <summary>Isothermal gas compressibility cg = 1/p − (1/Z)(∂Z/∂p)_T, 1/psi (central finite difference).</summary>
    public static double Compressibility(double pressurePsia, double temperatureF, double gasSpecificGravity,
        double co2MoleFraction = 0, double h2sMoleFraction = 0, ZFactorCorrelation correlation = ZFactorCorrelation.DranchukAbouKassem)
    {
        double h = Math.Max(0.5, 1e-4 * pressurePsia);
        double z = ZFactor(pressurePsia, temperatureF, gasSpecificGravity, co2MoleFraction, h2sMoleFraction, correlation);
        double zp = ZFactor(pressurePsia + h, temperatureF, gasSpecificGravity, co2MoleFraction, h2sMoleFraction, correlation);
        double zm = ZFactor(pressurePsia - h, temperatureF, gasSpecificGravity, co2MoleFraction, h2sMoleFraction, correlation);
        return 1.0 / pressurePsia - (zp - zm) / (2 * h) / z;
    }
}
