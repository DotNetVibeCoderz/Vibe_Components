namespace CivilEngineering.Hydrology.Hydraulics;

/// <summary>Flow regime by Froude number.</summary>
public enum FlowRegime
{
    /// <summary>Fr &lt; 1.</summary>
    Subcritical,
    /// <summary>Fr ≈ 1 (within ±1 %).</summary>
    Critical,
    /// <summary>Fr &gt; 1.</summary>
    Supercritical,
}

/// <summary>Hydraulic state of a section at a given discharge and depth.</summary>
/// <param name="Depth">Flow depth y, m.</param>
/// <param name="Discharge">Q, m³/s.</param>
/// <param name="Area">A, m².</param>
/// <param name="WettedPerimeter">P, m.</param>
/// <param name="HydraulicRadius">R, m.</param>
/// <param name="TopWidth">T, m.</param>
/// <param name="Velocity">V = Q/A, m/s.</param>
/// <param name="Froude">Fr = V/√(g·A/T).</param>
/// <param name="SpecificEnergy">E = y + V²/2g, m.</param>
/// <param name="Regime">Flow regime.</param>
public sealed record SectionFlow(double Depth, double Discharge, double Area, double WettedPerimeter, double HydraulicRadius,
    double TopWidth, double Velocity, double Froude, double SpecificEnergy, FlowRegime Regime);

/// <summary>Result of a pressure-pipe friction calculation.</summary>
/// <param name="Velocity">Mean velocity, m/s.</param>
/// <param name="Reynolds">Reynolds number.</param>
/// <param name="FrictionFactor">Darcy friction factor f.</param>
/// <param name="HeadLoss">Friction head loss h_f, m.</param>
/// <param name="IsLaminar">True for Re &lt; 2000.</param>
public sealed record PipeFlowResult(double Velocity, double Reynolds, double FrictionFactor, double HeadLoss, bool IsLaminar);

/// <summary>Result of sizing a conduit or channel.</summary>
/// <param name="Section">Selected section.</param>
/// <param name="Flow">Hydraulic state at the design discharge (normal depth).</param>
/// <param name="DepthRatio">Normal depth / section height (circular) or 0 for open channels.</param>
/// <param name="FullCapacity">Capacity flowing full (circular) or at the design height including freeboard (open), m³/s.</param>
/// <param name="TotalHeight">Channel height including freeboard (open channels) or the diameter, m.</param>
public sealed record SizingResult(ChannelSection Section, SectionFlow Flow, double DepthRatio, double FullCapacity, double TotalHeight);

/// <summary>Open-channel hydraulics: Manning's equation, normal and critical depth (Chow 1959, Open-Channel Hydraulics, ch. 4–6).</summary>
public static class OpenChannel
{
    /// <summary>Gravitational acceleration, m/s².</summary>
    public const double Gravity = 9.80665;

    /// <summary>Manning discharge Q = (1/n)·A·R^(2/3)·S^(1/2), m³/s (SI).</summary>
    /// <param name="section">Section.</param>
    /// <param name="depth">Depth, m.</param>
    /// <param name="manningN">Manning roughness n (s/m^(1/3)), e.g. 0.013 concrete, 0.025 earth, 0.035 natural.</param>
    /// <param name="slope">Energy (bed) slope, m/m.</param>
    public static double ManningDischarge(ChannelSection section, double depth, double manningN, double slope)
    {
        ArgumentNullException.ThrowIfNull(section);
        CheckNS(manningN, slope);
        if (depth == 0) return 0;
        return section.Area(depth) * Math.Pow(section.HydraulicRadius(depth), 2.0 / 3.0) * Math.Sqrt(slope) / manningN;
    }

    /// <summary>Hydraulic state of a section carrying <paramref name="discharge"/> at depth <paramref name="depth"/>.</summary>
    public static SectionFlow Analyze(ChannelSection section, double discharge, double depth)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (!(depth > 0)) throw new ArgumentOutOfRangeException(nameof(depth), "Depth must be positive.");
        double a = section.Area(depth), p = section.WettedPerimeter(depth), t = section.TopWidth(depth);
        double v = discharge / a;
        double fr = t > 0 ? v / Math.Sqrt(Gravity * a / t) : double.PositiveInfinity;
        var regime = Math.Abs(fr - 1) <= 0.01 ? FlowRegime.Critical : fr < 1 ? FlowRegime.Subcritical : FlowRegime.Supercritical;
        return new SectionFlow(depth, discharge, a, p, a / p, t, v, fr, depth + v * v / (2 * Gravity), regime);
    }

    /// <summary>
    /// Normal (uniform-flow) depth from Manning's equation by bracketed bisection. For circular conduits the maximum
    /// part-full capacity occurs at y ≈ 0.938·D (≈ 1.076·Q_full); larger discharges throw.
    /// </summary>
    /// <exception cref="InvalidOperationException">The conduit cannot carry the discharge in open-channel flow.</exception>
    public static double NormalDepth(ChannelSection section, double discharge, double manningN, double slope)
    {
        ArgumentNullException.ThrowIfNull(section);
        CheckNS(manningN, slope);
        if (discharge < 0) throw new ArgumentOutOfRangeException(nameof(discharge), "Discharge must be non-negative.");
        if (discharge == 0) return 0;
        double hi;
        if (double.IsPositiveInfinity(section.MaxDepth))
        {
            hi = 1;
            while (ManningDischarge(section, hi, manningN, slope) < discharge)
            {
                hi *= 2;
                if (hi > 1e6) throw new InvalidOperationException("Normal depth exceeds 1000 km; check inputs.");
            }
        }
        else
        {
            hi = DepthOfMaxDischarge(section, manningN, slope);
            if (ManningDischarge(section, hi, manningN, slope) < discharge)
                throw new InvalidOperationException($"Discharge {discharge:0.###} m³/s exceeds the open-channel capacity of the conduit; it would surcharge.");
        }
        return Bisect(y => ManningDischarge(section, y, manningN, slope) - discharge, 0, hi);
    }

    /// <summary>
    /// Critical depth where Q²·T/(g·A³) = 1 (minimum specific energy), by bisection.
    /// </summary>
    /// <exception cref="InvalidOperationException">No critical depth within a closed conduit.</exception>
    public static double CriticalDepth(ChannelSection section, double discharge)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (!(discharge > 0)) throw new ArgumentOutOfRangeException(nameof(discharge), "Discharge must be positive.");
        double F(double y)
        {
            double a = section.Area(y);
            return discharge * discharge * section.TopWidth(y) / (Gravity * a * a * a) - 1;
        }
        double hi;
        if (double.IsPositiveInfinity(section.MaxDepth))
        {
            hi = 1;
            while (F(hi) > 0) { hi *= 2; if (hi > 1e6) throw new InvalidOperationException("Critical depth not found."); }
        }
        else
        {
            hi = section.MaxDepth * (1 - 1e-9);
            if (F(hi) > 0) throw new InvalidOperationException("Flow is supercritical even at full conduit depth; no critical depth.");
        }
        return Bisect(y => -F(y), hi * 1e-12, hi);
    }

    /// <summary>Critical slope S_c at which the normal depth equals the critical depth for discharge Q.</summary>
    public static double CriticalSlope(ChannelSection section, double discharge, double manningN)
    {
        double yc = CriticalDepth(section, discharge);
        double a = section.Area(yc), r = section.HydraulicRadius(yc);
        double k = a * Math.Pow(r, 2.0 / 3.0) / manningN;
        return discharge * discharge / (k * k);
    }

    /// <summary>Uniform-flow state: normal depth plus all section properties.</summary>
    public static SectionFlow UniformFlow(ChannelSection section, double discharge, double manningN, double slope) =>
        Analyze(section, discharge, NormalDepth(section, discharge, manningN, slope));

    /// <summary>Depth (m) giving the maximum Manning discharge in a closed conduit (golden-section search).</summary>
    public static double DepthOfMaxDischarge(ChannelSection section, double manningN, double slope)
    {
        double a = 0.5 * section.MaxDepth, b = section.MaxDepth;
        const double g = 0.6180339887498949;
        double c = b - g * (b - a), d = a + g * (b - a);
        for (int i = 0; i < 100; i++)
        {
            if (ManningDischarge(section, c, manningN, slope) > ManningDischarge(section, d, manningN, slope)) b = d; else a = c;
            c = b - g * (b - a);
            d = a + g * (b - a);
        }
        return 0.5 * (a + b);
    }

    internal static double Bisect(Func<double, double> f, double lo, double hi)
    {
        double flo = f(lo);
        for (int i = 0; i < 200; i++)
        {
            double mid = 0.5 * (lo + hi);
            double fm = f(mid);
            if ((fm < 0) == (flo < 0)) { lo = mid; flo = fm; } else hi = mid;
            if (hi - lo <= 1e-13 * Math.Max(1, hi)) break;
        }
        return 0.5 * (lo + hi);
    }

    internal static void CheckNS(double n, double s)
    {
        if (!(n > 0)) throw new ArgumentOutOfRangeException(nameof(n), "Manning n must be positive.");
        if (!(s > 0)) throw new ArgumentOutOfRangeException(nameof(s), "Slope must be positive.");
    }
}

/// <summary>Pressure-pipe friction losses (SI).</summary>
public static class PipeFlow
{
    /// <summary>Kinematic viscosity of water at 20 °C, m²/s.</summary>
    public const double WaterViscosity20C = 1.004e-6;

    /// <summary>
    /// Hazen–Williams head loss h_f = 10.67·L·Q^1.852 / (C^1.852·D^4.8704) in metres (SI form), Q in m³/s, D and L in m.
    /// C ≈ 140 PVC/HDPE, 130 new steel, 100 old cast iron.
    /// </summary>
    public static double HazenWilliamsHeadLoss(double discharge, double diameter, double length, double c)
    {
        CheckPipe(discharge, diameter, length);
        if (!(c > 0)) throw new ArgumentOutOfRangeException(nameof(c), "Hazen–Williams C must be positive.");
        return 10.67 * length * Math.Pow(discharge, 1.852) / (Math.Pow(c, 1.852) * Math.Pow(diameter, 4.8704));
    }

    /// <summary>Hazen–Williams discharge (m³/s) for a given head loss (inverse of <see cref="HazenWilliamsHeadLoss"/>).</summary>
    public static double HazenWilliamsDischarge(double headLoss, double diameter, double length, double c)
    {
        if (!(headLoss >= 0)) throw new ArgumentOutOfRangeException(nameof(headLoss), "Head loss must be non-negative.");
        CheckPipe(0, diameter, length);
        return Math.Pow(headLoss * Math.Pow(c, 1.852) * Math.Pow(diameter, 4.8704) / (10.67 * length), 1 / 1.852);
    }

    /// <summary>Reynolds number Re = V·D/ν.</summary>
    public static double Reynolds(double velocity, double diameter, double kinematicViscosity = WaterViscosity20C) =>
        Math.Abs(velocity) * diameter / kinematicViscosity;

    /// <summary>
    /// Darcy friction factor by Swamee &amp; Jain (1976): f = 0.25 / [log₁₀(ε/(3.7D) + 5.74/Re^0.9)]² for turbulent flow
    /// (within ~1 % of Colebrook for 5000 ≤ Re ≤ 1e8, 1e-6 ≤ ε/D ≤ 1e-2); f = 64/Re for Re &lt; 2000.
    /// </summary>
    public static double SwameeJain(double reynolds, double relativeRoughness)
    {
        if (!(reynolds > 0)) throw new ArgumentOutOfRangeException(nameof(reynolds), "Reynolds number must be positive.");
        if (reynolds < 2000) return 64 / reynolds;
        double l = Math.Log10(relativeRoughness / 3.7 + 5.74 / Math.Pow(reynolds, 0.9));
        return 0.25 / (l * l);
    }

    /// <summary>Darcy friction factor from the implicit Colebrook–White equation (fixed-point iteration); 64/Re when laminar.</summary>
    public static double Colebrook(double reynolds, double relativeRoughness)
    {
        if (!(reynolds > 0)) throw new ArgumentOutOfRangeException(nameof(reynolds), "Reynolds number must be positive.");
        if (reynolds < 2000) return 64 / reynolds;
        double x = 1 / Math.Sqrt(SwameeJain(reynolds, relativeRoughness));
        for (int i = 0; i < 50; i++)
        {
            double nx = -2 * Math.Log10(relativeRoughness / 3.7 + 2.51 * x / reynolds);
            if (Math.Abs(nx - x) < 1e-12) { x = nx; break; }
            x = nx;
        }
        return 1 / (x * x);
    }

    /// <summary>
    /// Darcy–Weisbach friction loss h_f = f·(L/D)·V²/(2g) with the Swamee–Jain friction factor.
    /// </summary>
    /// <param name="discharge">Q, m³/s.</param>
    /// <param name="diameter">Internal diameter, m.</param>
    /// <param name="length">Pipe length, m.</param>
    /// <param name="roughness">Absolute roughness ε, m (0.0015e-3 PVC, 0.045e-3 commercial steel, 0.26e-3 cast iron).</param>
    /// <param name="kinematicViscosity">ν, m²/s.</param>
    public static PipeFlowResult DarcyWeisbach(double discharge, double diameter, double length, double roughness, double kinematicViscosity = WaterViscosity20C)
    {
        CheckPipe(discharge, diameter, length);
        if (roughness < 0) throw new ArgumentOutOfRangeException(nameof(roughness), "Roughness must be non-negative.");
        double v = discharge / (Math.PI * diameter * diameter / 4);
        double re = Reynolds(v, diameter, kinematicViscosity);
        if (re == 0) return new PipeFlowResult(0, 0, 0, 0, true);
        double f = SwameeJain(re, roughness / diameter);
        return new PipeFlowResult(v, re, f, f * length / diameter * v * v / (2 * OpenChannel.Gravity), re < 2000);
    }

    private static void CheckPipe(double q, double d, double l)
    {
        if (q < 0) throw new ArgumentOutOfRangeException(nameof(q), "Discharge must be non-negative.");
        if (!(d > 0)) throw new ArgumentOutOfRangeException(nameof(d), "Diameter must be positive.");
        if (!(l > 0)) throw new ArgumentOutOfRangeException(nameof(l), "Length must be positive.");
    }
}

/// <summary>Sizing of drains, culverts and pressure pipes for a design discharge.</summary>
public static class ChannelDesign
{
    /// <summary>Common commercial / precast diameters, m (200 mm … 3000 mm).</summary>
    public static IReadOnlyList<double> StandardDiameters { get; } =
        [0.2, 0.25, 0.3, 0.375, 0.45, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0, 1.2, 1.35, 1.5, 1.8, 2.1, 2.4, 2.7, 3.0];

    /// <summary>
    /// Smallest standard circular pipe/culvert whose normal depth for <paramref name="discharge"/> is at most
    /// <paramref name="maxDepthRatio"/>·D (part-full Manning flow).
    /// </summary>
    /// <exception cref="InvalidOperationException">No candidate diameter is large enough.</exception>
    public static SizingResult SizeCircularPipe(double discharge, double slope, double manningN, double maxDepthRatio = 0.8, IReadOnlyList<double>? diameters = null)
    {
        if (maxDepthRatio is <= 0 or > 0.938) throw new ArgumentOutOfRangeException(nameof(maxDepthRatio), "Depth ratio must be in (0, 0.938].");
        foreach (double d in (diameters ?? StandardDiameters).OrderBy(x => x))
        {
            var sec = new CircularSection(d);
            if (OpenChannel.ManningDischarge(sec, maxDepthRatio * d, manningN, slope) < discharge) continue;
            var flow = OpenChannel.UniformFlow(sec, discharge, manningN, slope);
            double full = OpenChannel.ManningDischarge(sec, d, manningN, slope);
            return new SizingResult(sec, flow, flow.Depth / d, full, d);
        }
        throw new InvalidOperationException("No candidate diameter can carry the discharge; use multiple barrels or a box culvert.");
    }

    /// <summary>
    /// Rectangular channel with width/depth ratio <paramref name="widthToDepth"/> (2 = best hydraulic section) carrying the discharge
    /// at normal depth, plus freeboard (default max(0.3 m, 0.2·y), cf. Bina Marga drainage guidance).
    /// </summary>
    public static SizingResult SizeRectangularChannel(double discharge, double slope, double manningN, double widthToDepth = 2, double? freeboard = null)
    {
        if (!(discharge > 0)) throw new ArgumentOutOfRangeException(nameof(discharge), "Discharge must be positive.");
        if (!(widthToDepth > 0)) throw new ArgumentOutOfRangeException(nameof(widthToDepth), "Width/depth ratio must be positive.");
        OpenChannel.CheckNS(manningN, slope);
        double Q(double y) => OpenChannel.ManningDischarge(new RectangularSection(widthToDepth * y), y, manningN, slope);
        double hi = 0.1;
        while (Q(hi) < discharge) hi *= 2;
        double y = OpenChannel.Bisect(v => Q(v) - discharge, 1e-9, hi);
        var sec = new RectangularSection(widthToDepth * y);
        double fb = freeboard ?? Math.Max(0.3, 0.2 * y);
        return new SizingResult(sec, OpenChannel.Analyze(sec, discharge, y), 0, OpenChannel.ManningDischarge(sec, y + fb, manningN, slope), y + fb);
    }

    /// <summary>
    /// Best hydraulic trapezoidal section for side slope z: b = 2y(√(1 + z²) − z) (Chow 1959, Table 7-1), sized by Manning, plus freeboard.
    /// </summary>
    public static SizingResult SizeTrapezoidalChannel(double discharge, double slope, double manningN, double sideSlope, double? freeboard = null)
    {
        if (!(discharge > 0)) throw new ArgumentOutOfRangeException(nameof(discharge), "Discharge must be positive.");
        if (sideSlope < 0) throw new ArgumentOutOfRangeException(nameof(sideSlope), "Side slope must be non-negative.");
        OpenChannel.CheckNS(manningN, slope);
        double ratio = 2 * (Math.Sqrt(1 + sideSlope * sideSlope) - sideSlope);
        TrapezoidalSection Sec(double y) => new(ratio * y, sideSlope);
        double Q(double y) => OpenChannel.ManningDischarge(Sec(y), y, manningN, slope);
        double hi = 0.1;
        while (Q(hi) < discharge) hi *= 2;
        double yN = OpenChannel.Bisect(v => Q(v) - discharge, 1e-9, hi);
        var sec = Sec(yN);
        double fb = freeboard ?? Math.Max(0.3, 0.2 * yN);
        return new SizingResult(sec, OpenChannel.Analyze(sec, discharge, yN), 0, OpenChannel.ManningDischarge(sec, yN + fb, manningN, slope), yN + fb);
    }

    /// <summary>Smallest standard diameter whose Darcy–Weisbach loss over <paramref name="length"/> stays below <paramref name="maxHeadLoss"/>.</summary>
    /// <exception cref="InvalidOperationException">No candidate diameter is large enough.</exception>
    public static (double Diameter, PipeFlowResult Flow) SizePressurePipe(double discharge, double length, double maxHeadLoss, double roughness, IReadOnlyList<double>? diameters = null)
    {
        foreach (double d in (diameters ?? StandardDiameters).OrderBy(x => x))
        {
            var r = PipeFlow.DarcyWeisbach(discharge, d, length, roughness);
            if (r.HeadLoss <= maxHeadLoss) return (d, r);
        }
        throw new InvalidOperationException("No candidate diameter keeps the head loss within the limit.");
    }
}
