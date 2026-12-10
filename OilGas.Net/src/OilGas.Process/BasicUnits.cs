namespace OilGas.Process;

/// <summary>Adiabatic mixer: outlet pressure = lowest inlet pressure, temperature from enthalpy balance (PH flash).</summary>
public sealed class Mixer : UnitOperation
{
    /// <summary>Create a mixer.</summary>
    public Mixer(string name, IEnumerable<MaterialStream> inlets, MaterialStream outlet) : base(name)
    {
        foreach (var s in inlets) AddInlet(s);
        AddOutlet(outlet);
    }

    /// <inheritdoc />
    public override void Calculate()
    {
        var o = Outlets[0];
        Span<double> f = stackalloc double[o.Components.Count];
        double hTot = SumInlets(f);
        double p = double.MaxValue, tGuess = 0, nTot = 0;
        foreach (var s in Inlets)
        {
            if (s.TotalMolarFlow <= 0) continue;
            p = System.Math.Min(p, s.PressureKPa);
            tGuess += s.TemperatureK * s.TotalMolarFlow; nTot += s.TotalMolarFlow;
        }
        o.SetFlows(f);
        if (nTot <= 0) { o.FlashPT(); return; }
        o.PressureKPa = p;
        o.TemperatureK = tGuess / nTot;
        o.FlashPH(hTot / nTot);
    }
}

/// <summary>Stream splitter (tee): outlets share the inlet composition and conditions with given split fractions.</summary>
public sealed class Splitter : UnitOperation
{
    private readonly double[] _fractions;

    /// <summary>Create a splitter. Fractions are normalised to sum to 1.</summary>
    public Splitter(string name, MaterialStream inlet, IReadOnlyList<MaterialStream> outlets, IReadOnlyList<double> fractions) : base(name)
    {
        if (outlets.Count != fractions.Count) throw new ArgumentException("One fraction per outlet is required.");
        AddInlet(inlet);
        foreach (var o in outlets) AddOutlet(o);
        _fractions = [.. fractions];
        SimpleThermo.Normalize(_fractions);
    }

    /// <summary>Split fractions (mutable).</summary>
    public Span<double> Fractions => _fractions;

    /// <inheritdoc />
    public override void Calculate()
    {
        var i = Inlets[0];
        for (int k = 0; k < Outlets.Count; k++)
        {
            var o = Outlets[k];
            o.CopyFrom(i);
            var f = o.MolarFlows;
            for (int c = 0; c < f.Length; c++) f[c] *= _fractions[k];
        }
    }
}

/// <summary>Isenthalpic valve (Joule–Thomson letdown).</summary>
public sealed class Valve : UnitOperation
{
    /// <summary>Create a valve with a fixed outlet pressure, kPa.</summary>
    public Valve(string name, MaterialStream inlet, MaterialStream outlet, double outletPressureKPa) : base(name)
    {
        AddInlet(inlet); AddOutlet(outlet);
        OutletPressureKPa = outletPressureKPa;
    }

    /// <summary>Outlet pressure, kPa.</summary>
    public double OutletPressureKPa { get; set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        var i = Inlets[0]; var o = Outlets[0];
        o.CopyFrom(i);
        o.PressureKPa = System.Math.Min(OutletPressureKPa, i.PressureKPa);
        if (o.TotalMolarFlow > 0) o.FlashPH(i.MolarEnthalpy);
    }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("Outlet P [kPa]", Outlets[0].PressureKPa), new("Outlet T [K]", Outlets[0].TemperatureK), new("Outlet VF", Outlets[0].VaporFraction)];
}

/// <summary>Centrifugal pump: head H = ΔP/(ρg), hydraulic power Q·ΔP, shaft power = hydraulic/η. Inefficiency heats the liquid.</summary>
public sealed class Pump : UnitOperation
{
    /// <summary>Create a pump with a discharge pressure (kPa) and overall efficiency.</summary>
    public Pump(string name, MaterialStream inlet, MaterialStream outlet, double outletPressureKPa, double efficiency = 0.75) : base(name)
    {
        AddInlet(inlet); AddOutlet(outlet);
        OutletPressureKPa = outletPressureKPa;
        Efficiency = efficiency;
    }

    /// <summary>Discharge pressure, kPa.</summary>
    public double OutletPressureKPa { get; set; }
    /// <summary>Overall pump efficiency (0–1).</summary>
    public double Efficiency { get; set; }
    /// <summary>Differential head, m.</summary>
    public double HeadM { get; private set; }
    /// <summary>Hydraulic power, kW.</summary>
    public double HydraulicPowerKW { get; private set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        var i = Inlets[0]; var o = Outlets[0];
        o.CopyFrom(i);
        double dp = OutletPressureKPa - i.PressureKPa;
        double rho = i.LiquidDensity;
        double qM3s = i.MassFlowKgPerH / 3600.0 / rho;
        HeadM = dp * 1000.0 / (rho * 9.80665);
        HydraulicPowerKW = qM3s * dp;
        PowerKW = HydraulicPowerKW / Efficiency;
        o.PressureKPa = OutletPressureKPa;
        double n = i.TotalMolarFlow;
        if (n > 0) o.FlashPH(i.MolarEnthalpy + PowerKW * 3600.0 / n);
    }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("Head [m]", HeadM), new("Hydraulic power [kW]", HydraulicPowerKW), new("Shaft power [kW]", PowerKW)];
}

/// <summary>Heater: specify outlet temperature (K) or duty (kW), with optional pressure drop.</summary>
public class Heater : UnitOperation
{
    /// <summary>Create a heater/cooler with outlet temperature specification, K.</summary>
    public Heater(string name, MaterialStream inlet, MaterialStream outlet, double outletTemperatureK, double pressureDropKPa = 0) : base(name)
    {
        AddInlet(inlet); AddOutlet(outlet);
        OutletTemperatureK = outletTemperatureK;
        PressureDropKPa = pressureDropKPa;
    }

    /// <summary>Outlet temperature specification, K (used when <see cref="SpecifiedDutyKW"/> is null).</summary>
    public double OutletTemperatureK { get; set; }
    /// <summary>Optional duty specification, kW (overrides the temperature spec).</summary>
    public double? SpecifiedDutyKW { get; set; }
    /// <summary>Pressure drop, kPa.</summary>
    public double PressureDropKPa { get; set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        var i = Inlets[0]; var o = Outlets[0];
        o.CopyFrom(i);
        o.PressureKPa = i.PressureKPa - PressureDropKPa;
        double n = i.TotalMolarFlow;
        if (n <= 0) { DutyKW = 0; return; }
        if (SpecifiedDutyKW is double q)
        {
            o.FlashPH(i.MolarEnthalpy + q * 3600.0 / n);
            DutyKW = q;
        }
        else
        {
            o.TemperatureK = OutletTemperatureK;
            o.FlashPT();
            DutyKW = n * (o.MolarEnthalpy - i.MolarEnthalpy) / 3600.0;
        }
    }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("Duty [kW]", DutyKW), new("Outlet T [K]", Outlets[0].TemperatureK), new("Outlet VF", Outlets[0].VaporFraction)];
}

/// <summary>Cooler: identical to <see cref="Heater"/>; the reported duty is negative (heat removed).</summary>
public sealed class Cooler : Heater
{
    /// <summary>Create a cooler with an outlet temperature specification, K.</summary>
    public Cooler(string name, MaterialStream inlet, MaterialStream outlet, double outletTemperatureK, double pressureDropKPa = 0)
        : base(name, inlet, outlet, outletTemperatureK, pressureDropKPa) { }
}
