namespace OilGas.Process;

/// <summary>Immutable snapshot of a material stream for reporting.</summary>
public sealed record StreamSnapshot(
    string Name, double TemperatureK, double PressureKPa, double MolarFlowKmolPerH, double MassFlowKgPerH,
    double VaporFraction, double MolarEnthalpyKJPerKmol, double EnthalpyFlowKW, double MolarMass,
    IReadOnlyList<string> ComponentNames, double[] MoleFractions);

/// <summary>
/// A process material stream on a component molar-flow basis (kmol/h) with temperature (K) and pressure (kPa abs).
/// Phase split and enthalpy are computed with <see cref="SimpleThermo"/> (Wilson K + Rachford–Rice, ideal-gas Cp + latent heat).
/// Named <c>MaterialStream</c> (HYSYS terminology) to avoid clashing with <see cref="System.IO.Stream"/>.
/// </summary>
public sealed class MaterialStream
{
    private readonly double[] _flows;
    private double[] _x, _y;

    /// <summary>Create an empty stream for a component slate.</summary>
    public MaterialStream(string name, IReadOnlyList<Component> components)
    {
        Name = name;
        Components = components;
        _flows = new double[components.Count];
        _x = new double[components.Count];
        _y = new double[components.Count];
        TemperatureK = 298.15;
        PressureKPa = 101.325;
    }

    /// <summary>Stream tag.</summary>
    public string Name { get; }
    /// <summary>Component slate (shared by all streams in a flowsheet).</summary>
    public IReadOnlyList<Component> Components { get; }
    /// <summary>Component molar flows, kmol/h (mutable view).</summary>
    public Span<double> MolarFlows => _flows;
    /// <summary>Temperature, K.</summary>
    public double TemperatureK { get; set; }
    /// <summary>Pressure, kPa (absolute).</summary>
    public double PressureKPa { get; set; }
    /// <summary>Molar vapour fraction from the last flash.</summary>
    public double VaporFraction { get; private set; }
    /// <summary>Molar enthalpy from the last flash, kJ/kmol.</summary>
    public double MolarEnthalpy { get; private set; }
    /// <summary>Liquid-phase mole fractions from the last flash.</summary>
    public ReadOnlySpan<double> LiquidComposition => _x;
    /// <summary>Vapour-phase mole fractions from the last flash.</summary>
    public ReadOnlySpan<double> VaporComposition => _y;

    /// <summary>Total molar flow, kmol/h.</summary>
    public double TotalMolarFlow { get { double s = 0; foreach (var f in _flows) s += f; return s; } }
    /// <summary>Total mass flow, kg/h.</summary>
    public double MassFlowKgPerH { get { double s = 0; for (int i = 0; i < _flows.Length; i++) s += _flows[i] * Components[i].MolarMass; return s; } }
    /// <summary>Mixture molar mass, kg/kmol.</summary>
    public double MolarMass { get { double f = TotalMolarFlow; return f > 0 ? MassFlowKgPerH / f : 0; } }
    /// <summary>Enthalpy flow, kW.</summary>
    public double EnthalpyFlowKW => TotalMolarFlow * MolarEnthalpy / 3600.0;

    /// <summary>Overall mole fractions (new array).</summary>
    public double[] MoleFractions()
    {
        var z = (double[])_flows.Clone();
        SimpleThermo.Normalize(z);
        return z;
    }

    /// <summary>Molar flow of one component, kmol/h.</summary>
    public double this[int componentIndex] { get => _flows[componentIndex]; set => _flows[componentIndex] = value; }

    /// <summary>Set composition by mole fractions and total flow (kmol/h); performs a PT flash.</summary>
    public MaterialStream SetComposition(ReadOnlySpan<double> moleFractions, double totalKmolPerH, double tK, double pKPa)
    {
        double s = 0;
        for (int i = 0; i < moleFractions.Length; i++) s += moleFractions[i];
        for (int i = 0; i < _flows.Length; i++) _flows[i] = moleFractions[i] / s * totalKmolPerH;
        TemperatureK = tK; PressureKPa = pKPa;
        FlashPT();
        return this;
    }

    /// <summary>Set component molar flows (kmol/h) without flashing.</summary>
    public void SetFlows(ReadOnlySpan<double> flows) => flows.CopyTo(_flows);

    /// <summary>Isothermal flash at the current T and P; updates phase split and enthalpy.</summary>
    public void FlashPT()
    {
        if (TotalMolarFlow <= 0) { VaporFraction = 0; MolarEnthalpy = 0; Array.Clear(_x); Array.Clear(_y); return; }
        Apply(SimpleThermo.FlashPT(Components, MoleFractions(), TemperatureK, PressureKPa));
    }

    /// <summary>Adiabatic/specified-enthalpy flash at the current P; solves for T.</summary>
    public void FlashPH(double molarEnthalpy)
    {
        if (TotalMolarFlow <= 0) { VaporFraction = 0; MolarEnthalpy = molarEnthalpy; return; }
        var r = SimpleThermo.FlashPH(Components, MoleFractions(), PressureKPa, molarEnthalpy, TemperatureK > 0 ? TemperatureK : 300);
        TemperatureK = r.TemperatureK;
        Apply(r);
    }

    private void Apply(FlashResult r)
    {
        VaporFraction = r.VaporFraction;
        MolarEnthalpy = r.MolarEnthalpy;
        r.X.CopyTo(_x, 0);
        r.Y.CopyTo(_y, 0);
    }

    /// <summary>Assign flows as a single phase (vapour or liquid) at T, P without flashing (used for separator outlets).</summary>
    public void SetSinglePhase(ReadOnlySpan<double> flows, double tK, double pKPa, bool vapor)
    {
        flows.CopyTo(_flows);
        TemperatureK = tK; PressureKPa = pKPa;
        var z = MoleFractions();
        z.CopyTo(_x, 0); z.CopyTo(_y, 0);
        VaporFraction = vapor ? 1 : 0;
        MolarEnthalpy = TotalMolarFlow <= 0 ? 0 : vapor ? SimpleThermo.VaporEnthalpy(Components, z, tK) : SimpleThermo.LiquidEnthalpy(Components, z, tK);
    }

    /// <summary>Copy state (flows, T, P, flash results) from another stream with the same slate.</summary>
    public void CopyFrom(MaterialStream other)
    {
        other._flows.CopyTo(_flows, 0);
        other._x.CopyTo(_x, 0); other._y.CopyTo(_y, 0);
        TemperatureK = other.TemperatureK; PressureKPa = other.PressureKPa;
        VaporFraction = other.VaporFraction; MolarEnthalpy = other.MolarEnthalpy;
    }

    /// <summary>Deep copy under a new name.</summary>
    public MaterialStream Clone(string? name = null)
    {
        var s = new MaterialStream(name ?? Name, Components);
        s.CopyFrom(this);
        return s;
    }

    /// <summary>Liquid-phase density from ideal mixing, kg/m³.</summary>
    public double LiquidDensity => SimpleThermo.LiquidDensity(Components, VaporFraction >= 1 ? MoleFractions() : _x);
    /// <summary>Vapour-phase density (Papay Z), kg/m³.</summary>
    public double VaporDensity => SimpleThermo.VaporDensity(Components, VaporFraction <= 0 ? MoleFractions() : _y, TemperatureK, PressureKPa);

    /// <summary>Actual vapour volumetric flow, m³/h.</summary>
    public double VaporVolumetricFlowM3PerH
    {
        get
        {
            double nv = TotalMolarFlow * VaporFraction;
            if (nv <= 0) return 0;
            double mv = nv * SimpleThermo.MolarMass(Components, _y);
            return mv / VaporDensity;
        }
    }

    /// <summary>Actual liquid volumetric flow, m³/h.</summary>
    public double LiquidVolumetricFlowM3PerH
    {
        get
        {
            double nl = TotalMolarFlow * (1 - VaporFraction);
            if (nl <= 0) return 0;
            return nl * SimpleThermo.MolarMass(Components, _x) / SimpleThermo.LiquidDensity(Components, _x);
        }
    }

    /// <summary>Total actual volumetric flow, m³/h.</summary>
    public double ActualVolumetricFlowM3PerH => VaporVolumetricFlowM3PerH + LiquidVolumetricFlowM3PerH;

    /// <summary>Immutable snapshot for reporting.</summary>
    public StreamSnapshot Snapshot()
    {
        var names = new string[Components.Count];
        for (int i = 0; i < names.Length; i++) names[i] = Components[i].Formula;
        return new StreamSnapshot(Name, TemperatureK, PressureKPa, TotalMolarFlow, MassFlowKgPerH, VaporFraction,
            MolarEnthalpy, EnthalpyFlowKW, MolarMass, names, MoleFractions());
    }

    /// <inheritdoc />
    public override string ToString() =>
        $"{Name}: {TotalMolarFlow:F2} kmol/h, {TemperatureK - 273.15:F1} °C, {PressureKPa:F1} kPa, VF={VaporFraction:F3}";
}
