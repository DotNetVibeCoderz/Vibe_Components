namespace OilGas.Process;

/// <summary>Compression thermodynamic path.</summary>
public enum CompressionModel
{
    /// <summary>Isentropic (adiabatic) head with isentropic efficiency.</summary>
    Isentropic,
    /// <summary>Polytropic head with polytropic efficiency: (n−1)/n = (k−1)/(k·ηp).</summary>
    Polytropic,
}

/// <summary>Single-stage compression result.</summary>
/// <param name="CompressionRatio">P2/P1.</param>
/// <param name="HeadKJPerKg">Isentropic or polytropic head, kJ/kg.</param>
/// <param name="PowerKW">Gas power (head·ṁ/η), kW.</param>
/// <param name="DischargeTemperatureK">Discharge temperature, K.</param>
/// <param name="PolytropicExponent">Polytropic exponent n (equals k for the isentropic path).</param>
public sealed record CompressionResult(double CompressionRatio, double HeadKJPerKg, double PowerKW, double DischargeTemperatureK, double PolytropicExponent);

/// <summary>Multistage compression with intercooling.</summary>
/// <param name="Stages">Per-stage results.</param>
/// <param name="TotalPowerKW">Sum of stage powers, kW.</param>
/// <param name="IntercoolerDutiesKW">Heat removed in each intercooler (positive), kW.</param>
/// <param name="StageRatio">Equal per-stage compression ratio.</param>
public sealed record MultistageResult(IReadOnlyList<CompressionResult> Stages, double TotalPowerKW, IReadOnlyList<double> IntercoolerDutiesKW, double StageRatio);

/// <summary>
/// Gas compression calculations (GPSA Engineering Data Book, Sec. 13; Campbell, <i>Gas Conditioning and Processing</i>).
/// Head: H = Z·R·T₁/M · [n/(n−1)]·[(P₂/P₁)^((n−1)/n) − 1].
/// </summary>
public static class CompressorCalc
{
    /// <summary>Single-stage compression.</summary>
    /// <param name="massFlowKgPerS">Mass flow, kg/s.</param>
    /// <param name="molarMass">Gas molar mass, kg/kmol.</param>
    /// <param name="suctionTemperatureK">Suction temperature, K.</param>
    /// <param name="suctionPressureKPa">Suction pressure, kPa abs.</param>
    /// <param name="dischargePressureKPa">Discharge pressure, kPa abs.</param>
    /// <param name="k">Ratio of specific heats Cp/Cv.</param>
    /// <param name="z">Average compressibility factor.</param>
    /// <param name="efficiency">Isentropic or polytropic efficiency (0–1).</param>
    /// <param name="model">Thermodynamic path.</param>
    public static CompressionResult Compress(double massFlowKgPerS, double molarMass, double suctionTemperatureK,
        double suctionPressureKPa, double dischargePressureKPa, double k, double z = 1.0, double efficiency = 0.75,
        CompressionModel model = CompressionModel.Isentropic)
    {
        double r = dischargePressureKPa / suctionPressureKPa;
        double rt = z * SimpleThermo.R * suctionTemperatureK / molarMass; // kJ/kg
        double head, t2, n;
        if (model == CompressionModel.Isentropic)
        {
            double e = (k - 1) / k;
            double tau = System.Math.Pow(r, e) - 1;
            head = rt / e * tau;
            t2 = suctionTemperatureK * (1 + tau / efficiency);
            n = k;
        }
        else
        {
            double e = (k - 1) / (k * efficiency); // (n-1)/n
            n = 1 / (1 - e);
            head = rt / e * (System.Math.Pow(r, e) - 1);
            t2 = suctionTemperatureK * System.Math.Pow(r, e);
        }
        return new CompressionResult(r, head, massFlowKgPerS * head / efficiency, t2, n);
    }

    /// <summary>Multistage compression with equal ratios and intercooling to a fixed temperature.</summary>
    /// <param name="stages">Number of stages (≥ 1).</param>
    /// <param name="intercoolerOutletK">Gas temperature after each intercooler, K.</param>
    /// <param name="cpKJPerKgK">Gas heat capacity used for intercooler duties, kJ/(kg·K).</param>
    /// <param name="intercoolerPressureDropKPa">Pressure drop across each intercooler, kPa.</param>
    public static MultistageResult Multistage(double massFlowKgPerS, double molarMass, double suctionTemperatureK,
        double suctionPressureKPa, double dischargePressureKPa, double k, int stages, double intercoolerOutletK,
        double cpKJPerKgK, double z = 1.0, double efficiency = 0.75, CompressionModel model = CompressionModel.Isentropic,
        double intercoolerPressureDropKPa = 0)
    {
        if (stages < 1) throw new ArgumentOutOfRangeException(nameof(stages));
        // Compensate intercooler pressure drops so that the final discharge pressure is met.
        double ratio = System.Math.Pow(dischargePressureKPa / suctionPressureKPa, 1.0 / stages);
        for (int iter = 0; iter < 50; iter++)
        {
            double p = suctionPressureKPa;
            for (int s = 0; s < stages; s++) { p *= ratio; if (s < stages - 1) p -= intercoolerPressureDropKPa; }
            double corr = System.Math.Pow(dischargePressureKPa / p, 1.0 / stages);
            ratio *= corr;
            if (System.Math.Abs(corr - 1) < 1e-12) break;
        }
        var list = new List<CompressionResult>(stages);
        var duties = new List<double>(stages - 1);
        double pin = suctionPressureKPa, tin = suctionTemperatureK, total = 0;
        for (int s = 0; s < stages; s++)
        {
            var r = Compress(massFlowKgPerS, molarMass, tin, pin, pin * ratio, k, z, efficiency, model);
            list.Add(r); total += r.PowerKW;
            pin = pin * ratio;
            if (s < stages - 1)
            {
                duties.Add(massFlowKgPerS * cpKJPerKgK * (r.DischargeTemperatureK - intercoolerOutletK));
                tin = intercoolerOutletK;
                pin -= intercoolerPressureDropKPa;
            }
        }
        return new MultistageResult(list, total, duties, ratio);
    }
}

/// <summary>Centrifugal/reciprocating compressor unit (isentropic or polytropic). k is taken from the inlet ideal-gas Cp and Z from Papay unless overridden.</summary>
public sealed class Compressor : UnitOperation
{
    /// <summary>Create a compressor.</summary>
    public Compressor(string name, MaterialStream inlet, MaterialStream outlet, double outletPressureKPa,
        double efficiency = 0.75, CompressionModel model = CompressionModel.Isentropic) : base(name)
    {
        AddInlet(inlet); AddOutlet(outlet);
        OutletPressureKPa = outletPressureKPa; Efficiency = efficiency; Model = model;
    }

    /// <summary>Discharge pressure, kPa.</summary>
    public double OutletPressureKPa { get; set; }
    /// <summary>Isentropic or polytropic efficiency.</summary>
    public double Efficiency { get; set; }
    /// <summary>Thermodynamic path.</summary>
    public CompressionModel Model { get; set; }
    /// <summary>Optional override of Cp/Cv.</summary>
    public double? HeatCapacityRatio { get; set; }
    /// <summary>Optional override of the compressibility factor.</summary>
    public double? Compressibility { get; set; }
    /// <summary>Last calculation result.</summary>
    public CompressionResult? Result { get; private set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        var i = Inlets[0]; var o = Outlets[0];
        o.CopyFrom(i);
        o.PressureKPa = OutletPressureKPa;
        if (i.TotalMolarFlow <= 0) { PowerKW = 0; return; }
        var z = i.MoleFractions();
        double k = HeatCapacityRatio ?? SimpleThermo.HeatCapacityRatio(i.Components, z, i.TemperatureK);
        double zz = Compressibility ?? SimpleThermo.CompressibilityFactor(i.Components, z, i.TemperatureK, i.PressureKPa);
        Result = CompressorCalc.Compress(i.MassFlowKgPerH / 3600.0, i.MolarMass, i.TemperatureK, i.PressureKPa,
            OutletPressureKPa, k, zz, Efficiency, Model);
        PowerKW = Result.PowerKW;
        o.TemperatureK = Result.DischargeTemperatureK;
        o.FlashPH(i.MolarEnthalpy + PowerKW * 3600.0 / i.TotalMolarFlow);
    }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("Ratio", Result?.CompressionRatio ?? 0), new("Head [kJ/kg]", Result?.HeadKJPerKg ?? 0),
         new("Power [kW]", PowerKW), new("Discharge T [K]", Outlets[0].TemperatureK)];
}

/// <summary>Turbo-expander: isentropic expansion with isentropic efficiency; recovered power is reported as negative <see cref="UnitOperation.PowerKW"/>.</summary>
public sealed class Expander : UnitOperation
{
    /// <summary>Create an expander.</summary>
    public Expander(string name, MaterialStream inlet, MaterialStream outlet, double outletPressureKPa, double efficiency = 0.80) : base(name)
    {
        AddInlet(inlet); AddOutlet(outlet);
        OutletPressureKPa = outletPressureKPa; Efficiency = efficiency;
    }

    /// <summary>Outlet pressure, kPa.</summary>
    public double OutletPressureKPa { get; set; }
    /// <summary>Isentropic efficiency.</summary>
    public double Efficiency { get; set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        var i = Inlets[0]; var o = Outlets[0];
        o.CopyFrom(i);
        o.PressureKPa = OutletPressureKPa;
        double n = i.TotalMolarFlow;
        if (n <= 0) { PowerKW = 0; return; }
        var z = i.MoleFractions();
        double k = SimpleThermo.HeatCapacityRatio(i.Components, z, i.TemperatureK);
        double zz = SimpleThermo.CompressibilityFactor(i.Components, z, i.TemperatureK, i.PressureKPa);
        double r = OutletPressureKPa / i.PressureKPa;
        double e = (k - 1) / k;
        double dhIs = zz * SimpleThermo.R * i.TemperatureK / e * (1 - System.Math.Pow(r, e)); // kJ/kmol recovered (isentropic)
        double w = Efficiency * dhIs;
        PowerKW = -n * w / 3600.0;
        o.TemperatureK = i.TemperatureK * (1 - Efficiency * (1 - System.Math.Pow(r, e)));
        o.FlashPH(i.MolarEnthalpy - w);
    }
}
