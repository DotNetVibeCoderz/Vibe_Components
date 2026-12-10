namespace OilGas.Process;

/// <summary>Liquid control-valve sizing result.</summary>
/// <param name="Cv">Required flow coefficient (US gpm/psi^0.5).</param>
/// <param name="Kv">Required flow coefficient (m³/h/bar^0.5).</param>
/// <param name="Choked">True if the actual ΔP exceeds the choked-flow limit.</param>
/// <param name="SizingPressureDropKPa">ΔP used for sizing (min of actual and choked limit), kPa.</param>
public sealed record ControlValveResult(double Cv, double Kv, bool Choked, double SizingPressureDropKPa);

/// <summary>Pressure-relief valve sizing result.</summary>
/// <param name="AreaMm2">Required effective discharge area, mm².</param>
/// <param name="AreaIn2">Required effective discharge area, in².</param>
/// <param name="Orifice">Smallest API 526 orifice letter that fits (or "&gt;T").</param>
/// <param name="OrificeAreaMm2">Effective area of the selected orifice, mm².</param>
/// <param name="CriticalFlow">True for critical (choked) gas flow.</param>
public sealed record ReliefValveResult(double AreaMm2, double AreaIn2, string Orifice, double OrificeAreaMm2, bool CriticalFlow);

/// <summary>Equipment sizing helpers: NPSH, control valves (ISA-75.01/IEC 60534) and relief valves (API 520 Part I).</summary>
public static class EquipmentSizing
{
    private const double G = 9.80665;

    /// <summary>Standard API 526 effective orifice areas (letter, mm²).</summary>
    public static IReadOnlyList<(string Letter, double AreaMm2)> ApiOrifices { get; } =
    [
        ("D", 71), ("E", 126), ("F", 198), ("G", 325), ("H", 506), ("J", 830), ("K", 1186),
        ("L", 1841), ("M", 2323), ("N", 2800), ("P", 4116), ("Q", 7129), ("R", 10323), ("T", 16774),
    ];

    /// <summary>
    /// Net positive suction head available: NPSHa = (P_s − P_v)/(ρg) + z − h_f, m.
    /// </summary>
    /// <param name="suctionVesselPressureKPa">Absolute pressure on the liquid surface, kPa.</param>
    /// <param name="vaporPressureKPa">Liquid vapour pressure at pumping temperature, kPa.</param>
    /// <param name="liquidDensity">Liquid density, kg/m³.</param>
    /// <param name="staticHeadM">Liquid level above pump centreline (negative for suction lift), m.</param>
    /// <param name="frictionLossM">Suction line friction loss, m.</param>
    public static double NpshAvailable(double suctionVesselPressureKPa, double vaporPressureKPa, double liquidDensity, double staticHeadM, double frictionLossM) =>
        (suctionVesselPressureKPa - vaporPressureKPa) * 1000 / (liquidDensity * G) + staticHeadM - frictionLossM;

    /// <summary>Liquid control valve Cv per ISA-75.01 (incompressible, non-choked unless limited): Cv = Q/N1·√(G/ΔP), N1 = 0.0865 (m³/h, kPa).</summary>
    /// <param name="flowM3PerH">Volumetric flow, m³/h.</param>
    /// <param name="inletPressureKPa">Upstream pressure, kPa abs.</param>
    /// <param name="outletPressureKPa">Downstream pressure, kPa abs.</param>
    /// <param name="specificGravity">Liquid specific gravity (water = 1).</param>
    /// <param name="vaporPressureKPa">Liquid vapour pressure, kPa abs.</param>
    /// <param name="criticalPressureKPa">Liquid critical pressure, kPa abs (22064 for water).</param>
    /// <param name="fl">Liquid pressure-recovery factor F_L (≈0.9 globe, 0.6 butterfly).</param>
    public static ControlValveResult ControlValveLiquid(double flowM3PerH, double inletPressureKPa, double outletPressureKPa, double specificGravity,
        double vaporPressureKPa = 0, double criticalPressureKPa = 22064, double fl = 0.9)
    {
        double dp = inletPressureKPa - outletPressureKPa;
        double ff = 0.96 - 0.28 * System.Math.Sqrt(vaporPressureKPa / criticalPressureKPa);
        double dpMax = fl * fl * (inletPressureKPa - ff * vaporPressureKPa);
        bool choked = dp >= dpMax;
        double dps = System.Math.Min(dp, dpMax);
        double cv = flowM3PerH / 0.0865 * System.Math.Sqrt(specificGravity / dps);
        return new ControlValveResult(cv, cv / 1.156, choked, dps);
    }

    /// <summary>Simple Cv (US units) for a liquid: Cv = Q[gpm]·√(SG/ΔP[psi]).</summary>
    public static double LiquidCvUs(double flowGpm, double pressureDropPsi, double specificGravity) =>
        flowGpm * System.Math.Sqrt(specificGravity / pressureDropPsi);

    /// <summary>API 520 gas coefficient C = 0.03948·√(k·(2/(k+1))^((k+1)/(k−1))) (SI).</summary>
    public static double Api520C(double k) => 0.03948 * System.Math.Sqrt(k * System.Math.Pow(2 / (k + 1), (k + 1) / (k - 1)));

    /// <summary>
    /// API 520 Part I gas/vapour relief area (SI). Critical flow: A = W/(C·Kd·P1·Kb·Kc)·√(T·Z/M);
    /// subcritical: A = W/(17.9·F2·Kd·Kc)·√(Z·T/(M·P1·(P1−P2))).
    /// </summary>
    /// <param name="massFlowKgPerH">Required relieving rate, kg/h.</param>
    /// <param name="relievingPressureKPa">Upstream relieving pressure (set + overpressure + atm), kPa abs.</param>
    /// <param name="backPressureKPa">Total back pressure, kPa abs.</param>
    /// <param name="relievingTemperatureK">Relieving temperature, K.</param>
    /// <param name="molarMass">Gas molar mass, kg/kmol.</param>
    /// <param name="k">Ideal-gas Cp/Cv.</param>
    /// <param name="z">Compressibility at relieving conditions.</param>
    /// <param name="kd">Effective discharge coefficient (0.975 preliminary).</param>
    /// <param name="kb">Back-pressure correction (balanced bellows).</param>
    /// <param name="kc">Rupture-disk combination factor.</param>
    public static ReliefValveResult ReliefValveGas(double massFlowKgPerH, double relievingPressureKPa, double backPressureKPa,
        double relievingTemperatureK, double molarMass, double k, double z = 1.0, double kd = 0.975, double kb = 1.0, double kc = 1.0)
    {
        double pcfRatio = System.Math.Pow(2 / (k + 1), k / (k - 1));
        bool critical = backPressureKPa / relievingPressureKPa <= pcfRatio;
        double a;
        if (critical)
        {
            a = massFlowKgPerH / (Api520C(k) * kd * relievingPressureKPa * kb * kc) * System.Math.Sqrt(relievingTemperatureK * z / molarMass);
        }
        else
        {
            double r = backPressureKPa / relievingPressureKPa;
            double f2 = System.Math.Sqrt(k / (k - 1) * System.Math.Pow(r, 2 / k) * (1 - System.Math.Pow(r, (k - 1) / k)) / (1 - r));
            a = massFlowKgPerH / (17.9 * f2 * kd * kc) * System.Math.Sqrt(z * relievingTemperatureK / (molarMass * relievingPressureKPa * (relievingPressureKPa - backPressureKPa)));
        }
        return Select(a, critical);
    }

    /// <summary>
    /// API 520 Part I liquid relief area (certified valves): A = 11.78·Q/(Kd·Kw·Kc·Kv)·√(G/(p1−p2)), A mm², Q L/min, p kPa(g).
    /// </summary>
    public static ReliefValveResult ReliefValveLiquid(double flowLPerMin, double specificGravity, double relievingPressureKPag, double backPressureKPag,
        double kd = 0.65, double kw = 1.0, double kc = 1.0, double kv = 1.0)
    {
        double a = 11.78 * flowLPerMin / (kd * kw * kc * kv) * System.Math.Sqrt(specificGravity / (relievingPressureKPag - backPressureKPag));
        return Select(a, false);
    }

    private static ReliefValveResult Select(double aMm2, bool critical)
    {
        foreach (var (l, ar) in ApiOrifices)
            if (ar >= aMm2) return new ReliefValveResult(aMm2, aMm2 / 645.16, l, ar, critical);
        return new ReliefValveResult(aMm2, aMm2 / 645.16, ">T", double.NaN, critical);
    }
}
