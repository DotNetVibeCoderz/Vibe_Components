namespace OilGas.Process;

/// <summary>
/// Two-phase flash separator. Operates at inlet conditions by default (adiabatic, no pressure drop),
/// or at a specified pressure (adiabatic PH flash) and/or temperature (PT flash).
/// </summary>
public sealed class Separator : UnitOperation
{
    /// <summary>Create a separator: inlet, vapour outlet, liquid outlet.</summary>
    public Separator(string name, MaterialStream inlet, MaterialStream vapor, MaterialStream liquid) : base(name)
    {
        AddInlet(inlet); AddOutlet(vapor); AddOutlet(liquid);
    }

    /// <summary>Optional operating pressure, kPa.</summary>
    public double? PressureKPa { get; set; }
    /// <summary>Optional operating temperature, K (non-adiabatic; duty is reported).</summary>
    public double? TemperatureK { get; set; }
    /// <summary>Vapour fraction at separator conditions.</summary>
    public double VaporFraction { get; private set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        var feed = Inlets[0].Clone("feed");
        FlashFeed(feed, Inlets[0], PressureKPa, TemperatureK);
        DutyKW = feed.TotalMolarFlow * (feed.MolarEnthalpy - Inlets[0].MolarEnthalpy) / 3600.0;
        VaporFraction = feed.VaporFraction;
        int nc = feed.Components.Count;
        Span<double> fv = stackalloc double[nc], fl = stackalloc double[nc];
        Split(feed, fv, fl);
        Outlets[0].SetSinglePhase(fv, feed.TemperatureK, feed.PressureKPa, true);
        Outlets[1].SetSinglePhase(fl, feed.TemperatureK, feed.PressureKPa, false);
    }

    internal static void FlashFeed(MaterialStream feed, MaterialStream inlet, double? p, double? t)
    {
        if (p is double pp) feed.PressureKPa = pp;
        if (t is double tt) { feed.TemperatureK = tt; feed.FlashPT(); }
        else if (p is not null) feed.FlashPH(inlet.MolarEnthalpy);
        else feed.FlashPT();
    }

    internal static void Split(MaterialStream feed, Span<double> fv, Span<double> fl)
    {
        double n = feed.TotalMolarFlow, v = feed.VaporFraction;
        var y = feed.VaporComposition; var x = feed.LiquidComposition;
        for (int i = 0; i < fv.Length; i++)
        {
            fv[i] = n * v * y[i];
            fl[i] = n * (1 - v) * x[i];
        }
    }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("VF", VaporFraction), new("Gas [kmol/h]", Outlets[0].TotalMolarFlow), new("Liquid [kmol/h]", Outlets[1].TotalMolarFlow), new("Duty [kW]", DutyKW)];
}

/// <summary>
/// Three-phase (gas / oil / free-water) separator. Hydrocarbon–water immiscibility is assumed:
/// the liquid water from the VLE flash forms the aqueous phase, all other liquid forms the oil phase.
/// </summary>
public sealed class ThreePhaseSeparator : UnitOperation
{
    /// <summary>Create a three-phase separator: inlet, vapour, oil, water.</summary>
    public ThreePhaseSeparator(string name, MaterialStream inlet, MaterialStream vapor, MaterialStream oil, MaterialStream water,
        int waterIndex = -1) : base(name)
    {
        AddInlet(inlet); AddOutlet(vapor); AddOutlet(oil); AddOutlet(water);
        WaterIndex = waterIndex >= 0 ? waterIndex : FindWater(inlet.Components);
    }

    private static int FindWater(IReadOnlyList<Component> comps)
    {
        for (int i = 0; i < comps.Count; i++) if (comps[i].Formula == "H2O") return i;
        return -1;
    }

    /// <summary>Index of water in the component slate (−1 if absent).</summary>
    public int WaterIndex { get; }
    /// <summary>Optional operating pressure, kPa.</summary>
    public double? PressureKPa { get; set; }
    /// <summary>Optional operating temperature, K.</summary>
    public double? TemperatureK { get; set; }

    /// <inheritdoc />
    public override void Calculate()
    {
        var feed = Inlets[0].Clone("feed");
        Separator.FlashFeed(feed, Inlets[0], PressureKPa, TemperatureK);
        DutyKW = feed.TotalMolarFlow * (feed.MolarEnthalpy - Inlets[0].MolarEnthalpy) / 3600.0;
        int nc = feed.Components.Count;
        Span<double> fv = stackalloc double[nc], fl = stackalloc double[nc], fw = stackalloc double[nc];
        Separator.Split(feed, fv, fl);
        fw.Clear();
        if (WaterIndex >= 0) { fw[WaterIndex] = fl[WaterIndex]; fl[WaterIndex] = 0; }
        Outlets[0].SetSinglePhase(fv, feed.TemperatureK, feed.PressureKPa, true);
        Outlets[1].SetSinglePhase(fl, feed.TemperatureK, feed.PressureKPa, false);
        Outlets[2].SetSinglePhase(fw, feed.TemperatureK, feed.PressureKPa, false);
    }

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("Gas [kmol/h]", Outlets[0].TotalMolarFlow), new("Oil [kmol/h]", Outlets[1].TotalMolarFlow), new("Water [kmol/h]", Outlets[2].TotalMolarFlow)];
}

/// <summary>Separator vessel dimensions.</summary>
/// <param name="DiameterM">Internal diameter, m.</param>
/// <param name="LengthM">Seam-to-seam length (horizontal) or height (vertical), m.</param>
/// <param name="MaxGasVelocityMps">Souders–Brown allowable gas velocity, m/s.</param>
/// <param name="LiquidVolumeM3">Liquid hold-up volume for the retention time, m³.</param>
/// <param name="SlendernessRatio">L/D.</param>
/// <param name="GasLimited">True when diameter is set by gas capacity rather than liquid retention.</param>
public sealed record SeparatorSize(double DiameterM, double LengthM, double MaxGasVelocityMps, double LiquidVolumeM3, double SlendernessRatio, bool GasLimited);

/// <summary>
/// Gas–liquid separator sizing per API Spec 12J and the Souders–Brown equation
/// v_max = K·√((ρL − ρG)/ρG) (Arnold &amp; Stewart, <i>Surface Production Operations</i>, Vol. 1).
/// </summary>
public static class SeparatorSizing
{
    /// <summary>Typical API 12J K-factor for vertical separators, m/s (0.12–0.24 ft/s → mid value 0.055 m/s).</summary>
    public const double KVertical = 0.055;
    /// <summary>Typical API 12J K-factor for horizontal separators, m/s (0.40–0.50 ft/s → 0.137 m/s).</summary>
    public const double KHorizontal = 0.137;

    /// <summary>Souders–Brown maximum gas velocity, m/s.</summary>
    public static double SoudersBrownVelocity(double kFactorMps, double liquidDensity, double gasDensity) =>
        kFactorMps * System.Math.Sqrt((liquidDensity - gasDensity) / gasDensity);

    /// <summary>API 12J recommended liquid retention time (two-phase), minutes, from oil API gravity.</summary>
    public static double Api12JRetentionTimeMinutes(double oilApi) => oilApi switch
    {
        > 35 => 1.0,
        > 25 => 1.5,
        > 20 => 2.0,
        _ => 3.0,
    };

    /// <summary>Vertical separator: diameter from gas capacity; height = liquid height + D + 1 m disengagement allowance.</summary>
    public static SeparatorSize Vertical(double gasFlowM3PerS, double liquidFlowM3PerS, double gasDensity, double liquidDensity,
        double retentionMinutes = 3, double kFactorMps = KVertical)
    {
        double v = SoudersBrownVelocity(kFactorMps, liquidDensity, gasDensity);
        double d = System.Math.Sqrt(4 * gasFlowM3PerS / (System.Math.PI * v));
        double vl = liquidFlowM3PerS * retentionMinutes * 60;
        // Keep liquid height reasonable (≤ 2D) by enlarging the vessel if needed.
        double area = System.Math.PI * d * d / 4;
        double hl = vl / area;
        bool gasLimited = true;
        if (hl > 2 * d)
        {
            d = System.Math.Cbrt(4 * vl / (2 * System.Math.PI));
            area = System.Math.PI * d * d / 4; hl = vl / area; gasLimited = false;
        }
        double h = hl + d + 1.0;
        return new SeparatorSize(d, h, v, vl, h / d, gasLimited);
    }

    /// <summary>
    /// Horizontal separator at a given liquid fill fraction of the cross-section. The diameter is increased
    /// from the gas-capacity minimum until L/D ≤ <paramref name="maxSlenderness"/>; L ≥ 3D.
    /// </summary>
    public static SeparatorSize Horizontal(double gasFlowM3PerS, double liquidFlowM3PerS, double gasDensity, double liquidDensity,
        double retentionMinutes = 3, double liquidFillFraction = 0.5, double kFactorMps = KHorizontal, double maxSlenderness = 5)
    {
        double v = SoudersBrownVelocity(kFactorMps, liquidDensity, gasDensity);
        double gasArea = gasFlowM3PerS / v;
        double dMin = System.Math.Sqrt(4 * gasArea / ((1 - liquidFillFraction) * System.Math.PI));
        double vl = liquidFlowM3PerS * retentionMinutes * 60;
        double d = System.Math.Max(dMin, 0.3);
        bool gasLimited = true;
        double l;
        while (true)
        {
            double a = System.Math.PI * d * d / 4;
            l = System.Math.Max(vl / (liquidFillFraction * a), 3 * d);
            if (l / d <= maxSlenderness) break;
            d *= 1.02; gasLimited = false;
        }
        return new SeparatorSize(d, l, v, vl, l / d, gasLimited);
    }
}
