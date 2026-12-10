namespace OilGas.Process;

/// <summary>Shell-and-tube / double-pipe heat-exchanger design relations (Kern; Incropera &amp; DeWitt; TEMA).</summary>
public static class HeatExchangerDesign
{
    /// <summary>Log-mean temperature difference. Counter-current by default.</summary>
    public static double Lmtd(double hotInK, double hotOutK, double coldInK, double coldOutK, bool counterCurrent = true)
    {
        double d1 = counterCurrent ? hotInK - coldOutK : hotInK - coldInK;
        double d2 = counterCurrent ? hotOutK - coldInK : hotOutK - coldOutK;
        if (d1 <= 0 || d2 <= 0) return double.NaN; // temperature cross
        if (System.Math.Abs(d1 - d2) < 1e-9) return d1;
        return (d1 - d2) / System.Math.Log(d1 / d2);
    }

    /// <summary>LMTD correction factor F for one shell pass and an even number of tube passes (Bowman, Mueller &amp; Nagle, 1940).</summary>
    public static double FCorrection12(double hotInK, double hotOutK, double coldInK, double coldOutK)
    {
        double r = (hotInK - hotOutK) / (coldOutK - coldInK);
        double p = (coldOutK - coldInK) / (hotInK - coldInK);
        double s = System.Math.Sqrt(r * r + 1);
        if (System.Math.Abs(r - 1) < 1e-6)
        {
            double num1 = s * p / (1 - p);
            double den1 = System.Math.Log((2 - p * (2 - s)) / (2 - p * (2 + s)));
            return num1 / den1;
        }
        double num = s * System.Math.Log((1 - p) / (1 - r * p));
        double arg = (2 - p * (r + 1 - s)) / (2 - p * (r + 1 + s));
        if (arg <= 0) return double.NaN; // infeasible (temperature cross)
        double den = (r - 1) * System.Math.Log(arg);
        return num / den;
    }

    /// <summary>Counter-flow effectiveness ε(NTU, Cr).</summary>
    public static double EffectivenessCounterflow(double ntu, double cr)
    {
        if (cr < 1e-9) return 1 - System.Math.Exp(-ntu);
        if (System.Math.Abs(cr - 1) < 1e-9) return ntu / (1 + ntu);
        double e = System.Math.Exp(-ntu * (1 - cr));
        return (1 - e) / (1 - cr * e);
    }

    /// <summary>Parallel-flow effectiveness.</summary>
    public static double EffectivenessParallel(double ntu, double cr) => (1 - System.Math.Exp(-ntu * (1 + cr))) / (1 + cr);

    /// <summary>Effectiveness of a 1-shell-pass, 2/4/…-tube-pass exchanger.</summary>
    public static double EffectivenessShell12(double ntu, double cr)
    {
        double s = System.Math.Sqrt(1 + cr * cr);
        double e = System.Math.Exp(-ntu * s);
        return 2 / (1 + cr + s * (1 + e) / (1 - e));
    }

    /// <summary>NTU for a counter-flow exchanger from effectiveness (inverse relation).</summary>
    public static double NtuCounterflow(double effectiveness, double cr)
    {
        if (System.Math.Abs(cr - 1) < 1e-9) return effectiveness / (1 - effectiveness);
        return System.Math.Log((effectiveness - 1) / (cr * effectiveness - 1)) / (cr - 1);
    }

    /// <summary>Required area A = Q/(U·F·LMTD), m². Duty in kW, U in W/(m²·K).</summary>
    public static double Area(double dutyKW, double uWPerM2K, double lmtdK, double f = 1.0) =>
        System.Math.Abs(dutyKW) * 1000.0 / (uWPerM2K * f * lmtdK);
}

/// <summary>Exchanger flow arrangement.</summary>
public enum ExchangerType
{
    /// <summary>Pure counter-current (double pipe).</summary>
    CounterCurrent,
    /// <summary>Co-current.</summary>
    CoCurrent,
    /// <summary>TEMA E shell, 1 shell pass / 2 tube passes.</summary>
    Shell1Tube2,
}

/// <summary>How the heat exchanger is specified.</summary>
public enum ExchangerSpec
{
    /// <summary>Cold outlet temperature specified (rating gives area from U).</summary>
    ColdOutletTemperature,
    /// <summary>Hot outlet temperature specified.</summary>
    HotOutletTemperature,
    /// <summary>Overall conductance UA specified (ε-NTU simulation).</summary>
    UA,
}

/// <summary>
/// Two-stream heat exchanger. Specify an outlet temperature (then the area is sized from U, LMTD and F)
/// or UA (then outlets follow from the ε-NTU method with effective heat-capacity rates).
/// </summary>
public sealed class HeatExchanger : UnitOperation
{
    /// <summary>Create an exchanger: hot in/out, cold in/out.</summary>
    public HeatExchanger(string name, MaterialStream hotIn, MaterialStream hotOut, MaterialStream coldIn, MaterialStream coldOut,
        ExchangerSpec spec, double specValue, double uWPerM2K = 500, ExchangerType type = ExchangerType.Shell1Tube2) : base(name)
    {
        AddInlet(hotIn); AddInlet(coldIn);
        AddOutlet(hotOut); AddOutlet(coldOut);
        Spec = spec; SpecValue = specValue; OverallUWPerM2K = uWPerM2K; Type = type;
    }

    /// <summary>Specification type.</summary>
    public ExchangerSpec Spec { get; set; }
    /// <summary>Specification value (K for temperatures, W/K for UA).</summary>
    public double SpecValue { get; set; }
    /// <summary>Overall heat-transfer coefficient used for sizing, W/(m²·K).</summary>
    public double OverallUWPerM2K { get; set; }
    /// <summary>Flow arrangement.</summary>
    public ExchangerType Type { get; set; }
    /// <summary>Hot-side pressure drop, kPa.</summary>
    public double HotPressureDropKPa { get; set; }
    /// <summary>Cold-side pressure drop, kPa.</summary>
    public double ColdPressureDropKPa { get; set; }
    /// <summary>Heat transferred, kW (positive).</summary>
    public double HeatDutyKW { get; private set; }
    /// <summary>Log-mean temperature difference, K.</summary>
    public double LmtdK { get; private set; }
    /// <summary>LMTD correction factor.</summary>
    public double FFactor { get; private set; }
    /// <summary>Required (or implied) heat-transfer area, m².</summary>
    public double AreaM2 { get; private set; }
    /// <summary>Thermal effectiveness ε.</summary>
    public double Effectiveness { get; private set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        MaterialStream hi = Inlets[0], ci = Inlets[1], ho = Outlets[0], co = Outlets[1];
        ho.CopyFrom(hi); co.CopyFrom(ci);
        ho.PressureKPa = hi.PressureKPa - HotPressureDropKPa;
        co.PressureKPa = ci.PressureKPa - ColdPressureDropKPa;
        double nh = hi.TotalMolarFlow, nc = ci.TotalMolarFlow;
        double q; // kW
        switch (Spec)
        {
            case ExchangerSpec.ColdOutletTemperature:
                co.TemperatureK = SpecValue; co.FlashPT();
                q = nc * (co.MolarEnthalpy - ci.MolarEnthalpy) / 3600.0;
                ho.FlashPH(hi.MolarEnthalpy - q * 3600.0 / nh);
                break;
            case ExchangerSpec.HotOutletTemperature:
                ho.TemperatureK = SpecValue; ho.FlashPT();
                q = nh * (hi.MolarEnthalpy - ho.MolarEnthalpy) / 3600.0;
                co.FlashPH(ci.MolarEnthalpy + q * 3600.0 / nc);
                break;
            default:
                {
                    // Effective heat-capacity rates over the full temperature span (captures latent heat approximately).
                    double th = hi.TemperatureK, tc = ci.TemperatureK, dT = th - tc;
                    var hAtTc = hi.Clone(); hAtTc.PressureKPa = ho.PressureKPa; hAtTc.TemperatureK = tc; hAtTc.FlashPT();
                    var cAtTh = ci.Clone(); cAtTh.PressureKPa = co.PressureKPa; cAtTh.TemperatureK = th; cAtTh.FlashPT();
                    double ch = nh * (hi.MolarEnthalpy - hAtTc.MolarEnthalpy) / 3600.0 / dT; // kW/K
                    double cc = nc * (cAtTh.MolarEnthalpy - ci.MolarEnthalpy) / 3600.0 / dT;
                    double cmin = System.Math.Min(ch, cc), cmax = System.Math.Max(ch, cc);
                    double ntu = SpecValue / 1000.0 / cmin, cr = cmin / cmax;
                    double eps = Type switch
                    {
                        ExchangerType.CounterCurrent => HeatExchangerDesign.EffectivenessCounterflow(ntu, cr),
                        ExchangerType.CoCurrent => HeatExchangerDesign.EffectivenessParallel(ntu, cr),
                        _ => HeatExchangerDesign.EffectivenessShell12(ntu, cr),
                    };
                    q = eps * cmin * dT;
                    ho.FlashPH(hi.MolarEnthalpy - q * 3600.0 / nh);
                    co.FlashPH(ci.MolarEnthalpy + q * 3600.0 / nc);
                    break;
                }
        }
        HeatDutyKW = q;
        DutyKW = 0; // internal exchange
        bool counter = Type != ExchangerType.CoCurrent;
        LmtdK = HeatExchangerDesign.Lmtd(hi.TemperatureK, ho.TemperatureK, ci.TemperatureK, co.TemperatureK, counter);
        FFactor = Type == ExchangerType.Shell1Tube2 ? HeatExchangerDesign.FCorrection12(hi.TemperatureK, ho.TemperatureK, ci.TemperatureK, co.TemperatureK) : 1.0;
        if (Spec == ExchangerSpec.UA)
            AreaM2 = SpecValue / OverallUWPerM2K;
        else
            AreaM2 = HeatExchangerDesign.Area(q, OverallUWPerM2K, LmtdK, FFactor);
        double qmax = System.Math.Max(nh * (hi.MolarEnthalpy - SimpleThermo.Enthalpy(hi.Components, hi.MoleFractions(), ci.TemperatureK, ho.PressureKPa)),
                                      0) / 3600.0;
        double qmaxC = nc * (SimpleThermo.Enthalpy(ci.Components, ci.MoleFractions(), hi.TemperatureK, co.PressureKPa) - ci.MolarEnthalpy) / 3600.0;
        double qm = System.Math.Min(qmax, qmaxC);
        Effectiveness = qm > 0 ? q / qm : 0;
    }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("Duty [kW]", HeatDutyKW), new("LMTD [K]", LmtdK), new("F", FFactor), new("Area [m2]", AreaM2), new("Effectiveness", Effectiveness)];
}
