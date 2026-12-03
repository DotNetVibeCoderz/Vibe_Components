namespace CivilEngineering.Transport.Pavement;

/// <summary>Inputs for the AASHTO 1993 flexible pavement layered design (US customary units, as in the Guide).</summary>
/// <param name="W18">Design 18-kip (80 kN) equivalent single axle loads.</param>
/// <param name="Reliability">Reliability R in percent (50–99.99).</param>
/// <param name="StandardDeviation">Overall standard deviation S₀ (flexible: 0.40–0.50).</param>
/// <param name="DeltaPsi">Design serviceability loss ΔPSI = p₀ − p_t.</param>
/// <param name="SubgradeModulusPsi">Subgrade effective resilient modulus M_R in psi.</param>
/// <param name="BaseModulusPsi">Granular base modulus E_BS in psi.</param>
/// <param name="SubbaseModulusPsi">Granular subbase modulus E_SB in psi.</param>
/// <param name="A1">Layer coefficient a₁ of the asphalt concrete (per inch).</param>
/// <param name="A2">Layer coefficient a₂ of the base.</param>
/// <param name="A3">Layer coefficient a₃ of the subbase.</param>
/// <param name="M2">Drainage coefficient m₂ of the base.</param>
/// <param name="M3">Drainage coefficient m₃ of the subbase.</param>
/// <param name="RoundingInches">Thickness rounding increment in inches.</param>
public sealed record FlexiblePavementInput(
    double W18,
    double Reliability,
    double StandardDeviation,
    double DeltaPsi,
    double SubgradeModulusPsi,
    double BaseModulusPsi = 30000,
    double SubbaseModulusPsi = 15000,
    double A1 = 0.44,
    double A2 = 0.14,
    double A3 = 0.11,
    double M2 = 1.0,
    double M3 = 1.0,
    double RoundingInches = 0.5);

/// <summary>Layered flexible pavement design.</summary>
/// <param name="Sn1">Required SN above the base (on E_BS).</param>
/// <param name="Sn2">Required SN above the subbase (on E_SB).</param>
/// <param name="Sn3">Required SN above the subgrade (on M_R).</param>
/// <param name="SurfaceInches">Asphalt concrete thickness D₁ (in).</param>
/// <param name="BaseInches">Base thickness D₂ (in).</param>
/// <param name="SubbaseInches">Subbase thickness D₃ (in).</param>
/// <param name="ProvidedSn">Structural number provided a₁D₁ + a₂m₂D₂ + a₃m₃D₃.</param>
public sealed record FlexiblePavementDesign(double Sn1, double Sn2, double Sn3, double SurfaceInches, double BaseInches, double SubbaseInches, double ProvidedSn)
{
    /// <summary>Asphalt thickness in millimetres.</summary>
    public double SurfaceMm => SurfaceInches * 25.4;
    /// <summary>Base thickness in millimetres.</summary>
    public double BaseMm => BaseInches * 25.4;
    /// <summary>Subbase thickness in millimetres.</summary>
    public double SubbaseMm => SubbaseInches * 25.4;
}

/// <summary>
/// AASHTO Guide for Design of Pavement Structures (1993), flexible pavements, eq. (Part II, §2.1):
/// log₁₀W₁₈ = Z_R·S₀ + 9.36·log₁₀(SN + 1) − 0.20 + log₁₀(ΔPSI/2.7)/(0.40 + 1094/(SN + 1)^5.19) + 2.32·log₁₀M_R − 8.07,
/// with M_R in psi and SN in inches. Layer thicknesses follow the layered analysis of Part II §3.1.5
/// and the minimum thicknesses of Part II Table (§3.1.5, by traffic).
/// </summary>
public static class Aashto93
{
    /// <summary>Converts MPa to psi.</summary>
    public static double PsiFromMpa(double mpa) => mpa * 145.0377;

    /// <summary>Standard normal deviate Z_R for reliability <paramref name="reliabilityPercent"/> (e.g. 95 → −1.645), AASHTO 1993 Table 4.1.</summary>
    public static double StandardNormalDeviate(double reliabilityPercent)
    {
        if (reliabilityPercent is <= 0 or >= 100) throw new ArgumentOutOfRangeException(nameof(reliabilityPercent), "Reliability must be within (0, 100) percent.");
        return InverseNormal(1 - reliabilityPercent / 100.0);
    }

    /// <summary>log₁₀ of allowable W₁₈ for a structural number.</summary>
    public static double LogW18(double sn, double zr, double s0, double deltaPsi, double mrPsi)
    {
        if (!(mrPsi > 0) || !(deltaPsi > 0) || deltaPsi >= 2.7) throw new ArgumentOutOfRangeException(nameof(deltaPsi), "ΔPSI must be within (0, 2.7) and M_R positive.");
        return zr * s0 + 9.36 * Math.Log10(sn + 1) - 0.20 + Math.Log10(deltaPsi / 2.7) / (0.40 + 1094 / Math.Pow(sn + 1, 5.19)) + 2.32 * Math.Log10(mrPsi) - 8.07;
    }

    /// <summary>Required structural number (inches) solving the design equation by bisection.</summary>
    public static double RequiredStructuralNumber(double w18, double zr, double s0, double deltaPsi, double mrPsi)
    {
        if (!(w18 > 0)) throw new ArgumentOutOfRangeException(nameof(w18));
        double target = Math.Log10(w18);
        double lo = 0, hi = 25;
        if (LogW18(lo, zr, s0, deltaPsi, mrPsi) >= target) return 0;
        if (LogW18(hi, zr, s0, deltaPsi, mrPsi) < target) throw new ArgumentException("Traffic too high for the design equation (SN > 25).");
        for (int i = 0; i < 100; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (LogW18(mid, zr, s0, deltaPsi, mrPsi) < target) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>Minimum AC and aggregate base thicknesses (in) by traffic, AASHTO 1993 Part II §3.1.5.</summary>
    public static (double Asphalt, double Base) MinimumThickness(double w18) => w18 switch
    {
        < 50_000 => (1.0, 4.0),
        < 150_000 => (2.0, 4.0),
        < 500_000 => (2.5, 4.0),
        < 2_000_000 => (3.0, 6.0),
        < 7_000_000 => (3.5, 6.0),
        _ => (4.0, 6.0),
    };

    /// <summary>Layered design: D₁* ≥ SN₁/a₁, D₂* ≥ (SN₂ − a₁D₁*)/(a₂m₂), D₃* ≥ (SN₃ − a₁D₁* − a₂m₂D₂*)/(a₃m₃), rounded up.</summary>
    public static FlexiblePavementDesign DesignLayers(FlexiblePavementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!(input.RoundingInches > 0)) throw new ArgumentOutOfRangeException(nameof(input));
        double zr = StandardNormalDeviate(input.Reliability);
        double sn1 = RequiredStructuralNumber(input.W18, zr, input.StandardDeviation, input.DeltaPsi, input.BaseModulusPsi);
        double sn2 = RequiredStructuralNumber(input.W18, zr, input.StandardDeviation, input.DeltaPsi, input.SubbaseModulusPsi);
        double sn3 = RequiredStructuralNumber(input.W18, zr, input.StandardDeviation, input.DeltaPsi, input.SubgradeModulusPsi);
        var (minAc, minBase) = MinimumThickness(input.W18);
        double r = input.RoundingInches;
        double Up(double v) => Math.Ceiling(v / r - 1e-9) * r;
        double d1 = Math.Max(Up(sn1 / input.A1), minAc);
        double sn1p = input.A1 * d1;
        double d2 = Math.Max(Up(Math.Max(0, sn2 - sn1p) / (input.A2 * input.M2)), minBase);
        double sn2p = input.A2 * input.M2 * d2;
        double d3 = Up(Math.Max(0, sn3 - sn1p - sn2p) / (input.A3 * input.M3));
        double provided = sn1p + sn2p + input.A3 * input.M3 * d3;
        return new FlexiblePavementDesign(sn1, sn2, sn3, d1, d2, d3, provided);
    }

    /// <summary>Inverse standard normal CDF (Acklam's rational approximation, |ε| &lt; 1.2e-9 after one Halley step).</summary>
    public static double InverseNormal(double p)
    {
        if (p is <= 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(p));
        double[] a = [-3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00];
        double[] b = [-5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01];
        double[] c = [-7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00];
        double[] d = [7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00];
        double q, x;
        if (p < 0.02425)
        {
            q = Math.Sqrt(-2 * Math.Log(p));
            x = (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        else if (p <= 1 - 0.02425)
        {
            q = p - 0.5;
            double rr = q * q;
            x = (((((a[0] * rr + a[1]) * rr + a[2]) * rr + a[3]) * rr + a[4]) * rr + a[5]) * q / (((((b[0] * rr + b[1]) * rr + b[2]) * rr + b[3]) * rr + b[4]) * rr + 1);
        }
        else
        {
            q = Math.Sqrt(-2 * Math.Log(1 - p));
            x = -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        // One Halley refinement step.
        double e = 0.5 * Erfc(-x / Math.Sqrt(2)) - p;
        double u = e * Math.Sqrt(2 * Math.PI) * Math.Exp(x * x / 2);
        return x - u / (1 + x * u / 2);
    }

    private static double Erfc(double x)
    {
        // Numerical Recipes erfc (Chebyshev), fractional error < 1.2e-7.
        double z = Math.Abs(x);
        double t = 1 / (1 + 0.5 * z);
        double r = t * Math.Exp(-z * z - 1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418 + t * (-0.18628806 + t * (0.27886807 + t * (-1.13520398 + t * (1.48851587 + t * (-0.82215223 + t * 0.17087277)))))))));
        return x >= 0 ? r : 2 - r;
    }
}

/// <summary>Axle group type.</summary>
public enum AxleType
{
    /// <summary>Single axle, single tyres (steering axle), Bina Marga standard 5.40 t.</summary>
    SingleSingleTire,
    /// <summary>Single axle, dual tyres, standard 8.16 t (80 kN, 18 kip).</summary>
    SingleDualTire,
    /// <summary>Tandem axle, dual tyres, standard 13.76 t.</summary>
    Tandem,
    /// <summary>Tridem axle, dual tyres, standard 18.45 t.</summary>
    Tridem,
}

/// <summary>Equivalent single axle loads (ESAL).</summary>
public static class Esal
{
    /// <summary>Standard axle loads in kN (Bina Marga Pd T-05-2005 / MDP 2017 standard axle groups).</summary>
    public static double StandardLoadKn(AxleType type) => type switch
    {
        AxleType.SingleSingleTire => 5.40 * 9.80665,
        AxleType.SingleDualTire => 8.16 * 9.80665,
        AxleType.Tandem => 13.76 * 9.80665,
        AxleType.Tridem => 18.45 * 9.80665,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>
    /// Load equivalency factor by the fourth-power law (AASHO Road Test approximation):
    /// LEF = (P / P_std)⁴. This is an approximation; use <see cref="AashtoLef"/> for the AASHTO 1993 equation.
    /// </summary>
    public static double FourthPowerLef(double axleLoadKn, AxleType type, double exponent = 4)
    {
        if (axleLoadKn < 0) throw new ArgumentOutOfRangeException(nameof(axleLoadKn));
        return Math.Pow(axleLoadKn / StandardLoadKn(type), exponent);
    }

    /// <summary>
    /// AASHTO 1993 flexible-pavement load equivalency factor (Appendix D):
    /// log(W_tx/W_t18) = 4.79 log(18 + 1) − 4.79 log(L_x + L₂) + 4.33 log L₂ + G_t/β_x − G_t/β₁₈,
    /// G_t = log((4.2 − p_t)/2.7), β = 0.40 + 0.081(L_x + L₂)^3.23/((SN + 1)^5.19 L₂^3.23); LEF = W_t18/W_tx.
    /// </summary>
    /// <param name="axleLoadKips">Axle group load L_x in kips.</param>
    /// <param name="axles">Axles in the group L₂ (1 single, 2 tandem, 3 tridem).</param>
    /// <param name="structuralNumber">Structural number SN.</param>
    /// <param name="terminalServiceability">Terminal serviceability p_t (2.0–3.0).</param>
    public static double AashtoLef(double axleLoadKips, int axles, double structuralNumber = 5, double terminalServiceability = 2.5)
    {
        if (!(axleLoadKips > 0)) throw new ArgumentOutOfRangeException(nameof(axleLoadKips));
        if (axles is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(axles));
        double l2 = axles;
        double gt = Math.Log10((4.2 - terminalServiceability) / 2.7);
        double Beta(double lx, double n2) => 0.40 + 0.081 * Math.Pow(lx + n2, 3.23) / (Math.Pow(structuralNumber + 1, 5.19) * Math.Pow(n2, 3.23));
        double logRatio = 4.79 * Math.Log10(18 + 1) - 4.79 * Math.Log10(axleLoadKips + l2) + 4.33 * Math.Log10(l2) + gt / Beta(axleLoadKips, l2) - gt / Beta(18, 1);
        return 1.0 / Math.Pow(10, logRatio);
    }

    /// <summary>
    /// Cumulative design ESAL: W₁₈ = ESAL_day,yr1 × 365 × [(1 + g)ⁿ − 1]/g × D_D × D_L
    /// (g = 0 → n years), AASHTO 1993 Part II eq. 2.1.
    /// </summary>
    public static double DesignEsal(double dailyEsalFirstYear, double growthRate, int years, double directionalFactor = 0.5, double laneFactor = 1.0)
    {
        if (years < 1) throw new ArgumentOutOfRangeException(nameof(years));
        double gf = Math.Abs(growthRate) < 1e-12 ? years : (Math.Pow(1 + growthRate, years) - 1) / growthRate;
        return dailyEsalFirstYear * 365 * gf * directionalFactor * laneFactor;
    }
}
