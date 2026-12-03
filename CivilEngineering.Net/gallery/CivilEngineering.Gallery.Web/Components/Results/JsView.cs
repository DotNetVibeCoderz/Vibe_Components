using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace CivilEngineering.Gallery.Web.Components.Results;

/// <summary>Component whose content is drawn by a JavaScript module exporting <c>create(element, data)</c> → { update, dispose }.</summary>
public abstract class JsView : LocalizedComponent, IAsyncDisposable
{
    private IJSObjectReference? _module, _view;
    private object? _sent;
    private bool _disposed;

    [Inject] protected IJSRuntime Js { get; set; } = null!;
    protected ElementReference Host;

    protected abstract string Module { get; }

    /// <summary>Data for the module. Called after each render; a value equal to the previous one is not sent again.</summary>
    protected abstract object Data();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        object data = Data();
        if (_disposed || Equals(data, _sent)) return;
        _sent = data;
        try
        {
            if (_view is not null) { await _view.InvokeVoidAsync("update", data); return; }
            if (!firstRender) return;
            _module = await Js.InvokeAsync<IJSObjectReference>("import", Module);
            if (_disposed) return;
            _view = await _module.InvokeAsync<IJSObjectReference>("create", Host, data);
            if (!Equals(Data(), _sent)) { _sent = Data(); await _view.InvokeVoidAsync("update", _sent); }
        }
        catch (JSDisconnectedException) { }
        catch (JSException) when (_disposed) { }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Dispose();
        GC.SuppressFinalize(this);
        try
        {
            if (_view is not null) { await _view.InvokeVoidAsync("dispose"); await _view.DisposeAsync(); }
            if (_module is not null) await _module.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
    }
}
