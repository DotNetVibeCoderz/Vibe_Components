using CivilEngineering.Gallery.Web.Services;
using Microsoft.AspNetCore.Components;

namespace CivilEngineering.Gallery.Web.Components;

/// <summary>Component that re-renders when the visitor changes the language.</summary>
public abstract class LocalizedComponent : ComponentBase, IDisposable
{
    [Inject] protected GalleryState T { get; set; } = null!;

    protected override void OnInitialized() => T.Changed += Refresh;

    private void Refresh() => _ = InvokeAsync(() => { OnLanguageChanged(); StateHasChanged(); });

    /// <summary>Called before re-rendering in the new language.</summary>
    protected virtual void OnLanguageChanged() { }

    public virtual void Dispose()
    {
        T.Changed -= Refresh;
        GC.SuppressFinalize(this);
    }
}
