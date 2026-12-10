namespace OilGas.Refinery;

/// <summary>Product blending rules (Gary &amp; Handwerk, <i>Petroleum Refining</i>, Ch. 12; ASTM D341/D976/D4737).</summary>
public static class Blending
{
    /// <summary>Linear volumetric average Σvᵢpᵢ/Σvᵢ (e.g. octane without interactions).</summary>
    public static double LinearByVolume(ReadOnlySpan<double> volumes, ReadOnlySpan<double> values)
    {
        double s = 0, v = 0;
        for (int i = 0; i < volumes.Length; i++) { s += volumes[i] * values[i]; v += volumes[i]; }
        return v > 0 ? s / v : 0;
    }

    /// <summary>Mass-weighted average (e.g. sulfur wt%) from volumes and specific gravities.</summary>
    public static double ByMass(ReadOnlySpan<double> volumes, ReadOnlySpan<double> specificGravities, ReadOnlySpan<double> values)
    {
        double s = 0, m = 0;
        for (int i = 0; i < volumes.Length; i++) { double mi = volumes[i] * specificGravities[i]; s += mi * values[i]; m += mi; }
        return m > 0 ? s / m : 0;
    }

    /// <summary>Chevron RVP blending index RVPBI = RVP^1.25.</summary>
    public static double RvpBlendingIndex(double rvp) => System.Math.Pow(rvp, 1.25);

    /// <summary>Blend RVP via the Chevron index: (Σvᵢ·RVPᵢ^1.25)^(1/1.25). Units of RVP are preserved (kPa or psi).</summary>
    public static double Rvp(ReadOnlySpan<double> volumes, ReadOnlySpan<double> rvps)
    {
        double s = 0, v = 0;
        for (int i = 0; i < volumes.Length; i++) { s += volumes[i] * RvpBlendingIndex(rvps[i]); v += volumes[i]; }
        return System.Math.Pow(s / v, 1 / 1.25);
    }

    /// <summary>Refutas viscosity blending number VBN = 14.534·ln(ln(ν + 0.8)) + 10.975 (ν in cSt).</summary>
    public static double RefutasVbn(double viscosityCSt) => 14.534 * System.Math.Log(System.Math.Log(viscosityCSt + 0.8)) + 10.975;

    /// <summary>Inverse Refutas: ν = exp(exp((VBN − 10.975)/14.534)) − 0.8, cSt.</summary>
    public static double RefutasViscosity(double vbn) => System.Math.Exp(System.Math.Exp((vbn - 10.975) / 14.534)) - 0.8;

    /// <summary>Blend kinematic viscosity (cSt, same temperature) by the Refutas method on mass fractions.</summary>
    public static double Viscosity(ReadOnlySpan<double> massFractions, ReadOnlySpan<double> viscositiesCSt)
    {
        double s = 0, w = 0;
        for (int i = 0; i < massFractions.Length; i++) { s += massFractions[i] * RefutasVbn(viscositiesCSt[i]); w += massFractions[i]; }
        return RefutasViscosity(s / w);
    }

    /// <summary>
    /// Ethyl RT-70 interaction method (Healy, Maassen &amp; Peterson, 1959):
    /// RON = r̄ + a₁(rs̄ − r̄·s̄) + a₂(Ō²̄ − Ō²) + a₃(Ā²̄ − Ā²)², MON = m̄ + b₁(ms̄ − m̄·s̄) + b₂(Ō²̄ − Ō²) + b₃(Ā²̄ − Ā²)²/10⁴,
    /// with s = RON − MON, O = olefins vol%, A = aromatics vol%; a = (0.03324, 0.00085, 0), b = (0.04285, 0.00066, −0.00632).
    /// </summary>
    public static (double Ron, double Mon) EthylRt70(ReadOnlySpan<double> volumes, ReadOnlySpan<double> ron, ReadOnlySpan<double> mon,
        ReadOnlySpan<double> olefinsVolPct, ReadOnlySpan<double> aromaticsVolPct)
    {
        double v = 0, r = 0, m = 0, s = 0, rs = 0, ms = 0, o = 0, o2 = 0, a = 0, a2 = 0;
        for (int i = 0; i < volumes.Length; i++)
        {
            double w = volumes[i], si = ron[i] - mon[i];
            v += w; r += w * ron[i]; m += w * mon[i]; s += w * si; rs += w * ron[i] * si; ms += w * mon[i] * si;
            o += w * olefinsVolPct[i]; o2 += w * olefinsVolPct[i] * olefinsVolPct[i];
            a += w * aromaticsVolPct[i]; a2 += w * aromaticsVolPct[i] * aromaticsVolPct[i];
        }
        r /= v; m /= v; s /= v; rs /= v; ms /= v; o /= v; o2 /= v; a /= v; a2 /= v;
        double da = a2 - a * a, dO = o2 - o * o;
        double ronB = r + 0.03324 * (rs - r * s) + 0.00085 * dO;
        double monB = m + 0.04285 * (ms - m * s) + 0.00066 * dO - 0.00632 * da * da / 1e4;
        return (ronB, monB);
    }

    /// <summary>ASTM D976 two-variable cetane index: CI = 454.74 − 1641.416D + 774.74D² − 0.554B + 97.803(log₁₀B)², D in g/mL at 15 °C, B = D86 50 % (°C).</summary>
    public static double CetaneIndexD976(double densityKgPerM3, double midBoilingPointC)
    {
        double d = densityKgPerM3 / 1000, b = midBoilingPointC, lb = System.Math.Log10(b);
        return 454.74 - 1641.416 * d + 774.74 * d * d - 0.554 * b + 97.803 * lb * lb;
    }

    /// <summary>ASTM D4737 (Procedure A) four-variable cetane index from density (kg/m³ at 15 °C) and D86 T10/T50/T90 (°C).</summary>
    public static double CetaneIndexD4737(double densityKgPerM3, double t10C, double t50C, double t90C)
    {
        double dn = densityKgPerM3 / 1000 - 0.85;
        double b = System.Math.Exp(-3.5 * dn) - 1;
        double t10 = t10C - 215, t50 = t50C - 260, t90 = t90C - 310;
        return 45.2 + 0.0892 * t10 + (0.131 + 0.901 * b) * t50 + (0.0523 - 0.42 * b) * t90 + 0.00049 * (t10 * t10 - t90 * t90) + 107 * b + 60 * b * b;
    }
}

/// <summary>One specification limit.</summary>
/// <param name="Property">Property key (e.g. "RON", "SulfurWtPct").</param>
/// <param name="Min">Minimum (inclusive) or null.</param>
/// <param name="Max">Maximum (inclusive) or null.</param>
/// <param name="Unit">Display unit.</param>
public sealed record SpecLimit(string Property, double? Min, double? Max, string Unit = "");

/// <summary>A product specification sheet.</summary>
public sealed record ProductSpec(string Product, IReadOnlyList<SpecLimit> Limits);

/// <summary>A violated limit.</summary>
public sealed record SpecViolation(string Property, double Value, double? Min, double? Max, string Unit);

/// <summary>Result of a specification check.</summary>
/// <param name="OnSpec">True if all supplied properties are within limits.</param>
/// <param name="Violations">Violated limits.</param>
/// <param name="Missing">Properties required by the spec but not supplied.</param>
public sealed record SpecCheckResult(bool OnSpec, IReadOnlyList<SpecViolation> Violations, IReadOnlyList<string> Missing);

/// <summary>Typical product specifications (simplified, Euro-5 / IMO-2020 style) and a checker.</summary>
public static class ProductSpecs
{
    /// <summary>Gasoline RON 92.</summary>
    public static ProductSpec Gasoline92 { get; } = new("Gasoline 92",
    [
        new("RON", 92, null), new("RvpKPa", null, 60, "kPa"), new("SulfurWtPct", null, 0.005, "wt%"),
        new("AromaticsVolPct", null, 35, "vol%"), new("OlefinsVolPct", null, 18, "vol%"),
    ]);

    /// <summary>Gasoline RON 95 (Euro 5).</summary>
    public static ProductSpec Gasoline95 { get; } = new("Gasoline 95",
    [
        new("RON", 95, null), new("MON", 85, null), new("RvpKPa", null, 60, "kPa"), new("SulfurWtPct", null, 0.001, "wt%"),
        new("AromaticsVolPct", null, 35, "vol%"), new("OlefinsVolPct", null, 18, "vol%"),
    ]);

    /// <summary>Diesel (EN 590 style).</summary>
    public static ProductSpec Diesel { get; } = new("Diesel EN590",
    [
        new("CetaneIndex", 46, null), new("DensityKgM3", 820, 845, "kg/m3"), new("SulfurWtPct", null, 0.001, "wt%"),
        new("ViscosityCSt40", 2.0, 4.5, "cSt"),
    ]);

    /// <summary>Jet A-1 (DEF STAN 91-091 style).</summary>
    public static ProductSpec JetA1 { get; } = new("Jet A-1",
        [new("DensityKgM3", 775, 840, "kg/m3"), new("SulfurWtPct", null, 0.30, "wt%")]);

    /// <summary>Marine fuel oil RMG 380 with IMO-2020 sulfur cap.</summary>
    public static ProductSpec FuelOil380 { get; } = new("RMG 380 (IMO 2020)",
        [new("ViscosityCSt50", null, 380, "cSt"), new("SulfurWtPct", null, 0.5, "wt%"), new("DensityKgM3", null, 991, "kg/m3")]);

    /// <summary>Check properties against a specification.</summary>
    public static SpecCheckResult Check(ProductSpec spec, IReadOnlyDictionary<string, double> properties)
    {
        var v = new List<SpecViolation>(); var missing = new List<string>();
        foreach (var l in spec.Limits)
        {
            if (!properties.TryGetValue(l.Property, out double x)) { missing.Add(l.Property); continue; }
            if ((l.Min is double mn && x < mn) || (l.Max is double mx && x > mx))
                v.Add(new SpecViolation(l.Property, x, l.Min, l.Max, l.Unit));
        }
        return new SpecCheckResult(v.Count == 0, v, missing);
    }
}
