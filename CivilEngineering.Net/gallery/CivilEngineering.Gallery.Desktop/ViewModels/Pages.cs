using Avalonia.Media;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;
using CommunityToolkit.Mvvm.Input;

namespace CivilEngineering.Gallery.Desktop.ViewModels;

/// <summary>Home: the long section, the directory of domains and the module stack.</summary>
public sealed class HomeViewModel : PageViewModel
{
    public HomeViewModel(MainViewModel main) : base(main)
    {
        Domains = [.. SampleCatalog.Categories.Select(c => new DomainCard(c, main))];
        OpenIfc = new RelayCommand(() => main.OpenSample(SampleCatalog.Find("ifc-viewer")!));
        OpenFlood = new RelayCommand(() => main.OpenSample(SampleCatalog.Find("flood-inundation")!));
        Layers =
        [
            new(Services.Ui.LayerAi, ["AI"]),
            new(Services.Ui.LayerDomain, ["Structural", "Hydrology", "Environment", "Transport", "DigitalTwin"]),
            new(Services.Ui.LayerOutput, ["BIM", "CAD", "GIS", "Visualization"]),
            new(Services.Ui.LayerCore, ["Geometry", "Core", "Rust.Native"]),
        ];
    }

    public IReadOnlyList<DomainCard> Domains { get; }
    public IReadOnlyList<ModuleLayer> Layers { get; }
    public IRelayCommand OpenIfc { get; }
    public IRelayCommand OpenFlood { get; }

    public override void Dispose()
    {
        foreach (var d in Domains) d.Dispose();
        foreach (var l in Layers) l.Dispose();
        base.Dispose();
    }
}

/// <summary>A row of the module stack: a layer of the framework and its packages.</summary>
public sealed class ModuleLayer(LocalizedText label, string[] names) : ViewModelBase
{
    public string Label => T(label);
    public IReadOnlyList<ModuleItem> Modules => [.. names.Select(n => new ModuleItem(SampleCatalog.Modules.First(m => m.Name == "CivilEngineering." + n)))];
}

/// <summary>A package in the module stack.</summary>
public sealed class ModuleItem(ModuleInfo info)
{
    public string Name { get; } = info.Name.Replace("CivilEngineering.", "", StringComparison.Ordinal);
    public string Summary => info.Summary.Get(GalleryState.Current.Language);
    public IBrush Mark { get; } = info.Category is { } c ? new SolidColorBrush(Color.Parse(SampleCatalog.Info(c).Color)) : new SolidColorBrush(Color.Parse("#8E94BA"));
}

/// <summary>A domain and its samples as cards.</summary>
public sealed class CategoryViewModel(CategoryInfo info, MainViewModel main) : PageViewModel(main)
{
    public DomainCard Domain { get; } = new(info, main);

    public override void Dispose()
    {
        Domain.Dispose();
        base.Dispose();
    }
}

/// <summary>About the gallery and its makers.</summary>
public sealed class AboutViewModel(MainViewModel main) : PageViewModel(main)
{
    public string Body => T(Services.Ui.AboutText);
    public Avalonia.Media.Imaging.Bitmap Logo => Pictures.Logo;
    public string Version => $"{CivilEngineering.Core.FrameworkInfo.Name} {CivilEngineering.Core.FrameworkInfo.Version} · .NET {System.Environment.Version.ToString(2)}";
    public string Renderer => Gpu.Adapter is { } a ? $"ThreeNet · {a}" : "ThreeNet";
}
