using Avalonia.Media;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CivilEngineering.Gallery.Desktop.ViewModels;

/// <summary>The window: sidebar, breadcrumb, language and theme, and the page on show with its history.</summary>
public sealed partial class MainViewModel : ViewModelBase
{
    private abstract record Place;
    private sealed record HomePlace : Place;
    private sealed record AboutPlace : Place;
    private sealed record CategoryPlace(CategoryInfo Info) : Place;
    private sealed record SamplePlace(Sample Sample) : Place;

    private readonly Stack<Place> _history = new();
    private Place _place = new HomePlace();

    public MainViewModel()
    {
        Tree = [.. SampleCatalog.Categories.Select(c => new CategoryNode(c, this))];
        _page = new HomeViewModel(this);
    }

    public IReadOnlyList<CategoryNode> Tree { get; }

    [ObservableProperty] private PageViewModel _page;
    [ObservableProperty] private string _query = "";

    public bool NoMatch => Tree.All(c => !c.IsVisible);
    public bool IsEnglish => State.Language == GalleryLanguage.English;
    public bool IsIndonesian => State.Language == GalleryLanguage.Indonesian;
    public bool CanGoBack => _history.Count > 0;
    public string Version => $"{CivilEngineering.Core.FrameworkInfo.Name} {CivilEngineering.Core.FrameworkInfo.Version}";

    /// <summary>Window title: the page, then the product.</summary>
    public string WindowTitle => _place switch
    {
        SamplePlace s => $"{T(s.Sample.Title)} – CivilEngineering.Net {Ui.Gallery}",
        CategoryPlace c => $"{T(c.Info.Title)} – CivilEngineering.Net {Ui.Gallery}",
        AboutPlace => $"{Ui.About} – CivilEngineering.Net {Ui.Gallery}",
        _ => $"CivilEngineering.Net {Ui.Gallery}",
    };

    public IReadOnlyList<Crumb> Crumbs
    {
        get
        {
            var list = new List<Crumb>();
            bool home = _place is HomePlace;
            list.Add(new Crumb(Ui.Gallery, home ? null : new RelayCommand(OpenHome), true));
            switch (_place)
            {
                case AboutPlace: list.Add(new Crumb(Ui.About, null, false)); break;
                case CategoryPlace c: list.Add(new Crumb(T(c.Info.Title), null, false)); break;
                case SamplePlace s:
                    var info = SampleCatalog.Info(s.Sample.Category);
                    list.Add(new Crumb(T(info.Title), new RelayCommand(() => OpenCategory(info)), false));
                    list.Add(new Crumb(T(s.Sample.Title), null, false));
                    break;
            }
            return list;
        }
    }

    partial void OnQueryChanged(string value)
    {
        var found = SampleCatalog.Search(value).ToHashSet();
        bool searching = !string.IsNullOrWhiteSpace(value);
        foreach (var c in Tree) c.Filter(found, searching);
        OnPropertyChanged(nameof(NoMatch));
    }

    [RelayCommand]
    public void OpenHome() => Go(new HomePlace());

    [RelayCommand]
    public void OpenAbout() => Go(new AboutPlace());

    public void OpenCategory(CategoryInfo info) => Go(new CategoryPlace(info));

    public void OpenSample(Sample sample, string tab = "result") => Go(new SamplePlace(sample), tab);

    [RelayCommand]
    public void Back()
    {
        if (_history.Count == 0) return;
        Show(_history.Pop(), "result");
        OnPropertyChanged(nameof(CanGoBack));
    }

    [RelayCommand]
    public void SetLanguage(string code) => State.SetLanguage(code == "id" ? GalleryLanguage.Indonesian : GalleryLanguage.English);

    [RelayCommand]
    public void ToggleTheme() => State.SetDark(!State.IsDark);

    private void Go(Place place, string tab = "result")
    {
        if (place == _place && tab == "result") return;
        _history.Push(_place);
        Show(place, tab);
        OnPropertyChanged(nameof(CanGoBack));
    }

    private void Show(Place place, string tab)
    {
        _place = place;
        var old = Page;
        Page = place switch
        {
            SamplePlace s => new SampleViewModel(s.Sample, this, tab),
            CategoryPlace c => new CategoryViewModel(c.Info, this),
            AboutPlace => new AboutViewModel(this),
            _ => new HomeViewModel(this),
        };
        old.Dispose();
        foreach (var c in Tree) c.MarkCurrent(place is SamplePlace sp ? sp.Sample : null, place is CategoryPlace cp ? cp.Info : null);
        OnPropertyChanged(nameof(Crumbs));
        OnPropertyChanged(nameof(WindowTitle));
    }

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        OnPropertyChanged(nameof(Crumbs));
    }
}

/// <summary>A domain in the sidebar.</summary>
public sealed partial class CategoryNode : ViewModelBase
{
    public CategoryNode(CategoryInfo info, MainViewModel main)
    {
        Info = info;
        Mark = new SolidColorBrush(Color.Parse(info.Color));
        Samples = [.. SampleCatalog.In(info.Category).Select(s => new SampleNode(s, main))];
    }

    public CategoryInfo Info { get; }
    public IBrush Mark { get; }
    public IReadOnlyList<SampleNode> Samples { get; }
    public string Title => T(Info.Title);
    public int Count => Samples.Count(s => s.IsVisible);
    public bool IsVisible => Count > 0;

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSearching;

    public bool IsOpen => IsExpanded || IsSearching;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(IsOpen));
    partial void OnIsSearchingChanged(bool value) => OnPropertyChanged(nameof(IsOpen));

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    public void Filter(HashSet<Sample> found, bool searching)
    {
        foreach (var s in Samples) s.IsVisible = found.Contains(s.Sample);
        IsSearching = searching;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(IsVisible));
    }

    public void MarkCurrent(Sample? sample, CategoryInfo? category)
    {
        bool here = false;
        foreach (var s in Samples)
        {
            s.IsCurrent = s.Sample == sample;
            here |= s.IsCurrent;
        }
        if (here || category == Info) IsExpanded = true;
    }
}

/// <summary>A sample in the sidebar.</summary>
public sealed partial class SampleNode(Sample sample, MainViewModel main) : ViewModelBase
{
    public Sample Sample { get; } = sample;
    public string Title => T(Sample.Title);

    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _isCurrent;

    [RelayCommand]
    private void Open() => main.OpenSample(Sample);
}
