namespace OilGas.Thermo;

/// <summary>Broad chemical family, used for default binary interaction parameters.</summary>
public enum ComponentFamily
{
    /// <summary>Hydrocarbon (paraffin or pseudo-component).</summary>
    Hydrocarbon,
    /// <summary>Nitrogen.</summary>
    Nitrogen,
    /// <summary>Carbon dioxide.</summary>
    CarbonDioxide,
    /// <summary>Hydrogen sulfide.</summary>
    HydrogenSulfide,
    /// <summary>Water.</summary>
    Water,
    /// <summary>Other inorganic (H2, O2, He...).</summary>
    OtherInorganic,
}

/// <summary>
/// A pure component or pseudo-component with the critical properties needed by cubic equations of state.
/// </summary>
/// <param name="Name">Short name (e.g. "C1", "CO2", "C7+").</param>
/// <param name="MolarMass">Molar mass, lbm/lbmol (= g/mol).</param>
/// <param name="CriticalTemperatureR">Critical temperature, °R.</param>
/// <param name="CriticalPressurePsia">Critical pressure, psia.</param>
/// <param name="AcentricFactor">Pitzer acentric factor ω.</param>
/// <param name="Family">Chemical family.</param>
/// <param name="NormalBoilingPointR">Normal boiling point, °R (NaN if unknown).</param>
/// <param name="SpecificGravity">Liquid specific gravity at 60/60 °F (NaN if not applicable).</param>
public sealed record Component(
    string Name,
    double MolarMass,
    double CriticalTemperatureR,
    double CriticalPressurePsia,
    double AcentricFactor,
    ComponentFamily Family = ComponentFamily.Hydrocarbon,
    double NormalBoilingPointR = double.NaN,
    double SpecificGravity = double.NaN)
{
    /// <summary>Critical temperature, °F.</summary>
    public double CriticalTemperatureF => CriticalTemperatureR - 459.67;

    /// <summary>Critical temperature, K.</summary>
    public double CriticalTemperatureK => CriticalTemperatureR / 1.8;

    /// <summary>Critical pressure, bar.</summary>
    public double CriticalPressureBar => CriticalPressurePsia / 14.5037738;

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>
/// Built-in pure-component database (critical constants from GPSA Engineering Data Book / Poling, Prausnitz &amp; O'Connell, 5th ed.).
/// </summary>
public static class Components
{
    /// <summary>Nitrogen.</summary>
    public static readonly Component N2 = new("N2", 28.0134, 227.16, 492.8, 0.0377, ComponentFamily.Nitrogen, 139.3);
    /// <summary>Carbon dioxide.</summary>
    public static readonly Component CO2 = new("CO2", 44.010, 547.42, 1069.5, 0.2236, ComponentFamily.CarbonDioxide, 350.4);
    /// <summary>Hydrogen sulfide.</summary>
    public static readonly Component H2S = new("H2S", 34.082, 672.12, 1299.5, 0.0942, ComponentFamily.HydrogenSulfide, 383.1);
    /// <summary>Water.</summary>
    public static readonly Component H2O = new("H2O", 18.015, 1164.85, 3200.1, 0.3449, ComponentFamily.Water, 671.64, 1.0);
    /// <summary>Hydrogen.</summary>
    public static readonly Component H2 = new("H2", 2.016, 59.76, 188.2, -0.216, ComponentFamily.OtherInorganic, 36.7);
    /// <summary>Oxygen.</summary>
    public static readonly Component O2 = new("O2", 31.999, 278.25, 731.4, 0.0222, ComponentFamily.OtherInorganic, 162.4);
    /// <summary>Helium-4.</summary>
    public static readonly Component He = new("He", 4.0026, 9.34, 33.0, -0.390, ComponentFamily.OtherInorganic, 7.6);
    /// <summary>Methane.</summary>
    public static readonly Component C1 = new("C1", 16.043, 343.01, 667.0, 0.0115, ComponentFamily.Hydrocarbon, 201.0, 0.30);
    /// <summary>Ethane.</summary>
    public static readonly Component C2 = new("C2", 30.070, 549.58, 706.6, 0.0995, ComponentFamily.Hydrocarbon, 332.2, 0.3562);
    /// <summary>Propane.</summary>
    public static readonly Component C3 = new("C3", 44.097, 665.69, 616.1, 0.1523, ComponentFamily.Hydrocarbon, 416.0, 0.5070);
    /// <summary>Isobutane.</summary>
    public static readonly Component IC4 = new("iC4", 58.123, 734.13, 527.9, 0.1808, ComponentFamily.Hydrocarbon, 470.6, 0.5629);
    /// <summary>n-Butane.</summary>
    public static readonly Component NC4 = new("nC4", 58.123, 765.29, 550.6, 0.2002, ComponentFamily.Hydrocarbon, 490.8, 0.5840);
    /// <summary>Isopentane.</summary>
    public static readonly Component IC5 = new("iC5", 72.150, 828.77, 490.4, 0.2275, ComponentFamily.Hydrocarbon, 541.8, 0.6247);
    /// <summary>n-Pentane.</summary>
    public static readonly Component NC5 = new("nC5", 72.150, 845.47, 488.6, 0.2515, ComponentFamily.Hydrocarbon, 556.6, 0.6311);
    /// <summary>n-Hexane.</summary>
    public static readonly Component C6 = new("C6", 86.177, 913.27, 436.9, 0.3013, ComponentFamily.Hydrocarbon, 615.4, 0.6638);
    /// <summary>n-Heptane.</summary>
    public static readonly Component C7 = new("C7", 100.204, 972.37, 396.8, 0.3495, ComponentFamily.Hydrocarbon, 668.8, 0.6882);
    /// <summary>n-Octane.</summary>
    public static readonly Component C8 = new("C8", 114.231, 1023.89, 360.7, 0.3996, ComponentFamily.Hydrocarbon, 717.9, 0.7070);
    /// <summary>n-Nonane.</summary>
    public static readonly Component C9 = new("C9", 128.258, 1070.35, 331.8, 0.4435, ComponentFamily.Hydrocarbon, 763.1, 0.7219);
    /// <summary>n-Decane.</summary>
    public static readonly Component C10 = new("C10", 142.285, 1111.67, 305.2, 0.4923, ComponentFamily.Hydrocarbon, 805.1, 0.7342);

    /// <summary>All built-in components.</summary>
    public static IReadOnlyList<Component> All { get; } =
        [N2, CO2, H2S, H2O, H2, O2, He, C1, C2, C3, IC4, NC4, IC5, NC5, C6, C7, C8, C9, C10];

    /// <summary>Looks up a component by name (case-insensitive; accepts aliases such as "methane", "nC6", "i-C4").</summary>
    public static Component Get(string name) =>
        TryGet(name, out var c) ? c : throw new KeyNotFoundException($"Unknown component '{name}'.");

    /// <summary>Tries to look up a component by name or alias.</summary>
    public static bool TryGet(string name, out Component component)
    {
        string key = name.Replace("-", "").Replace(" ", "").ToUpperInvariant();
        Component? c = key switch
        {
            "N2" or "NITROGEN" => N2,
            "CO2" or "CARBONDIOXIDE" => CO2,
            "H2S" or "HYDROGENSULFIDE" => H2S,
            "H2O" or "WATER" => H2O,
            "H2" or "HYDROGEN" => H2,
            "O2" or "OXYGEN" => O2,
            "HE" or "HELIUM" => He,
            "C1" or "CH4" or "METHANE" => C1,
            "C2" or "C2H6" or "ETHANE" => C2,
            "C3" or "C3H8" or "PROPANE" => C3,
            "IC4" or "ISOBUTANE" => IC4,
            "NC4" or "C4" or "BUTANE" or "NBUTANE" => NC4,
            "IC5" or "ISOPENTANE" => IC5,
            "NC5" or "C5" or "PENTANE" or "NPENTANE" => NC5,
            "C6" or "NC6" or "HEXANE" or "NHEXANE" => C6,
            "C7" or "NC7" or "HEPTANE" or "NHEPTANE" => C7,
            "C8" or "NC8" or "OCTANE" or "NOCTANE" => C8,
            "C9" or "NC9" or "NONANE" or "NNONANE" => C9,
            "C10" or "NC10" or "DECANE" or "NDECANE" => C10,
            _ => null,
        };
        component = c!;
        return c is not null;
    }
}

/// <summary>Correlation set used to estimate critical properties of a petroleum fraction.</summary>
public enum PseudoCriticalMethod
{
    /// <summary>Kesler-Lee (1976) Tc/Pc with Edmister (1958) acentric factor.</summary>
    KeslerLee,
    /// <summary>Riazi-Daubert (1980) Tc/Pc with Edmister (1958) acentric factor.</summary>
    RiaziDaubert,
}

/// <summary>Characterization of heavy (C7+) petroleum fractions into EOS pseudo-components.</summary>
public static class PseudoComponent
{
    /// <summary>
    /// Normal boiling point from molar mass and specific gravity, °R — Søreide (1989):
    /// Tb = 1928.3 − 1.695e5·M^−0.03522·γ^3.266·exp(−4.922e-3·M − 4.7685·γ + 3.462e-3·M·γ).
    /// </summary>
    public static double SoreideBoilingPointR(double molarMass, double specificGravity) =>
        1928.3 - 1.695e5 * Math.Pow(molarMass, -0.03522) * Math.Pow(specificGravity, 3.266)
        * Math.Exp(-4.922e-3 * molarMass - 4.7685 * specificGravity + 3.462e-3 * molarMass * specificGravity);

    /// <summary>Kesler-Lee (1976) critical temperature, °R.</summary>
    public static double KeslerLeeTcR(double boilingPointR, double specificGravity)
    {
        double g = specificGravity, tb = boilingPointR;
        return 341.7 + 811 * g + (0.4244 + 0.1174 * g) * tb + (0.4669 - 3.2623 * g) * 1e5 / tb;
    }

    /// <summary>Kesler-Lee (1976) critical pressure, psia.</summary>
    public static double KeslerLeePcPsia(double boilingPointR, double specificGravity)
    {
        double g = specificGravity, tb = boilingPointR;
        double lnPc = 8.3634 - 0.0566 / g
                      - (0.24244 + 2.2898 / g + 0.11857 / (g * g)) * 1e-3 * tb
                      + (1.4685 + 3.648 / g + 0.47227 / (g * g)) * 1e-7 * tb * tb
                      - (0.42019 + 1.6977 / (g * g)) * 1e-10 * tb * tb * tb;
        return Math.Exp(lnPc);
    }

    /// <summary>Riazi-Daubert (1980) critical temperature, °R: Tc = 24.2787·Tb^0.58848·γ^0.3596.</summary>
    public static double RiaziDaubertTcR(double boilingPointR, double specificGravity) =>
        24.2787 * Math.Pow(boilingPointR, 0.58848) * Math.Pow(specificGravity, 0.3596);

    /// <summary>Riazi-Daubert (1980) critical pressure, psia: Pc = 3.12281e9·Tb^−2.3125·γ^2.3201.</summary>
    public static double RiaziDaubertPcPsia(double boilingPointR, double specificGravity) =>
        3.12281e9 * Math.Pow(boilingPointR, -2.3125) * Math.Pow(specificGravity, 2.3201);

    /// <summary>Edmister (1958) acentric factor: ω = (3/7)·log10(Pc/14.696)/(Tc/Tb − 1) − 1.</summary>
    public static double EdmisterAcentric(double criticalTemperatureR, double criticalPressurePsia, double boilingPointR) =>
        3.0 / 7.0 * Math.Log10(criticalPressurePsia / 14.696) / (criticalTemperatureR / boilingPointR - 1) - 1;

    /// <summary>
    /// Builds an EOS pseudo-component (e.g. C7+) from molar mass and specific gravity: Søreide Tb, then Kesler-Lee or
    /// Riazi-Daubert Tc/Pc and the Edmister acentric factor.
    /// </summary>
    /// <param name="name">Component name, e.g. "C7+".</param>
    /// <param name="molarMass">Molar mass, lbm/lbmol.</param>
    /// <param name="specificGravity">Specific gravity at 60/60 °F.</param>
    /// <param name="method">Critical property correlation.</param>
    /// <param name="boilingPointR">Optional measured normal boiling point (°R); estimated from M and γ if omitted.</param>
    public static Component Create(string name, double molarMass, double specificGravity,
        PseudoCriticalMethod method = PseudoCriticalMethod.KeslerLee, double? boilingPointR = null)
    {
        double tb = boilingPointR ?? SoreideBoilingPointR(molarMass, specificGravity);
        double tc, pc;
        if (method == PseudoCriticalMethod.RiaziDaubert)
        {
            tc = RiaziDaubertTcR(tb, specificGravity);
            pc = RiaziDaubertPcPsia(tb, specificGravity);
        }
        else
        {
            tc = KeslerLeeTcR(tb, specificGravity);
            pc = KeslerLeePcPsia(tb, specificGravity);
        }
        double w = EdmisterAcentric(tc, pc, tb);
        return new Component(name, molarMass, tc, pc, w, ComponentFamily.Hydrocarbon, tb, specificGravity);
    }
}
