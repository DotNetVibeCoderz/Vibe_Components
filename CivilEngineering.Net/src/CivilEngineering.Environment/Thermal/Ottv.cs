namespace CivilEngineering.Environment.Thermal;

/// <summary>Eight façade orientations used by SNI 6389 solar factors.</summary>
public enum FacadeOrientation
{
    /// <summary>North (Utara).</summary>
    North,
    /// <summary>North-east (Timur Laut).</summary>
    NorthEast,
    /// <summary>East (Timur).</summary>
    East,
    /// <summary>South-east (Tenggara).</summary>
    SouthEast,
    /// <summary>South (Selatan).</summary>
    South,
    /// <summary>South-west (Barat Daya).</summary>
    SouthWest,
    /// <summary>West (Barat).</summary>
    West,
    /// <summary>North-west (Barat Laut).</summary>
    NorthWest,
}

/// <summary>One façade (wall orientation) for the OTTV calculation.</summary>
/// <param name="Orientation">Façade orientation.</param>
/// <param name="GrossArea">Gross wall area including glazing A₀ᵢ in m².</param>
/// <param name="GlazingArea">Fenestration area in m².</param>
/// <param name="WallU">U-value of the opaque wall U_w in W/(m²·K).</param>
/// <param name="GlazingU">U-value of the fenestration U_f in W/(m²·K).</param>
/// <param name="WallAbsorptance">Solar absorptance α of the wall's outer surface (0…1; e.g. white paint 0.3, brick 0.89).</param>
/// <param name="ShadingCoefficient">Effective shading coefficient SC = SC_k (glass) × SC_eff (external shading).</param>
/// <param name="WallArealMass">Areal mass of the wall in kg/m², selecting TD_ek (SNI 6389 table).</param>
public sealed record OttvFacade(
    FacadeOrientation Orientation,
    double GrossArea,
    double GlazingArea,
    double WallU,
    double GlazingU,
    double WallAbsorptance,
    double ShadingCoefficient,
    double WallArealMass);

/// <summary>Per-façade OTTV breakdown in W/m² of gross wall area.</summary>
/// <param name="Facade">Input façade.</param>
/// <param name="WindowToWallRatio">WWR.</param>
/// <param name="SolarFactor">SF in W/m² for the orientation.</param>
/// <param name="EquivalentTemperatureDifference">TD_ek in K.</param>
/// <param name="WallConduction">α·U_w·(1 − WWR)·TD_ek.</param>
/// <param name="GlazingConduction">U_f·WWR·ΔT.</param>
/// <param name="GlazingSolar">SC·WWR·SF.</param>
public sealed record OttvFacadeResult(OttvFacade Facade, double WindowToWallRatio, double SolarFactor, double EquivalentTemperatureDifference, double WallConduction, double GlazingConduction, double GlazingSolar)
{
    /// <summary>Façade OTTV in W/m².</summary>
    public double Ottv => WallConduction + GlazingConduction + GlazingSolar;
}

/// <summary>Overall OTTV result.</summary>
/// <param name="Facades">Per-façade breakdown.</param>
/// <param name="Ottv">Area-weighted OTTV in W/m².</param>
/// <param name="Limit">Maximum allowed value in W/m² (35 per SNI 6389:2020).</param>
public sealed record OttvResult(IReadOnlyList<OttvFacadeResult> Facades, double Ottv, double Limit)
{
    /// <summary>True when OTTV ≤ limit.</summary>
    public bool Complies => Ottv <= Limit;
}

/// <summary>Roof input for RTTV.</summary>
/// <param name="RoofArea">Opaque roof area A_r in m².</param>
/// <param name="SkylightArea">Skylight area A_s in m².</param>
/// <param name="RoofU">Opaque roof U-value in W/(m²·K).</param>
/// <param name="SkylightU">Skylight U-value in W/(m²·K).</param>
/// <param name="RoofAbsorptance">Solar absorptance α of the roof surface.</param>
/// <param name="SkylightShadingCoefficient">Shading coefficient of the skylight.</param>
/// <param name="RoofArealMass">Areal mass of the roof in kg/m² (selects TD_ek).</param>
public sealed record RttvRoof(double RoofArea, double SkylightArea, double RoofU, double SkylightU, double RoofAbsorptance, double SkylightShadingCoefficient, double RoofArealMass);

/// <summary>RTTV result in W/m².</summary>
/// <param name="RoofConduction">α·A_r·U_r·TD_ek / A₀.</param>
/// <param name="SkylightConduction">A_s·U_s·ΔT / A₀.</param>
/// <param name="SkylightSolar">A_s·SC·SF / A₀.</param>
/// <param name="Limit">Maximum allowed value in W/m².</param>
public sealed record RttvResult(double RoofConduction, double SkylightConduction, double SkylightSolar, double Limit)
{
    /// <summary>Roof thermal transfer value in W/m².</summary>
    public double Rttv => RoofConduction + SkylightConduction + SkylightSolar;

    /// <summary>True when RTTV ≤ limit.</summary>
    public bool Complies => Rttv <= Limit;
}

/// <summary>
/// Overall and roof thermal transfer value per SNI 6389:2020 "Konservasi energi selubung
/// bangunan pada bangunan gedung":
/// OTTVᵢ = α·U_w·(1 − WWR)·TD_ek + U_f·WWR·ΔT + SC·WWR·SF, OTTV = Σ(A₀ᵢ·OTTVᵢ)/ΣA₀ᵢ ≤ 35 W/m²;
/// RTTV = (α·A_r·U_r·TD_ek + A_s·U_s·ΔT + A_s·SC·SF)/A₀ ≤ 35 W/m². ΔT = 5 K.
/// </summary>
public static class Ottv
{
    /// <summary>Design indoor/outdoor temperature difference ΔT for fenestration conduction (5 K).</summary>
    public const double DeltaT = 5.0;

    /// <summary>Maximum OTTV/RTTV (35 W/m²).</summary>
    public const double Limit = 35.0;

    /// <summary>Skylight solar factor for horizontal fenestration, W/m².</summary>
    public const double RoofSolarFactor = 316.0;

    /// <summary>
    /// Solar factor SF in W/m² for vertical fenestration by orientation (SNI 6389 table): N 130,
    /// NE 113, E 112, SE 97, S 97, SW 176, W 243, NW 211.
    /// </summary>
    public static double SolarFactor(FacadeOrientation orientation) => orientation switch
    {
        FacadeOrientation.North => 130,
        FacadeOrientation.NorthEast => 113,
        FacadeOrientation.East => 112,
        FacadeOrientation.SouthEast => 97,
        FacadeOrientation.South => 97,
        FacadeOrientation.SouthWest => 176,
        FacadeOrientation.West => 243,
        FacadeOrientation.NorthWest => 211,
        _ => throw new ArgumentOutOfRangeException(nameof(orientation)),
    };

    /// <summary>Nearest of the eight orientations to an outward-normal azimuth in degrees from north.</summary>
    public static FacadeOrientation OrientationFromAzimuth(double azimuthDeg)
    {
        double a = ((azimuthDeg % 360) + 360) % 360;
        return (FacadeOrientation)((int)Math.Floor((a + 22.5) / 45.0) % 8);
    }

    /// <summary>Equivalent temperature difference TD_ek for walls in K by areal mass (kg/m²): &lt;125 → 15, 125–195 → 12, &gt;195 → 10.</summary>
    public static double WallEquivalentTemperatureDifference(double arealMass) =>
        arealMass < 125 ? 15 : arealMass <= 195 ? 12 : 10;

    /// <summary>Equivalent temperature difference TD_ek for roofs in K by areal mass (kg/m²): &lt;50 → 24, 50–230 → 20, &gt;230 → 16.</summary>
    public static double RoofEquivalentTemperatureDifference(double arealMass) =>
        arealMass < 50 ? 24 : arealMass <= 230 ? 20 : 16;

    /// <summary>OTTV of one façade.</summary>
    public static OttvFacadeResult Facade(OttvFacade f)
    {
        ArgumentNullException.ThrowIfNull(f);
        if (!(f.GrossArea > 0)) throw new ArgumentOutOfRangeException(nameof(f), "Gross façade area must be positive.");
        if (f.GlazingArea < 0 || f.GlazingArea > f.GrossArea) throw new ArgumentOutOfRangeException(nameof(f), "Glazing area must be within 0…gross area.");
        if (f.WallAbsorptance is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(f), "Absorptance must be within 0…1.");
        double wwr = f.GlazingArea / f.GrossArea;
        double sf = SolarFactor(f.Orientation);
        double td = WallEquivalentTemperatureDifference(f.WallArealMass);
        return new OttvFacadeResult(f, wwr, sf, td,
            f.WallAbsorptance * f.WallU * (1 - wwr) * td,
            f.GlazingU * wwr * DeltaT,
            f.ShadingCoefficient * wwr * sf);
    }

    /// <summary>Area-weighted OTTV of the whole envelope.</summary>
    public static OttvResult Compute(IEnumerable<OttvFacade> facades)
    {
        ArgumentNullException.ThrowIfNull(facades);
        var results = new List<OttvFacadeResult>();
        double sumA = 0, sumAO = 0;
        foreach (var f in facades)
        {
            var r = Facade(f);
            results.Add(r);
            sumA += f.GrossArea;
            sumAO += f.GrossArea * r.Ottv;
        }
        if (results.Count == 0) throw new ArgumentException("At least one façade is required.", nameof(facades));
        return new OttvResult(results, sumAO / sumA, Limit);
    }

    /// <summary>Roof thermal transfer value.</summary>
    public static RttvResult Roof(RttvRoof roof)
    {
        ArgumentNullException.ThrowIfNull(roof);
        double a0 = roof.RoofArea + roof.SkylightArea;
        if (!(a0 > 0) || roof.RoofArea < 0 || roof.SkylightArea < 0) throw new ArgumentOutOfRangeException(nameof(roof), "Roof areas must be non-negative with a positive total.");
        double td = RoofEquivalentTemperatureDifference(roof.RoofArealMass);
        return new RttvResult(
            roof.RoofAbsorptance * roof.RoofArea * roof.RoofU * td / a0,
            roof.SkylightArea * roof.SkylightU * DeltaT / a0,
            roof.SkylightArea * roof.SkylightShadingCoefficient * RoofSolarFactor / a0,
            Limit);
    }
}
