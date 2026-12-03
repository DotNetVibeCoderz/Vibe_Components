namespace CivilEngineering.Gallery.Shared;

/// <summary>Languages of the gallery.</summary>
public enum GalleryLanguage
{
    /// <summary>English.</summary>
    English,
    /// <summary>Bahasa Indonesia.</summary>
    Indonesian,
}

/// <summary>
/// A text in both gallery languages. A plain string converts implicitly: <c>"Base shear | Gaya geser dasar"</c>
/// gives the two languages, a string without <c>" | "</c> is the same in both (symbols, names, units).
/// </summary>
/// <param name="En">English text.</param>
/// <param name="Id">Indonesian text.</param>
public sealed record LocalizedText(string En, string Id)
{
    /// <summary>The text in <paramref name="language"/>.</summary>
    public string Get(GalleryLanguage language) => language == GalleryLanguage.Indonesian ? Id : En;

    /// <summary>True when the two languages differ.</summary>
    public bool IsBilingual => !string.Equals(En, Id, StringComparison.Ordinal);

    /// <summary>Parses <c>"English | Indonesia"</c>.</summary>
    public static LocalizedText Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int i = text.IndexOf(" | ", StringComparison.Ordinal);
        return i < 0 ? new LocalizedText(text, text) : new LocalizedText(text[..i].Trim(), text[(i + 3)..].Trim());
    }

    public static implicit operator LocalizedText(string text) => Parse(text);

    public override string ToString() => En;
}
