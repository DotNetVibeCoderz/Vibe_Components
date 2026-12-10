namespace OilGas.Process;

/// <summary>A single reaction defined by stoichiometric coefficients (negative = reactant) and a key (limiting) reactant.</summary>
/// <param name="Name">Reaction label.</param>
/// <param name="Stoichiometry">Coefficient per component of the flowsheet slate.</param>
/// <param name="KeyComponent">Index of the key reactant on which conversion is defined.</param>
public sealed record Reaction(string Name, double[] Stoichiometry, int KeyComponent)
{
    /// <summary>Standard heat of reaction at 298.15 K per unit extent, kJ/kmol (from ideal-gas heats of formation).</summary>
    public double HeatOfReaction298(IReadOnlyList<Component> comps)
    {
        double h = 0;
        for (int i = 0; i < Stoichiometry.Length; i++) h += Stoichiometry[i] * comps[i].HeatOfFormationKJPerMol * 1000;
        return h;
    }

    internal void Apply(Span<double> flows, double conversion)
    {
        double nu = Stoichiometry[KeyComponent];
        if (nu >= 0) throw new InvalidOperationException("Key component must be a reactant (negative coefficient).");
        double extent = conversion * flows[KeyComponent] / -nu;
        for (int i = 0; i < flows.Length; i++) flows[i] = System.Math.Max(0, flows[i] + Stoichiometry[i] * extent);
    }
}

/// <summary>Conversion reactor: fixed fractional conversion of the key reactant; isothermal at a set outlet temperature or adiabatic.</summary>
public sealed class ConversionReactor : UnitOperation
{
    /// <summary>Create a conversion reactor. If <paramref name="outletTemperatureK"/> is null the reactor is adiabatic.</summary>
    public ConversionReactor(string name, MaterialStream inlet, MaterialStream outlet, Reaction reaction, double conversion, double? outletTemperatureK = null) : base(name)
    {
        AddInlet(inlet); AddOutlet(outlet);
        Reaction = reaction; Conversion = conversion; OutletTemperatureK = outletTemperatureK;
    }

    /// <summary>The reaction.</summary>
    public Reaction Reaction { get; }
    /// <summary>Key-component conversion (0–1).</summary>
    public double Conversion { get; set; }
    /// <summary>Outlet temperature for isothermal operation; null = adiabatic.</summary>
    public double? OutletTemperatureK { get; set; }

    /// <inheritdoc />
    public override void Calculate() => ReactorCore.Run(Inlets[0], Outlets[0], Reaction, Conversion, OutletTemperatureK, d => DutyKW = d);

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("Conversion", Conversion), new("Duty [kW]", DutyKW), new("Outlet T [K]", Outlets[0].TemperatureK)];
}

/// <summary>Ideal reactor type.</summary>
public enum ReactorType
{
    /// <summary>Continuous stirred-tank reactor: X = kτ/(1+kτ).</summary>
    Cstr,
    /// <summary>Plug-flow reactor: X = 1 − exp(−kτ).</summary>
    Pfr,
}

/// <summary>
/// Isothermal kinetic reactor with first-order irreversible Arrhenius kinetics k = A·exp(−Ea/RT)
/// in the key reactant (Fogler, <i>Elements of Chemical Reaction Engineering</i>, Ch. 5).
/// Space time τ = V/Q with Q the actual volumetric flow at reactor conditions (constant density assumed).
/// </summary>
public sealed class KineticReactor : UnitOperation
{
    /// <summary>Create a kinetic reactor.</summary>
    public KineticReactor(string name, MaterialStream inlet, MaterialStream outlet, Reaction reaction, ReactorType type,
        double volumeM3, double preExponentialPerS, double activationEnergyKJPerMol, double temperatureK) : base(name)
    {
        AddInlet(inlet); AddOutlet(outlet);
        Reaction = reaction; Type = type; VolumeM3 = volumeM3;
        PreExponentialPerS = preExponentialPerS; ActivationEnergyKJPerMol = activationEnergyKJPerMol; TemperatureK = temperatureK;
    }

    /// <summary>The reaction.</summary>
    public Reaction Reaction { get; }
    /// <summary>CSTR or PFR.</summary>
    public ReactorType Type { get; set; }
    /// <summary>Reactor volume, m³.</summary>
    public double VolumeM3 { get; set; }
    /// <summary>Arrhenius pre-exponential factor, 1/s.</summary>
    public double PreExponentialPerS { get; set; }
    /// <summary>Activation energy, kJ/mol.</summary>
    public double ActivationEnergyKJPerMol { get; set; }
    /// <summary>Isothermal operating temperature, K.</summary>
    public double TemperatureK { get; set; }
    /// <summary>Computed conversion.</summary>
    public double Conversion { get; private set; }
    /// <summary>Space time τ, s.</summary>
    public double SpaceTimeS { get; private set; }
    /// <summary>Rate constant at T, 1/s.</summary>
    public double RateConstantPerS { get; private set; }

    /// <summary>Arrhenius rate constant, 1/s.</summary>
    public static double Arrhenius(double a, double eaKJPerMol, double tK) => a * System.Math.Exp(-eaKJPerMol * 1000.0 / (SimpleThermo.R * tK));

    /// <summary>First-order conversion for an ideal reactor.</summary>
    public static double FirstOrderConversion(ReactorType type, double kPerS, double tauS) =>
        type == ReactorType.Cstr ? kPerS * tauS / (1 + kPerS * tauS) : 1 - System.Math.Exp(-kPerS * tauS);

    /// <inheritdoc />
    public override void Calculate()
    {
        var i = Inlets[0];
        var atT = i.Clone(); atT.TemperatureK = TemperatureK; atT.FlashPT();
        double q = atT.ActualVolumetricFlowM3PerH / 3600.0;
        SpaceTimeS = q > 0 ? VolumeM3 / q : 0;
        RateConstantPerS = Arrhenius(PreExponentialPerS, ActivationEnergyKJPerMol, TemperatureK);
        Conversion = FirstOrderConversion(Type, RateConstantPerS, SpaceTimeS);
        ReactorCore.Run(i, Outlets[0], Reaction, Conversion, TemperatureK, d => DutyKW = d);
    }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("k [1/s]", RateConstantPerS), new("tau [s]", SpaceTimeS), new("Conversion", Conversion), new("Duty [kW]", DutyKW)];
}

internal static class ReactorCore
{
    public static void Run(MaterialStream i, MaterialStream o, Reaction rxn, double conversion, double? tOut, Action<double> setDuty)
    {
        o.CopyFrom(i);
        rxn.Apply(o.MolarFlows, conversion);
        double hin = i.EnthalpyFlowKW;
        if (tOut is double t)
        {
            o.TemperatureK = t; o.FlashPT();
            setDuty(o.EnthalpyFlowKW - hin);
        }
        else
        {
            double n = o.TotalMolarFlow;
            if (n > 0) o.FlashPH(hin * 3600.0 / n);
            setDuty(0);
        }
    }
}
