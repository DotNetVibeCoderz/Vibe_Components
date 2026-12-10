using OilGas.Numerics;

namespace OilGas.Drilling;

/// <summary>Bourgoyne-Young ROP model coefficients a1..a8.</summary>
public sealed record BourgoyneYoungCoefficients(double A1 = 3.9, double A2 = 0.00007, double A3 = 0.00005, double A4 = 0.00004,
    double A5 = 0.8, double A6 = 0.6, double A7 = 0.5, double A8 = 0.4)
{
    /// <summary>Coefficients as an array [a1..a8].</summary>
    public double[] ToArray() => [A1, A2, A3, A4, A5, A6, A7, A8];

    /// <summary>Create from an array [a1..a8].</summary>
    public static BourgoyneYoungCoefficients FromArray(ReadOnlySpan<double> a) => new(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7]);
}

/// <summary>Drilling parameters for one ROP evaluation (field units).</summary>
/// <param name="DepthFt">True vertical depth, ft.</param>
/// <param name="PorePressureGradientPpg">Pore pressure EMW, ppg.</param>
/// <param name="EcdPpg">Equivalent circulating density, ppg.</param>
/// <param name="WobKlbf">Weight on bit, klbf.</param>
/// <param name="BitDiameterIn">Bit diameter, in.</param>
/// <param name="Rpm">Rotary speed, rpm.</param>
/// <param name="ToothWearFraction">Fractional tooth dullness h (0 new … 1 worn).</param>
/// <param name="JetImpactForceLbf">Bit jet impact force, lbf.</param>
/// <param name="ThresholdWobPerInchKlbf">Threshold bit weight per inch of diameter, klbf/in.</param>
public sealed record RopParameters(double DepthFt, double PorePressureGradientPpg, double EcdPpg, double WobKlbf, double BitDiameterIn,
    double Rpm, double ToothWearFraction, double JetImpactForceLbf, double ThresholdWobPerInchKlbf = 0.5);

/// <summary>
/// Drilling performance: Teale mechanical specific energy, Bourgoyne-Young (1974) ROP model with least-squares coefficient fitting,
/// and drilling cost per foot.
/// </summary>
public static class DrillingPerformance
{
    /// <summary>
    /// Mechanical specific energy (Teale, 1965), psi: MSE = 4·WOB/(π·d²) + 480·N·T/(d²·ROP), WOB lbf, T ft-lbf, N rpm, ROP ft/hr.
    /// </summary>
    public static double MechanicalSpecificEnergy(double wobKlbf, double bitDiameterIn, double rpm, double torqueKftLbf, double ropFtPerHr)
    {
        double d2 = bitDiameterIn * bitDiameterIn;
        return 4 * wobKlbf * 1000 / (Math.PI * d2) + 480 * rpm * torqueKftLbf * 1000 / (d2 * ropFtPerHr);
    }

    /// <summary>Bourgoyne-Young regressors x2..x8 for a parameter set.</summary>
    public static double[] BourgoyneYoungX(RopParameters p)
    {
        double wd = p.WobKlbf / p.BitDiameterIn, wt = p.ThresholdWobPerInchKlbf;
        return
        [
            10000 - p.DepthFt,
            Math.Pow(p.DepthFt, 0.69) * (p.PorePressureGradientPpg - 9.0),
            p.DepthFt * (p.PorePressureGradientPpg - p.EcdPpg),
            Math.Log(Math.Max(wd - wt, 1e-6) / (4.0 - wt)),
            Math.Log(p.Rpm / 60.0),
            -p.ToothWearFraction,
            p.JetImpactForceLbf / 1000.0,
        ];
    }

    /// <summary>Bourgoyne-Young ROP, ft/hr: ROP = exp(a1 + Σ a_j·x_j).</summary>
    public static double BourgoyneYoungRop(RopParameters p, BourgoyneYoungCoefficients c)
    {
        var x = BourgoyneYoungX(p);
        double e = c.A1 + c.A2 * x[0] + c.A3 * x[1] + c.A4 * x[2] + c.A5 * x[3] + c.A6 * x[4] + c.A7 * x[5] + c.A8 * x[6];
        return Math.Exp(e);
    }

    /// <summary>Fit Bourgoyne-Young coefficients from field data by linear least squares on ln(ROP).</summary>
    public static BourgoyneYoungCoefficients FitBourgoyneYoung(IReadOnlyList<RopParameters> data, ReadOnlySpan<double> ropFtPerHr)
    {
        int m = data.Count;
        if (m < 8) throw new ArgumentException("At least 8 data points are required to fit 8 coefficients.");
        var a = new Matrix(m, 8);
        var b = new double[m];
        for (int i = 0; i < m; i++)
        {
            var x = BourgoyneYoungX(data[i]);
            a[i, 0] = 1;
            for (int j = 0; j < 7; j++) a[i, j + 1] = x[j];
            b[i] = Math.Log(ropFtPerHr[i]);
        }
        return BourgoyneYoungCoefficients.FromArray(Solvers.LeastSquares(a, b));
    }

    /// <summary>Drilling cost per foot ($/ft): C = [Cb + Cr·(tb + tc + tt)]/ΔD.</summary>
    /// <param name="bitCost">Bit cost, $.</param>
    /// <param name="rigCostPerHour">Rig spread rate, $/hr.</param>
    /// <param name="rotatingHours">Rotating time tb, hr.</param>
    /// <param name="connectionHours">Non-rotating (connection) time tc, hr.</param>
    /// <param name="tripHours">Trip time tt, hr.</param>
    /// <param name="footageFt">Footage drilled ΔD, ft.</param>
    public static double CostPerFoot(double bitCost, double rigCostPerHour, double rotatingHours, double connectionHours, double tripHours, double footageFt) =>
        (bitCost + rigCostPerHour * (rotatingHours + connectionHours + tripHours)) / footageFt;

    /// <summary>Approximate round-trip time (hr) from depth and stand handling time (hr per stand of ~93 ft).</summary>
    public static double TripTimeHours(double depthFt, double hoursPerStand = 0.05, double standLengthFt = 93) => 2 * depthFt / standLengthFt * hoursPerStand;
}
