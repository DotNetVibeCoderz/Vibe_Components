namespace OilGas.Pipeline;

/// <summary>Steady hydraulic state of a liquid line.</summary>
/// <param name="VelocityMps">Mean velocity, m/s.</param>
/// <param name="Reynolds">Reynolds number.</param>
/// <param name="FrictionFactor">Darcy friction factor.</param>
/// <param name="FrictionGradientKPaPerKm">Frictional pressure gradient, kPa/km.</param>
public sealed record LiquidHydraulics(double VelocityMps, double Reynolds, double FrictionFactor, double FrictionGradientKPaPerKm);

/// <summary>Pressure profile along a pipeline.</summary>
/// <param name="ChainageKm">Chainage of each point, km.</param>
/// <param name="ElevationM">Elevation, m.</param>
/// <param name="PressureKPa">Pressure, kPa (gauge or absolute as supplied).</param>
/// <param name="HydraulicGradeLineM">Hydraulic grade line z + P/(ρg), m.</param>
/// <param name="Hydraulics">Friction state.</param>
/// <param name="MinimumPressureKPa">Lowest pressure along the line.</param>
/// <param name="MinimumPressureChainageKm">Chainage of the lowest pressure.</param>
public sealed record PressureProfile(double[] ChainageKm, double[] ElevationM, double[] PressureKPa, double[] HydraulicGradeLineM,
    LiquidHydraulics Hydraulics, double MinimumPressureKPa, double MinimumPressureChainageKm);

/// <summary>Pump-station plan from the hydraulic-gradient method.</summary>
/// <param name="Count">Number of pump stations including the origin.</param>
/// <param name="LocationsKm">Station chainages.</param>
/// <param name="SuctionPressureKPa">Station suction pressures.</param>
/// <param name="DischargePressureKPa">Station discharge pressures.</param>
/// <param name="StationPowerKW">Hydraulic power / efficiency per station, kW.</param>
/// <param name="TotalPowerKW">Total shaft power, kW.</param>
/// <param name="DeliveryPressureKPa">Arrival pressure at the terminal.</param>
public sealed record PumpStationPlan(int Count, double[] LocationsKm, double[] SuctionPressureKPa, double[] DischargePressureKPa,
    double[] StationPowerKW, double TotalPowerKW, double DeliveryPressureKPa);

/// <summary>
/// Single-phase liquid pipeline (SI): Darcy–Weisbach friction with Colebrook (or Swamee–Jain) factor, piecewise-linear
/// elevation profile, pressure/HGL profile along chainage and pump-station requirement (Menon, <i>Liquid Pipeline Hydraulics</i>).
/// Inputs: chainage km, elevation m, inner diameter m, roughness m, flow m³/h, density kg/m³, viscosity cP, pressures kPa.
/// Use <see cref="PipelineUnits"/> to convert field data (bbl/d, psi, in, mi).
/// </summary>
public sealed class LiquidPipeline
{
    private const double G = 9.80665;
    private readonly double[] _x, _z;

    /// <summary>Create a pipeline from an elevation profile.</summary>
    public LiquidPipeline(double[] chainageKm, double[] elevationM, double innerDiameterM, double roughnessM = 45e-6)
    {
        if (chainageKm.Length != elevationM.Length || chainageKm.Length < 2) throw new ArgumentException("Profile needs ≥ 2 points.");
        _x = (double[])chainageKm.Clone(); _z = (double[])elevationM.Clone();
        InnerDiameterM = innerDiameterM; RoughnessM = roughnessM;
    }

    /// <summary>Create a straight line of given length and end elevations.</summary>
    public LiquidPipeline(double lengthKm, double innerDiameterM, double roughnessM = 45e-6, double inletElevationM = 0, double outletElevationM = 0)
        : this([0, lengthKm], [inletElevationM, outletElevationM], innerDiameterM, roughnessM) { }

    /// <summary>Inner diameter, m.</summary>
    public double InnerDiameterM { get; }
    /// <summary>Absolute roughness, m.</summary>
    public double RoughnessM { get; }
    /// <summary>Total length, km.</summary>
    public double LengthKm => _x[^1] - _x[0];
    /// <summary>Use Colebrook (true) or Swamee–Jain (false).</summary>
    public bool UseColebrook { get; set; } = true;

    /// <summary>Friction state for a flow.</summary>
    public LiquidHydraulics Hydraulics(double flowM3PerH, double densityKgPerM3, double viscosityCP)
    {
        double a = System.Math.PI * InnerDiameterM * InnerDiameterM / 4;
        double v = flowM3PerH / 3600 / a;
        double re = Friction.Reynolds(densityKgPerM3, v, InnerDiameterM, viscosityCP * 1e-3);
        double f = Friction.Darcy(re, RoughnessM / InnerDiameterM, UseColebrook);
        double grad = f / InnerDiameterM * densityKgPerM3 * v * v / 2; // Pa/m == kPa/km
        return new LiquidHydraulics(v, re, f, grad);
    }

    /// <summary>Pressure profile marching downstream from the inlet pressure.</summary>
    public PressureProfile Profile(double flowM3PerH, double densityKgPerM3, double viscosityCP, double inletPressureKPa)
    {
        var h = Hydraulics(flowM3PerH, densityKgPerM3, viscosityCP);
        int n = _x.Length;
        var p = new double[n]; var hgl = new double[n];
        p[0] = inletPressureKPa;
        double rg = densityKgPerM3 * G / 1000; // kPa per m
        double pmin = p[0], xmin = _x[0];
        for (int i = 1; i < n; i++)
        {
            p[i] = p[i - 1] - h.FrictionGradientKPaPerKm * (_x[i] - _x[i - 1]) - rg * (_z[i] - _z[i - 1]);
            if (p[i] < pmin) { pmin = p[i]; xmin = _x[i]; }
        }
        for (int i = 0; i < n; i++) hgl[i] = _z[i] + p[i] / rg;
        return new PressureProfile((double[])_x.Clone(), (double[])_z.Clone(), p, hgl, h, pmin, xmin);
    }

    /// <summary>Inlet pressure required to deliver at a given terminal pressure (ignores intermediate slack-line), kPa.</summary>
    public double RequiredInletPressureKPa(double flowM3PerH, double densityKgPerM3, double viscosityCP, double deliveryPressureKPa)
    {
        var h = Hydraulics(flowM3PerH, densityKgPerM3, viscosityCP);
        return deliveryPressureKPa + h.FrictionGradientKPaPerKm * LengthKm + densityKgPerM3 * G / 1000 * (_z[^1] - _z[0]);
    }

    /// <summary>
    /// Place pump stations by the hydraulic-gradient method: each station discharges at <paramref name="maxDischargeKPa"/> (MAOP)
    /// and a new station is located where the pressure falls to <paramref name="minSuctionKPa"/>.
    /// </summary>
    public PumpStationPlan PumpStations(double flowM3PerH, double densityKgPerM3, double viscosityCP, double maxDischargeKPa,
        double minSuctionKPa, double originSuctionKPa, double pumpEfficiency = 0.75)
    {
        var h = Hydraulics(flowM3PerH, densityKgPerM3, viscosityCP);
        double rg = densityKgPerM3 * G / 1000;
        var loc = new List<double> { _x[0] }; var suc = new List<double> { originSuctionKPa }; var dis = new List<double> { maxDischargeKPa };
        double p = maxDischargeKPa;
        for (int i = 1; i < _x.Length; i++)
        {
            double x0 = _x[i - 1], len = _x[i] - x0;
            double slope = h.FrictionGradientKPaPerKm + rg * (_z[i] - _z[i - 1]) / len; // kPa/km drop
            double pos = 0;
            int guard = 0;
            while (guard++ < 1000)
            {
                double pEnd = p - slope * (len - pos);
                if (pEnd >= minSuctionKPa || slope <= 0) { p = pEnd; break; }
                double dx = (p - minSuctionKPa) / slope;
                pos += dx;
                loc.Add(x0 + pos); suc.Add(minSuctionKPa); dis.Add(maxDischargeKPa);
                p = maxDischargeKPa;
                if (dx <= 1e-9) throw new InvalidOperationException("Maximum discharge pressure cannot overcome the local gradient.");
            }
        }
        double q = flowM3PerH / 3600;
        var power = new double[loc.Count]; double tot = 0;
        for (int k = 0; k < loc.Count; k++) { power[k] = q * (dis[k] - suc[k]) / pumpEfficiency; tot += power[k]; }
        return new PumpStationPlan(loc.Count, [.. loc], [.. suc], [.. dis], power, tot, p);
    }
}
