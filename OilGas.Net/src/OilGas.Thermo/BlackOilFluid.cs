namespace OilGas.Thermo;

/// <summary>Bubble-point pressure correlation.</summary>
public enum BubblePointCorrelation
{
    /// <summary>Standing (1947).</summary>
    Standing,
    /// <summary>Vasquez-Beggs (1980).</summary>
    VasquezBeggs,
    /// <summary>Glasø (1980).</summary>
    Glaso,
}

/// <summary>Correlation used for solution GOR and saturated oil FVF.</summary>
public enum OilFvfCorrelation
{
    /// <summary>Standing (1947).</summary>
    Standing,
    /// <summary>Vasquez-Beggs (1980).</summary>
    VasquezBeggs,
}

/// <summary>One row of a black-oil PVT table.</summary>
/// <param name="PressurePsia">Pressure, psia.</param>
/// <param name="TemperatureF">Temperature, °F.</param>
/// <param name="SolutionGorScfStb">Solution gas-oil ratio Rs, scf/STB.</param>
/// <param name="OilFvfRbStb">Oil formation volume factor Bo, rb/STB.</param>
/// <param name="OilViscosityCp">Oil viscosity μo, cP.</param>
/// <param name="OilDensityLbmFt3">Oil density ρo, lbm/ft³.</param>
/// <param name="OilCompressibilityPerPsi">Undersaturated oil compressibility co (Vasquez-Beggs), 1/psi.</param>
/// <param name="GasZFactor">Gas compressibility factor Z.</param>
/// <param name="GasFvfFt3PerScf">Gas FVF Bg, ft³/scf.</param>
/// <param name="GasViscosityCp">Gas viscosity μg, cP.</param>
/// <param name="GasDensityLbmFt3">Gas density ρg, lbm/ft³.</param>
/// <param name="WaterFvfRbStb">Water FVF Bw, rb/STB.</param>
/// <param name="WaterViscosityCp">Water viscosity μw, cP.</param>
/// <param name="WaterDensityLbmFt3">Water density ρw, lbm/ft³.</param>
/// <param name="OilGasTensionDynCm">Gas-oil interfacial tension, dyn/cm.</param>
/// <param name="WaterGasTensionDynCm">Gas-water interfacial tension, dyn/cm.</param>
/// <param name="BubblePointPsia">Bubble-point pressure at this temperature, psia.</param>
public sealed record PvtRow(
    double PressurePsia,
    double TemperatureF,
    double SolutionGorScfStb,
    double OilFvfRbStb,
    double OilViscosityCp,
    double OilDensityLbmFt3,
    double OilCompressibilityPerPsi,
    double GasZFactor,
    double GasFvfFt3PerScf,
    double GasViscosityCp,
    double GasDensityLbmFt3,
    double WaterFvfRbStb,
    double WaterViscosityCp,
    double WaterDensityLbmFt3,
    double OilGasTensionDynCm,
    double WaterGasTensionDynCm,
    double BubblePointPsia)
{
    /// <summary>True when p ≤ Pb (gas is liberated).</summary>
    public bool IsSaturated => PressurePsia <= BubblePointPsia;

    /// <summary>Gas FVF in rb/Mscf.</summary>
    public double GasFvfRbPerMscf => GasFvfFt3PerScf * 1000 / 5.614583;
}

/// <summary>
/// Black-oil fluid model bundling surface data (API, gas gravity, solution GOR, salinity) and producing consistent PVT properties.
/// Below Pb the Rs correlation is scaled so that Rs(Pb) = Rsb, which keeps any Pb/Rs correlation combination consistent.
/// </summary>
public sealed class BlackOilFluid
{
    /// <summary>Creates a black-oil fluid.</summary>
    /// <param name="apiGravity">Stock-tank oil gravity, °API.</param>
    /// <param name="gasSpecificGravity">Separator gas specific gravity (air = 1).</param>
    /// <param name="solutionGorScfStb">Solution GOR at bubble point Rsb, scf/STB.</param>
    /// <param name="temperatureF">Reservoir temperature, °F (default temperature for property calls).</param>
    /// <param name="waterSalinityWtPct">Formation water salinity, wt% TDS.</param>
    /// <param name="co2MoleFraction">CO2 mole fraction in gas (Wichert-Aziz correction).</param>
    /// <param name="h2sMoleFraction">H2S mole fraction in gas (Wichert-Aziz correction).</param>
    public BlackOilFluid(double apiGravity, double gasSpecificGravity, double solutionGorScfStb, double temperatureF,
        double waterSalinityWtPct = 0, double co2MoleFraction = 0, double h2sMoleFraction = 0)
    {
        ApiGravity = OilGas.Core.Guard.InRange(apiGravity, 5, 80);
        GasSpecificGravity = OilGas.Core.Guard.InRange(gasSpecificGravity, 0.55, 2.0);
        SolutionGorScfStb = OilGas.Core.Guard.NonNegative(solutionGorScfStb);
        TemperatureF = temperatureF;
        WaterSalinityWtPct = OilGas.Core.Guard.InRange(waterSalinityWtPct, 0, 30);
        Co2MoleFraction = OilGas.Core.Guard.Fraction(co2MoleFraction);
        H2sMoleFraction = OilGas.Core.Guard.Fraction(h2sMoleFraction);
    }

    /// <summary>Oil gravity, °API.</summary>
    public double ApiGravity { get; }
    /// <summary>Gas specific gravity.</summary>
    public double GasSpecificGravity { get; }
    /// <summary>Solution GOR at bubble point, scf/STB.</summary>
    public double SolutionGorScfStb { get; }
    /// <summary>Reservoir temperature, °F.</summary>
    public double TemperatureF { get; }
    /// <summary>Water salinity, wt%.</summary>
    public double WaterSalinityWtPct { get; }
    /// <summary>CO2 mole fraction in gas.</summary>
    public double Co2MoleFraction { get; }
    /// <summary>H2S mole fraction in gas.</summary>
    public double H2sMoleFraction { get; }

    /// <summary>Bubble-point correlation (default Standing).</summary>
    public BubblePointCorrelation BubblePointMethod { get; init; } = BubblePointCorrelation.Standing;
    /// <summary>Rs/Bo correlation (default Standing).</summary>
    public OilFvfCorrelation OilFvfMethod { get; init; } = OilFvfCorrelation.Standing;
    /// <summary>Z-factor correlation (default Dranchuk-Abou-Kassem).</summary>
    public ZFactorCorrelation ZFactorMethod { get; init; } = ZFactorCorrelation.DranchukAbouKassem;
    /// <summary>Separator pressure for the Vasquez-Beggs gas gravity correction, psia.</summary>
    public double SeparatorPressurePsia { get; init; } = 114.7;
    /// <summary>Separator temperature for the Vasquez-Beggs gas gravity correction, °F.</summary>
    public double SeparatorTemperatureF { get; init; } = 60;

    /// <summary>Stock-tank oil specific gravity.</summary>
    public double OilSpecificGravity => OilPvt.SpecificGravityFromApi(ApiGravity);

    /// <summary>Separator-corrected gas gravity for Vasquez-Beggs.</summary>
    public double CorrectedGasGravity => OilPvt.VasquezBeggsCorrectedGasGravity(GasSpecificGravity, ApiGravity, SeparatorPressurePsia, SeparatorTemperatureF);

    /// <summary>Bubble-point pressure at reservoir temperature, psia.</summary>
    public double BubblePointPsia => BubblePointAt(TemperatureF);

    /// <summary>Bubble-point pressure at any temperature, psia.</summary>
    public double BubblePointAt(double temperatureF)
    {
        if (SolutionGorScfStb <= 0) return 14.696;
        double pb = BubblePointMethod switch
        {
            BubblePointCorrelation.VasquezBeggs => OilPvt.VasquezBeggsBubblePoint(SolutionGorScfStb, CorrectedGasGravity, ApiGravity, temperatureF),
            BubblePointCorrelation.Glaso => OilPvt.GlasoBubblePoint(SolutionGorScfStb, GasSpecificGravity, ApiGravity, temperatureF),
            _ => OilPvt.StandingBubblePoint(SolutionGorScfStb, GasSpecificGravity, ApiGravity, temperatureF),
        };
        return Math.Max(14.696, pb);
    }

    private double RsCorrelation(double p, double t) => OilFvfMethod == OilFvfCorrelation.VasquezBeggs
        ? OilPvt.VasquezBeggsSolutionGor(p, CorrectedGasGravity, ApiGravity, t)
        : OilPvt.StandingSolutionGor(p, GasSpecificGravity, ApiGravity, t);

    private double BoCorrelation(double rs, double t) => OilFvfMethod == OilFvfCorrelation.VasquezBeggs
        ? OilPvt.VasquezBeggsOilFvf(rs, CorrectedGasGravity, ApiGravity, t)
        : OilPvt.StandingOilFvf(rs, GasSpecificGravity, OilSpecificGravity, t);

    /// <summary>Solution GOR at p and T, scf/STB (capped at Rsb above the bubble point).</summary>
    public double SolutionGorAt(double pressurePsia, double? temperatureF = null)
    {
        double t = temperatureF ?? TemperatureF;
        double pb = BubblePointAt(t);
        if (pressurePsia >= pb) return SolutionGorScfStb;
        double scale = SolutionGorScfStb / RsCorrelation(pb, t);
        return Math.Clamp(RsCorrelation(Math.Max(pressurePsia, 14.696), t) * scale, 0, SolutionGorScfStb);
    }

    /// <summary>Full PVT property set at a pressure (and optionally a temperature other than reservoir temperature).</summary>
    public PvtRow At(double pressurePsia, double? temperatureF = null)
    {
        double t = temperatureF ?? TemperatureF;
        double p = Math.Max(pressurePsia, 14.696);
        double pb = BubblePointAt(t);
        double rs = SolutionGorAt(p, t);
        double gs = CorrectedGasGravity;

        double bo, muo;
        double muod = OilPvt.BeggsRobinsonDeadOilViscosity(ApiGravity, Math.Max(t, 1));
        if (p <= pb)
        {
            bo = BoCorrelation(rs, t);
            muo = OilPvt.BeggsRobinsonLiveOilViscosity(muod, rs);
        }
        else
        {
            double bob = BoCorrelation(SolutionGorScfStb, t);
            bo = OilPvt.UndersaturatedOilFvf(bob, p, pb, SolutionGorScfStb, t, gs, ApiGravity);
            double muob = OilPvt.BeggsRobinsonLiveOilViscosity(muod, SolutionGorScfStb);
            muo = OilPvt.VasquezBeggsUndersaturatedViscosity(muob, p, pb);
        }
        double co = Math.Max(0, OilPvt.VasquezBeggsCompressibility(p, rs, t, gs, ApiGravity));
        double rhoO = OilPvt.Density(OilSpecificGravity, rs, GasSpecificGravity, bo);

        double z = GasPvt.ZFactor(p, t, GasSpecificGravity, Co2MoleFraction, H2sMoleFraction, ZFactorMethod);
        double bg = GasPvt.FvfFt3PerScf(z, p, t);
        double rhoG = GasPvt.DensityLbmFt3(p, t, GasSpecificGravity, z);
        double mug = GasPvt.LeeGonzalezEakinViscosity(t, rhoG, 28.9647 * GasSpecificGravity);

        double bw = WaterPvt.Fvf(p, t);
        double muw = WaterPvt.Viscosity(p, t, WaterSalinityWtPct);
        double rhoW = WaterPvt.StandardDensityLbmFt3(WaterSalinityWtPct) / bw;

        return new PvtRow(p, t, rs, bo, muo, rhoO, co, z, bg, mug, rhoG, bw, muw, rhoW,
            OilPvt.SurfaceTension(ApiGravity, t, p), WaterPvt.SurfaceTension(p, t), pb);
    }

    /// <summary>
    /// PVT table over a pressure range (linearly spaced, always including the bubble point if it falls inside the range).
    /// </summary>
    public PvtRow[] Table(double minPressurePsia, double maxPressurePsia, int points = 25, double? temperatureF = null)
    {
        if (points < 2) throw new ArgumentOutOfRangeException(nameof(points));
        double t = temperatureF ?? TemperatureF;
        double pb = BubblePointAt(t);
        var ps = new List<double>(points + 1);
        for (int i = 0; i < points; i++) ps.Add(minPressurePsia + (maxPressurePsia - minPressurePsia) * i / (points - 1));
        if (pb > minPressurePsia && pb < maxPressurePsia && !ps.Contains(pb)) { ps.Add(pb); ps.Sort(); }
        var rows = new PvtRow[ps.Count];
        for (int i = 0; i < rows.Length; i++) rows[i] = At(ps[i], t);
        return rows;
    }
}
