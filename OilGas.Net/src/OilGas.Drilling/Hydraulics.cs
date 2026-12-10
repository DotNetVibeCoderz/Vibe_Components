namespace OilGas.Drilling;

/// <summary>Drilling fluid rheological model.</summary>
public enum RheologyModel
{
    /// <summary>Newtonian fluid (viscosity = PV).</summary>
    Newtonian,
    /// <summary>Bingham plastic: τ = τy + μp·γ̇.</summary>
    BinghamPlastic,
    /// <summary>Power law (Ostwald-de Waele): τ = K·γ̇ⁿ.</summary>
    PowerLaw,
    /// <summary>Herschel-Bulkley (yield power law): τ = τ0 + K·γ̇ⁿ.</summary>
    HerschelBulkley,
}

/// <summary>
/// Drilling fluid description in field units. PV in cP, YP and τ0 in lbf/100 ft², K in equivalent cP (dyne·sⁿ/cm² × 100).
/// </summary>
public sealed record DrillingFluid(RheologyModel Model, double DensityPpg, double PlasticViscosityCp = 0, double YieldPointLbf100Ft2 = 0,
    double FlowIndexN = 1, double ConsistencyKEqCp = 0, double YieldStressLbf100Ft2 = 0)
{
    /// <summary>Bingham plastic from Fann 600/300 readings: PV = θ600 − θ300, YP = θ300 − PV.</summary>
    public static DrillingFluid BinghamFromFann(double mudWeightPpg, double theta600, double theta300) =>
        new(RheologyModel.BinghamPlastic, mudWeightPpg, theta600 - theta300, 2 * theta300 - theta600);

    /// <summary>Power-law from Fann readings: n = 3.32·log(θ600/θ300), K = 510·θ300/511ⁿ.</summary>
    public static DrillingFluid PowerLawFromFann(double mudWeightPpg, double theta600, double theta300)
    {
        double n = 3.32 * Math.Log10(theta600 / theta300);
        return new(RheologyModel.PowerLaw, mudWeightPpg, theta600 - theta300, 2 * theta300 - theta600, n, 510 * theta300 / Math.Pow(511, n));
    }

    /// <summary>Herschel-Bulkley from Fann readings with τ0 ≈ θ3: n = 3.32·log[(θ600−τ0)/(θ300−τ0)], K = 510(θ300−τ0)/511ⁿ.</summary>
    public static DrillingFluid HerschelBulkleyFromFann(double mudWeightPpg, double theta600, double theta300, double theta3)
    {
        double t0 = theta3;
        double n = 3.32 * Math.Log10((theta600 - t0) / (theta300 - t0));
        return new(RheologyModel.HerschelBulkley, mudWeightPpg, theta600 - theta300, 2 * theta300 - theta600, n,
            510 * (theta300 - t0) / Math.Pow(511, n), t0);
    }
}

/// <summary>Frictional pressure loss result for a pipe or annular section.</summary>
public readonly record struct FlowLoss(double VelocityFtPerSec, double ReynoldsNumber, double CriticalReynolds, bool IsTurbulent,
    double GradientPsiPerFt, double PressureLossPsi);

/// <summary>Bit hydraulics summary.</summary>
public readonly record struct BitHydraulics(double TfaIn2, double PressureDropPsi, double JetVelocityFtPerSec, double HydraulicHorsepower,
    double HsiHpPerIn2, double ImpactForceLbf);

/// <summary>Optimum nozzle selection result.</summary>
public sealed record NozzleOptimization(string Criterion, double FlowRateGpm, double ParasiticLossPsi, double BitPressureDropPsi,
    double TfaIn2, double[] NozzleSizes32nds);

/// <summary>Annulus section (hole or casing ID vs pipe OD).</summary>
public readonly record struct AnnulusSection(double HoleIdIn, double PipeOdIn, double LengthFt);

/// <summary>Pipe (drill string bore) section.</summary>
public readonly record struct PipeSection(double IdIn, double LengthFt);

/// <summary>Full circulating-system hydraulics report.</summary>
public sealed record HydraulicsReport(FlowLoss[] PipeLosses, FlowLoss[] AnnulusLosses, BitHydraulics Bit, double SurfaceLossPsi,
    double PipeLossPsi, double AnnulusLossPsi, double StandpipePressurePsi, double EcdPpg, double PercentAtBit);

/// <summary>Surge/swab result.</summary>
public readonly record struct SurgeSwabResult(double EffectiveAnnularVelocityFtPerSec, double PressureChangePsi, double SurgeEmwPpg, double SwabEmwPpg);

/// <summary>
/// Drilling hydraulics in API field units (Bourgoyne et al., Applied Drilling Engineering ch. 4; API RP 13D):
/// Newtonian, Bingham plastic and power-law (Dodge-Metzner turbulence) pressure losses, Herschel-Bulkley laminar flow
/// by exact Rabinowitsch-Mooney / slot integration, bit nozzle hydraulics, nozzle optimization, ECD and Burkhardt surge/swab.
/// </summary>
public static class Hydraulics
{
    /// <summary>Discharge coefficient of bit nozzles.</summary>
    public const double NozzleCd = 0.95;

    /// <summary>Mean velocity in a pipe, ft/s: v = q/(2.448·d²).</summary>
    public static double PipeVelocity(double flowGpm, double idIn) => flowGpm / (2.448 * idIn * idIn);

    /// <summary>Mean annular velocity, ft/s: v = q/[2.448·(d2² − d1²)].</summary>
    public static double AnnularVelocity(double flowGpm, double holeIn, double pipeOdIn) => flowGpm / (2.448 * (holeIn * holeIn - pipeOdIn * pipeOdIn));

    /// <summary>Frictional pressure loss inside a pipe.</summary>
    public static FlowLoss PipeLoss(DrillingFluid f, double flowGpm, double idIn, double lengthFt)
    {
        double v = PipeVelocity(flowGpm, idIn), rho = f.DensityPpg, d = idIn;
        double re, reC, g; bool turb;
        switch (f.Model)
        {
            case RheologyModel.Newtonian:
                re = 928 * rho * v * d / f.PlasticViscosityCp; reC = 2100; turb = re > reC;
                g = turb ? 0.0791 / Math.Pow(re, 0.25) * rho * v * v / (25.8 * d) : f.PlasticViscosityCp * v / (1500 * d * d);
                break;
            case RheologyModel.BinghamPlastic:
            {
                double mua = f.PlasticViscosityCp + 6.66 * f.YieldPointLbf100Ft2 * d / v;
                re = 928 * rho * v * d / mua; reC = 2100; turb = re > reC;
                g = turb ? Math.Pow(rho, 0.75) * Math.Pow(v, 1.75) * Math.Pow(f.PlasticViscosityCp, 0.25) / (1800 * Math.Pow(d, 1.25))
                         : f.PlasticViscosityCp * v / (1500 * d * d) + f.YieldPointLbf100Ft2 / (225 * d);
                break;
            }
            case RheologyModel.PowerLaw:
            {
                double n = f.FlowIndexN, k = f.ConsistencyKEqCp;
                re = 89100 * rho * Math.Pow(v, 2 - n) / k * Math.Pow(0.0416 * d / (3 + 1 / n), n);
                reC = 3470 - 1370 * n; turb = re > reC;
                g = turb ? DodgeMetzner(re, n) * rho * v * v / (25.8 * d)
                         : k * Math.Pow(v, n) * Math.Pow((3 + 1 / n) / 0.0416, n) / (144000 * Math.Pow(d, 1 + n));
                break;
            }
            default:
                (re, reC, turb, g) = HerschelBulkley(f, v, d, annulus: false);
                break;
        }
        return new FlowLoss(v, re, reC, turb, g, g * lengthFt);
    }

    /// <summary>Frictional pressure loss in a concentric annulus.</summary>
    public static FlowLoss AnnulusLoss(DrillingFluid f, double flowGpm, double holeIdIn, double pipeOdIn, double lengthFt)
    {
        double v = AnnularVelocity(flowGpm, holeIdIn, pipeOdIn), rho = f.DensityPpg, dh = holeIdIn - pipeOdIn;
        double re, reC, g; bool turb;
        switch (f.Model)
        {
            case RheologyModel.Newtonian:
                re = 757 * rho * v * dh / f.PlasticViscosityCp; reC = 2100; turb = re > reC;
                g = turb ? 0.0791 / Math.Pow(re, 0.25) * rho * v * v / (21.1 * dh) : f.PlasticViscosityCp * v / (1000 * dh * dh);
                break;
            case RheologyModel.BinghamPlastic:
            {
                double mua = f.PlasticViscosityCp + 5 * f.YieldPointLbf100Ft2 * dh / v;
                re = 757 * rho * v * dh / mua; reC = 2100; turb = re > reC;
                g = turb ? Math.Pow(rho, 0.75) * Math.Pow(v, 1.75) * Math.Pow(f.PlasticViscosityCp, 0.25) / (1396 * Math.Pow(dh, 1.25))
                         : f.PlasticViscosityCp * v / (1000 * dh * dh) + f.YieldPointLbf100Ft2 / (200 * dh);
                break;
            }
            case RheologyModel.PowerLaw:
            {
                double n = f.FlowIndexN, k = f.ConsistencyKEqCp;
                re = 109000 * rho * Math.Pow(v, 2 - n) / k * Math.Pow(0.0208 * dh / (2 + 1 / n), n);
                reC = 3470 - 1370 * n; turb = re > reC;
                g = turb ? DodgeMetzner(re, n) * rho * v * v / (21.1 * dh)
                         : k * Math.Pow(v, n) * Math.Pow((2 + 1 / n) / 0.0208, n) / (144000 * Math.Pow(dh, 1 + n));
                break;
            }
            default:
                (re, reC, turb, g) = HerschelBulkley(f, v, dh, annulus: true, holeIn: holeIdIn, pipeIn: pipeOdIn);
                break;
        }
        return new FlowLoss(v, re, reC, turb, g, g * lengthFt);
    }

    /// <summary>Dodge-Metzner Fanning friction factor for power-law fluids: 1/√f = 4/n^0.75·log(Re·f^(1−n/2)) − 0.395/n^1.2.</summary>
    public static double DodgeMetzner(double re, double n)
    {
        double f = 0.005;
        for (int i = 0; i < 100; i++)
        {
            double inv = 4.0 / Math.Pow(n, 0.75) * Math.Log10(re * Math.Pow(f, 1 - n / 2)) - 0.395 / Math.Pow(n, 1.2);
            double fn = 1.0 / (inv * inv);
            if (Math.Abs(fn - f) < 1e-10) return fn;
            f = 0.5 * (f + fn);
        }
        return f;
    }

    // SI conversions
    private const double PpgToKgM3 = 119.826427;
    private const double InToM = 0.0254;
    private const double Lbf100Ft2ToPa = 0.47880259;
    private const double PaPerMToPsiPerFt = 1.0 / 22620.6;

    private static (double re, double reC, bool turb, double gradPsiFt) HerschelBulkley(DrillingFluid f, double vFtS, double dIn, bool annulus,
        double holeIn = 0, double pipeIn = 0)
    {
        double rho = f.DensityPpg * PpgToKgM3, v = vFtS * 0.3048, n = f.FlowIndexN;
        double k = f.ConsistencyKEqCp / 1000.0; // eq cP → Pa·sⁿ
        double t0 = f.YieldStressLbf100Ft2 * Lbf100Ft2ToPa;
        double gamma(double tau) => tau <= t0 ? 0 : Math.Pow((tau - t0) / k, 1 / n);
        double tw, grad, dHyd, nominalShear;
        if (!annulus)
        {
            double R = dIn * InToM / 2, Q = v * Math.PI * R * R;
            double target = Q / (Math.PI * R * R * R);
            tw = SolveWallStress(t => Integrate(gamma, t0, t, 2) / (t * t * t), target, t0);
            grad = 2 * tw / R;
            dHyd = 2 * R; nominalShear = 8 * v / dHyd;
        }
        else
        {
            double d2 = holeIn * InToM, d1 = pipeIn * InToM;
            double B = (d2 - d1) / 4, W = Math.PI * (d2 + d1) / 2;
            double area = Math.PI / 4 * (d2 * d2 - d1 * d1);
            double q = v * area / W;
            double target = q / (2 * B * B);
            tw = SolveWallStress(t => Integrate(gamma, t0, t, 1) / (t * t), target, t0);
            grad = tw / B;
            dHyd = 0.816 * (d2 - d1); nominalShear = 12 * v / (d2 - d1);
        }
        double muEff = tw / nominalShear;
        double re = rho * v * dHyd / muEff;
        double reC = 3470 - 1370 * n;
        bool turb = re > reC;
        if (turb)
        {
            double ff = DodgeMetzner(re, n);
            grad = Math.Max(grad, 2 * ff * rho * v * v / dHyd);
        }
        return (re, reC, turb, grad * PaPerMToPsiPerFt);
    }

    private static double Integrate(Func<double, double> gamma, double t0, double tw, int power)
    {
        if (tw <= t0) return 0;
        const int N = 200;
        double h = (tw - t0) / N, s = 0;
        for (int i = 0; i <= N; i++)
        {
            double t = t0 + i * h;
            double val = Math.Pow(t, power) * gamma(t);
            s += (i == 0 || i == N ? 1 : (i % 2 == 1 ? 4 : 2)) * val;
        }
        return s * h / 3;
    }

    private static double SolveWallStress(Func<double, double> flowFn, double target, double t0)
    {
        double lo = Math.Max(t0, 1e-9), hi = Math.Max(2 * t0, 1.0);
        while (flowFn(hi) < target) hi *= 2;
        for (int i = 0; i < 100; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (flowFn(mid) < target) lo = mid; else hi = mid;
            if (hi - lo < 1e-10 * hi) break;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>Total flow area of nozzles given in 1/32 in, in².</summary>
    public static double TotalFlowArea(ReadOnlySpan<double> nozzles32nds)
    {
        double a = 0;
        foreach (var d in nozzles32nds) a += Math.PI / 4 * (d / 32) * (d / 32);
        return a;
    }

    /// <summary>Bit hydraulics: ΔP = 8.311e-5·ρ·q²/(Cd²·A²), vn = 0.3208·q/A, HHP = ΔP·q/1714, Fj = 0.01823·Cd·q·√(ρ·ΔP).</summary>
    public static BitHydraulics Bit(double mudWeightPpg, double flowGpm, double tfaIn2, double bitDiameterIn = 8.5)
    {
        double dp = 8.311e-5 * mudWeightPpg * flowGpm * flowGpm / (NozzleCd * NozzleCd * tfaIn2 * tfaIn2);
        double vn = 0.3208 * flowGpm / tfaIn2;
        double hhp = dp * flowGpm / 1714;
        double fj = 0.01823 * NozzleCd * flowGpm * Math.Sqrt(mudWeightPpg * dp);
        return new BitHydraulics(tfaIn2, dp, vn, hhp, hhp / (Math.PI / 4 * bitDiameterIn * bitDiameterIn), fj);
    }

    /// <summary>
    /// Optimum bit hydraulics (Bourgoyne §4.13). Parasitic losses follow Δpd = c·qᵐ calibrated from one measurement.
    /// Max bit hydraulic horsepower: Δpd = Pmax/(m+1); max jet impact force: Δpd = 2·Pmax/(m+2).
    /// </summary>
    public static NozzleOptimization OptimizeNozzles(double maxPumpPressurePsi, double measuredFlowGpm, double measuredParasiticLossPsi,
        double mudWeightPpg, bool maximizeImpactForce = false, double minFlowGpm = 0, double maxFlowGpm = double.MaxValue,
        int nozzleCount = 3, double m = 1.75)
    {
        double dpdOpt = maximizeImpactForce ? 2 * maxPumpPressurePsi / (m + 2) : maxPumpPressurePsi / (m + 1);
        double c = measuredParasiticLossPsi / Math.Pow(measuredFlowGpm, m);
        double q = Math.Pow(dpdOpt / c, 1 / m);
        q = Math.Clamp(q, minFlowGpm, maxFlowGpm);
        double dpd = c * Math.Pow(q, m);
        double dpBit = maxPumpPressurePsi - dpd;
        if (dpBit <= 0) throw new ArgumentException("Parasitic loss exceeds maximum pump pressure at the selected flow rate.");
        double tfa = Math.Sqrt(8.311e-5 * mudWeightPpg * q * q / (NozzleCd * NozzleCd * dpBit));
        double dn = 32 * Math.Sqrt(4 * tfa / (Math.PI * nozzleCount));
        var sizes = new double[nozzleCount];
        Array.Fill(sizes, dn);
        return new NozzleOptimization(maximizeImpactForce ? "Max jet impact force" : "Max bit hydraulic horsepower", q, dpd, dpBit, tfa, sizes);
    }

    /// <summary>Equivalent circulating density, ppg: ECD = MW + ΣΔp_annulus/(0.052·TVD).</summary>
    public static double Ecd(double mudWeightPpg, double annulusLossPsi, double tvdFt) => mudWeightPpg + annulusLossPsi / (0.052 * tvdFt);

    /// <summary>Hydrostatic pressure, psi = 0.052·MW·TVD.</summary>
    public static double Hydrostatic(double mudWeightPpg, double tvdFt) => 0.052 * mudWeightPpg * tvdFt;

    /// <summary>Full circulating system: surface + string + bit + annulus, ECD at <paramref name="tvdFt"/>.</summary>
    public static HydraulicsReport Circulate(DrillingFluid fluid, double flowGpm, IReadOnlyList<PipeSection> pipe, IReadOnlyList<AnnulusSection> annulus,
        ReadOnlySpan<double> nozzles32nds, double tvdFt, double surfaceLossPsi = 50, double bitDiameterIn = 8.5)
    {
        var pl = new FlowLoss[pipe.Count]; var al = new FlowLoss[annulus.Count];
        double sp = 0, sa = 0;
        for (int i = 0; i < pl.Length; i++) { pl[i] = PipeLoss(fluid, flowGpm, pipe[i].IdIn, pipe[i].LengthFt); sp += pl[i].PressureLossPsi; }
        for (int i = 0; i < al.Length; i++) { al[i] = AnnulusLoss(fluid, flowGpm, annulus[i].HoleIdIn, annulus[i].PipeOdIn, annulus[i].LengthFt); sa += al[i].PressureLossPsi; }
        var bit = Bit(fluid.DensityPpg, flowGpm, TotalFlowArea(nozzles32nds), bitDiameterIn);
        double spp = surfaceLossPsi + sp + bit.PressureDropPsi + sa;
        return new HydraulicsReport(pl, al, bit, surfaceLossPsi, sp, sa, spp, Ecd(fluid.DensityPpg, sa, tvdFt), 100 * bit.PressureDropPsi / spp);
    }

    /// <summary>
    /// Surge/swab pressure (Burkhardt 1961): effective annular velocity v = vp·[d1²/(d2²−d1²) + Kc] (closed end) or
    /// vp·[(d1²−di²)/(d2²−d1²+di²) + Kc] (open end), maximum pipe speed = 1.5 × average; loss computed with the fluid model.
    /// </summary>
    public static SurgeSwabResult SurgeSwab(DrillingFluid fluid, double pipeSpeedFtPerMin, double pipeOdIn, double pipeIdIn, double holeIdIn,
        double lengthFt, double tvdFt, bool closedEnd = true, double clingingConstant = 0.45)
    {
        double vp = 1.5 * pipeSpeedFtPerMin / 60.0;
        double d1 = pipeOdIn, d2 = holeIdIn, di = pipeIdIn;
        double ratio = closedEnd ? d1 * d1 / (d2 * d2 - d1 * d1) : (d1 * d1 - di * di) / (d2 * d2 - d1 * d1 + di * di);
        double ve = vp * (ratio + clingingConstant);
        double q = ve * 2.448 * (d2 * d2 - d1 * d1);
        var loss = AnnulusLoss(fluid, q, d2, d1, lengthFt);
        double emw = loss.PressureLossPsi / (0.052 * tvdFt);
        return new SurgeSwabResult(ve, loss.PressureLossPsi, fluid.DensityPpg + emw, fluid.DensityPpg - emw);
    }
}
