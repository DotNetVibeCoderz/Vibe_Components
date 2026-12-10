using OilGas.Numerics;

namespace OilGas.Pipeline;

/// <summary>Steady-state gas flow equation.</summary>
public enum GasFlowEquation
{
    /// <summary>General flow equation with Colebrook–White friction factor.</summary>
    General,
    /// <summary>AGA fully-turbulent transmission factor F = 4·log₁₀(3.7D/ε).</summary>
    AgaFullyTurbulent,
    /// <summary>Weymouth (1912).</summary>
    Weymouth,
    /// <summary>Panhandle A.</summary>
    PanhandleA,
    /// <summary>Panhandle B.</summary>
    PanhandleB,
}

/// <summary>Z-factor method.</summary>
public enum ZFactorMethod
{
    /// <summary>Dranchuk–Abou-Kassem.</summary>
    Dak,
    /// <summary>Papay explicit.</summary>
    Papay,
}

/// <summary>Gas description for pipeline calculations.</summary>
/// <param name="SpecificGravity">Gas gravity (air = 1).</param>
/// <param name="ViscosityPaS">Dynamic viscosity, Pa·s.</param>
/// <param name="ZMethod">Z-factor correlation (at average pressure and flowing temperature).</param>
/// <param name="FixedZ">Optional fixed compressibility overriding the correlation.</param>
public sealed record GasProperties(double SpecificGravity = 0.65, double ViscosityPaS = 1.1e-5, ZFactorMethod ZMethod = ZFactorMethod.Dak, double? FixedZ = null)
{
    /// <summary>Z at P (kPa abs) and T (K).</summary>
    public double Z(double pKPa, double tK) => FixedZ ?? (ZMethod == ZFactorMethod.Dak ? GasCorrelations.ZDak(pKPa, tK, SpecificGravity) : GasCorrelations.ZPapay(pKPa, tK, SpecificGravity));
}

/// <summary>
/// Gas transmission equations in the forms given by Menon, <i>Gas Pipeline Hydraulics</i> (2005), Ch. 2,
/// in SI (Q std m³/d, P kPa abs, T K, L km, D mm) and USCS (Q SCFD, P psia, T °R, L mi, D in) units.
/// The elevation-adjusted pressure term is P1² − e^s·P2² with effective length Le = L(e^s − 1)/s.
/// </summary>
public static class GasFlowEquations
{
    /// <summary>Elevation parameter s (SI): s = 0.0684·G·ΔH/(Tf·Z), ΔH in m.</summary>
    public static double ElevationParameterSi(double g, double dhM, double tfK, double z) => 0.0684 * g * dhM / (tfK * z);
    /// <summary>Elevation parameter s (USCS): s = 0.0375·G·ΔH/(Tf·Z), ΔH in ft, Tf in °R.</summary>
    public static double ElevationParameterField(double g, double dhFt, double tfR, double z) => 0.0375 * g * dhFt / (tfR * z);

    /// <summary>Effective length factor (e^s − 1)/s.</summary>
    public static double EffectiveLengthFactor(double s) => System.Math.Abs(s) < 1e-10 ? 1 : (System.Math.Exp(s) - 1) / s;

    /// <summary>SI flow rate, std m³/d. <paramref name="darcyF"/> is used by General/AGA; <paramref name="efficiency"/> by Weymouth/Panhandle.</summary>
    public static double FlowSi(GasFlowEquation eq, double p1KPa, double p2KPa, double g, double tfK, double lengthKm, double diameterMm,
        double z, double darcyF, double efficiency = 1, double s = 0, double tbK = 288.15, double pbKPa = 101.325)
    {
        double le = lengthKm * EffectiveLengthFactor(s);
        double dp2 = p1KPa * p1KPa - System.Math.Exp(s) * p2KPa * p2KPa;
        double sign = System.Math.Sign(dp2); dp2 = System.Math.Abs(dp2);
        double tp = tbK / pbKPa;
        double q = eq switch
        {
            GasFlowEquation.General or GasFlowEquation.AgaFullyTurbulent =>
                1.1494e-3 * tp * System.Math.Sqrt(dp2 / (g * tfK * le * z * darcyF)) * System.Math.Pow(diameterMm, 2.5),
            GasFlowEquation.Weymouth =>
                3.7435e-3 * efficiency * tp * System.Math.Sqrt(dp2 / (g * tfK * le * z)) * System.Math.Pow(diameterMm, 2.667),
            GasFlowEquation.PanhandleA =>
                4.5965e-3 * efficiency * System.Math.Pow(tp, 1.0788) * System.Math.Pow(dp2 / (System.Math.Pow(g, 0.8539) * tfK * le * z), 0.5394) * System.Math.Pow(diameterMm, 2.6182),
            _ =>
                1.002e-2 * efficiency * System.Math.Pow(tp, 1.02) * System.Math.Pow(dp2 / (System.Math.Pow(g, 0.961) * tfK * le * z), 0.51) * System.Math.Pow(diameterMm, 2.53),
        };
        return sign * q;
    }

    /// <summary>USCS flow rate, SCFD (Tb °R, Pb psia, Tf °R, L mi, D in).</summary>
    public static double FlowField(GasFlowEquation eq, double p1Psia, double p2Psia, double g, double tfR, double lengthMi, double diameterIn,
        double z, double darcyF, double efficiency = 1, double s = 0, double tbR = 520, double pbPsia = 14.73)
    {
        double le = lengthMi * EffectiveLengthFactor(s);
        double dp2 = System.Math.Abs(p1Psia * p1Psia - System.Math.Exp(s) * p2Psia * p2Psia);
        double tp = tbR / pbPsia;
        return eq switch
        {
            GasFlowEquation.General or GasFlowEquation.AgaFullyTurbulent =>
                77.54 * tp * System.Math.Sqrt(dp2 / (g * tfR * le * z * darcyF)) * System.Math.Pow(diameterIn, 2.5),
            GasFlowEquation.Weymouth =>
                433.5 * efficiency * tp * System.Math.Sqrt(dp2 / (g * tfR * le * z)) * System.Math.Pow(diameterIn, 2.667),
            GasFlowEquation.PanhandleA =>
                435.87 * efficiency * System.Math.Pow(tp, 1.0788) * System.Math.Pow(dp2 / (System.Math.Pow(g, 0.8539) * tfR * le * z), 0.5394) * System.Math.Pow(diameterIn, 2.6182),
            _ =>
                737.0 * efficiency * System.Math.Pow(tp, 1.02) * System.Math.Pow(dp2 / (System.Math.Pow(g, 0.961) * tfR * le * z), 0.51) * System.Math.Pow(diameterIn, 2.53),
        };
    }

    /// <summary>AGA fully-turbulent Darcy friction factor: F = 4 log₁₀(3.7D/ε), f = 4/F².</summary>
    public static double AgaFullyTurbulentFriction(double diameter, double roughness)
    {
        double f = 4 * System.Math.Log10(3.7 * diameter / roughness);
        return 4 / (f * f);
    }

    /// <summary>Gas Reynolds number (Menon SI): Re = 0.5134·(Pb/Tb)·G·Q/(μ[poise]·D[mm]).</summary>
    public static double ReynoldsSi(double qSm3PerDay, double g, double viscosityPaS, double diameterMm, double tbK = 288.15, double pbKPa = 101.325) =>
        0.5134 * (pbKPa / tbK) * g * System.Math.Abs(qSm3PerDay) / (viscosityPaS * 10 * diameterMm);
}

/// <summary>Gas pipeline profile result.</summary>
public sealed record GasProfile(double[] ChainageKm, double[] PressureKPa, double[] TemperatureK, double[] Z, double[] VelocityMps, double LinePackSm3);

/// <summary>
/// Steady-state gas transmission pipeline (SI). Supports the General (Colebrook), AGA fully turbulent, Weymouth and
/// Panhandle A/B equations with average-pressure Z (DAK or Papay), elevation correction, exponential ground heat-transfer
/// temperature profile (with optional Joule–Thomson term) and line pack.
/// </summary>
public sealed class GasPipeline
{
    /// <summary>Create a gas pipeline.</summary>
    /// <param name="lengthKm">Length, km.</param>
    /// <param name="innerDiameterMm">Inner diameter, mm.</param>
    /// <param name="roughnessMm">Absolute roughness, mm.</param>
    /// <param name="efficiency">Pipeline efficiency E (Weymouth/Panhandle).</param>
    /// <param name="inletElevationM">Inlet elevation, m.</param>
    /// <param name="outletElevationM">Outlet elevation, m.</param>
    public GasPipeline(double lengthKm, double innerDiameterMm, double roughnessMm = 0.02, double efficiency = 0.95,
        double inletElevationM = 0, double outletElevationM = 0)
    {
        LengthKm = lengthKm; InnerDiameterMm = innerDiameterMm; RoughnessMm = roughnessMm; Efficiency = efficiency;
        InletElevationM = inletElevationM; OutletElevationM = outletElevationM;
    }

    /// <summary>Length, km.</summary>
    public double LengthKm { get; }
    /// <summary>Inner diameter, mm.</summary>
    public double InnerDiameterMm { get; }
    /// <summary>Roughness, mm.</summary>
    public double RoughnessMm { get; }
    /// <summary>Efficiency factor.</summary>
    public double Efficiency { get; }
    /// <summary>Inlet elevation, m.</summary>
    public double InletElevationM { get; }
    /// <summary>Outlet elevation, m.</summary>
    public double OutletElevationM { get; }
    /// <summary>Base temperature, K.</summary>
    public double BaseTemperatureK { get; init; } = 288.15;
    /// <summary>Base pressure, kPa.</summary>
    public double BasePressureKPa { get; init; } = 101.325;

    /// <summary>Darcy friction factor for a flow and equation.</summary>
    public double FrictionFactor(double qSm3PerDay, GasProperties gas, GasFlowEquation eq)
    {
        if (eq == GasFlowEquation.AgaFullyTurbulent) return GasFlowEquations.AgaFullyTurbulentFriction(InnerDiameterMm, RoughnessMm);
        double re = GasFlowEquations.ReynoldsSi(qSm3PerDay, gas.SpecificGravity, gas.ViscosityPaS, InnerDiameterMm, BaseTemperatureK, BasePressureKPa);
        return Friction.Darcy(System.Math.Max(re, 1), RoughnessMm / InnerDiameterMm);
    }

    private double Q(GasFlowEquation eq, double p1, double p2, GasProperties gas, double tf, double f)
    {
        double z = gas.Z(GasCorrelations.AveragePressure(p1, System.Math.Max(p2, 1e-6)), tf);
        double s = GasFlowEquations.ElevationParameterSi(gas.SpecificGravity, OutletElevationM - InletElevationM, tf, z);
        return GasFlowEquations.FlowSi(eq, p1, p2, gas.SpecificGravity, tf, LengthKm, InnerDiameterMm, z, f, Efficiency, s, BaseTemperatureK, BasePressureKPa);
    }

    /// <summary>Flow capacity for given end pressures, std m³/d (iterates friction factor with Reynolds number).</summary>
    public double FlowRate(double inletPressureKPa, double outletPressureKPa, GasProperties gas, double flowingTemperatureK, GasFlowEquation eq = GasFlowEquation.General)
    {
        double f = 0.01, q = 0;
        for (int i = 0; i < 50; i++)
        {
            q = Q(eq, inletPressureKPa, outletPressureKPa, gas, flowingTemperatureK, f);
            double fn = FrictionFactor(q, gas, eq);
            if (System.Math.Abs(fn - f) < 1e-12 * f) break;
            f = fn;
        }
        return q;
    }

    /// <summary>Outlet pressure for a flow (std m³/d), kPa; NaN if the flow is not achievable.</summary>
    public double OutletPressure(double inletPressureKPa, double qSm3PerDay, GasProperties gas, double flowingTemperatureK, GasFlowEquation eq = GasFlowEquation.General)
    {
        double f = FrictionFactor(qSm3PerDay, gas, eq);
        double F(double p2) => Q(eq, inletPressureKPa, p2, gas, flowingTemperatureK, f) - qSm3PerDay;
        double lo = 1.0, hi = inletPressureKPa * 1.5;
        if (F(lo) < 0) return double.NaN;
        if (F(hi) > 0) return hi;
        return Roots.Brent(F, lo, hi, 1e-9);
    }

    /// <summary>Required inlet pressure for a flow and delivery pressure, kPa.</summary>
    public double InletPressure(double outletPressureKPa, double qSm3PerDay, GasProperties gas, double flowingTemperatureK, GasFlowEquation eq = GasFlowEquation.General)
    {
        double f = FrictionFactor(qSm3PerDay, gas, eq);
        double F(double p1) => Q(eq, p1, outletPressureKPa, gas, flowingTemperatureK, f) - qSm3PerDay;
        double lo = outletPressureKPa * 0.5, hi = outletPressureKPa * 2;
        while (F(hi) < 0 && hi < 1e7) hi *= 2;
        return Roots.Brent(F, lo, hi, 1e-9);
    }

    /// <summary>
    /// Gas temperature at distance x with ground heat transfer (Coulter–Bardon form):
    /// T(x) = Ts + (T1 − Ts)·e^(−a·x) − (μJT·dP/dx)/a·(1 − e^(−a·x)), a = U·π·D/(ṁ·cp).
    /// </summary>
    /// <param name="xKm">Distance, km.</param>
    /// <param name="inletTemperatureK">Inlet gas temperature, K.</param>
    /// <param name="groundTemperatureK">Soil temperature, K.</param>
    /// <param name="overallUWPerM2K">Overall heat-transfer coefficient (to soil), W/(m²·K).</param>
    /// <param name="qSm3PerDay">Flow, std m³/d.</param>
    /// <param name="gas">Gas properties.</param>
    /// <param name="cpJPerKgK">Gas heat capacity, J/(kg·K).</param>
    /// <param name="jouleThomsonKPerKPa">Joule–Thomson coefficient, K/kPa (≈0.0045 for natural gas); 0 to ignore.</param>
    /// <param name="pressureGradientKPaPerKm">Average pressure gradient (positive = falling), kPa/km.</param>
    public double Temperature(double xKm, double inletTemperatureK, double groundTemperatureK, double overallUWPerM2K, double qSm3PerDay,
        GasProperties gas, double cpJPerKgK = 2200, double jouleThomsonKPerKPa = 0, double pressureGradientKPaPerKm = 0)
    {
        double rhoStd = GasCorrelations.Density(BasePressureKPa, BaseTemperatureK, gas.SpecificGravity, 1.0);
        double m = qSm3PerDay / 86400 * rhoStd;
        double a = overallUWPerM2K * System.Math.PI * InnerDiameterMm / 1000 / (m * cpJPerKgK); // 1/m
        double x = xKm * 1000, e = System.Math.Exp(-a * x);
        double jt = jouleThomsonKPerKPa * pressureGradientKPaPerKm / 1000; // K/m
        return groundTemperatureK + (inletTemperatureK - groundTemperatureK) * e - jt / a * (1 - e);
    }

    /// <summary>Line pack, standard m³: V·(Pavg/Pb)·(Tb/Tf)/Zavg.</summary>
    public double LinePack(double inletPressureKPa, double outletPressureKPa, GasProperties gas, double flowingTemperatureK)
    {
        double pavg = GasCorrelations.AveragePressure(inletPressureKPa, outletPressureKPa);
        double z = gas.Z(pavg, flowingTemperatureK);
        double v = System.Math.PI * System.Math.Pow(InnerDiameterMm / 1000, 2) / 4 * LengthKm * 1000;
        return v * pavg / BasePressureKPa * BaseTemperatureK / flowingTemperatureK / z;
    }

    /// <summary>
    /// March the pressure along <paramref name="segments"/> segments with the local temperature from the heat-transfer profile.
    /// </summary>
    public GasProfile Profile(double inletPressureKPa, double qSm3PerDay, GasProperties gas, double inletTemperatureK, double groundTemperatureK,
        double overallUWPerM2K = 2.0, int segments = 50, GasFlowEquation eq = GasFlowEquation.General, double cpJPerKgK = 2200)
    {
        int n = segments + 1;
        var x = new double[n]; var p = new double[n]; var t = new double[n]; var z = new double[n]; var v = new double[n];
        double dl = LengthKm / segments, dz = (OutletElevationM - InletElevationM) / segments;
        p[0] = inletPressureKPa; t[0] = inletTemperatureK;
        double area = System.Math.PI * System.Math.Pow(InnerDiameterMm / 1000, 2) / 4;
        double pack = 0;
        double rhoStd = GasCorrelations.Density(BasePressureKPa, BaseTemperatureK, gas.SpecificGravity, 1.0);
        for (int i = 0; i < n; i++)
        {
            x[i] = i * dl;
            t[i] = Temperature(x[i], inletTemperatureK, groundTemperatureK, overallUWPerM2K, qSm3PerDay, gas, cpJPerKgK);
        }
        for (int i = 1; i < n; i++)
        {
            var seg = new GasPipeline(dl, InnerDiameterMm, RoughnessMm, Efficiency, 0, dz) { BaseTemperatureK = BaseTemperatureK, BasePressureKPa = BasePressureKPa };
            double tf = 0.5 * (t[i - 1] + t[i]);
            p[i] = seg.OutletPressure(p[i - 1], qSm3PerDay, gas, tf, eq);
            if (double.IsNaN(p[i])) { for (int k = i; k < n; k++) p[k] = double.NaN; break; }
            pack += seg.LinePack(p[i - 1], p[i], gas, tf);
        }
        for (int i = 0; i < n; i++)
        {
            z[i] = double.IsNaN(p[i]) ? double.NaN : gas.Z(p[i], t[i]);
            double rho = GasCorrelations.Density(p[i], t[i], gas.SpecificGravity, z[i]);
            v[i] = qSm3PerDay / 86400 * rhoStd / rho / area;
        }
        return new GasProfile(x, p, t, z, v, pack);
    }
}
