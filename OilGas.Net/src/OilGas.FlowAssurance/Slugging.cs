using OilGas.Numerics;

namespace OilGas.FlowAssurance;

/// <summary>Taitel-Dukler (1976) flow regime for horizontal and near-horizontal pipes.</summary>
public enum TaitelDuklerRegime
{
    /// <summary>Stratified smooth.</summary>
    StratifiedSmooth,
    /// <summary>Stratified wavy.</summary>
    StratifiedWavy,
    /// <summary>Intermittent (slug / elongated bubble).</summary>
    Intermittent,
    /// <summary>Annular-dispersed liquid.</summary>
    AnnularDispersed,
    /// <summary>Dispersed bubble.</summary>
    DispersedBubble,
}

/// <summary>Taitel-Dukler prediction details.</summary>
/// <param name="Regime">Predicted regime.</param>
/// <param name="LiquidLevelRatio">Equilibrium stratified liquid level hL/D.</param>
/// <param name="StratifiedHoldup">Stratified liquid holdup AL/A at the equilibrium level.</param>
/// <param name="X">Lockhart-Martinelli parameter X.</param>
/// <param name="Y">Inclination parameter Y.</param>
/// <param name="F">Modified Froude number F.</param>
/// <param name="K">Parameter K = F·√Re_SL.</param>
/// <param name="T">Parameter T.</param>
public sealed record TaitelDuklerResult(TaitelDuklerRegime Regime, double LiquidLevelRatio, double StratifiedHoldup, double X, double Y, double F, double K, double T);

/// <summary>
/// Taitel &amp; Dukler (1976) mechanistic flow-pattern map for gas-liquid flow in horizontal and slightly inclined pipes.
/// Inputs in field units, computed internally in SI.
/// </summary>
public static class TaitelDukler
{
    /// <summary>Predicts the flow regime.</summary>
    /// <param name="superficialLiquidVelocityFtS">vsl, ft/s.</param>
    /// <param name="superficialGasVelocityFtS">vsg, ft/s.</param>
    /// <param name="liquidDensityLbmFt3">Liquid density, lbm/ft³.</param>
    /// <param name="gasDensityLbmFt3">Gas density, lbm/ft³.</param>
    /// <param name="liquidViscosityCp">Liquid viscosity, cP.</param>
    /// <param name="gasViscosityCp">Gas viscosity, cP.</param>
    /// <param name="diameterIn">Pipe ID, in.</param>
    /// <param name="inclinationDeg">Inclination from horizontal, degrees (positive upward; |θ| ≲ 10°).</param>
    public static TaitelDuklerResult Predict(double superficialLiquidVelocityFtS, double superficialGasVelocityFtS,
        double liquidDensityLbmFt3, double gasDensityLbmFt3, double liquidViscosityCp, double gasViscosityCp,
        double diameterIn, double inclinationDeg = 0)
    {
        const double g = 9.80665, s = 0.01;
        double uls = Math.Max(superficialLiquidVelocityFtS, 1e-7) * 0.3048;
        double ugs = Math.Max(superficialGasVelocityFtS, 1e-7) * 0.3048;
        double rl = liquidDensityLbmFt3 * 16.01846, rg = gasDensityLbmFt3 * 16.01846;
        double ml = liquidViscosityCp * 1e-3, mg = gasViscosityCp * 1e-3;
        double d = diameterIn * 0.0254;
        double a = inclinationDeg * Math.PI / 180;

        double rel = rl * uls * d / ml, reg = rg * ugs * d / mg;
        var (n, cl) = rel > 2000 ? (0.2, 0.046) : (1.0, 16.0);
        var (m, cg) = reg > 2000 ? (0.2, 0.046) : (1.0, 16.0);
        double dpl = 4 * cl * Math.Pow(rel, -n) / d * rl * uls * uls / 2;
        double dpg = 4 * cg * Math.Pow(reg, -m) / d * rg * ugs * ugs / 2;
        double x2 = dpl / dpg;
        double y = (rl - rg) * g * Math.Sin(a) / dpg;

        double Fh(double h)
        {
            var geo = new Geometry(h);
            double ul = geo.UL, ug = geo.UG;
            double left = x2 * Math.Pow(ul * geo.DL, -n) * ul * ul * geo.SL / geo.AL;
            double right = Math.Pow(ug * geo.DG, -m) * ug * ug * (geo.SG / geo.AG + geo.Si / geo.AL + geo.Si / geo.AG);
            return left - right + 4 * y; // y uses α positive upward (Taitel-Dukler define α positive downward)
        }
        double hL = Roots.Brent(Fh, 1e-6, 1 - 1e-6, 1e-12);
        var gm = new Geometry(hL);

        double cosA = Math.Max(Math.Cos(a), 1e-6);
        double f = Math.Sqrt(rg / (rl - rg)) * ugs / Math.Sqrt(d * g * cosA);
        double k = f * Math.Sqrt(rel);
        double t = Math.Sqrt(dpl / ((rl - rg) * g * cosA));

        TaitelDuklerRegime regime;
        double c2 = 1 - hL;
        double critA = f * f * gm.UG * gm.UG * gm.Si / (c2 * c2 * gm.AG);
        if (critA >= 1)
        {
            if (hL >= 0.35)
            {
                double critB = 8 * gm.AG / (gm.Si * gm.UL * gm.UL * Math.Pow(gm.UL * gm.DL, -n));
                regime = t * t >= critB ? TaitelDuklerRegime.DispersedBubble : TaitelDuklerRegime.Intermittent;
            }
            else regime = TaitelDuklerRegime.AnnularDispersed;
        }
        else
        {
            double critC = 2 / (Math.Sqrt(gm.UL) * gm.UG * Math.Sqrt(s));
            regime = k >= critC ? TaitelDuklerRegime.StratifiedWavy : TaitelDuklerRegime.StratifiedSmooth;
        }
        return new TaitelDuklerResult(regime, hL, gm.AL / (Math.PI / 4), Math.Sqrt(x2), y, f, k, t);
    }

    private readonly struct Geometry
    {
        public readonly double AL, AG, SL, SG, Si, DL, DG, UL, UG;
        public Geometry(double h)
        {
            double c = 2 * h - 1;
            double ac = Math.Acos(c), sq = Math.Sqrt(Math.Max(0, 1 - c * c));
            AL = 0.25 * (Math.PI - ac + c * sq);
            AG = 0.25 * (ac - c * sq);
            SL = Math.PI - ac; SG = ac; Si = sq;
            DL = 4 * AL / SL; DG = 4 * AG / (SG + Si);
            double at = Math.PI / 4;
            UL = at / AL; UG = at / AG;
        }
    }
}

/// <summary>Severe (terrain) slugging assessment result.</summary>
/// <param name="PotsNumber">Pots/Boe number Πss = p·vsg/(ρL·g·L·αG·vsl); severe slugging likely when &lt; 1.</param>
/// <param name="FlowlineRegime">Taitel-Dukler regime in the (downward-inclined) flowline.</param>
/// <param name="StratifiedInFlowline">True if the flowline flow is stratified (precondition for severe slugging).</param>
/// <param name="GasVoidFraction">Flowline gas void fraction used.</param>
/// <param name="SevereSluggingLikely">True if stratified and Πss &lt; 1.</param>
public sealed record SevereSluggingResult(double PotsNumber, TaitelDuklerResult FlowlineRegime, bool StratifiedInFlowline, double GasVoidFraction, bool SevereSluggingLikely);

/// <summary>Severe slugging in flowline-riser systems (Boe 1981 criterion, Pots et al. 1987 number).</summary>
public static class SevereSlugging
{
    /// <summary>
    /// Pots number Πss = (ṁg·ZRT/M)/(ṁL·g·L·αG) = p·vsg/(ρL·g·L·αG·vsl): ratio of pipeline gas pressure build-up rate to riser
    /// hydrostatic build-up rate. Field units: p psia, ρL lbm/ft³, L ft.
    /// </summary>
    public static double PotsNumber(double pressurePsia, double superficialGasVelocityFtS, double superficialLiquidVelocityFtS,
        double liquidDensityLbmFt3, double flowlineLengthFt, double gasVoidFraction) =>
        144.0 * pressurePsia * superficialGasVelocityFtS /
        (liquidDensityLbmFt3 * flowlineLengthFt * gasVoidFraction * superficialLiquidVelocityFtS);

    /// <summary>
    /// Evaluates severe-slugging risk: flowline regime by Taitel-Dukler (void fraction from the stratified equilibrium level)
    /// and the Boe/Pots criterion at the riser base pressure.
    /// </summary>
    public static SevereSluggingResult Evaluate(double superficialLiquidVelocityFtS, double superficialGasVelocityFtS,
        double liquidDensityLbmFt3, double gasDensityLbmFt3, double liquidViscosityCp, double gasViscosityCp, double diameterIn,
        double flowlineInclinationDeg, double flowlineLengthFt, double riserBasePressurePsia)
    {
        var td = TaitelDukler.Predict(superficialLiquidVelocityFtS, superficialGasVelocityFtS, liquidDensityLbmFt3, gasDensityLbmFt3,
            liquidViscosityCp, gasViscosityCp, diameterIn, flowlineInclinationDeg);
        double alphaG = Math.Clamp(1 - td.StratifiedHoldup, 1e-4, 1);
        double pi = PotsNumber(riserBasePressurePsia, superficialGasVelocityFtS, superficialLiquidVelocityFtS, liquidDensityLbmFt3, flowlineLengthFt, alphaG);
        bool strat = td.Regime is TaitelDuklerRegime.StratifiedSmooth or TaitelDuklerRegime.StratifiedWavy;
        return new SevereSluggingResult(pi, td, strat, alphaG, strat && pi < 1);
    }
}

/// <summary>Slug catcher sizing result.</summary>
/// <param name="MixtureVelocityFtS">Mixture velocity, ft/s.</param>
/// <param name="MeanSlugLengthFt">Mean slug length, ft.</param>
/// <param name="DesignSlugLengthFt">Design (rare, e.g. 1-in-1000) slug length, ft.</param>
/// <param name="SlugLiquidHoldup">Liquid holdup in the slug body (Gregory et al. 1978).</param>
/// <param name="DesignSlugVolumeBbl">Liquid volume of the design slug, bbl.</param>
/// <param name="PiggingVolumeBbl">Pigging surge volume considered, bbl.</param>
/// <param name="RequiredVolumeBbl">Required slug catcher liquid volume (max of slug and pigging, plus margin), bbl.</param>
public sealed record SlugCatcherSizing(double MixtureVelocityFtS, double MeanSlugLengthFt, double DesignSlugLengthFt, double SlugLiquidHoldup,
    double DesignSlugVolumeBbl, double PiggingVolumeBbl, double RequiredVolumeBbl);

/// <summary>Hydrodynamic slug statistics and slug catcher volume sizing.</summary>
public static class SlugCatcher
{
    /// <summary>
    /// Mean slug length (ft) — Scott, Shoham &amp; Brill (1989) for large lines: ln Ls = −25.4144 + 28.4948·(ln d)^0.1 (d in inches),
    /// bounded below by 30 pipe diameters (Dukler-Hubbard / Barnea-Brauner for small lines).
    /// </summary>
    public static double MeanSlugLengthFt(double diameterIn)
    {
        double min = 30 * diameterIn / 12;
        if (diameterIn <= 1.5) return min;
        double scott = Math.Exp(-25.4144 + 28.4948 * Math.Pow(Math.Log(diameterIn), 0.1));
        return Math.Max(min, scott);
    }

    /// <summary>Gregory, Nicholson &amp; Aziz (1978) slug-body holdup: HLs = 1/(1 + (vm/28.4)^1.39), vm in ft/s.</summary>
    public static double GregorySlugHoldup(double mixtureVelocityFtS) => 1 / (1 + Math.Pow(mixtureVelocityFtS / 28.4, 1.39));

    /// <summary>
    /// Sizes a slug catcher for hydrodynamic slugs (log-normal slug length, Brill et al. 1981) and pigging surges.
    /// </summary>
    /// <param name="diameterIn">Pipeline ID, in.</param>
    /// <param name="superficialLiquidVelocityFtS">vsl, ft/s.</param>
    /// <param name="superficialGasVelocityFtS">vsg, ft/s.</param>
    /// <param name="slugLengthLogStdDev">Standard deviation of ln(slug length) (≈0.5 field data).</param>
    /// <param name="exceedanceZ">Standard-normal quantile for the design slug (3.09 ≈ 1-in-1000).</param>
    /// <param name="piggingVolumeBbl">Liquid swept ahead of a pig, bbl (0 if not pigged).</param>
    /// <param name="designMargin">Fractional margin on the governing volume.</param>
    public static SlugCatcherSizing Size(double diameterIn, double superficialLiquidVelocityFtS, double superficialGasVelocityFtS,
        double slugLengthLogStdDev = 0.5, double exceedanceZ = 3.09, double piggingVolumeBbl = 0, double designMargin = 0.2)
    {
        double vm = superficialLiquidVelocityFtS + superficialGasVelocityFtS;
        double mean = MeanSlugLengthFt(diameterIn);
        double sig = slugLengthLogStdDev;
        double design = mean * Math.Exp(-0.5 * sig * sig + exceedanceZ * sig); // log-normal quantile with the given mean
        double hls = GregorySlugHoldup(vm);
        double area = Math.PI * diameterIn * diameterIn / 4 / 144;
        double vol = design * area * hls / 5.614583;
        double req = Math.Max(vol, piggingVolumeBbl) * (1 + designMargin);
        return new SlugCatcherSizing(vm, mean, design, hls, vol, piggingVolumeBbl, req);
    }
}
