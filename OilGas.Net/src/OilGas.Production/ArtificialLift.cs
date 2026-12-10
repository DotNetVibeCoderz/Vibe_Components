using OilGas.Numerics;
using OilGas.Thermo;

namespace OilGas.Production;

// ============================================================ ESP ============================================================

/// <summary>
/// Single-stage ESP catalog curve at base frequency. Head is a quadratic through shut-off, best-efficiency point (BEP) and
/// maximum rate; efficiency is a parabola peaking at the BEP. Affinity laws give other frequencies.
/// </summary>
/// <param name="BepRateBblD">Rate at best efficiency point, bbl/d.</param>
/// <param name="BepHeadPerStageFt">Head per stage at BEP, ft.</param>
/// <param name="ShutoffHeadPerStageFt">Head per stage at zero flow, ft.</param>
/// <param name="MaxRateBblD">Rate at zero head, bbl/d.</param>
/// <param name="BepEfficiency">Pump efficiency at BEP (fraction).</param>
/// <param name="BaseFrequencyHz">Catalog frequency, Hz.</param>
public sealed record EspPumpCurve(double BepRateBblD, double BepHeadPerStageFt, double ShutoffHeadPerStageFt, double MaxRateBblD,
    double BepEfficiency = 0.65, double BaseFrequencyHz = 60)
{
    /// <summary>Head per stage (ft) at a rate.</summary>
    public double HeadPerStageFt(double rateBblD)
    {
        // H = H0 + a q + b q² through (qb, Hb) and (qmax, 0)
        double h0 = ShutoffHeadPerStageFt, qb = BepRateBblD, hb = BepHeadPerStageFt, qm = MaxRateBblD;
        double det = qb * qm * qm - qm * qb * qb;
        double a = ((hb - h0) * qm * qm - (0 - h0) * qb * qb) / det;
        double b = (qb * (0 - h0) - qm * (hb - h0)) / det;
        return Math.Max(0, h0 + a * rateBblD + b * rateBblD * rateBblD);
    }

    /// <summary>Pump efficiency at a rate (parabolic, zero at q = 0 and q = 2·qBEP).</summary>
    public double Efficiency(double rateBblD)
    {
        double r = rateBblD / BepRateBblD;
        return Math.Max(0.01, BepEfficiency * r * (2 - r));
    }

    /// <summary>Brake horsepower per stage: BHP = 7.368e-6·q·H·SG/η.</summary>
    public double BrakeHpPerStage(double rateBblD, double specificGravity) =>
        7.368e-6 * rateBblD * HeadPerStageFt(rateBblD) * specificGravity / Efficiency(rateBblD);

    /// <summary>Curve scaled to another frequency by the affinity laws (q ∝ f, H ∝ f²).</summary>
    public EspPumpCurve AtFrequency(double frequencyHz)
    {
        double r = frequencyHz / BaseFrequencyHz;
        return new EspPumpCurve(BepRateBblD * r, BepHeadPerStageFt * r * r, ShutoffHeadPerStageFt * r * r, MaxRateBblD * r, BepEfficiency, frequencyHz);
    }
}

/// <summary>ESP design inputs.</summary>
/// <param name="TargetRateBblD">Design total liquid rate, bbl/d.</param>
/// <param name="PumpDepthFt">Pump setting depth (TVD = MD assumed), ft.</param>
/// <param name="PumpIntakePressurePsia">Pump intake pressure at design rate, psia.</param>
/// <param name="WellheadPressurePsia">Required wellhead (tubing) pressure, psia.</param>
/// <param name="FluidSpecificGravity">Produced-fluid composite specific gravity.</param>
/// <param name="TubingInnerDiameterIn">Tubing ID, in.</param>
/// <param name="Pump">Selected pump curve.</param>
/// <param name="HazenWilliamsC">Hazen-Williams C (120 new steel, 94 old).</param>
/// <param name="MotorDesignMargin">Motor HP margin over pump BHP (default 1.15).</param>
public sealed record EspDesignInput(double TargetRateBblD, double PumpDepthFt, double PumpIntakePressurePsia, double WellheadPressurePsia,
    double FluidSpecificGravity, double TubingInnerDiameterIn, EspPumpCurve Pump, double HazenWilliamsC = 120, double MotorDesignMargin = 1.15);

/// <summary>ESP design result.</summary>
/// <param name="NetVerticalLiftFt">Net vertical lift Hd = pump depth − fluid level above pump, ft.</param>
/// <param name="FrictionLossFt">Tubing friction head, ft.</param>
/// <param name="TubingHeadFt">Wellhead pressure head, ft.</param>
/// <param name="TotalDynamicHeadFt">TDH = Hd + Ft + Ht, ft.</param>
/// <param name="HeadPerStageFt">Head per stage at design rate, ft.</param>
/// <param name="Stages">Number of stages (rounded up).</param>
/// <param name="PumpEfficiency">Pump efficiency at design rate.</param>
/// <param name="HydraulicHp">Hydraulic horsepower.</param>
/// <param name="BrakeHp">Pump brake horsepower.</param>
/// <param name="MotorHp">Required motor nameplate horsepower (with margin).</param>
/// <param name="WithinRecommendedRange">True if the design rate is 70–130 % of BEP rate.</param>
public sealed record EspDesignResult(double NetVerticalLiftFt, double FrictionLossFt, double TubingHeadFt, double TotalDynamicHeadFt,
    double HeadPerStageFt, int Stages, double PumpEfficiency, double HydraulicHp, double BrakeHp, double MotorHp, bool WithinRecommendedRange);

/// <summary>Electrical submersible pump sizing (classic TDH method, e.g. Centrilift/Baker Hughes "nine steps").</summary>
public static class EspDesign
{
    /// <summary>
    /// Hazen-Williams friction head, ft per 100 ft: hf = 0.2083·(100/C)^1.852·Q^1.852/d^4.8655 with Q in gpm (bbl/d ÷ 34.2857), d in inches.
    /// </summary>
    public static double HazenWilliamsFtPer100Ft(double rateBblD, double innerDiameterIn, double c = 120)
    {
        double gpm = rateBblD / 34.2857;
        return 0.2083 * Math.Pow(100 / c, 1.852) * Math.Pow(gpm, 1.852) / Math.Pow(innerDiameterIn, 4.8655);
    }

    /// <summary>Sizes an ESP for the design rate.</summary>
    public static EspDesignResult Design(EspDesignInput input)
    {
        double grad = 0.433 * input.FluidSpecificGravity;
        double fluidAbovePump = Math.Max(0, (input.PumpIntakePressurePsia - 14.696) / grad);
        double hd = input.PumpDepthFt - fluidAbovePump;
        double ft = HazenWilliamsFtPer100Ft(input.TargetRateBblD, input.TubingInnerDiameterIn, input.HazenWilliamsC) * input.PumpDepthFt / 100.0;
        double ht = Math.Max(0, input.WellheadPressurePsia - 14.696) / grad;
        double tdh = hd + ft + ht;
        double hs = input.Pump.HeadPerStageFt(input.TargetRateBblD);
        if (hs <= 0) throw new InvalidOperationException("Design rate is beyond the pump's maximum rate.");
        int stages = (int)Math.Ceiling(tdh / hs);
        double eff = input.Pump.Efficiency(input.TargetRateBblD);
        double hhp = 7.368e-6 * input.TargetRateBblD * tdh * input.FluidSpecificGravity;
        double bhp = stages * input.Pump.BrakeHpPerStage(input.TargetRateBblD, input.FluidSpecificGravity);
        double ratio = input.TargetRateBblD / input.Pump.BepRateBblD;
        return new EspDesignResult(hd, ft, ht, tdh, hs, stages, eff, hhp, bhp, bhp * input.MotorDesignMargin, ratio is >= 0.7 and <= 1.3);
    }
}

// ============================================================ Gas lift ============================================================

/// <summary>Continuous gas-lift design result.</summary>
/// <param name="TargetLiquidRateStbD">Design liquid rate, STB/d.</param>
/// <param name="FlowingBottomholePressurePsia">pwf from the IPR at the design rate, psia.</param>
/// <param name="BalancePointDepthFt">Measured depth where tubing pressure equals casing gas pressure, ft.</param>
/// <param name="InjectionDepthFt">Measured depth of the operating valve (balance point less the valve Δp), ft.</param>
/// <param name="TubingPressureAtInjectionPsia">Tubing pressure at the injection point, psia.</param>
/// <param name="CasingPressureAtInjectionPsia">Casing (injection gas) pressure at the injection point, psia.</param>
/// <param name="FormationGlrScfStb">Formation gas-liquid ratio, scf/STB.</param>
/// <param name="RequiredTotalGlrScfStb">Total GLR above the valve required to reach the wellhead pressure, scf/STB.</param>
/// <param name="InjectionGasRateMscfD">Required lift-gas injection rate, Mscf/d.</param>
/// <param name="Feasible">False if the design cannot be achieved with the available injection pressure/GLR range.</param>
/// <param name="Message">Explanation.</param>
public sealed record GasLiftDesignResult(double TargetLiquidRateStbD, double FlowingBottomholePressurePsia, double BalancePointDepthFt,
    double InjectionDepthFt, double TubingPressureAtInjectionPsia, double CasingPressureAtInjectionPsia, double FormationGlrScfStb,
    double RequiredTotalGlrScfStb, double InjectionGasRateMscfD, bool Feasible, string Message);

/// <summary>Continuous-flow gas lift: injection depth (point of balance) and required GLR/injection rate using the VLP traverse.</summary>
public static class GasLift
{
    /// <summary>
    /// Casing gas pressure at vertical depth for a static gas column, with average Z (Dranchuk-Abou-Kassem) iterated on average p, T.
    /// </summary>
    public static double CasingPressureAtDepthPsia(double surfaceInjectionPressurePsia, double gasSpecificGravity, double verticalDepthFt,
        double surfaceTemperatureF, double depthTemperatureF)
    {
        double tAvg = 0.5 * (surfaceTemperatureF + depthTemperatureF);
        double p = surfaceInjectionPressurePsia;
        for (int i = 0; i < 4; i++)
        {
            double z = GasPvt.ZFactor(0.5 * (surfaceInjectionPressurePsia + p), tAvg, gasSpecificGravity);
            p = OilGas.Physics.Hydrostatics.GasColumnPressurePsia(surfaceInjectionPressurePsia, gasSpecificGravity, verticalDepthFt, tAvg, z);
        }
        return p;
    }

    /// <summary>
    /// Designs continuous gas lift for a target liquid rate: (1) pwf from IPR; (2) traverse up from the perforations with formation GLR;
    /// (3) injection depth where tubing pressure = casing pressure − valve Δp; (4) search the total GLR such that the traverse from the
    /// wellhead down to the injection depth reproduces the tubing pressure there.
    /// </summary>
    /// <param name="well">Well system (IPR, fluid, tubing, correlation, wellhead conditions).</param>
    /// <param name="targetLiquidRateStbD">Design liquid rate, STB/d.</param>
    /// <param name="surfaceInjectionPressurePsia">Available surface injection (casing) pressure, psia.</param>
    /// <param name="injectionGasSpecificGravity">Lift gas specific gravity.</param>
    /// <param name="valvePressureDropPsi">Design pressure differential across the operating valve, psi.</param>
    /// <param name="maxGlrScfStb">Upper bound of total GLR to search, scf/STB.</param>
    public static GasLiftDesignResult Design(WellSystem well, double targetLiquidRateStbD, double surfaceInjectionPressurePsia,
        double injectionGasSpecificGravity = 0.65, double valvePressureDropPsi = 100, double maxGlrScfStb = 10000)
    {
        double q = targetLiquidRateStbD;
        double pwf = well.Inflow.FlowingPressure(q);
        var rates = well.RatesFor(q);
        double glrForm = rates.GasLiquidRatioScfStb;
        if (pwf <= 14.696)
            return new GasLiftDesignResult(q, pwf, double.NaN, double.NaN, double.NaN, double.NaN, glrForm, double.NaN, double.NaN, false,
                "Target rate exceeds the reservoir deliverability (AOF).");

        var trav = well.Traverse;
        var tub = well.Tubing;
        double sinT = Math.Sin(tub.AngleFromHorizontalDeg * Math.PI / 180);
        double TAt(double md) => well.WellheadTemperatureF + (well.BottomholeTemperatureF - well.WellheadTemperatureF) * md / tub.LengthFt;
        double Pcas(double md) => CasingPressureAtDepthPsia(surfaceInjectionPressurePsia, injectionGasSpecificGravity, md * sinT, well.WellheadTemperatureF, TAt(md));

        var up = trav.Run(rates, pwf, tub.LengthFt, 0, well.WellheadTemperatureF, well.BottomholeTemperatureF);
        double FindCrossing(double dp)
        {
            var pts = up.Points;
            double prevMd = pts[0].MeasuredDepthFt, prevD = pts[0].PressurePsia - (Pcas(prevMd) - dp);
            if (prevD <= 0) return prevMd;
            for (int i = 1; i < pts.Count; i++)
            {
                double md = pts[i].MeasuredDepthFt;
                double d = pts[i].PressurePsia - (Pcas(md) - dp);
                if (d <= 0) return md + (prevMd - md) * (-d) / (prevD - d);
                prevMd = md; prevD = d;
            }
            return double.NaN;
        }
        double balance = FindCrossing(0);
        double injMd = FindCrossing(valvePressureDropPsi);
        if (double.IsNaN(injMd))
            return new GasLiftDesignResult(q, pwf, balance, double.NaN, double.NaN, double.NaN, glrForm, double.NaN, double.NaN, false,
                "Injection pressure too low: no point of balance between tubing and casing pressures.");

        // tubing pressure at injection depth from the upward traverse (linear interpolation)
        double ptInj = InterpolateTraverse(up.Points, injMd);
        double pcInj = Pcas(injMd);

        double F(double glr)
        {
            var r = FlowRates.FromGlr(q, well.WaterCut, glr);
            return trav.Run(r, well.WellheadPressurePsia, 0, injMd, well.WellheadTemperatureF, well.BottomholeTemperatureF).OutletPressurePsia - ptInj;
        }

        double f0 = F(Math.Max(glrForm, 1));
        if (f0 <= 0)
            return new GasLiftDesignResult(q, pwf, balance, injMd, ptInj, pcInj, glrForm, glrForm, 0, true, "Well flows naturally at the target rate; no lift gas required.");

        double lo = Math.Max(glrForm, 1), flo = f0, hi = double.NaN;
        int steps = 24;
        for (int i = 1; i <= steps; i++)
        {
            double g = lo * Math.Pow(maxGlrScfStb / Math.Max(glrForm, 1), 1.0 / steps);
            double fg = F(g);
            if (fg <= 0) { hi = g; break; }
            if (fg > flo + 1e-6 && i > 2) break; // past the minimum-gradient GLR (friction dominated)
            lo = g; flo = fg;
        }
        if (double.IsNaN(hi))
            return new GasLiftDesignResult(q, pwf, balance, injMd, ptInj, pcInj, glrForm, double.NaN, double.NaN, false,
                "Even the optimum GLR cannot lift the target rate to the wellhead pressure.");
        double glrReq = Roots.Brent(F, lo, hi, tol: 0.5);
        double inj = (glrReq - glrForm) * q / 1000.0;
        return new GasLiftDesignResult(q, pwf, balance, injMd, ptInj, pcInj, glrForm, glrReq, inj, true, "OK");
    }

    private static double InterpolateTraverse(IReadOnlyList<TraversePoint> pts, double md)
    {
        for (int i = 1; i < pts.Count; i++)
        {
            double a = pts[i - 1].MeasuredDepthFt, b = pts[i].MeasuredDepthFt;
            if ((md - a) * (md - b) <= 0)
            {
                double w = Math.Abs(b - a) < 1e-12 ? 0 : (md - a) / (b - a);
                return pts[i - 1].PressurePsia + w * (pts[i].PressurePsia - pts[i - 1].PressurePsia);
            }
        }
        return pts[^1].PressurePsia;
    }
}

// ============================================================ Rod pump ============================================================

/// <summary>Sucker-rod pumping unit inputs.</summary>
/// <param name="PumpDepthFt">Pump depth (rod string length), ft.</param>
/// <param name="PlungerDiameterIn">Plunger diameter, in.</param>
/// <param name="StrokeLengthIn">Polished-rod stroke length S, in.</param>
/// <param name="StrokesPerMinute">Pumping speed N, spm.</param>
/// <param name="RodDiameterIn">Rod diameter (single taper), in.</param>
/// <param name="FluidSpecificGravity">Produced fluid specific gravity G.</param>
/// <param name="NetLiftFt">Net lift (dynamic fluid level depth), ft. Defaults to pump depth.</param>
/// <param name="TubingAnchored">Tubing anchored (no tubing stretch).</param>
/// <param name="TubingMetalAreaIn2">Tubing cross-sectional metal area, in² (2-7/8" = 1.812).</param>
/// <param name="VolumetricEfficiency">Pump volumetric efficiency.</param>
public sealed record RodPumpInput(double PumpDepthFt, double PlungerDiameterIn, double StrokeLengthIn, double StrokesPerMinute,
    double RodDiameterIn = 0.75, double FluidSpecificGravity = 1.0, double? NetLiftFt = null, bool TubingAnchored = true,
    double TubingMetalAreaIn2 = 1.812, double VolumetricEfficiency = 0.85);

/// <summary>Sucker-rod pumping results.</summary>
public sealed record RodPumpResult(
    double FluidLoadLbf,
    double RodWeightAirLbf,
    double RodWeightBuoyantLbf,
    double AccelerationFactor,
    double PeakPolishedRodLoadLbf,
    double MinimumPolishedRodLoadLbf,
    double CounterbalanceLbf,
    double PeakTorqueInLbf,
    double PolishedRodHp,
    double RodStretchIn,
    double TubingStretchIn,
    double OvertravelIn,
    double PlungerStrokeIn,
    double PumpDisplacementBblD,
    double ProductionRateBblD,
    double MaxRodStressPsi);

/// <summary>
/// Sucker-rod pump loads by the conventional (Mills acceleration factor / Craft &amp; Holden) method used before and alongside
/// API RP 11L: PPRL = Wf + Wr(1 + α), MPRL = Wr(1 − α − 0.127G), α = S·N²/70500; plunger stroke by Marsh-Coberly
/// (overtravel − rod and tubing stretch). Single-taper steel rods (E = 30e6 psi).
/// </summary>
public static class RodPump
{
    /// <summary>Elastic modulus of steel rods, psi.</summary>
    public const double SteelModulusPsi = 30.5e6;

    /// <summary>Steel sucker-rod weight including couplings, lb/ft ≈ 2.904·d² (API 11B: 3/4" = 1.634, 7/8" = 2.224).</summary>
    public static double RodWeightLbPerFt(double rodDiameterIn) => 2.904 * rodDiameterIn * rodDiameterIn;

    /// <summary>Pump constant: displacement = 0.1166·Sp·N·dp² bbl/d.</summary>
    public static double PumpDisplacementBblD(double plungerStrokeIn, double strokesPerMinute, double plungerDiameterIn) =>
        0.1166 * plungerStrokeIn * strokesPerMinute * plungerDiameterIn * plungerDiameterIn;

    /// <summary>Computes loads, torque, power, plunger stroke and displacement.</summary>
    public static RodPumpResult Analyze(RodPumpInput input)
    {
        double l = input.PumpDepthFt, g = input.FluidSpecificGravity, s = input.StrokeLengthIn, n = input.StrokesPerMinute;
        double h = input.NetLiftFt ?? l;
        double ap = Math.PI * input.PlungerDiameterIn * input.PlungerDiameterIn / 4;
        double ar = Math.PI * input.RodDiameterIn * input.RodDiameterIn / 4;
        double wr = RodWeightLbPerFt(input.RodDiameterIn) * l;
        double wrf = wr * (1 - 0.128 * g);
        double fo = 0.433 * g * h * ap;
        double wf = 0.433 * g * (h * ap - 0.294 * wr * h / l);
        double alpha = s * n * n / 70500;
        double pprl = wf + wr * (1 + alpha);
        double mprl = wr * (1 - alpha - 0.127 * g);
        double cbe = 0.5 * (pprl + mprl);
        double pt = (pprl - cbe) * s / 2;
        double prhp = (pprl - mprl) * s * n / 750000;
        double er = fo * l * 12 / (SteelModulusPsi * ar);
        double et = input.TubingAnchored ? 0 : fo * l * 12 / (SteelModulusPsi * input.TubingMetalAreaIn2);
        double ep = 40.8 * l * l * alpha / SteelModulusPsi;
        double sp = Math.Max(0, s + ep - er - et);
        double pd = PumpDisplacementBblD(sp, n, input.PlungerDiameterIn);
        return new RodPumpResult(fo, wr, wrf, alpha, pprl, mprl, cbe, pt, prhp, er, et, ep, sp, pd, pd * input.VolumetricEfficiency, pprl / ar);
    }
}

// ============================================================ PCP ============================================================

/// <summary>
/// Progressing cavity pump: Q = D·rpm·ηv(Δp), with volumetric efficiency decreasing linearly with differential pressure (slip),
/// hydraulic torque T = 0.0894·D·Δp (ft·lbf, D in bbl/d/rpm).
/// </summary>
/// <param name="DisplacementBblDPerRpm">Geometric displacement, bbl/d per rpm.</param>
/// <param name="RatedDifferentialPsi">Rated (maximum) differential pressure, psi.</param>
/// <param name="SlipFractionAtRated">Fractional slip at rated Δp (1 − ηv at rated pressure).</param>
/// <param name="FrictionTorqueFtLbf">Rotor/stator friction torque, ft·lbf.</param>
public sealed record ProgressingCavityPump(double DisplacementBblDPerRpm, double RatedDifferentialPsi, double SlipFractionAtRated = 0.2,
    double FrictionTorqueFtLbf = 50)
{
    /// <summary>Volumetric efficiency at a differential pressure.</summary>
    public double VolumetricEfficiency(double differentialPsi) =>
        Math.Clamp(1 - SlipFractionAtRated * differentialPsi / RatedDifferentialPsi, 0, 1);

    /// <summary>Delivered rate, bbl/d.</summary>
    public double Rate(double rpm, double differentialPsi) => DisplacementBblDPerRpm * rpm * VolumetricEfficiency(differentialPsi);

    /// <summary>Speed required for a target rate, rpm.</summary>
    public double RequiredRpm(double targetRateBblD, double differentialPsi) =>
        targetRateBblD / (DisplacementBblDPerRpm * Math.Max(1e-9, VolumetricEfficiency(differentialPsi)));

    /// <summary>Hydraulic torque T = 0.0894·D·Δp, ft·lbf.</summary>
    public double HydraulicTorqueFtLbf(double differentialPsi) => 0.08936 * DisplacementBblDPerRpm * differentialPsi;

    /// <summary>Total shaft torque (hydraulic + friction), ft·lbf.</summary>
    public double ShaftTorqueFtLbf(double differentialPsi) => HydraulicTorqueFtLbf(differentialPsi) + FrictionTorqueFtLbf;

    /// <summary>Shaft horsepower = T·rpm/5252.</summary>
    public double ShaftHp(double rpm, double differentialPsi) => ShaftTorqueFtLbf(differentialPsi) * rpm / 5252.0;

    /// <summary>Hydraulic horsepower = 1.7015e-5·q·Δp.</summary>
    public double HydraulicHp(double rpm, double differentialPsi) => 1.7015e-5 * Rate(rpm, differentialPsi) * differentialPsi;
}
