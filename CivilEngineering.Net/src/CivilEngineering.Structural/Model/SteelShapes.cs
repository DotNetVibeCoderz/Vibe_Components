namespace CivilEngineering.Structural.Model;

/// <summary>Nominal dimensions of a rolled I/H shape (mm), as printed in the producer tables.</summary>
/// <param name="Name">Designation, e.g. "WF 300x150".</param>
/// <param name="D">Depth d (mm).</param>
/// <param name="Bf">Flange width bf (mm).</param>
/// <param name="Tw">Web thickness tw (mm).</param>
/// <param name="Tf">Flange thickness tf (mm).</param>
/// <param name="R">Root radius r (mm).</param>
public sealed record RolledShapeDimensions(string Name, double D, double Bf, double Tw, double Tf, double R);

/// <summary>
/// Built-in table of hot-rolled WF (wide-flange, IWF) and H shapes commonly used in Indonesia, with the
/// nominal dimensions of JIS G 3192 / SNI 07-7178 as published by Indonesian mills (e.g. Gunung Garuda,
/// Krakatau). Section properties are computed from the dimensions including root fillets and agree with
/// the published A and Ix values to well under 1 %. Example: WF 300x150 → A = 46.78 cm², Ix = 7210 cm⁴.
/// </summary>
public static class SteelShapes
{
    private static readonly RolledShapeDimensions[] Table =
    [
        new("WF 150x75", 150, 75, 5, 7, 8),
        new("WF 200x100", 200, 100, 5.5, 8, 11),
        new("WF 250x125", 250, 125, 6, 9, 12),
        new("WF 300x150", 300, 150, 6.5, 9, 13),
        new("WF 350x175", 350, 175, 7, 11, 14),
        new("WF 400x200", 400, 200, 8, 13, 16),
        new("WF 450x200", 450, 200, 9, 14, 18),
        new("WF 500x200", 500, 200, 10, 16, 20),
        new("WF 600x200", 600, 200, 11, 17, 22),
        new("H 100x100", 100, 100, 6, 8, 10),
        new("H 125x125", 125, 125, 6.5, 9, 10),
        new("H 150x150", 150, 150, 7, 10, 11),
        new("H 175x175", 175, 175, 7.5, 11, 12),
        new("H 200x200", 200, 200, 8, 12, 13),
        new("H 250x250", 250, 250, 9, 14, 16),
        new("H 300x300", 300, 300, 10, 15, 18),
        new("H 350x350", 350, 350, 12, 19, 20),
        new("H 400x400", 400, 400, 13, 21, 22),
    ];

    private static readonly Dictionary<string, RolledShapeDimensions> ByKey =
        Table.ToDictionary(s => Normalize(s.Name), StringComparer.Ordinal);

    /// <summary>All designations in the table.</summary>
    public static IReadOnlyList<string> Names { get; } = Table.Select(t => t.Name).ToArray();

    /// <summary>Nominal dimensions of every shape in the table.</summary>
    public static IReadOnlyList<RolledShapeDimensions> Dimensions => Table;

    /// <summary>True when <paramref name="name"/> is a known designation (spaces, case and "IWF"/"×" variants ignored).</summary>
    public static bool Contains(string name) => ByKey.ContainsKey(Normalize(name));

    /// <summary>Section properties (SI) of a catalogued shape, e.g. <c>SteelShapes.Get("WF 300x150")</c>.</summary>
    public static SectionProperties Get(string name)
    {
        if (!TryGet(name, out var s)) throw new KeyNotFoundException($"Steel shape '{name}' is not in the catalogue. Known: {string.Join(", ", Names)}.");
        return s!;
    }

    /// <summary>Looks up a catalogued shape.</summary>
    public static bool TryGet(string name, out SectionProperties? section)
    {
        if (!ByKey.TryGetValue(Normalize(name), out var d)) { section = null; return false; }
        section = SectionProperties.ISection(d.Name, d.D / 1000, d.Bf / 1000, d.Tf / 1000, d.Tw / 1000, d.R / 1000);
        return true;
    }

    /// <summary>Linear mass of a catalogued shape (kg/m) for steel density 7850 kg/m³.</summary>
    public static double MassPerMetre(string name) => Get(name).A * 7850;

    private static string Normalize(string name)
    {
        var s = name.ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal).Replace('×', 'X');
        if (s.StartsWith("IWF", StringComparison.Ordinal)) s = "WF" + s[3..];
        return s;
    }
}
