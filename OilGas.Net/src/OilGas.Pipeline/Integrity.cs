namespace OilGas.Pipeline;

/// <summary>ASME B31.8 location class.</summary>
public enum LocationClass
{
    /// <summary>Class 1 Division 1 (F = 0.80).</summary>
    Class1Division1,
    /// <summary>Class 1 Division 2 (F = 0.72).</summary>
    Class1Division2,
    /// <summary>Class 2 (F = 0.60).</summary>
    Class2,
    /// <summary>Class 3 (F = 0.50).</summary>
    Class3,
    /// <summary>Class 4 (F = 0.40).</summary>
    Class4,
}

/// <summary>Corrosion defect assessment.</summary>
/// <param name="Method">Assessment method.</param>
/// <param name="FailureStressMPa">Predicted hoop stress at failure.</param>
/// <param name="FailurePressureMPa">Predicted burst pressure 2·Sf·t/D.</param>
/// <param name="SafePressureMPa">Safe operating pressure (failure pressure × design factor).</param>
/// <param name="FoliasFactor">Bulging (Folias) factor M.</param>
/// <param name="FlowStressMPa">Flow stress used.</param>
/// <param name="Erf">Estimated repair factor MAOP/P_safe (NaN when no MAOP is given).</param>
/// <param name="Acceptable">True if ERF ≤ 1 and d/t ≤ 0.8.</param>
public sealed record CorrosionAssessment(string Method, double FailureStressMPa, double FailurePressureMPa, double SafePressureMPa,
    double FoliasFactor, double FlowStressMPa, double Erf, bool Acceptable);

/// <summary>
/// Pipeline integrity basics: ASME B31.8 / B31.4 Barlow design pressure and wall thickness, and remaining strength of corroded pipe
/// by ASME B31G (original), modified B31G (0.85dL) and RSTRENG effective area (Kiefner &amp; Vieth, 1989).
/// Inputs in mm and MPa.
/// </summary>
public static class PipeIntegrity
{
    /// <summary>B31.8 design factor F for a location class.</summary>
    public static double DesignFactor(LocationClass c) => c switch
    {
        LocationClass.Class1Division1 => 0.80,
        LocationClass.Class1Division2 => 0.72,
        LocationClass.Class2 => 0.60,
        LocationClass.Class3 => 0.50,
        _ => 0.40,
    };

    /// <summary>B31.8 temperature derating factor T (Table 841.1.8-1), interpolated.</summary>
    public static double TemperatureDerating(double temperatureC)
    {
        double[] t = [121, 149, 177, 204, 232];
        double[] f = [1.0, 0.967, 0.933, 0.900, 0.867];
        if (temperatureC <= 121) return 1.0;
        return Numerics.Interp.Linear(t, f, temperatureC);
    }

    /// <summary>B31.8 design pressure P = 2·S·t·F·E·T/D, MPa.</summary>
    public static double MaopB318(double outsideDiameterMm, double wallMm, double smysMPa, LocationClass locationClass, double jointFactor = 1.0, double temperatureC = 20) =>
        2 * smysMPa * wallMm * DesignFactor(locationClass) * jointFactor * TemperatureDerating(temperatureC) / outsideDiameterMm;

    /// <summary>B31.4 internal design pressure P = 2·S·t·F·E/D with F = 0.72, MPa.</summary>
    public static double MaopB314(double outsideDiameterMm, double wallMm, double smysMPa, double jointFactor = 1.0, double designFactor = 0.72) =>
        2 * smysMPa * wallMm * designFactor * jointFactor / outsideDiameterMm;

    /// <summary>B31.8 required wall thickness t = P·D/(2·S·F·E·T) + corrosion allowance, mm.</summary>
    public static double WallThicknessB318(double pressureMPa, double outsideDiameterMm, double smysMPa, LocationClass locationClass,
        double jointFactor = 1.0, double temperatureC = 20, double corrosionAllowanceMm = 0) =>
        pressureMPa * outsideDiameterMm / (2 * smysMPa * DesignFactor(locationClass) * jointFactor * TemperatureDerating(temperatureC)) + corrosionAllowanceMm;

    /// <summary>B31.4 required wall thickness, mm.</summary>
    public static double WallThicknessB314(double pressureMPa, double outsideDiameterMm, double smysMPa, double jointFactor = 1.0,
        double designFactor = 0.72, double corrosionAllowanceMm = 0) =>
        pressureMPa * outsideDiameterMm / (2 * smysMPa * designFactor * jointFactor) + corrosionAllowanceMm;

    /// <summary>Original ASME B31G: flow stress 1.1·SMYS, parabolic (2/3) area, M = √(1 + 0.8z), z = L²/(D·t); z &gt; 20 → Sf = Sflow(1 − d/t).</summary>
    public static CorrosionAssessment B31G(double outsideDiameterMm, double wallMm, double smysMPa, double depthMm, double lengthMm,
        double? maopMPa = null, double designFactor = 0.72)
    {
        double z = lengthMm * lengthMm / (outsideDiameterMm * wallMm), dt = depthMm / wallMm, flow = 1.1 * smysMPa;
        double m = System.Math.Sqrt(1 + 0.8 * z), sf;
        if (z <= 20) sf = flow * (1 - 2.0 / 3 * dt) / (1 - 2.0 / 3 * dt / m);
        else { sf = flow * (1 - dt); m = double.PositiveInfinity; }
        return Build("B31G", sf, m, flow, outsideDiameterMm, wallMm, dt, maopMPa, designFactor);
    }

    /// <summary>Modified B31G (0.85dL): flow stress SMYS + 68.95 MPa; M = √(1 + 0.6275z − 0.003375z²) (z ≤ 50) else 0.032z + 3.3.</summary>
    public static CorrosionAssessment ModifiedB31G(double outsideDiameterMm, double wallMm, double smysMPa, double depthMm, double lengthMm,
        double? maopMPa = null, double designFactor = 0.72)
    {
        double dt = depthMm / wallMm, flow = smysMPa + 68.95;
        double m = FoliasModified(lengthMm, outsideDiameterMm, wallMm);
        double sf = flow * (1 - 0.85 * dt) / (1 - 0.85 * dt / m);
        return Build("Modified B31G", sf, m, flow, outsideDiameterMm, wallMm, dt, maopMPa, designFactor);
    }

    /// <summary>Folias factor of the modified B31G / RSTRENG method.</summary>
    public static double FoliasModified(double lengthMm, double outsideDiameterMm, double wallMm)
    {
        double z = lengthMm * lengthMm / (outsideDiameterMm * wallMm);
        return z <= 50 ? System.Math.Sqrt(1 + 0.6275 * z - 0.003375 * z * z) : 0.032 * z + 3.3;
    }

    /// <summary>
    /// RSTRENG effective-area method on a river-bottom depth profile: for every sub-length [i, j] the metal loss area A is integrated
    /// (trapezoidal) and Sf = Sflow(1 − A/A₀)/(1 − A/(A₀·M)); the minimum over all sub-lengths governs.
    /// </summary>
    /// <param name="axialPositionMm">Axial positions along the defect, mm (ascending).</param>
    /// <param name="depthMm">Corrosion depth at each position, mm.</param>
    public static CorrosionAssessment Rstreng(double outsideDiameterMm, double wallMm, double smysMPa, ReadOnlySpan<double> axialPositionMm,
        ReadOnlySpan<double> depthMm, double? maopMPa = null, double designFactor = 0.72)
    {
        double flow = smysMPa + 68.95, best = double.MaxValue, bestM = 1, maxD = 0;
        int n = axialPositionMm.Length;
        for (int i = 0; i < n; i++) maxD = System.Math.Max(maxD, depthMm[i]);
        for (int i = 0; i < n - 1; i++)
        {
            double area = 0;
            for (int j = i + 1; j < n; j++)
            {
                area += 0.5 * (depthMm[j - 1] + depthMm[j]) * (axialPositionMm[j] - axialPositionMm[j - 1]);
                double len = axialPositionMm[j] - axialPositionMm[i];
                double a0 = len * wallMm, ratio = area / a0;
                double m = FoliasModified(len, outsideDiameterMm, wallMm);
                double sf = flow * (1 - ratio) / (1 - ratio / m);
                if (sf < best) { best = sf; bestM = m; }
            }
        }
        return Build("RSTRENG", best, bestM, flow, outsideDiameterMm, wallMm, maxD / wallMm, maopMPa, designFactor);
    }

    private static CorrosionAssessment Build(string method, double sf, double m, double flow, double d, double t, double dt, double? maop, double f)
    {
        double pf = 2 * sf * t / d, ps = pf * f;
        double erf = maop is double mp ? mp / ps : double.NaN;
        bool ok = dt <= 0.8 && (double.IsNaN(erf) || erf <= 1.0);
        return new CorrosionAssessment(method, sf, pf, ps, m, flow, erf, ok);
    }
}
