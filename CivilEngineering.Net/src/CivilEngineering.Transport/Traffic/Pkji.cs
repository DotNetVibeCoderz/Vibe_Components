using CivilEngineering.Transport.Design;

namespace CivilEngineering.Transport.Traffic;

/// <summary>Urban road types of PKJI 2014 (Pedoman Kapasitas Jalan Indonesia), jalan perkotaan.</summary>
public enum UrbanRoadType
{
    /// <summary>2/2TT: two-lane two-way undivided (capacity for both directions).</summary>
    TwoLaneUndivided,
    /// <summary>4/2TT: four-lane two-way undivided (capacity for both directions).</summary>
    FourLaneUndivided,
    /// <summary>4/2T: four-lane divided (capacity per direction).</summary>
    FourLaneDivided,
    /// <summary>6/2T: six-lane divided (capacity per direction).</summary>
    SixLaneDivided,
    /// <summary>One-way road (capacity for the carriageway).</summary>
    OneWay,
}

/// <summary>Side friction class (kelas hambatan samping).</summary>
public enum SideFrictionClass
{
    /// <summary>Very low (SR).</summary>
    VeryLow,
    /// <summary>Low (R).</summary>
    Low,
    /// <summary>Medium (S).</summary>
    Medium,
    /// <summary>High (T).</summary>
    High,
    /// <summary>Very high (ST).</summary>
    VeryHigh,
}

/// <summary>PKJI 2014 urban road segment input.</summary>
/// <param name="RoadType">Road type.</param>
/// <param name="LaneWidth">Effective lane width in m (for 2/2TT: total carriageway width).</param>
/// <param name="SideFriction">Side friction class.</param>
/// <param name="SideClearance">Effective shoulder width, or kerb-to-obstruction distance for kerbed roads, in m.</param>
/// <param name="HasKerb">True for kerbed roads (kereb), false for shoulders (bahu).</param>
/// <param name="CityPopulationMillions">City population in millions.</param>
/// <param name="DirectionalSplit">Share of the heavier direction (0.5–0.7), undivided roads only.</param>
/// <param name="OneWayLanes">Lanes for one-way roads.</param>
public sealed record UrbanRoadSegment(
    UrbanRoadType RoadType,
    double LaneWidth,
    SideFrictionClass SideFriction,
    double SideClearance,
    bool HasKerb,
    double CityPopulationMillions,
    double DirectionalSplit = 0.5,
    int OneWayLanes = 2);

/// <summary>Capacity breakdown and performance (PKJI 2014).</summary>
/// <param name="BaseCapacity">C₀ for the analysis unit in pcu/h (skr/jam).</param>
/// <param name="WidthFactor">FC_LJ (lane width).</param>
/// <param name="SplitFactor">FC_PA (directional split).</param>
/// <param name="SideFrictionFactor">FC_HS (side friction).</param>
/// <param name="CitySizeFactor">FC_UK (city size).</param>
/// <param name="Capacity">C = C₀·FC_LJ·FC_PA·FC_HS·FC_UK in pcu/h.</param>
/// <param name="Flow">Demand flow in pcu/h, if supplied.</param>
public sealed record UrbanRoadCapacity(double BaseCapacity, double WidthFactor, double SplitFactor, double SideFrictionFactor, double CitySizeFactor, double Capacity, double? Flow)
{
    /// <summary>Degree of saturation DS = Q/C (null without flow).</summary>
    public double? DegreeOfSaturation => Flow / Capacity;

    /// <summary>Level of service from DS (null without flow).</summary>
    public char? LevelOfService => DegreeOfSaturation is { } ds ? PkjiUrbanRoad.LevelOfService(ds) : null;

    /// <summary>PKJI recommends DS ≤ 0.85 for design.</summary>
    public bool? MeetsDesignTarget => DegreeOfSaturation is { } ds ? ds <= 0.85 : null;
}

/// <summary>
/// Urban road segment capacity per PKJI 2014 (Kementerian PUPR, Pedoman Kapasitas Jalan Indonesia,
/// Jalan Perkotaan; factor tables carried over from MKJI 1997):
/// C = C₀ × FC_LJ × FC_PA × FC_HS × FC_UK (C0 × FCw × FCsp × FCsf × FCcs).
/// </summary>
public static class PkjiUrbanRoad
{
    private static readonly double[] W4 = [3.00, 3.25, 3.50, 3.75, 4.00];
    private static readonly double[] FcwDivided = [0.92, 0.96, 1.00, 1.04, 1.08];
    private static readonly double[] FcwFourUndivided = [0.91, 0.95, 1.00, 1.05, 1.09];
    private static readonly double[] W2 = [5, 6, 7, 8, 9, 10, 11];
    private static readonly double[] FcwTwoLane = [0.56, 0.87, 1.00, 1.14, 1.25, 1.29, 1.34];
    private static readonly double[] SplitX = [0.50, 0.55, 0.60, 0.65, 0.70];
    private static readonly double[] SplitTwoLane = [1.00, 0.97, 0.94, 0.91, 0.88];
    private static readonly double[] SplitFourLane = [1.00, 0.985, 0.97, 0.955, 0.94];
    private static readonly double[] Clear = [0.5, 1.0, 1.5, 2.0];

    // [class][width] tables: shoulder / kerb, for 4/2T, 4/2TT, 2/2TT (also one-way).
    private static readonly double[][] ShoulderDivided = [[0.96, 0.98, 1.01, 1.03], [0.94, 0.97, 1.00, 1.02], [0.92, 0.95, 0.98, 1.00], [0.88, 0.92, 0.95, 0.98], [0.84, 0.88, 0.92, 0.96]];
    private static readonly double[][] ShoulderFourUndivided = [[0.96, 0.99, 1.01, 1.03], [0.94, 0.97, 1.00, 1.02], [0.92, 0.95, 0.98, 1.00], [0.87, 0.91, 0.94, 0.98], [0.80, 0.86, 0.90, 0.95]];
    private static readonly double[][] ShoulderTwoLane = [[0.94, 0.96, 0.99, 1.01], [0.92, 0.94, 0.97, 1.00], [0.89, 0.92, 0.95, 0.98], [0.82, 0.86, 0.90, 0.95], [0.73, 0.79, 0.85, 0.91]];
    private static readonly double[][] KerbDivided = [[0.95, 0.97, 0.99, 1.01], [0.94, 0.96, 0.98, 1.00], [0.91, 0.93, 0.95, 0.98], [0.86, 0.89, 0.92, 0.95], [0.81, 0.85, 0.88, 0.92]];
    private static readonly double[][] KerbFourUndivided = [[0.95, 0.97, 0.99, 1.01], [0.93, 0.95, 0.97, 1.00], [0.90, 0.92, 0.95, 0.97], [0.84, 0.87, 0.90, 0.93], [0.77, 0.81, 0.85, 0.90]];
    private static readonly double[][] KerbTwoLane = [[0.93, 0.95, 0.97, 0.99], [0.90, 0.92, 0.95, 0.97], [0.86, 0.88, 0.91, 0.94], [0.78, 0.81, 0.84, 0.88], [0.68, 0.72, 0.77, 0.82]];

    /// <summary>Computes capacity and, if <paramref name="flowPcu"/> (pcu/h) is given, the degree of saturation.</summary>
    public static UrbanRoadCapacity Capacity(UrbanRoadSegment segment, double? flowPcu = null)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (!(segment.LaneWidth > 0)) throw new ArgumentOutOfRangeException(nameof(segment), "Lane width must be positive.");
        if (segment.SideClearance < 0 || segment.CityPopulationMillions < 0) throw new ArgumentOutOfRangeException(nameof(segment));
        if (segment.DirectionalSplit is < 0.5 or > 1) throw new ArgumentOutOfRangeException(nameof(segment), "Directional split is the heavier direction's share (0.5–1).");
        if (flowPcu < 0) throw new ArgumentOutOfRangeException(nameof(flowPcu));

        double c0, fcw, fcsp = 1, fcsf;
        int cls = (int)segment.SideFriction;
        double sf(double[][] t) => GeometricDesign.Interpolate(Clear, t[cls], segment.SideClearance);
        switch (segment.RoadType)
        {
            case UrbanRoadType.TwoLaneUndivided:
                c0 = 2900;
                fcw = GeometricDesign.Interpolate(W2, FcwTwoLane, segment.LaneWidth);
                fcsp = GeometricDesign.Interpolate(SplitX, SplitTwoLane, segment.DirectionalSplit);
                fcsf = sf(segment.HasKerb ? KerbTwoLane : ShoulderTwoLane);
                break;
            case UrbanRoadType.FourLaneUndivided:
                c0 = 1500 * 4;
                fcw = GeometricDesign.Interpolate(W4, FcwFourUndivided, segment.LaneWidth);
                fcsp = GeometricDesign.Interpolate(SplitX, SplitFourLane, segment.DirectionalSplit);
                fcsf = sf(segment.HasKerb ? KerbFourUndivided : ShoulderFourUndivided);
                break;
            case UrbanRoadType.FourLaneDivided:
                c0 = 1650 * 2;
                fcw = GeometricDesign.Interpolate(W4, FcwDivided, segment.LaneWidth);
                fcsf = sf(segment.HasKerb ? KerbDivided : ShoulderDivided);
                break;
            case UrbanRoadType.SixLaneDivided:
                c0 = 1650 * 3;
                fcw = GeometricDesign.Interpolate(W4, FcwDivided, segment.LaneWidth);
                fcsf = 1 - 0.8 * (1 - sf(segment.HasKerb ? KerbDivided : ShoulderDivided)); // FC6,HS = 1 − 0.8(1 − FC4,HS)
                break;
            case UrbanRoadType.OneWay:
                if (segment.OneWayLanes < 1) throw new ArgumentOutOfRangeException(nameof(segment), "One-way roads need at least one lane.");
                c0 = 1650 * segment.OneWayLanes;
                fcw = GeometricDesign.Interpolate(W4, FcwDivided, segment.LaneWidth);
                fcsf = sf(segment.HasKerb ? KerbTwoLane : ShoulderTwoLane);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(segment));
        }
        double fccs = CitySizeFactor(segment.CityPopulationMillions);
        double cap = c0 * fcw * fcsp * fcsf * fccs;
        return new UrbanRoadCapacity(c0, fcw, fcsp, fcsf, fccs, cap, flowPcu);
    }

    /// <summary>City size factor FC_UK: &lt;0.1 M 0.86; 0.1–0.5 0.90; 0.5–1.0 0.94; 1.0–3.0 1.00; &gt;3.0 1.04.</summary>
    public static double CitySizeFactor(double populationMillions) => populationMillions switch
    {
        < 0.1 => 0.86,
        < 0.5 => 0.90,
        < 1.0 => 0.94,
        <= 3.0 => 1.00,
        _ => 1.04,
    };

    /// <summary>
    /// Level of service from the degree of saturation (V/C thresholds of Permenhub PM 96/2015):
    /// A ≤ 0.20, B ≤ 0.44, C ≤ 0.74, D ≤ 0.84, E ≤ 1.00, F &gt; 1.00.
    /// </summary>
    public static char LevelOfService(double degreeOfSaturation) => degreeOfSaturation switch
    {
        <= 0.20 => 'A',
        <= 0.44 => 'B',
        <= 0.74 => 'C',
        <= 0.84 => 'D',
        <= 1.00 => 'E',
        _ => 'F',
    };

    /// <summary>
    /// Converts a classified count (veh/h) to pcu/h with PKJI/MKJI urban equivalents: light vehicles
    /// 1.0; heavy vehicles 1.3 (1.2 at high flow); motorcycles 0.40 (0.25 at high flow; 2/2TT ≤ 6 m: 0.5/0.35).
    /// High flow means ≥ 1800 veh/h (2/2TT), ≥ 3700 (4/2TT) or ≥ 1050 veh/h per direction (divided/one-way).
    /// </summary>
    public static double EquivalentFlow(UrbanRoadType type, double lightVehicles, double heavyVehicles, double motorcycles, double carriagewayWidth = 7)
    {
        if (lightVehicles < 0 || heavyVehicles < 0 || motorcycles < 0) throw new ArgumentOutOfRangeException(nameof(lightVehicles));
        double total = lightVehicles + heavyVehicles + motorcycles;
        bool high = type switch
        {
            UrbanRoadType.TwoLaneUndivided => total >= 1800,
            UrbanRoadType.FourLaneUndivided => total >= 3700,
            _ => total >= 1050,
        };
        double hv = high ? 1.2 : 1.3;
        double mc = type == UrbanRoadType.TwoLaneUndivided && carriagewayWidth <= 6
            ? (high ? 0.35 : 0.5)
            : (high ? 0.25 : 0.40);
        return lightVehicles + hv * heavyVehicles + mc * motorcycles;
    }
}
