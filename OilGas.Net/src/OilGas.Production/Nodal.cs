using OilGas.Numerics;
using OilGas.Thermo;

namespace OilGas.Production;

/// <summary>Intersection of inflow (IPR) and outflow (VLP) curves.</summary>
/// <param name="Rate">Operating rate (STB/d of liquid, or Mscf/d for gas IPRs).</param>
/// <param name="FlowingPressurePsia">Operating bottomhole flowing pressure, psia.</param>
/// <param name="Found">False if the curves do not intersect (well does not flow naturally).</param>
public readonly record struct OperatingPoint(double Rate, double FlowingPressurePsia, bool Found);

/// <summary>Sampled nodal-analysis curves.</summary>
/// <param name="Rates">Rates.</param>
/// <param name="InflowPwfPsia">IPR flowing pressures at each rate.</param>
/// <param name="OutflowPwfPsia">VLP (tubing intake) pressures at each rate.</param>
public sealed record NodalCurves(double[] Rates, double[] InflowPwfPsia, double[] OutflowPwfPsia);

/// <summary>One case of a nodal sensitivity study.</summary>
/// <param name="Parameter">Sensitivity parameter name.</param>
/// <param name="Value">Parameter value.</param>
/// <param name="Point">Resulting operating point.</param>
public sealed record SensitivityCase(string Parameter, double Value, OperatingPoint Point);

/// <summary>Generic nodal analysis at the bottomhole node.</summary>
public static class NodalAnalysis
{
    /// <summary>
    /// Finds the stable operating point: the highest-rate intersection where the IPR crosses the VLP from above
    /// (IPR pwf − VLP pwf goes from positive to negative), refined with Brent's method.
    /// </summary>
    /// <param name="inflow">Inflow model.</param>
    /// <param name="outflowPwf">Outflow curve: required bottomhole pressure (psia) as a function of rate.</param>
    /// <param name="scanPoints">Number of scan points between ~0 and AOF.</param>
    public static OperatingPoint Solve(IInflowModel inflow, Func<double, double> outflowPwf, int scanPoints = 30)
    {
        double aof = inflow.AbsoluteOpenFlow;
        double D(double q) => inflow.FlowingPressure(q) - outflowPwf(q);
        double qPrev = aof * 0.005, dPrev = D(qPrev);
        double lo = double.NaN, hi = double.NaN;
        for (int i = 1; i <= scanPoints; i++)
        {
            double q = aof * (0.005 + 0.99 * i / scanPoints);
            double d = D(q);
            if (dPrev > 0 && d <= 0) { lo = qPrev; hi = q; }
            qPrev = q; dPrev = d;
        }
        if (double.IsNaN(lo)) return new OperatingPoint(0, inflow.ReservoirPressurePsia, false);
        double qs = Roots.Brent(D, lo, hi, tol: 1e-6 * aof);
        return new OperatingPoint(qs, inflow.FlowingPressure(qs), true);
    }
}

/// <summary>
/// A producing oil well system (reservoir IPR + tubing VLP) for nodal analysis and sensitivities.
/// IPR rates are interpreted as total liquid rate in STB/d.
/// </summary>
public sealed class WellSystem
{
    /// <summary>Creates a well system.</summary>
    /// <param name="inflow">Reservoir inflow model (liquid STB/d).</param>
    /// <param name="fluid">Black-oil fluid.</param>
    /// <param name="tubing">Tubing string.</param>
    /// <param name="correlation">Multiphase correlation.</param>
    /// <param name="wellheadPressurePsia">Flowing wellhead pressure, psia.</param>
    /// <param name="wellheadTemperatureF">Flowing wellhead temperature, °F.</param>
    /// <param name="bottomholeTemperatureF">Bottomhole temperature, °F.</param>
    /// <param name="waterCut">Water cut, fraction.</param>
    /// <param name="producingGorScfStb">Producing GOR (defaults to the fluid's solution GOR).</param>
    public WellSystem(IInflowModel inflow, BlackOilFluid fluid, TubingString tubing, IMultiphaseCorrelation correlation,
        double wellheadPressurePsia, double wellheadTemperatureF, double bottomholeTemperatureF, double waterCut = 0, double? producingGorScfStb = null)
    {
        Inflow = inflow; Fluid = fluid; Tubing = tubing; Correlation = correlation;
        WellheadPressurePsia = wellheadPressurePsia; WellheadTemperatureF = wellheadTemperatureF;
        BottomholeTemperatureF = bottomholeTemperatureF;
        WaterCut = OilGas.Core.Guard.Fraction(waterCut);
        ProducingGorScfStb = producingGorScfStb ?? fluid.SolutionGorScfStb;
    }

    /// <summary>Inflow model.</summary>
    public IInflowModel Inflow { get; }
    /// <summary>Fluid model.</summary>
    public BlackOilFluid Fluid { get; }
    /// <summary>Tubing.</summary>
    public TubingString Tubing { get; }
    /// <summary>Multiphase correlation.</summary>
    public IMultiphaseCorrelation Correlation { get; }
    /// <summary>Wellhead pressure, psia.</summary>
    public double WellheadPressurePsia { get; }
    /// <summary>Wellhead temperature, °F.</summary>
    public double WellheadTemperatureF { get; }
    /// <summary>Bottomhole temperature, °F.</summary>
    public double BottomholeTemperatureF { get; }
    /// <summary>Water cut fraction.</summary>
    public double WaterCut { get; }
    /// <summary>Producing gas-oil ratio, scf/STB.</summary>
    public double ProducingGorScfStb { get; }
    /// <summary>Number of traverse segments (default 40).</summary>
    public int Segments { get; init; } = 40;

    /// <summary>Surface rates for a liquid rate.</summary>
    public FlowRates RatesFor(double liquidRateStbD) => FlowRates.FromLiquid(liquidRateStbD, WaterCut, ProducingGorScfStb);

    /// <summary>Pressure traverse calculator for this well.</summary>
    public PressureTraverse Traverse => new(Fluid, Tubing, Correlation, Segments);

    /// <summary>VLP: required flowing bottomhole pressure for a liquid rate, psia.</summary>
    public double OutflowPwf(double liquidRateStbD) =>
        Traverse.BottomholePressure(RatesFor(Math.Max(liquidRateStbD, 1e-3)), WellheadPressurePsia, WellheadTemperatureF, BottomholeTemperatureF);

    /// <summary>Samples IPR and VLP curves on a common rate grid up to the AOF.</summary>
    public NodalCurves Curves(int points = 25)
    {
        var q = new double[points]; var ipr = new double[points]; var vlp = new double[points];
        var trav = Traverse;
        for (int i = 0; i < points; i++)
        {
            q[i] = Inflow.AbsoluteOpenFlow * (0.01 + 0.98 * i / (points - 1));
            ipr[i] = Inflow.FlowingPressure(q[i]);
            vlp[i] = trav.BottomholePressure(RatesFor(q[i]), WellheadPressurePsia, WellheadTemperatureF, BottomholeTemperatureF);
        }
        return new NodalCurves(q, ipr, vlp);
    }

    /// <summary>Operating point (IPR ∩ VLP).</summary>
    public OperatingPoint Solve()
    {
        var trav = Traverse;
        return NodalAnalysis.Solve(Inflow, q => trav.BottomholePressure(RatesFor(q), WellheadPressurePsia, WellheadTemperatureF, BottomholeTemperatureF));
    }

    /// <summary>Returns a copy with selected parameters changed.</summary>
    public WellSystem With(IInflowModel? inflow = null, TubingString? tubing = null, double? wellheadPressurePsia = null,
        double? waterCut = null, double? producingGorScfStb = null, IMultiphaseCorrelation? correlation = null) =>
        new(inflow ?? Inflow, Fluid, tubing ?? Tubing, correlation ?? Correlation, wellheadPressurePsia ?? WellheadPressurePsia,
            WellheadTemperatureF, BottomholeTemperatureF, waterCut ?? WaterCut, producingGorScfStb ?? ProducingGorScfStb)
        { Segments = Segments };

    /// <summary>Operating points for alternative tubing inner diameters (in).</summary>
    public IReadOnlyList<SensitivityCase> TubingSizeSensitivity(params double[] innerDiametersIn)
    {
        var res = new SensitivityCase[innerDiametersIn.Length];
        for (int i = 0; i < res.Length; i++)
            res[i] = new SensitivityCase("TubingID_in", innerDiametersIn[i], With(tubing: Tubing with { InnerDiameterIn = innerDiametersIn[i] }).Solve());
        return res;
    }

    /// <summary>Operating points for alternative wellhead pressures (psia).</summary>
    public IReadOnlyList<SensitivityCase> WellheadPressureSensitivity(params double[] pressuresPsia)
    {
        var res = new SensitivityCase[pressuresPsia.Length];
        for (int i = 0; i < res.Length; i++)
            res[i] = new SensitivityCase("WellheadPressure_psia", pressuresPsia[i], With(wellheadPressurePsia: pressuresPsia[i]).Solve());
        return res;
    }

    /// <summary>Operating points for alternative water cuts.</summary>
    public IReadOnlyList<SensitivityCase> WaterCutSensitivity(params double[] waterCuts)
    {
        var res = new SensitivityCase[waterCuts.Length];
        for (int i = 0; i < res.Length; i++)
            res[i] = new SensitivityCase("WaterCut", waterCuts[i], With(waterCut: waterCuts[i]).Solve());
        return res;
    }
}
