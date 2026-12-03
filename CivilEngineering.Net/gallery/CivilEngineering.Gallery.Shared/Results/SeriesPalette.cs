namespace CivilEngineering.Gallery.Shared;

/// <summary>
/// Categorical chart colours by slot (indigo, amber, teal, violet, pink, sky). Adjacent slots stay distinguishable under
/// protan, deutan and tritan vision, and both lists reach 3:1 contrast on their surface.
/// </summary>
public static class SeriesPalette
{
    public static IReadOnlyList<string> Light { get; } = ["#3D4BD8", "#B87A00", "#0C9A8C", "#8A4FD0", "#D9327C", "#2E95E0"];
    public static IReadOnlyList<string> Dark { get; } = ["#7783FF", "#C08A1E", "#12A594", "#A873E8", "#E8558F", "#3C9FE6"];

    public const int Indigo = 0, Amber = 1, Teal = 2, Violet = 3, Pink = 4, Sky = 5;

    /// <summary>Colour of a slot.</summary>
    public static string Color(int slot, bool dark) => (dark ? Dark : Light)[slot % Light.Count];
}
