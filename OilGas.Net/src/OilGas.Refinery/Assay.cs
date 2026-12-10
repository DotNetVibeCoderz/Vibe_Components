using OilGas.Numerics;

namespace OilGas.Refinery;

/// <summary>Petroleum-fraction property correlations.</summary>
public static class PetroleumCorrelations
{
    /// <summary>Specific gravity (60/60 °F) from API gravity.</summary>
    public static double SpecificGravityFromApi(double api) => 141.5 / (api + 131.5);
    /// <summary>API gravity from specific gravity.</summary>
    public static double ApiFromSpecificGravity(double sg) => 141.5 / sg - 131.5;

    /// <summary>Watson (UOP) characterisation factor K = (Tb[°R])^(1/3)/SG.</summary>
    public static double WatsonK(double boilingPointC, double sg) => System.Math.Cbrt((boilingPointC + 273.15) * 1.8) / sg;

    /// <summary>Specific gravity from Watson K and boiling point.</summary>
    public static double SpecificGravityFromWatsonK(double watsonK, double boilingPointC) => System.Math.Cbrt((boilingPointC + 273.15) * 1.8) / watsonK;

    /// <summary>
    /// Riazi–Daubert (1987; API TDB 2B2.1) molecular weight:
    /// M = 42.965·exp(2.097e−4·Tb − 7.78712·SG + 2.08476e−3·Tb·SG)·Tb^1.26007·SG^4.98308 (Tb in K). Valid M ≈ 70–700.
    /// </summary>
    public static double RiaziDaubertMolarMass(double boilingPointC, double sg)
    {
        double t = boilingPointC + 273.15;
        return 42.965 * System.Math.Exp(2.097e-4 * t - 7.78712 * sg + 2.08476e-3 * t * sg) * System.Math.Pow(t, 1.26007) * System.Math.Pow(sg, 4.98308);
    }

    /// <summary>Barrels per day → tonnes per day for a given specific gravity (water 999.0 kg/m³ at 60 °F).</summary>
    public static double BpdToTpd(double bpd, double sg) => bpd * 0.158987 * sg * 0.999;
    /// <summary>Tonnes per day → barrels per day.</summary>
    public static double TpdToBpd(double tpd, double sg) => tpd / (0.158987 * sg * 0.999);
}

/// <summary>
/// ASTM D86 ↔ TBP conversion using the Riazi–Daubert (1987) power-law method adopted by the API Technical Data Book:
/// TBP = a·(D86)^b with temperatures in K, at 0, 10, 30, 50, 70, 90 and 95 vol% distilled.
/// </summary>
public static class DistillationConversion
{
    /// <summary>Volume-percent points at which the conversion is defined.</summary>
    public static IReadOnlyList<double> Points { get; } = [0, 10, 30, 50, 70, 90, 95];
    private static readonly double[] A = [0.9177, 0.5564, 0.7617, 0.9013, 0.8821, 0.9552, 0.8177];
    private static readonly double[] B = [1.0019, 1.0900, 1.0425, 1.0176, 1.0226, 1.0110, 1.0355];

    /// <summary>Convert seven D86 temperatures (°C at 0,10,30,50,70,90,95 %) to TBP temperatures (°C).</summary>
    public static double[] D86ToTbp(ReadOnlySpan<double> d86C)
    {
        Check(d86C);
        var r = new double[7];
        for (int i = 0; i < 7; i++) r[i] = A[i] * System.Math.Pow(d86C[i] + 273.15, B[i]) - 273.15;
        return r;
    }

    /// <summary>Inverse: TBP (°C) → D86 (°C).</summary>
    public static double[] TbpToD86(ReadOnlySpan<double> tbpC)
    {
        Check(tbpC);
        var r = new double[7];
        for (int i = 0; i < 7; i++) r[i] = System.Math.Pow((tbpC[i] + 273.15) / A[i], 1 / B[i]) - 273.15;
        return r;
    }

    private static void Check(ReadOnlySpan<double> t)
    {
        if (t.Length != 7) throw new ArgumentException("Seven temperatures are required (0, 10, 30, 50, 70, 90, 95 vol%).");
    }
}

/// <summary>A distillation cut by TBP cut points (°C). Use ±∞ for open ends.</summary>
public sealed record CutDefinition(string Name, double StartC, double EndC);

/// <summary>Properties of a crude cut (pseudo-component).</summary>
/// <param name="Name">Cut name.</param>
/// <param name="StartC">Initial TBP cut point, °C.</param>
/// <param name="EndC">Final TBP cut point, °C.</param>
/// <param name="VolumePercent">Yield, vol% of crude.</param>
/// <param name="MassPercent">Yield, wt% of crude.</param>
/// <param name="MidBoilingPointC">TBP temperature at the cut mid-volume, °C.</param>
/// <param name="SpecificGravity">Specific gravity 60/60 °F.</param>
/// <param name="Api">API gravity.</param>
/// <param name="WatsonK">Watson characterisation factor.</param>
/// <param name="MolarMass">Riazi–Daubert molar mass, kg/kmol.</param>
/// <param name="SulfurWtPct">Sulfur, wt%.</param>
/// <param name="ConradsonCarbonWtPct">Conradson carbon residue, wt%.</param>
public sealed record CutProperties(string Name, double StartC, double EndC, double VolumePercent, double MassPercent,
    double MidBoilingPointC, double SpecificGravity, double Api, double WatsonK, double MolarMass, double SulfurWtPct, double ConradsonCarbonWtPct);

/// <summary>
/// Crude oil assay built from a TBP curve (vol% distilled vs °C), API gravity, sulfur and Conradson carbon.
/// Cut specific gravities assume a constant Watson K across the crude (Nelson; Riazi, <i>Characterization and Properties of
/// Petroleum Fractions</i>, ASTM MNL50, Ch. 4) and are corrected so that cut masses close the crude mass balance exactly.
/// Sulfur is distributed ∝ Tb(K)³ and Conradson carbon ∝ (Tb − 350 °C)², both normalised to the whole-crude values.
/// </summary>
public sealed class CrudeAssay
{
    private const int Slices = 400;
    private readonly double[] _vol, _temp;
    private readonly double[] _sliceSg, _sliceS, _sliceCcr; // per-slice properties

    /// <summary>Create an assay.</summary>
    /// <param name="name">Crude name.</param>
    /// <param name="api">API gravity.</param>
    /// <param name="sulfurWtPct">Whole-crude sulfur, wt%.</param>
    /// <param name="tbpVolumePercent">Cumulative vol% distilled (must start at 0 and end at 100, ascending).</param>
    /// <param name="tbpTemperatureC">TBP temperatures, °C (ascending).</param>
    /// <param name="conradsonCarbonWtPct">Whole-crude Conradson carbon residue, wt%.</param>
    public CrudeAssay(string name, double api, double sulfurWtPct, double[] tbpVolumePercent, double[] tbpTemperatureC, double conradsonCarbonWtPct = 3.0)
    {
        if (tbpVolumePercent.Length != tbpTemperatureC.Length || tbpVolumePercent.Length < 3)
            throw new ArgumentException("TBP volume and temperature arrays must have equal length ≥ 3.");
        if (tbpVolumePercent[0] != 0 || tbpVolumePercent[^1] != 100)
            throw new ArgumentException("TBP curve must span 0–100 vol%.");
        for (int i = 1; i < tbpVolumePercent.Length; i++)
            if (tbpVolumePercent[i] <= tbpVolumePercent[i - 1] || tbpTemperatureC[i] <= tbpTemperatureC[i - 1])
                throw new ArgumentException("TBP curve must be strictly increasing.");
        Name = name; Api = api; SulfurWtPct = sulfurWtPct; ConradsonCarbonWtPct = conradsonCarbonWtPct;
        _vol = (double[])tbpVolumePercent.Clone();
        _temp = (double[])tbpTemperatureC.Clone();
        SpecificGravity = PetroleumCorrelations.SpecificGravityFromApi(api);
        double vabp = (TemperatureAtC(10) + TemperatureAtC(30) + TemperatureAtC(50) + TemperatureAtC(70) + TemperatureAtC(90)) / 5;
        WatsonK = PetroleumCorrelations.WatsonK(vabp, SpecificGravity);

        _sliceSg = new double[Slices]; _sliceS = new double[Slices]; _sliceCcr = new double[Slices];
        double sumSg = 0;
        for (int k = 0; k < Slices; k++)
        {
            double t = TemperatureAtC((k + 0.5) * 100.0 / Slices);
            _sliceSg[k] = PetroleumCorrelations.SpecificGravityFromWatsonK(WatsonK, t);
            sumSg += _sliceSg[k];
        }
        double corr = SpecificGravity / (sumSg / Slices);
        double mS = 0, mC = 0, mass = 0;
        for (int k = 0; k < Slices; k++)
        {
            _sliceSg[k] *= corr;
            double tK = TemperatureAtC((k + 0.5) * 100.0 / Slices) + 273.15;
            _sliceS[k] = System.Math.Pow(tK / 600.0, 3);
            double ex = System.Math.Max(0, tK - 623.15);
            _sliceCcr[k] = ex * ex;
            mass += _sliceSg[k]; mS += _sliceSg[k] * _sliceS[k]; mC += _sliceSg[k] * _sliceCcr[k];
        }
        double fS = mS > 0 ? sulfurWtPct * mass / mS : 0, fC = mC > 0 ? conradsonCarbonWtPct * mass / mC : 0;
        for (int k = 0; k < Slices; k++) { _sliceS[k] *= fS; _sliceCcr[k] *= fC; }
    }

    /// <summary>Crude name.</summary>
    public string Name { get; }
    /// <summary>API gravity.</summary>
    public double Api { get; }
    /// <summary>Specific gravity 60/60 °F.</summary>
    public double SpecificGravity { get; }
    /// <summary>Sulfur, wt%.</summary>
    public double SulfurWtPct { get; }
    /// <summary>Conradson carbon residue, wt%.</summary>
    public double ConradsonCarbonWtPct { get; }
    /// <summary>Whole-crude Watson K (from VABP and SG).</summary>
    public double WatsonK { get; }
    /// <summary>TBP vol% points.</summary>
    public ReadOnlySpan<double> TbpVolumePercent => _vol;
    /// <summary>TBP temperatures, °C.</summary>
    public ReadOnlySpan<double> TbpTemperatureC => _temp;

    /// <summary>TBP temperature at a cumulative vol% (linear interpolation), °C.</summary>
    public double TemperatureAtC(double volumePercent) => Interp.Linear(_vol, _temp, volumePercent);
    /// <summary>Cumulative vol% distilled at a TBP temperature (clamped to 0–100).</summary>
    public double VolumePercentAtC(double temperatureC) => Interp.Linear(_temp, _vol, temperatureC);
    /// <summary>Volume yield between two cut points, vol%.</summary>
    public double CutYieldVolumePercent(double startC, double endC) => VolumePercentAtC(endC) - VolumePercentAtC(startC);

    /// <summary>Full property set for one cut.</summary>
    public CutProperties Cut(string name, double startC, double endC)
    {
        double v0 = VolumePercentAtC(startC), v1 = VolumePercentAtC(endC);
        double vol = v1 - v0;
        double mid = TemperatureAtC(0.5 * (v0 + v1));
        if (vol <= 1e-9)
        {
            double sg0 = PetroleumCorrelations.SpecificGravityFromWatsonK(WatsonK, mid);
            return new CutProperties(name, startC, endC, 0, 0, mid, sg0, PetroleumCorrelations.ApiFromSpecificGravity(sg0), WatsonK,
                PetroleumCorrelations.RiaziDaubertMolarMass(mid, sg0), 0, 0);
        }
        // integrate slice properties over [v0, v1] by volume
        double mass = 0, sMass = 0, cMass = 0;
        double dv = 100.0 / Slices;
        for (int k = 0; k < Slices; k++)
        {
            double a = k * dv, b = a + dv;
            double ov = System.Math.Min(b, v1) - System.Math.Max(a, v0);
            if (ov <= 0) continue;
            double m = ov * _sliceSg[k];
            mass += m; sMass += m * _sliceS[k]; cMass += m * _sliceCcr[k];
        }
        double sg = mass / vol;
        double massPct = mass / SpecificGravity;
        return new CutProperties(name, startC, endC, vol, massPct, mid, sg, PetroleumCorrelations.ApiFromSpecificGravity(sg),
            PetroleumCorrelations.WatsonK(mid, sg), PetroleumCorrelations.RiaziDaubertMolarMass(mid, sg), sMass / mass, cMass / mass);
    }

    /// <summary>Properties for a set of cuts.</summary>
    public IReadOnlyList<CutProperties> Cuts(IEnumerable<CutDefinition> cuts)
    {
        var list = new List<CutProperties>();
        foreach (var c in cuts) list.Add(Cut(c.Name, c.StartC, c.EndC));
        return list;
    }

    /// <summary>Standard refinery cut set: LPG, light naphtha, heavy naphtha, kerosene, diesel, AGO, VGO, vacuum residue.</summary>
    public static IReadOnlyList<CutDefinition> StandardCuts { get; } =
    [
        new("LPG", double.NegativeInfinity, 30), new("LightNaphtha", 30, 90), new("HeavyNaphtha", 90, 180),
        new("Kerosene", 180, 240), new("Diesel", 240, 340), new("AGO", 340, 370),
        new("VGO", 370, 550), new("VacuumResidue", 550, double.PositiveInfinity),
    ];

    /// <inheritdoc />
    public override string ToString() => $"{Name} ({Api:F1} °API, {SulfurWtPct:F2} wt% S)";
}

/// <summary>Representative (illustrative, not certified) crude assays for demos and tests.</summary>
public static class SampleAssays
{
    /// <summary>Arabian-Light-type medium sour crude (≈33 °API, 1.8 wt% S).</summary>
    public static CrudeAssay ArabLight() => new("Arab Light (representative)", 33.4, 1.8,
        [0, 2, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100],
        [-40, 30, 95, 155, 215, 275, 340, 405, 475, 560, 680, 850], 3.5);

    /// <summary>Minas-type (Indonesia) light sweet waxy crude (≈35 °API, 0.08 wt% S).</summary>
    public static CrudeAssay Minas() => new("Minas (representative)", 35.2, 0.08,
        [0, 1, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100],
        [-20, 30, 120, 190, 250, 310, 365, 420, 480, 550, 650, 820], 2.8);

    /// <summary>Brent-type light sweet crude (≈38 °API, 0.37 wt% S).</summary>
    public static CrudeAssay Brent() => new("Brent (representative)", 38.3, 0.37,
        [0, 3, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100],
        [-40, 30, 85, 140, 195, 255, 315, 375, 440, 520, 630, 800], 2.0);

    /// <summary>Maya-type heavy sour crude (≈22 °API, 3.4 wt% S).</summary>
    public static CrudeAssay Maya() => new("Maya (representative)", 21.8, 3.4,
        [0, 1, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100],
        [-30, 30, 130, 215, 290, 360, 430, 500, 580, 670, 780, 950], 11.5);
}
