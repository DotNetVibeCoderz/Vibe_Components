namespace CivilEngineering.Environment.Thermal;

/// <summary>Building material thermal properties.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Conductivity">Thermal conductivity λ in W/(m·K); NaN for layers defined by a fixed resistance.</param>
/// <param name="Density">Density ρ in kg/m³.</param>
/// <param name="SpecificHeat">Specific heat capacity c in J/(kg·K).</param>
/// <param name="FixedResistance">Thermal resistance in m²K/W for air gaps and similar layers whose resistance does not scale with thickness; null otherwise.</param>
public sealed record Material(string Name, double Conductivity, double Density, double SpecificHeat, double? FixedResistance = null)
{
    /// <summary>Thermal resistance R in m²K/W of a layer <paramref name="thickness"/> metres thick.</summary>
    public double Resistance(double thickness)
    {
        if (FixedResistance is { } r) return r;
        if (!(thickness > 0)) throw new ArgumentOutOfRangeException(nameof(thickness), "Layer thickness must be positive.");
        if (!(Conductivity > 0)) throw new InvalidOperationException($"Material '{Name}' has no valid conductivity.");
        return thickness / Conductivity;
    }
}

/// <summary>
/// Typical design values of common Indonesian building materials. Conductivities follow the
/// informative tables used with SNI 6389 (OTTV calculations) and CIBSE Guide A (2015) Table 3.x;
/// verify against product data for compliance submissions.
/// </summary>
public static class MaterialLibrary
{
    /// <summary>Dense cast concrete (λ 1.448 W/mK, 2400 kg/m³).</summary>
    public static Material Concrete { get; } = new("Concrete (dense)", 1.448, 2400, 880);

    /// <summary>Lightweight concrete (λ 0.40 W/mK, 1200 kg/m³).</summary>
    public static Material LightweightConcrete { get; } = new("Concrete (lightweight)", 0.40, 1200, 1000);

    /// <summary>Common clay brick, "bata merah" (λ 0.807 W/mK, 1760 kg/m³).</summary>
    public static Material Brick { get; } = new("Clay brick (bata merah)", 0.807, 1760, 840);

    /// <summary>Autoclaved aerated concrete block, "hebel"/AAC (λ 0.16 W/mK, 600 kg/m³).</summary>
    public static Material Aac { get; } = new("AAC block (hebel)", 0.16, 600, 1000);

    /// <summary>Concrete hollow block, "batako" (λ 0.70 W/mK equivalent, 1200 kg/m³).</summary>
    public static Material ConcreteBlock { get; } = new("Concrete block (batako)", 0.70, 1200, 840);

    /// <summary>Cement–sand plaster/render (λ 0.533 W/mK, 1568 kg/m³).</summary>
    public static Material CementPlaster { get; } = new("Cement plaster", 0.533, 1568, 840);

    /// <summary>Gypsum plasterboard (λ 0.17 W/mK, 800 kg/m³).</summary>
    public static Material Gypsum { get; } = new("Gypsum board", 0.17, 800, 1090);

    /// <summary>Calcium silicate board (λ 0.24 W/mK, 1000 kg/m³).</summary>
    public static Material CalciumSilicate { get; } = new("Calcium silicate board", 0.24, 1000, 1000);

    /// <summary>Float glass (λ 1.053 W/mK, 2500 kg/m³).</summary>
    public static Material Glass { get; } = new("Glass", 1.053, 2500, 840);

    /// <summary>Mineral (rock/glass) wool insulation (λ 0.035 W/mK, 40 kg/m³).</summary>
    public static Material MineralWool { get; } = new("Mineral wool", 0.035, 40, 840);

    /// <summary>Expanded polystyrene insulation (λ 0.035 W/mK, 20 kg/m³).</summary>
    public static Material Eps { get; } = new("EPS insulation", 0.035, 20, 1300);

    /// <summary>Extruded polystyrene insulation (λ 0.030 W/mK, 35 kg/m³).</summary>
    public static Material Xps { get; } = new("XPS insulation", 0.030, 35, 1300);

    /// <summary>Polyurethane foam (λ 0.025 W/mK, 30 kg/m³).</summary>
    public static Material Polyurethane { get; } = new("PU foam", 0.025, 30, 1400);

    /// <summary>Softwood timber (λ 0.14 W/mK, 600 kg/m³).</summary>
    public static Material Timber { get; } = new("Timber", 0.14, 600, 1600);

    /// <summary>Ceramic floor tile (λ 1.30 W/mK, 2300 kg/m³).</summary>
    public static Material CeramicTile { get; } = new("Ceramic tile", 1.30, 2300, 840);

    /// <summary>Clay roof tile, "genteng" (λ 0.836 W/mK, 1890 kg/m³).</summary>
    public static Material ClayRoofTile { get; } = new("Clay roof tile (genteng)", 0.836, 1890, 880);

    /// <summary>Steel (λ 50 W/mK, 7800 kg/m³).</summary>
    public static Material Steel { get; } = new("Steel", 50, 7800, 450);

    /// <summary>Aluminium (λ 211 W/mK, 2700 kg/m³).</summary>
    public static Material Aluminium { get; } = new("Aluminium", 211, 2700, 880);

    /// <summary>Bitumen/asphalt membrane (λ 0.50 W/mK, 1700 kg/m³).</summary>
    public static Material Asphalt { get; } = new("Asphalt/bitumen", 0.50, 1700, 1000);

    /// <summary>Unventilated vertical air gap ≥ 25 mm, high-emissivity faces (R 0.18 m²K/W, CIBSE Guide A / ISO 6946 Table 8).</summary>
    public static Material AirGap { get; } = new("Air gap (25 mm+)", double.NaN, 1.2, 1005, 0.18);

    /// <summary>Roof-space air cavity under pitched tiles (R 0.16 m²K/W, ISO 6946 slightly ventilated).</summary>
    public static Material RoofSpace { get; } = new("Roof space", double.NaN, 1.2, 1005, 0.16);

    /// <summary>All library materials for UI pickers.</summary>
    public static IReadOnlyList<Material> All { get; } =
    [
        Concrete, LightweightConcrete, Brick, Aac, ConcreteBlock, CementPlaster, Gypsum, CalciumSilicate, Glass,
        MineralWool, Eps, Xps, Polyurethane, Timber, CeramicTile, ClayRoofTile, Steel, Aluminium, Asphalt, AirGap, RoofSpace,
    ];
}

/// <summary>Inside and outside surface film resistances in m²K/W.</summary>
/// <param name="Inside">Inside surface resistance R_si.</param>
/// <param name="Outside">Outside surface resistance R_se.</param>
public readonly record struct SurfaceResistances(double Inside, double Outside)
{
    /// <summary>ISO 6946 walls (horizontal heat flow): R_si 0.13, R_se 0.04.</summary>
    public static SurfaceResistances Wall => new(0.13, 0.04);

    /// <summary>ISO 6946 roofs (upward heat flow): R_si 0.10, R_se 0.04.</summary>
    public static SurfaceResistances RoofUpward => new(0.10, 0.04);

    /// <summary>ISO 6946 floors/ceilings with downward heat flow (tropical roofs in daytime): R_si 0.17, R_se 0.04.</summary>
    public static SurfaceResistances Downward => new(0.17, 0.04);

    /// <summary>Values commonly used with SNI 6389 OTTV calculations for walls: R_si 0.120, R_se 0.044.</summary>
    public static SurfaceResistances Sni6389Wall => new(0.120, 0.044);
}

/// <summary>A material layer of a construction.</summary>
/// <param name="Material">Layer material.</param>
/// <param name="Thickness">Layer thickness in metres.</param>
public readonly record struct Layer(Material Material, double Thickness)
{
    /// <summary>Thermal resistance of the layer in m²K/W.</summary>
    public double Resistance => Material.Resistance(Thickness);

    /// <summary>Areal mass of the layer in kg/m².</summary>
    public double ArealMass => Material.FixedResistance is null ? Material.Density * Thickness : 0;
}

/// <summary>
/// Layered opaque construction (outside to inside). U = 1 / (R_si + Σ dᵢ/λᵢ + R_se)
/// (ISO 6946 for homogeneous layers).
/// </summary>
public sealed class Construction
{
    /// <summary>Creates a construction from layers listed outside → inside.</summary>
    /// <exception cref="ArgumentException">No layers.</exception>
    public Construction(string name, IEnumerable<Layer> layers, SurfaceResistances? surfaces = null)
    {
        ArgumentNullException.ThrowIfNull(layers);
        Name = name;
        Layers = [.. layers];
        if (Layers.Count == 0) throw new ArgumentException("A construction needs at least one layer.", nameof(layers));
        foreach (var l in Layers) _ = l.Resistance; // validates thicknesses
        Surfaces = surfaces ?? SurfaceResistances.Wall;
    }

    /// <summary>Display name.</summary>
    public string Name { get; }

    /// <summary>Layers from outside to inside.</summary>
    public IReadOnlyList<Layer> Layers { get; }

    /// <summary>Surface film resistances.</summary>
    public SurfaceResistances Surfaces { get; }

    /// <summary>Total resistance R_T = R_si + ΣR + R_se in m²K/W.</summary>
    public double TotalResistance
    {
        get
        {
            double r = Surfaces.Inside + Surfaces.Outside;
            foreach (var l in Layers) r += l.Resistance;
            return r;
        }
    }

    /// <summary>Thermal transmittance U in W/(m²·K).</summary>
    public double UValue => 1.0 / TotalResistance;

    /// <summary>Total thickness in metres.</summary>
    public double Thickness { get { double t = 0; foreach (var l in Layers) t += l.Thickness; return t; } }

    /// <summary>Areal mass in kg/m² (used to select the SNI 6389 equivalent temperature difference).</summary>
    public double ArealMass { get { double m = 0; foreach (var l in Layers) m += l.ArealMass; return m; } }

    /// <summary>Areal heat capacity Σ ρ c d in J/(m²·K).</summary>
    public double ArealHeatCapacity
    {
        get
        {
            double c = 0;
            foreach (var l in Layers) if (l.Material.FixedResistance is null) c += l.Material.Density * l.Material.SpecificHeat * l.Thickness;
            return c;
        }
    }

    /// <summary>15 mm plaster + 150 mm brick + 15 mm plaster (typical Indonesian brick wall).</summary>
    public static Construction PlasteredBrickWall => new("Plastered brick wall 150 mm",
        [new(MaterialLibrary.CementPlaster, 0.015), new(MaterialLibrary.Brick, 0.15), new(MaterialLibrary.CementPlaster, 0.015)]);

    /// <summary>15 mm plaster + 100 mm AAC + 15 mm plaster.</summary>
    public static Construction PlasteredAacWall => new("Plastered AAC wall 100 mm",
        [new(MaterialLibrary.CementPlaster, 0.015), new(MaterialLibrary.Aac, 0.10), new(MaterialLibrary.CementPlaster, 0.015)]);

    /// <summary>120 mm concrete slab + 50 mm XPS + 20 mm screed (insulated flat roof).</summary>
    public static Construction InsulatedConcreteRoof => new("Insulated concrete roof",
        [new(MaterialLibrary.CementPlaster, 0.02), new(MaterialLibrary.Xps, 0.05), new(MaterialLibrary.Concrete, 0.12)], SurfaceResistances.Downward);
}
