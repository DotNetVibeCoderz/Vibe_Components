using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CivilEngineering.Gallery.Desktop.ViewModels;

/// <summary>Base of every view model: text in the current language, refreshed when the language changes.</summary>
public abstract class ViewModelBase : ObservableObject, IDisposable
{
    protected ViewModelBase()
    {
        GalleryState.Current.Changed += OnLanguageChanged;
    }

    protected static GalleryState State => GalleryState.Current;

    protected static string T(LocalizedText? text) => State.T(text);

    /// <summary>Interface texts for the bindings.</summary>
    public UiText Ui => UiText.Current;

    protected virtual void OnLanguageChanged() => OnPropertyChanged(string.Empty);

    public virtual void Dispose()
    {
        GalleryState.Current.Changed -= OnLanguageChanged;
        GC.SuppressFinalize(this);
    }
}

/// <summary>The interface texts of <see cref="Services.Ui"/> as bindable properties in the current language.</summary>
public sealed class UiText
{
    public static UiText Current => new();
    private static string T(LocalizedText t) => GalleryState.Current.T(t);

    public string Gallery => T(Services.Ui.Gallery);
    public string Home => T(Services.Ui.Home);
    public string About => T(Services.Ui.About);
    public string Search => T(Services.Ui.Search);
    public string NoMatch => T(Services.Ui.NoMatch);
    public string Theme => T(Services.Ui.Theme);
    public string Back => T(Services.Ui.Back);
    public string LanguageLabel => T(Services.Ui.LanguageLabel);
    public string HeroTitle => T(Services.Ui.HeroTitle);
    public string HeroText => T(Services.Ui.HeroText);
    public string HeroStart => T(Services.Ui.HeroStart);
    public string HeroFlood => T(Services.Ui.HeroFlood);
    public string Directory => T(Services.Ui.Directory);
    public string ModulesTitle => T(Services.Ui.ModulesTitle);
    public string ModulesText => T(Services.Ui.ModulesText);
    public string Result => T(Services.Ui.Result);
    public string Code => T(Services.Ui.Code);
    public string Inputs => T(Services.Ui.Inputs);
    public string NoInputs => T(Services.Ui.NoInputs);
    public string Reset => T(Services.Ui.Reset);
    public string Copy => T(Services.Ui.Copy);
    public string CodeNote => T(Services.Ui.CodeNote);
    public string Module => T(Services.Ui.Module);
    public string Tags => T(Services.Ui.Tags);
    public string Source => T(Services.Ui.Source);
    public string Related => T(Services.Ui.Related);
    public string Credit => T(Services.Ui.Credit);
    public string AboutTagline => T(Services.Ui.AboutTagline);
}

/// <summary>Pictures of the samples, shared with the web gallery.</summary>
public static class Pictures
{
    private static readonly Dictionary<string, Bitmap?> Cache = [];

    public static Bitmap? Sample(string id)
    {
        if (Cache.TryGetValue(id, out var b)) return b;
        try
        {
            using var s = AssetLoader.Open(new Uri($"avares://CivilEngineering.Gallery.Desktop/Assets/Samples/{id}.webp"));
            b = new Bitmap(s);
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or ArgumentException or InvalidOperationException)
        {
            b = null;
        }
        return Cache[id] = b;
    }

    public static Bitmap Logo { get; } = new(AssetLoader.Open(new Uri("avares://CivilEngineering.Gallery.Desktop/Assets/logo.png")));
}

/// <summary>A link to a sample (directory lists, related samples, cards).</summary>
public sealed class SampleLink(Sample sample, MainViewModel main) : ViewModelBase
{
    public Sample Sample { get; } = sample;
    public string Title => T(Sample.Title);
    public string Summary => T(Sample.Summary);
    public IReadOnlyList<string> Tags => Sample.Tags;
    public Bitmap? Picture => Pictures.Sample(Sample.Id);
    public IBrush Mark { get; } = new SolidColorBrush(Color.Parse(SampleCatalog.Info(sample.Category).Color));
    public IRelayCommand Open { get; } = new RelayCommand(() => main.OpenSample(sample));
}

/// <summary>A domain with its samples (home directory, category page).</summary>
public sealed class DomainCard : ViewModelBase
{
    public DomainCard(CategoryInfo info, MainViewModel main)
    {
        Info = info;
        Samples = [.. SampleCatalog.In(info.Category).Select(s => new SampleLink(s, main))];
        Open = new RelayCommand(() => main.OpenCategory(info));
    }

    public CategoryInfo Info { get; }
    public string Title => T(Info.Title);
    public string Summary => T(Info.Summary);
    public string Module => Info.Module;
    public string Count => T(Services.Ui.SampleCount(Samples.Count));
    public Bitmap? Picture => Pictures.Sample(Info.Cover);
    public IBrush Mark => new SolidColorBrush(Color.Parse(Info.Color));
    public IReadOnlyList<SampleLink> Samples { get; }
    public IRelayCommand Open { get; }

    public override void Dispose()
    {
        foreach (var s in Samples) s.Dispose();
        base.Dispose();
    }
}

/// <summary>A page shown in the main area.</summary>
public abstract class PageViewModel(MainViewModel main) : ViewModelBase
{
    public MainViewModel Main { get; } = main;
}

/// <summary>One step of the breadcrumb.</summary>
public sealed record Crumb(string Title, IRelayCommand? Open, bool IsFirst)
{
    public bool IsLink => Open is not null;
    public bool IsCurrent => Open is null;
    public bool ShowSlash => !IsFirst;
}
