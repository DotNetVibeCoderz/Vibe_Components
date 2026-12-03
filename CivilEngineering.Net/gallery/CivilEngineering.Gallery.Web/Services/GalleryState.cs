using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Web.Services;

/// <summary>Language of one visitor. Components re-render through <see cref="Changed"/>.</summary>
public sealed class GalleryState
{
    public GalleryLanguage Language { get; private set; }
    public bool Indonesian => Language == GalleryLanguage.Indonesian;
    public event Action? Changed;

    /// <summary>The text in the visitor's language.</summary>
    public string this[LocalizedText text] => text.Get(Language);

    /// <summary>Sets the language without notifying (first render).</summary>
    public void Initialize(GalleryLanguage language) => Language = language;

    public void SetLanguage(GalleryLanguage language)
    {
        if (Language == language) return;
        Language = language;
        Changed?.Invoke();
    }

    /// <summary>Language code of a cookie or query value.</summary>
    public static GalleryLanguage Parse(string? code) => code == "id" ? GalleryLanguage.Indonesian : GalleryLanguage.English;
}
