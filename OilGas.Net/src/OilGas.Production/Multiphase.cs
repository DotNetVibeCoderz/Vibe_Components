using OilGas.Physics;

namespace OilGas.Production;

/// <summary>Flow pattern predicted by a multiphase correlation.</summary>
public enum FlowPattern
{
    /// <summary>Single-phase liquid.</summary>
    SinglePhaseLiquid,
    /// <summary>Single-phase gas.</summary>
    SinglePhaseGas,
    /// <summary>Beggs-Brill segregated (stratified/wavy/annular).</summary>
    Segregated,
    /// <summary>Beggs-Brill transition between segregated and intermittent.</summary>
    Transition,
    /// <summary>Beggs-Brill intermittent (plug/slug).</summary>
    Intermittent,
    /// <summary>Beggs-Brill distributed (bubble/mist).</summary>
    Distributed,
    /// <summary>Bubble flow (Griffith, used by modified Hagedorn-Brown).</summary>
    Bubble,
    /// <summary>Non-bubble flow treated by the Hagedorn-Brown holdup correlation.</summary>
    HagedornBrown,
}

/// <summary>Local in-situ flow conditions in field units.</summary>
/// <param name="PressurePsia">Pressure, psia.</param>
/// <param name="SuperficialLiquidVelocityFtS">vsl, ft/s.</param>
/// <param name="SuperficialGasVelocityFtS">vsg, ft/s.</param>
/// <param name="LiquidDensityLbmFt3">Liquid density, lbm/ft³.</param>
/// <param name="GasDensityLbmFt3">Gas density, lbm/ft³.</param>
/// <param name="LiquidViscosityCp">Liquid viscosity, cP.</param>
/// <param name="GasViscosityCp">Gas viscosity, cP.</param>
/// <param name="SurfaceTensionDynCm">Gas-liquid surface tension, dyn/cm.</param>
/// <param name="DiameterIn">Pipe inner diameter, in.</param>
/// <param name="RoughnessIn">Absolute roughness, in.</param>
/// <param name="AngleFromHorizontalDeg">Inclination from horizontal, degrees (+90 = vertical upward flow).</param>
public readonly record struct FlowConditions(
    double PressurePsia,
    double SuperficialLiquidVelocityFtS,
    double SuperficialGasVelocityFtS,
    double LiquidDensityLbmFt3,
    double GasDensityLbmFt3,
    double LiquidViscosityCp,
    double GasViscosityCp,
    double SurfaceTensionDynCm,
    double DiameterIn,
    double RoughnessIn,
    double AngleFromHorizontalDeg)
{
    /// <summary>Mixture velocity vm = vsl + vsg, ft/s.</summary>
    public double MixtureVelocityFtS => SuperficialLiquidVelocityFtS + SuperficialGasVelocityFtS;

    /// <summary>No-slip liquid holdup λL = vsl/vm.</summary>
    public double NoSlipHoldup => MixtureVelocityFtS > 0 ? SuperficialLiquidVelocityFtS / MixtureVelocityFtS : 1;
}

/// <summary>Pressure gradient and holdup from a multiphase correlation.</summary>
/// <param name="TotalPsiFt">Total pressure gradient along the pipe, psi/ft (positive = pressure decreases in flow direction).</param>
/// <param name="ElevationPsiFt">Hydrostatic component, psi/ft.</param>
/// <param name="FrictionPsiFt">Frictional component, psi/ft.</param>
/// <param name="LiquidHoldup">In-situ liquid holdup HL.</param>
/// <param name="NoSlipHoldup">No-slip holdup λL.</param>
/// <param name="Pattern">Flow pattern.</param>
/// <param name="MixtureDensityLbmFt3">Slip (in-situ) mixture density, lbm/ft³.</param>
public readonly record struct GradientResult(
    double TotalPsiFt,
    double ElevationPsiFt,
    double FrictionPsiFt,
    double LiquidHoldup,
    double NoSlipHoldup,
    FlowPattern Pattern,
    double MixtureDensityLbmFt3);

/// <summary>A multiphase pressure-gradient correlation.</summary>
public interface IMultiphaseCorrelation
{
    /// <summary>Display name.</summary>
    string Name { get; }

    /// <summary>Computes the pressure gradient for local flow conditions.</summary>
    GradientResult Gradient(in FlowConditions c);
}

internal static class SinglePhase
{
    public static GradientResult Gradient(in FlowConditions c, bool liquid)
    {
        double rho = liquid ? c.LiquidDensityLbmFt3 : c.GasDensityLbmFt3;
        double mu = liquid ? c.LiquidViscosityCp : c.GasViscosityCp;
        double v = liquid ? c.SuperficialLiquidVelocityFtS : c.SuperficialGasVelocityFtS;
        double re = Dimensionless.ReynoldsField(rho, v, c.DiameterIn, mu);
        double f = Friction.DarcyFactor(re, c.RoughnessIn / c.DiameterIn, FrictionCorrelation.Chen);
        double fric = Friction.PressureGradientPsiFt(f, rho, v, c.DiameterIn);
        double el = rho * Math.Sin(c.AngleFromHorizontalDeg * Math.PI / 180) / 144.0;
        return new GradientResult(el + fric, el, fric, liquid ? 1 : 0, liquid ? 1 : 0,
            liquid ? FlowPattern.SinglePhaseLiquid : FlowPattern.SinglePhaseGas, rho);
    }
}

/// <summary>
/// Beggs &amp; Brill (1973) multiphase correlation for any inclination, with the Payne et al. (1979) holdup corrections
/// (×0.924 uphill, ×0.685 downhill) and rough-pipe no-slip friction factor (Chen).
/// </summary>
public sealed class BeggsBrill : IMultiphaseCorrelation
{
    /// <summary>Apply the Payne et al. (1979) holdup correction factors (default true).</summary>
    public bool PayneCorrection { get; init; } = true;

    /// <inheritdoc />
    public string Name => "Beggs-Brill";

    /// <summary>Determines the Beggs-Brill horizontal flow pattern from λL and the mixture Froude number.</summary>
    public static FlowPattern Pattern(double noSlipHoldup, double froude)
    {
        double l = noSlipHoldup;
        double l1 = 316 * Math.Pow(l, 0.302), l2 = 0.0009252 * Math.Pow(l, -2.4684);
        double l3 = 0.10 * Math.Pow(l, -1.4516), l4 = 0.5 * Math.Pow(l, -6.738);
        if ((l < 0.01 && froude < l1) || (l >= 0.01 && froude < l2)) return FlowPattern.Segregated;
        if (l >= 0.01 && froude >= l2 && froude <= l3) return FlowPattern.Transition;
        if ((l >= 0.01 && l < 0.4 && froude > l3 && froude <= l1) || (l >= 0.4 && froude > l3 && froude <= l4)) return FlowPattern.Intermittent;
        return FlowPattern.Distributed;
    }

    /// <inheritdoc />
    public GradientResult Gradient(in FlowConditions c)
    {
        double vm = c.MixtureVelocityFtS;
        double lambda = c.NoSlipHoldup;
        if (c.SuperficialGasVelocityFtS <= 1e-9 || lambda > 0.99999) return SinglePhase.Gradient(c, liquid: true);
        if (lambda < 1e-6) return SinglePhase.Gradient(c, liquid: false);

        double d = c.DiameterIn / 12.0;
        double nfr = vm * vm / (32.174 * d);
        var pattern = Pattern(lambda, nfr);
        double theta = c.AngleFromHorizontalDeg * Math.PI / 180;
        double nlv = 1.938 * c.SuperficialLiquidVelocityFtS * Math.Pow(c.LiquidDensityLbmFt3 / c.SurfaceTensionDynCm, 0.25);

        double hl;
        if (pattern == FlowPattern.Transition)
        {
            double l2 = 0.0009252 * Math.Pow(lambda, -2.4684), l3 = 0.10 * Math.Pow(lambda, -1.4516);
            double a = (l3 - nfr) / (l3 - l2);
            hl = a * Holdup(FlowPattern.Segregated, lambda, nfr, nlv, theta) + (1 - a) * Holdup(FlowPattern.Intermittent, lambda, nfr, nlv, theta);
        }
        else hl = Holdup(pattern, lambda, nfr, nlv, theta);
        hl = Math.Clamp(hl, 1e-6, 1.0);

        double rhoS = c.LiquidDensityLbmFt3 * hl + c.GasDensityLbmFt3 * (1 - hl);
        double rhoN = c.LiquidDensityLbmFt3 * lambda + c.GasDensityLbmFt3 * (1 - lambda);
        double muN = c.LiquidViscosityCp * lambda + c.GasViscosityCp * (1 - lambda);
        double re = Dimensionless.ReynoldsField(rhoN, vm, c.DiameterIn, muN);
        double fn = Friction.DarcyFactor(re, c.RoughnessIn / c.DiameterIn, FrictionCorrelation.Chen);

        double y = lambda / (hl * hl);
        double s;
        if (y > 1 && y < 1.2) s = Math.Log(2.2 * y - 1.2);
        else
        {
            double ly = Math.Log(y);
            s = ly / (-0.0523 + 3.182 * ly - 0.8725 * ly * ly + 0.01853 * ly * ly * ly * ly);
        }
        if (!double.IsFinite(s)) s = 0;
        double ftp = fn * Math.Exp(s);

        double el = rhoS * Math.Sin(theta) / 144.0;
        double fr = ftp * rhoN * vm * vm / (2 * 32.174 * d) / 144.0;
        double ek = Math.Min(0.95, rhoS * vm * c.SuperficialGasVelocityFtS / (32.174 * c.PressurePsia * 144.0));
        double total = (el + fr) / (1 - ek);
        return new GradientResult(total, el, fr, hl, lambda, pattern, rhoS);
    }

    private double Holdup(FlowPattern p, double lambda, double nfr, double nlv, double theta)
    {
        var (a, b, cc) = p switch
        {
            FlowPattern.Segregated => (0.98, 0.4846, 0.0868),
            FlowPattern.Intermittent => (0.845, 0.5351, 0.0173),
            _ => (1.065, 0.5824, 0.0609),
        };
        double hl0 = Math.Max(lambda, a * Math.Pow(lambda, b) / Math.Pow(nfr, cc));
        hl0 = Math.Min(hl0, 1.0);
        double coef;
        if (theta >= 0)
        {
            coef = p switch
            {
                FlowPattern.Segregated => (1 - lambda) * Math.Log(0.011 * Math.Pow(lambda, -3.768) * Math.Pow(nlv, 3.539) * Math.Pow(nfr, -1.614)),
                FlowPattern.Intermittent => (1 - lambda) * Math.Log(2.96 * Math.Pow(lambda, 0.305) * Math.Pow(nlv, -0.4473) * Math.Pow(nfr, 0.0978)),
                _ => 0,
            };
        }
        else coef = (1 - lambda) * Math.Log(4.70 * Math.Pow(lambda, -0.3692) * Math.Pow(nlv, 0.1244) * Math.Pow(nfr, -0.5056));
        if (!double.IsFinite(coef) || coef < 0) coef = 0;
        double s18 = Math.Sin(1.8 * theta);
        double psi = 1 + coef * (s18 - 0.333 * s18 * s18 * s18);
        double hl = hl0 * psi;
        if (PayneCorrection) hl *= theta >= 0 ? 0.924 : 0.685;
        return Math.Clamp(hl, 1e-6, 1.0);
    }
}

/// <summary>
/// Modified Hagedorn &amp; Brown (1965) vertical-well correlation (Brown 1977 modifications: Griffith bubble-flow and HL ≥ λL),
/// using the Economides et al. curve fits for CNL, HL/ψ and ψ. Elevation term is scaled by sin(θ) for deviated wells.
/// </summary>
public sealed class HagedornBrown : IMultiphaseCorrelation
{
    /// <inheritdoc />
    public string Name => "Hagedorn-Brown";

    /// <inheritdoc />
    public GradientResult Gradient(in FlowConditions c)
    {
        double vsl = c.SuperficialLiquidVelocityFtS, vsg = c.SuperficialGasVelocityFtS, vm = vsl + vsg;
        double lambda = c.NoSlipHoldup;
        if (vsg <= 1e-9 || lambda > 0.99999) return SinglePhase.Gradient(c, liquid: true);
        if (lambda < 1e-6) return SinglePhase.Gradient(c, liquid: false);

        double d = c.DiameterIn / 12.0;
        double rhoL = c.LiquidDensityLbmFt3, rhoG = c.GasDensityLbmFt3, sigma = c.SurfaceTensionDynCm;
        double sinT = Math.Sin(c.AngleFromHorizontalDeg * Math.PI / 180);
        double rel = c.RoughnessIn / c.DiameterIn;

        // Griffith (1962) bubble-flow check
        double lb = Math.Max(0.13, 1.071 - 0.2218 * vm * vm / d);
        if (vsg / vm < lb)
        {
            const double vs = 0.8;
            double t = 1 + vm / vs;
            double hlB = 1 - 0.5 * (t - Math.Sqrt(Math.Max(0, t * t - 4 * vsg / vs)));
            hlB = Math.Clamp(hlB, lambda, 1);
            double vl = vsl / hlB;
            double rhoSb = rhoL * hlB + rhoG * (1 - hlB);
            double reB = Dimensionless.ReynoldsField(rhoL, vl, c.DiameterIn, c.LiquidViscosityCp);
            double fB = Friction.DarcyFactor(reB, rel, FrictionCorrelation.Chen);
            double frB = fB * rhoL * vl * vl / (2 * 32.174 * d) / 144.0;
            double elB = rhoSb * sinT / 144.0;
            return new GradientResult(elB + frB, elB, frB, hlB, lambda, FlowPattern.Bubble, rhoSb);
        }

        double q = Math.Pow(rhoL / sigma, 0.25);
        double nlv = 1.938 * vsl * q;
        double ngv = 1.938 * vsg * q;
        double nd = 120.872 * d * Math.Sqrt(rhoL / sigma);
        double nl = 0.15726 * c.LiquidViscosityCp * Math.Pow(1.0 / (rhoL * sigma * sigma * sigma), 0.25);

        double cnl = (0.0019 + 0.0322 * nl - 0.6642 * nl * nl + 4.9951 * nl * nl * nl)
                     / (1 - 10.0147 * nl + 33.8696 * nl * nl + 277.2817 * nl * nl * nl);
        cnl = Math.Max(cnl, 0.0019);
        double h = nlv / Math.Pow(ngv, 0.575) * Math.Pow(c.PressurePsia / 14.7, 0.1) * cnl / nd;
        double hlPsi = Math.Sqrt((0.0047 + 1123.32 * h + 729489.64 * h * h) / (1 + 1097.1566 * h + 722153.97 * h * h));
        hlPsi = Math.Clamp(hlPsi, 0, 1);
        double b = ngv * Math.Pow(nl, 0.380) / Math.Pow(nd, 2.14);
        double psi = 1;
        if (b > 0.01)
        {
            double bb = Math.Min(b, 0.09);
            psi = (1.0886 - 69.9473 * bb + 2334.3497 * bb * bb - 12896.683 * bb * bb * bb)
                  / (1 - 53.4401 * bb + 1517.9369 * bb * bb - 8419.8115 * bb * bb * bb);
            psi = Math.Max(1, psi);
        }
        double hl = Math.Clamp(Math.Max(hlPsi * psi, lambda), 1e-6, 1);

        double rhoS = rhoL * hl + rhoG * (1 - hl);
        double rhoN = rhoL * lambda + rhoG * (1 - lambda);
        // NRe = 0.022·m/(D·μL^HL·μg^(1−HL)), m in lbm/d — equivalently ρn·vm·D/μs
        double muS = Math.Pow(c.LiquidViscosityCp, hl) * Math.Pow(c.GasViscosityCp, 1 - hl);
        double re = Dimensionless.ReynoldsField(rhoN, vm, c.DiameterIn, muS);
        double f = Friction.DarcyFactor(re, rel, FrictionCorrelation.Chen);
        double fr = f * rhoN * rhoN * vm * vm / (2 * 32.174 * d * rhoS) / 144.0;
        double el = rhoS * sinT / 144.0;
        return new GradientResult(el + fr, el, fr, hl, lambda, FlowPattern.HagedornBrown, rhoS);
    }
}
