namespace OilGas.Process;

/// <summary>Ready-made flowsheets for demos and the Gallery.</summary>
public static class SampleFlowsheets
{
    /// <summary>
    /// Typical associated/wet-gas feed (mole fractions on <see cref="ComponentLibrary.NaturalGasSlate"/>):
    /// N2, CO2, H2S, C1, C2, C3, iC4, nC4, iC5, nC5, nC6, nC7, nC8, nC10, H2O.
    /// </summary>
    public static double[] WetGasComposition() =>
        [0.005, 0.020, 0.000, 0.700, 0.080, 0.055, 0.015, 0.020, 0.010, 0.010, 0.015, 0.020, 0.015, 0.015, 0.010];

    /// <summary>
    /// Gas-processing train with recycle:
    /// FEED + RECYCLE → MIX-100 → V-100 (3-phase inlet separator) → K-100 compressor → E-100 after-cooler →
    /// V-101 HP separator → SALES GAS; HP condensate → VLV-100 letdown → RECYCLE back to MIX-100.
    /// Stream names: FEED, MIXED, INLET GAS, CONDENSATE, WATER, COMP OUT, COOLED, SALES GAS, HP LIQ, RECYCLE.
    /// </summary>
    /// <param name="feedKmolPerH">Feed molar flow, kmol/h.</param>
    /// <param name="inletPressureKPa">Inlet separator pressure, kPa abs.</param>
    /// <param name="inletTemperatureK">Feed temperature, K.</param>
    /// <param name="dischargePressureKPa">Compressor discharge pressure, kPa abs.</param>
    /// <param name="coolerOutletK">After-cooler outlet temperature, K.</param>
    /// <param name="compressorEfficiency">Isentropic efficiency.</param>
    public static Flowsheet GasProcessing(double feedKmolPerH = 1000, double inletPressureKPa = 3000, double inletTemperatureK = 313.15,
        double dischargePressureKPa = 7000, double coolerOutletK = 308.15, double compressorEfficiency = 0.75)
    {
        var comps = ComponentLibrary.NaturalGasSlate();
        var feed = new MaterialStream("FEED", comps).SetComposition(WetGasComposition(), feedKmolPerH, inletTemperatureK, inletPressureKPa);
        var recycle = new MaterialStream("RECYCLE", comps) { TemperatureK = inletTemperatureK, PressureKPa = inletPressureKPa };
        var mixed = new MaterialStream("MIXED", comps);
        var gas = new MaterialStream("INLET GAS", comps);
        var cond = new MaterialStream("CONDENSATE", comps);
        var water = new MaterialStream("WATER", comps);
        var compOut = new MaterialStream("COMP OUT", comps);
        var cooled = new MaterialStream("COOLED", comps);
        var sales = new MaterialStream("SALES GAS", comps);
        var hpLiq = new MaterialStream("HP LIQ", comps);

        var fs = new Flowsheet("Gas processing");
        fs.Add(new Mixer("MIX-100", [feed, recycle], mixed));
        fs.Add(new ThreePhaseSeparator("V-100", mixed, gas, cond, water));
        fs.Add(new Compressor("K-100", gas, compOut, dischargePressureKPa, compressorEfficiency));
        fs.Add(new Cooler("E-100", compOut, cooled, coolerOutletK, 50));
        fs.Add(new Separator("V-101", cooled, sales, hpLiq));
        fs.Add(new Valve("VLV-100", hpLiq, recycle, inletPressureKPa));
        return fs;
    }
}
