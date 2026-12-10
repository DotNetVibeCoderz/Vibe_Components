namespace OilGas.Process;

/// <summary>
/// Pure-component data used by the simple process property package.
/// Critical constants, acentric factor, normal boiling point, heat of vaporisation at Tb, ideal-gas heat of formation
/// and ideal-gas heat-capacity polynomial (Cp = A + B·T + C·T² + D·T³ in J/(mol·K), T in K) follow
/// Poling, Prausnitz &amp; O'Connell, <i>The Properties of Gases and Liquids</i> (5th ed., Appendix A).
/// </summary>
/// <param name="Name">Component name (e.g. "Methane").</param>
/// <param name="Formula">Short label / formula (e.g. "C1").</param>
/// <param name="MolarMass">Molar mass, kg/kmol.</param>
/// <param name="CriticalTemperatureK">Critical temperature, K.</param>
/// <param name="CriticalPressureKPa">Critical pressure, kPa.</param>
/// <param name="AcentricFactor">Pitzer acentric factor.</param>
/// <param name="NormalBoilingPointK">Normal boiling point, K.</param>
/// <param name="HeatOfVaporizationKJPerMol">Latent heat at the normal boiling point, kJ/mol.</param>
/// <param name="HeatOfFormationKJPerMol">Ideal-gas heat of formation at 298.15 K, kJ/mol.</param>
/// <param name="LiquidDensityKgPerM3">Liquid density near 15 °C (or at Tb for light gases), kg/m³.</param>
/// <param name="CpA">Cp polynomial coefficient A.</param>
/// <param name="CpB">Cp polynomial coefficient B.</param>
/// <param name="CpC">Cp polynomial coefficient C.</param>
/// <param name="CpD">Cp polynomial coefficient D.</param>
public sealed record Component(
    string Name, string Formula, double MolarMass,
    double CriticalTemperatureK, double CriticalPressureKPa, double AcentricFactor,
    double NormalBoilingPointK, double HeatOfVaporizationKJPerMol, double HeatOfFormationKJPerMol,
    double LiquidDensityKgPerM3,
    double CpA, double CpB, double CpC, double CpD)
{
    /// <summary>Reference temperature for enthalpies, K.</summary>
    public const double ReferenceTemperatureK = 298.15;

    /// <summary>Ideal-gas heat capacity, J/(mol·K) = kJ/(kmol·K).</summary>
    public double IdealGasCp(double tK) => CpA + tK * (CpB + tK * (CpC + tK * CpD));

    /// <summary>∫Cp dT between <paramref name="t0K"/> and <paramref name="t1K"/>, kJ/kmol.</summary>
    public double IdealGasEnthalpyChange(double t0K, double t1K) =>
        Antiderivative(t1K) - Antiderivative(t0K);

    private double Antiderivative(double t) =>
        t * (CpA + t * (CpB / 2 + t * (CpC / 3 + t * CpD / 4)));

    /// <summary>Ideal-gas molar enthalpy including heat of formation (reference: elements at 298.15 K), kJ/kmol.</summary>
    public double IdealGasEnthalpy(double tK) =>
        HeatOfFormationKJPerMol * 1000.0 + IdealGasEnthalpyChange(ReferenceTemperatureK, tK);

    /// <summary>Ideal-gas molar entropy change ∫Cp/T dT (pressure term excluded), kJ/(kmol·K).</summary>
    public double IdealGasEntropyChange(double t0K, double t1K)
    {
        static double S(double t, double a, double b, double c, double d) =>
            a * System.Math.Log(t) + t * (b + t * (c / 2 + t * d / 3));
        return S(t1K, CpA, CpB, CpC, CpD) - S(t0K, CpA, CpB, CpC, CpD);
    }

    /// <summary>Latent heat at <paramref name="tK"/> by the Watson correlation (exponent 0.38), kJ/kmol. Zero above Tc.</summary>
    public double HeatOfVaporization(double tK)
    {
        double tc = CriticalTemperatureK;
        if (tK >= tc) return 0;
        double trb = NormalBoilingPointK / tc;
        if (trb >= 1) return 0;
        return HeatOfVaporizationKJPerMol * 1000.0 * System.Math.Pow((1 - tK / tc) / (1 - trb), 0.38);
    }

    /// <summary>Wilson (1968) K-value estimate: K = (Pc/P)·exp[5.373(1+ω)(1−Tc/T)].</summary>
    public double WilsonK(double tK, double pKPa) =>
        CriticalPressureKPa / pKPa * System.Math.Exp(5.373 * (1 + AcentricFactor) * (1 - CriticalTemperatureK / tK));

    /// <summary>Vapour pressure implied by the Wilson equation, kPa.</summary>
    public double VaporPressureKPa(double tK) => WilsonK(tK, 1.0);
}

/// <summary>Built-in component library (Poling et al. data, SI units).</summary>
public static class ComponentLibrary
{
    // Name, formula, MW, Tc K, Pc kPa, ω, Tb K, ΔHvap kJ/mol, ΔHf kJ/mol, ρL kg/m3, Cp A, B, C, D
    public static readonly Component Nitrogen = new("Nitrogen", "N2", 28.014, 126.2, 3398, 0.037, 77.4, 5.58, 0, 808, 31.15, -1.357e-2, 2.680e-5, -1.168e-8);
    public static readonly Component Oxygen = new("Oxygen", "O2", 31.999, 154.6, 5043, 0.022, 90.2, 6.82, 0, 1141, 28.11, -3.680e-6, 1.746e-5, -1.065e-8);
    public static readonly Component CarbonMonoxide = new("Carbon monoxide", "CO", 28.010, 132.9, 3499, 0.045, 81.7, 6.04, -110.53, 789, 30.87, -1.285e-2, 2.789e-5, -1.272e-8);
    public static readonly Component CarbonDioxide = new("Carbon dioxide", "CO2", 44.010, 304.1, 7374, 0.225, 194.7, 16.7, -393.51, 820, 19.80, 7.344e-2, -5.602e-5, 1.715e-8);
    public static readonly Component HydrogenSulfide = new("Hydrogen sulfide", "H2S", 34.08, 373.2, 8937, 0.090, 212.8, 18.67, -20.63, 800, 31.94, 1.436e-3, 2.432e-5, -1.176e-8);
    public static readonly Component Hydrogen = new("Hydrogen", "H2", 2.016, 33.19, 1313, -0.216, 20.3, 0.90, 0, 71, 27.14, 9.274e-3, -1.381e-5, 7.645e-9);
    public static readonly Component Water = new("Water", "H2O", 18.015, 647.1, 22055, 0.345, 373.15, 40.66, -241.82, 999, 32.24, 1.924e-3, 1.055e-5, -3.596e-9);
    public static readonly Component Methane = new("Methane", "C1", 16.043, 190.6, 4599, 0.011, 111.7, 8.19, -74.85, 300, 19.25, 5.213e-2, 1.197e-5, -1.132e-8);
    public static readonly Component Ethylene = new("Ethylene", "C2=", 28.054, 282.3, 5040, 0.087, 169.4, 13.53, 52.5, 568, 3.806, 1.566e-1, -8.348e-5, 1.755e-8);
    public static readonly Component Ethane = new("Ethane", "C2", 30.070, 305.3, 4872, 0.099, 184.6, 14.70, -84.68, 356, 5.409, 1.781e-1, -6.938e-5, 8.713e-9);
    public static readonly Component Propane = new("Propane", "C3", 44.097, 369.8, 4248, 0.152, 231.1, 19.04, -103.85, 507, -4.224, 3.063e-1, -1.586e-4, 3.215e-8);
    public static readonly Component IsoButane = new("i-Butane", "iC4", 58.123, 408.1, 3648, 0.181, 261.4, 21.30, -134.52, 563, -1.390, 3.847e-1, -1.846e-4, 2.895e-8);
    public static readonly Component NButane = new("n-Butane", "nC4", 58.123, 425.1, 3796, 0.200, 272.7, 22.44, -126.15, 584, 9.487, 3.313e-1, -1.108e-4, -2.822e-9);
    public static readonly Component IsoPentane = new("i-Pentane", "iC5", 72.150, 460.4, 3380, 0.229, 301.0, 24.69, -153.7, 625, -9.525, 5.066e-1, -2.729e-4, 5.723e-8);
    public static readonly Component NPentane = new("n-Pentane", "nC5", 72.150, 469.7, 3370, 0.252, 309.2, 25.79, -146.44, 631, -3.626, 4.873e-1, -2.580e-4, 5.305e-8);
    public static readonly Component NHexane = new("n-Hexane", "nC6", 86.177, 507.6, 3025, 0.300, 341.9, 28.85, -166.92, 664, -4.413, 5.820e-1, -3.119e-4, 6.494e-8);
    public static readonly Component NHeptane = new("n-Heptane", "nC7", 100.204, 540.2, 2740, 0.350, 371.6, 31.77, -187.78, 688, -5.146, 6.762e-1, -3.651e-4, 7.658e-8);
    public static readonly Component NOctane = new("n-Octane", "nC8", 114.231, 568.7, 2490, 0.399, 398.8, 34.41, -208.45, 707, -6.096, 7.712e-1, -4.195e-4, 8.855e-8);
    public static readonly Component NDecane = new("n-Decane", "nC10", 142.285, 617.7, 2110, 0.490, 447.3, 38.75, -249.66, 734, -7.913, 9.609e-1, -5.288e-4, 1.131e-7);
    public static readonly Component Benzene = new("Benzene", "C6H6", 78.114, 562.2, 4898, 0.210, 353.2, 30.72, 82.93, 885, -33.92, 4.739e-1, -3.017e-4, 7.130e-8);
    public static readonly Component Toluene = new("Toluene", "C7H8", 92.141, 591.8, 4106, 0.262, 383.8, 33.18, 50.0, 871, -24.35, 5.125e-1, -2.765e-4, 4.911e-8);
    public static readonly Component Methanol = new("Methanol", "MeOH", 32.042, 512.6, 8097, 0.565, 337.7, 35.21, -200.94, 796, 21.15, 7.092e-2, 2.587e-5, -2.852e-8);

    /// <summary>All built-in components.</summary>
    public static IReadOnlyList<Component> All { get; } =
    [
        Nitrogen, Oxygen, CarbonMonoxide, CarbonDioxide, HydrogenSulfide, Hydrogen, Water,
        Methane, Ethylene, Ethane, Propane, IsoButane, NButane, IsoPentane, NPentane,
        NHexane, NHeptane, NOctane, NDecane, Benzene, Toluene, Methanol,
    ];

    /// <summary>Find a component by name or formula (case-insensitive).</summary>
    public static Component Get(string nameOrFormula)
    {
        foreach (var c in All)
            if (string.Equals(c.Name, nameOrFormula, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Formula, nameOrFormula, StringComparison.OrdinalIgnoreCase))
                return c;
        throw new KeyNotFoundException($"Component '{nameOrFormula}' is not in the library.");
    }

    /// <summary>Typical natural-gas component slate: N2, CO2, H2S, C1, C2, C3, iC4, nC4, iC5, nC5, nC6, nC7, nC8, nC10, H2O.</summary>
    public static Component[] NaturalGasSlate() =>
    [
        Nitrogen, CarbonDioxide, HydrogenSulfide, Methane, Ethane, Propane, IsoButane, NButane,
        IsoPentane, NPentane, NHexane, NHeptane, NOctane, NDecane, Water,
    ];
}
