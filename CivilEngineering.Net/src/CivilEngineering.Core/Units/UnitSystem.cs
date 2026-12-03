namespace CivilEngineering.Core.Units;

/// <summary>
/// A named measurement system: the display unit for each common engineering quantity.
/// Calculations always run in SI; a unit system only decides how values are shown and read.
/// </summary>
public sealed record UnitSystem(
    string Name,
    string Length,
    string SectionLength,
    string Area,
    string Force,
    string ForcePerLength,
    string Moment,
    string Stress,
    string Mass,
    string Density,
    string Temperature,
    string FlowRate,
    string Velocity)
{
    /// <summary>SI with kN and MPa, the default for SNI and Eurocode work.</summary>
    public static readonly UnitSystem SI = new("SI", "m", "mm", "m2", "kN", "kN/m", "kN*m", "MPa", "kg", "kg/m3", "degC", "m3/s", "m/s");

    /// <summary>Gravitational metric (kgf, tf, kgf/cm²) still used on many Indonesian drawings.</summary>
    public static readonly UnitSystem MKS = new("MKS", "m", "cm", "m2", "tf", "tf/m", "tf*m", "kgf/cm2", "kg", "kg/m3", "degC", "m3/s", "m/s");

    /// <summary>US customary (ACI / AISC).</summary>
    public static readonly UnitSystem Imperial = new("Imperial", "ft", "in", "ft2", "kip", "kip/ft", "kip*ft", "ksi", "lb", "lb/ft3", "degF", "ft3/s", "ft/s");

    public static IReadOnlyList<UnitSystem> All { get; } = [SI, MKS, Imperial];

    public static UnitSystem FromName(string name) =>
        All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown unit system '{name}'. Use SI, MKS or Imperial.", nameof(name));
}
