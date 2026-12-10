using OilGas.Thermo;

namespace OilGas.Production;

/// <summary>Production tubing (or flowline) geometry.</summary>
/// <param name="LengthFt">Measured length, ft.</param>
/// <param name="InnerDiameterIn">Inner diameter, in (e.g. 2.441 for 2-7/8" tubing).</param>
/// <param name="RoughnessIn">Absolute roughness, in (new steel ≈ 0.0006).</param>
/// <param name="AngleFromHorizontalDeg">Inclination from horizontal, degrees (90 = vertical well).</param>
public sealed record TubingString(double LengthFt, double InnerDiameterIn, double RoughnessIn = 0.0006, double AngleFromHorizontalDeg = 90)
{
    /// <summary>True vertical depth of the tubing, ft.</summary>
    public double VerticalDepthFt => LengthFt * Math.Sin(AngleFromHorizontalDeg * Math.PI / 180);

    /// <summary>Flow area, ft².</summary>
    public double AreaFt2 => Math.PI * InnerDiameterIn * InnerDiameterIn / 4.0 / 144.0;
}

/// <summary>Surface production rates.</summary>
/// <param name="OilRateStbD">Oil rate, STB/d.</param>
/// <param name="WaterRateStbD">Water rate, STB/d.</param>
/// <param name="GasOilRatioScfStb">Producing (total) gas-oil ratio, scf/STB (includes lift gas when applicable).</param>
public sealed record FlowRates(double OilRateStbD, double WaterRateStbD, double GasOilRatioScfStb)
{
    /// <summary>Builds rates from a liquid rate, water cut (fraction) and GOR.</summary>
    public static FlowRates FromLiquid(double liquidRateStbD, double waterCut, double gasOilRatioScfStb) =>
        new(liquidRateStbD * (1 - waterCut), liquidRateStbD * waterCut, gasOilRatioScfStb);

    /// <summary>Builds rates from a liquid rate, water cut and gas-liquid ratio (scf/STB of liquid).</summary>
    public static FlowRates FromGlr(double liquidRateStbD, double waterCut, double gasLiquidRatioScfStb)
    {
        double oil = liquidRateStbD * (1 - waterCut);
        double gas = gasLiquidRatioScfStb * liquidRateStbD;
        // all-water wells: carry the gas on a tiny oil rate to keep GOR finite
        return oil > 1e-9 ? new FlowRates(oil, liquidRateStbD * waterCut, gas / oil)
                          : new FlowRates(1e-6, liquidRateStbD, gas / 1e-6);
    }

    /// <summary>Total liquid rate, STB/d.</summary>
    public double LiquidRateStbD => OilRateStbD + WaterRateStbD;

    /// <summary>Water cut, fraction.</summary>
    public double WaterCut => LiquidRateStbD > 0 ? WaterRateStbD / LiquidRateStbD : 0;

    /// <summary>Total produced gas rate, Mscf/d.</summary>
    public double GasRateMscfD => OilRateStbD * GasOilRatioScfStb / 1000.0;

    /// <summary>Gas-liquid ratio, scf/STB.</summary>
    public double GasLiquidRatioScfStb => LiquidRateStbD > 0 ? OilRateStbD * GasOilRatioScfStb / LiquidRateStbD : 0;
}

/// <summary>A computed point along a pressure traverse.</summary>
/// <param name="MeasuredDepthFt">Measured depth, ft.</param>
/// <param name="PressurePsia">Pressure, psia.</param>
/// <param name="TemperatureF">Temperature, °F.</param>
/// <param name="LiquidHoldup">Liquid holdup.</param>
/// <param name="Pattern">Flow pattern.</param>
/// <param name="GradientPsiFt">Total gradient, psi/ft.</param>
public readonly record struct TraversePoint(double MeasuredDepthFt, double PressurePsia, double TemperatureF, double LiquidHoldup, FlowPattern Pattern, double GradientPsiFt);

/// <summary>Result of a pressure traverse.</summary>
/// <param name="Points">Traverse points, in marching order.</param>
/// <param name="OutletPressurePsia">Pressure at the end of the march, psia.</param>
/// <param name="ReachedAtmospheric">True if pressure dropped to atmospheric before the end (well cannot flow).</param>
public sealed record TraverseResult(IReadOnlyList<TraversePoint> Points, double OutletPressurePsia, bool ReachedAtmospheric);

/// <summary>
/// Multiphase pressure traverse along a tubing string: marches in measured depth with a predictor-corrector (trapezoidal)
/// scheme, evaluating black-oil PVT from <see cref="BlackOilFluid"/> at local p and T (linear temperature profile).
/// </summary>
public sealed class PressureTraverse
{
    /// <summary>Creates a traverse calculator.</summary>
    public PressureTraverse(BlackOilFluid fluid, TubingString tubing, IMultiphaseCorrelation correlation, int segments = 50)
    {
        Fluid = fluid; Tubing = tubing; Correlation = correlation;
        Segments = Math.Max(2, segments);
    }

    /// <summary>Fluid model.</summary>
    public BlackOilFluid Fluid { get; }
    /// <summary>Tubing geometry.</summary>
    public TubingString Tubing { get; }
    /// <summary>Multiphase correlation.</summary>
    public IMultiphaseCorrelation Correlation { get; }
    /// <summary>Number of depth segments.</summary>
    public int Segments { get; }

    /// <summary>In-situ flow conditions at p and T for the given surface rates.</summary>
    public FlowConditions Conditions(FlowRates rates, double pressurePsia, double temperatureF)
    {
        var row = Fluid.At(pressurePsia, temperatureF);
        double qo = rates.OilRateStbD * row.OilFvfRbStb * 5.614583 / 86400.0;      // ft3/s
        double qw = rates.WaterRateStbD * row.WaterFvfRbStb * 5.614583 / 86400.0;
        double freeGas = Math.Max(0, rates.OilRateStbD * (rates.GasOilRatioScfStb - row.SolutionGorScfStb));
        double qg = freeGas * row.GasFvfFt3PerScf / 86400.0;
        double area = Tubing.AreaFt2;
        double ql = qo + qw;
        double fo = ql > 0 ? qo / ql : 1;
        double rhoL = fo * row.OilDensityLbmFt3 + (1 - fo) * row.WaterDensityLbmFt3;
        double muL = fo * row.OilViscosityCp + (1 - fo) * row.WaterViscosityCp;
        double sig = fo * row.OilGasTensionDynCm + (1 - fo) * row.WaterGasTensionDynCm;
        return new FlowConditions(pressurePsia, ql / area, qg / area, rhoL, row.GasDensityLbmFt3, muL, row.GasViscosityCp,
            sig, Tubing.InnerDiameterIn, Tubing.RoughnessIn, Tubing.AngleFromHorizontalDeg);
    }

    /// <summary>Pressure gradient at p and T.</summary>
    public GradientResult Gradient(FlowRates rates, double pressurePsia, double temperatureF) =>
        Correlation.Gradient(Conditions(rates, pressurePsia, temperatureF));

    /// <summary>
    /// Marches from a known pressure at <paramref name="fromMdFt"/> to <paramref name="toMdFt"/>. Marching downward
    /// (toMd &gt; fromMd) adds the gradient (flowing bottomhole from wellhead); marching upward subtracts it.
    /// </summary>
    public TraverseResult Run(FlowRates rates, double knownPressurePsia, double fromMdFt, double toMdFt,
        double wellheadTemperatureF, double bottomholeTemperatureF)
    {
        var pts = new List<TraversePoint>(Segments + 1);
        double sign = toMdFt >= fromMdFt ? 1 : -1;
        double dl = Math.Abs(toMdFt - fromMdFt) / Segments;
        double md = fromMdFt, p = knownPressurePsia;
        double T(double m) => wellheadTemperatureF + (bottomholeTemperatureF - wellheadTemperatureF) * Math.Clamp(m / Tubing.LengthFt, 0, 1);
        var g0 = Gradient(rates, p, T(md));
        pts.Add(new TraversePoint(md, p, T(md), g0.LiquidHoldup, g0.Pattern, g0.TotalPsiFt));
        bool atm = false;
        for (int i = 0; i < Segments; i++)
        {
            double md1 = md + sign * dl;
            double t1 = T(md1);
            double p1 = p + sign * g0.TotalPsiFt * dl;
            GradientResult g1 = g0;
            for (int k = 0; k < 3; k++)
            {
                if (p1 < 14.696) p1 = 14.696;
                g1 = Gradient(rates, p1, t1);
                double pn = p + sign * 0.5 * (g0.TotalPsiFt + g1.TotalPsiFt) * dl;
                if (Math.Abs(pn - p1) < 0.01) { p1 = pn; break; }
                p1 = pn;
            }
            if (p1 <= 14.696) { p1 = 14.696; atm = true; }
            md = md1; p = p1; g0 = g1;
            pts.Add(new TraversePoint(md, p, t1, g1.LiquidHoldup, g1.Pattern, g1.TotalPsiFt));
            if (atm) break;
        }
        return new TraverseResult(pts, p, atm);
    }

    /// <summary>Flowing bottomhole pressure from wellhead pressure (marching down the full tubing length).</summary>
    public double BottomholePressure(FlowRates rates, double wellheadPressurePsia, double wellheadTemperatureF, double bottomholeTemperatureF) =>
        Run(rates, wellheadPressurePsia, 0, Tubing.LengthFt, wellheadTemperatureF, bottomholeTemperatureF).OutletPressurePsia;

    /// <summary>Wellhead pressure from flowing bottomhole pressure (marching up the full tubing length).</summary>
    public double WellheadPressure(FlowRates rates, double bottomholePressurePsia, double wellheadTemperatureF, double bottomholeTemperatureF) =>
        Run(rates, bottomholePressurePsia, Tubing.LengthFt, 0, wellheadTemperatureF, bottomholeTemperatureF).OutletPressurePsia;
}
