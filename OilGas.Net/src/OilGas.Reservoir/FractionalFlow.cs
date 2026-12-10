namespace OilGas.Reservoir;

/// <summary>
/// Corey-type oil-water relative permeability: krw = krw°·Swnⁿʷ, kro = kro°·(1−Swn)ⁿᵒ, Swn = (Sw − Swc)/(1 − Swc − Sor).
/// </summary>
public sealed record CoreyRelPerm(double Swc = 0.2, double Sor = 0.2, double KrwMax = 0.3, double KroMax = 0.8, double Nw = 2, double No = 2)
{
    /// <summary>Normalized water saturation clamped to [0, 1].</summary>
    public double Normalized(double sw) => Math.Clamp((sw - Swc) / (1 - Swc - Sor), 0, 1);

    /// <summary>Water relative permeability.</summary>
    public double Krw(double sw) => KrwMax * Math.Pow(Normalized(sw), Nw);

    /// <summary>Oil relative permeability.</summary>
    public double Kro(double sw) => KroMax * Math.Pow(1 - Normalized(sw), No);
}

/// <summary>Welge / Buckley-Leverett analysis result.</summary>
/// <param name="FrontSaturation">Shock-front saturation Swf.</param>
/// <param name="FrontFractionalFlow">fw at the front.</param>
/// <param name="AverageSaturationAtBreakthrough">Average water saturation behind the front at breakthrough.</param>
/// <param name="PvInjectedAtBreakthrough">Pore volumes injected at breakthrough = 1/(dfw/dSw)f.</param>
/// <param name="RecoveryAtBreakthrough">Oil recovery at breakthrough (fraction of initial oil in place).</param>
/// <param name="PvInjected">Pore volumes injected curve.</param>
/// <param name="Recovery">Recovery factor (fraction of OOIP) vs PV injected.</param>
/// <param name="ProducingWaterCut">Producing water cut (reservoir) vs PV injected.</param>
public sealed record BuckleyLeverettResult(double FrontSaturation, double FrontFractionalFlow, double AverageSaturationAtBreakthrough,
    double PvInjectedAtBreakthrough, double RecoveryAtBreakthrough, double[] PvInjected, double[] Recovery, double[] ProducingWaterCut);

/// <summary>
/// Fractional flow theory: fw(Sw) with optional gravity term, Buckley-Leverett (1942) frontal advance and Welge (1952) tangent construction.
/// </summary>
public sealed class FractionalFlow
{
    private readonly CoreyRelPerm _kr;
    private readonly double _muW, _muO, _gravity;

    /// <summary>Create a fractional flow model.</summary>
    /// <param name="relPerm">Relative permeability model.</param>
    /// <param name="waterViscosityCp">μw, cP.</param>
    /// <param name="oilViscosityCp">μo, cP.</param>
    /// <param name="permeabilityMd">Absolute permeability (for the gravity term), mD.</param>
    /// <param name="areaFt2">Cross-sectional area (for gravity term), ft².</param>
    /// <param name="totalRateRbPerDay">Total injection rate (for gravity term), rb/d.</param>
    /// <param name="densityDifferenceGcc">ρw − ρo, g/cc.</param>
    /// <param name="dipAngleDeg">Formation dip, deg (positive = up-dip flow).</param>
    public FractionalFlow(CoreyRelPerm relPerm, double waterViscosityCp, double oilViscosityCp, double permeabilityMd = 0, double areaFt2 = 0,
        double totalRateRbPerDay = 0, double densityDifferenceGcc = 0, double dipAngleDeg = 0)
    {
        _kr = relPerm; _muW = waterViscosityCp; _muO = oilViscosityCp;
        _gravity = totalRateRbPerDay > 0 ? 0.001127 * permeabilityMd * areaFt2 / totalRateRbPerDay * 0.433 * densityDifferenceGcc * Math.Sin(dipAngleDeg * Math.PI / 180) : 0;
    }

    /// <summary>Relative permeability model.</summary>
    public CoreyRelPerm RelPerm => _kr;

    /// <summary>Water fractional flow fw(Sw) = [1 − G·kro/μo]/[1 + kro·μw/(krw·μo)].</summary>
    public double Fw(double sw)
    {
        double krw = _kr.Krw(sw), kro = _kr.Kro(sw);
        if (krw <= 0) return 0;
        double lo = kro / _muO, lw = krw / _muW;
        double f = (1 - _gravity * lo) / (1 + lo / lw);
        return Math.Clamp(f, 0, 1);
    }

    /// <summary>Derivative dfw/dSw by central differences.</summary>
    public double DFw(double sw, double h = 1e-5)
    {
        double a = Math.Max(_kr.Swc, sw - h), b = Math.Min(1 - _kr.Sor, sw + h);
        return (Fw(b) - Fw(a)) / (b - a);
    }

    /// <summary>Sampled fractional flow curve.</summary>
    public (double[] Sw, double[] Fw) Curve(int points = 101)
    {
        var s = new double[points]; var f = new double[points];
        for (int i = 0; i < points; i++)
        {
            s[i] = _kr.Swc + (1 - _kr.Swc - _kr.Sor) * i / (points - 1);
            f[i] = Fw(s[i]);
        }
        return (s, f);
    }

    /// <summary>Welge tangent from (Swi, 0): maximize fw(Sw)/(Sw − Swi) → front saturation, then recovery vs PV injected.</summary>
    /// <param name="initialWaterSaturation">Initial water saturation (defaults to Swc).</param>
    /// <param name="maxPvInjected">End of the recovery curve, PV.</param>
    /// <param name="points">Points on the post-breakthrough curve.</param>
    public BuckleyLeverettResult Welge(double? initialWaterSaturation = null, double maxPvInjected = 5, int points = 100)
    {
        double swi = initialWaterSaturation ?? _kr.Swc;
        double smax = 1 - _kr.Sor;
        double best = -1, swf = swi;
        const int N = 4000;
        for (int i = 1; i <= N; i++)
        {
            double s = swi + (smax - swi) * i / N;
            double slope = Fw(s) / (s - swi);
            if (slope > best) { best = slope; swf = s; }
        }
        // refine with golden section on the tangency
        double lo = Math.Max(swi + 1e-6, swf - (smax - swi) / N), hi = Math.Min(smax, swf + (smax - swi) / N);
        swf = OilGas.Numerics.Optimize.GoldenSection(s => -Fw(s) / (s - swi), lo, hi, 1e-10);
        double fwf = Fw(swf);
        double tdBt = (swf - swi) / fwf; // 1/slope
        double swBarBt = swi + tdBt;     // S̄w = Swi + Qi·(1 − 0)
        double oil0 = 1 - swi;
        double rBt = (swBarBt - swi) / oil0;
        var pv = new List<double> { 0, tdBt }; var rec = new List<double> { 0, rBt }; var wc = new List<double> { 0, fwf };
        for (int i = 1; i <= points; i++)
        {
            double s = swf + (smax - swf) * i / points;
            double d = DFw(s);
            if (d <= 1e-12) continue;
            double qi = 1 / d;
            if (qi > maxPvInjected) { break; }
            if (qi <= pv[^1]) continue;
            double sbar = s + (1 - Fw(s)) * qi;
            pv.Add(qi); rec.Add((sbar - swi) / oil0); wc.Add(Fw(s));
        }
        return new BuckleyLeverettResult(swf, fwf, swBarBt, tdBt, rBt, pv.ToArray(), rec.ToArray(), wc.ToArray());
    }

    /// <summary>Saturation profile Sw(xD) at a dimensionless time tD (PV injected) from the Buckley-Leverett solution xD = tD·fw′(Sw).</summary>
    public (double[] XD, double[] Sw) SaturationProfile(double tD, double? initialWaterSaturation = null, int points = 100)
    {
        var w = Welge(initialWaterSaturation);
        double swi = initialWaterSaturation ?? _kr.Swc, smax = 1 - _kr.Sor;
        var xs = new List<double>(); var ss = new List<double>();
        for (int i = 0; i <= points; i++)
        {
            double s = smax - (smax - w.FrontSaturation) * i / points;
            double x = tD * DFw(s);
            if (x > 1) continue;
            xs.Add(x); ss.Add(s);
        }
        double xf = tD * DFw(w.FrontSaturation);
        if (xf <= 1) { xs.Add(xf); ss.Add(swi); xs.Add(1); ss.Add(swi); }
        return (xs.ToArray(), ss.ToArray());
    }
}
