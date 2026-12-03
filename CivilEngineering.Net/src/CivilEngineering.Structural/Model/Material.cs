namespace CivilEngineering.Structural.Model;

/// <summary>Broad material family, used to pick the applicable design code.</summary>
public enum MaterialKind
{
    /// <summary>Structural steel (SNI 1729 / AISC 360, EN 1993).</summary>
    Steel,
    /// <summary>Reinforced concrete (SNI 2847 / ACI 318).</summary>
    Concrete,
    /// <summary>Anything else (timber, aluminium, a user-defined elastic material).</summary>
    Other,
}

/// <summary>
/// Isotropic linear-elastic material. All values in SI: moduli and strengths in Pa, density in kg/m³,
/// thermal expansion in 1/K.
/// </summary>
/// <param name="Name">Unique name within the model.</param>
/// <param name="Kind">Material family.</param>
/// <param name="E">Young's modulus (Pa).</param>
/// <param name="G">Shear modulus (Pa).</param>
/// <param name="Density">Mass density (kg/m³), used for self-weight and lumped mass.</param>
/// <param name="Fy">Steel yield stress, or reinforcement yield stress for concrete (Pa).</param>
/// <param name="Fu">Steel tensile strength (Pa); 0 when not applicable.</param>
/// <param name="Fc">Concrete specified compressive strength f'c (Pa); 0 for steel.</param>
/// <param name="ThermalExpansion">Coefficient of thermal expansion (1/K).</param>
public sealed record Material(string Name, MaterialKind Kind, double E, double G, double Density, double Fy = 0, double Fu = 0, double Fc = 0,
    double ThermalExpansion = 1.2e-5)
{
    /// <summary>Standard gravity (m/s²) used to convert mass to weight.</summary>
    public const double Gravity = 9.80665;

    /// <summary>Poisson's ratio implied by E and G: ν = E / 2G − 1.</summary>
    public double PoissonRatio => E / (2 * G) - 1;

    /// <summary>Unit weight γ = ρ·g (N/m³).</summary>
    public double UnitWeight => Density * Gravity;

    /// <summary>Creates a material from E and Poisson's ratio (G = E / 2(1 + ν)).</summary>
    public static Material Elastic(string name, double e, double poisson, double density, MaterialKind kind = MaterialKind.Other) =>
        new(name, kind, e, e / (2 * (1 + poisson)), density);

    /// <summary>
    /// Structural steel with E = 200 GPa, ν = 0.3, ρ = 7850 kg/m³ (SNI 1729:2020 / AISC 360-16 §B4 uses
    /// E = 200 000 MPa).
    /// </summary>
    /// <param name="name">Name, e.g. "BJ 41".</param>
    /// <param name="fy">Yield stress (Pa).</param>
    /// <param name="fu">Tensile strength (Pa).</param>
    public static Material Steel(string name = "BJ 41", double fy = 250e6, double fu = 410e6) =>
        new(name, MaterialKind.Steel, 200e9, 200e9 / 2.6, 7850, fy, fu, 0, 1.2e-5);

    /// <summary>
    /// Indonesian structural steel grades (SNI 03-1729 / SNI 1729 commentary): BJ 34 (fy 210, fu 340 MPa),
    /// BJ 37 (240/370), BJ 41 (250/410), BJ 50 (290/500), BJ 55 (410/550). Also accepts "A36" (250/400)
    /// and "A992" (345/450).
    /// </summary>
    public static Material SteelGrade(string grade)
    {
        string g = grade.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        return g switch
        {
            "BJ34" => Steel("BJ 34", 210e6, 340e6),
            "BJ37" => Steel("BJ 37", 240e6, 370e6),
            "BJ41" => Steel("BJ 41", 250e6, 410e6),
            "BJ50" => Steel("BJ 50", 290e6, 500e6),
            "BJ55" => Steel("BJ 55", 410e6, 550e6),
            "A36" => Steel("A36", 250e6, 400e6),
            "A992" => Steel("A992", 345e6, 450e6),
            _ => throw new ArgumentException($"Unknown steel grade '{grade}'. Known: BJ 34, BJ 37, BJ 41, BJ 50, BJ 55, A36, A992.", nameof(grade)),
        };
    }

    /// <summary>
    /// Normal-weight concrete with Ec = 4700·√f'c (MPa) per SNI 2847:2019 / ACI 318-19 §19.2.2.1(b),
    /// ν = 0.2, ρ = 2400 kg/m³ and reinforcement yield stress <paramref name="fyRebar"/>.
    /// </summary>
    /// <param name="name">Name, e.g. "fc' 30".</param>
    /// <param name="fc">Specified compressive strength f'c (Pa).</param>
    /// <param name="fyRebar">Longitudinal reinforcement yield stress fy (Pa), 420 MPa by default (BjTS 420).</param>
    public static Material Concrete(string name, double fc, double fyRebar = 420e6)
    {
        if (fc <= 0) throw new ArgumentOutOfRangeException(nameof(fc), "f'c must be positive.");
        double ec = 4700 * Math.Sqrt(fc / 1e6) * 1e6;
        return new(name, MaterialKind.Concrete, ec, ec / 2.4, 2400, fyRebar, 0, fc, 1.0e-5);
    }
}
