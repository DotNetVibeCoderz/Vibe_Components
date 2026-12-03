namespace CivilEngineering.Gallery.Shared;

/// <summary>Engineering domain of a sample.</summary>
public enum SampleCategory
{
    Gis,
    Hydrology,
    Structural,
    DigitalTwin,
    Transport,
    Geometry,
    Cad,
    Bim,
    Environment,
    Ai,
}

/// <summary>Display data of a category.</summary>
/// <param name="Category">The category.</param>
/// <param name="Slug">URL-friendly key.</param>
/// <param name="Title">Title.</param>
/// <param name="Summary">One-sentence description.</param>
/// <param name="Module">NuGet package / project that implements the domain.</param>
/// <param name="Color">Hex colour that identifies the category.</param>
/// <param name="Cover">Id of the sample whose picture represents the category.</param>
public sealed record CategoryInfo(SampleCategory Category, string Slug, LocalizedText Title, LocalizedText Summary, string Module, string Color, string Cover);

/// <summary>A framework module, for the module overview.</summary>
/// <param name="Name">Project / package name.</param>
/// <param name="Summary">What it does.</param>
/// <param name="Category">Category whose samples use it most.</param>
public sealed record ModuleInfo(string Name, LocalizedText Summary, SampleCategory? Category);
