using System.Globalization;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CivilEngineering.Gallery.Desktop.ViewModels;

/// <summary>
/// A sample: its inputs, the run in progress or finished, and the Code and About tabs. Runs go to the thread pool; a newer
/// change supersedes an older run, and slider drags are debounced so the sample runs when the hand rests.
/// </summary>
public sealed partial class SampleViewModel : PageViewModel
{
    private int _request;
    private CancellationTokenSource? _pending;
    private TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SampleViewModel(Sample sample, MainViewModel main, string tab) : base(main)
    {
        Sample = sample;
        Info = SampleCatalog.Info(sample.Category);
        _tab = tab is "code" or "about" ? tab : "result";
        Parameters = [.. sample.Parameters.Select<SampleParameter, ParameterViewModel>(p => p switch
        {
            NumberParameter n => new NumberParameterViewModel(n, this),
            ChoiceParameter c => new ChoiceParameterViewModel(c, this),
            TextParameter t => new TextParameterViewModel(t, this),
            _ => throw new NotSupportedException(p.GetType().Name),
        })];
        Related = [.. SampleCatalog.In(sample.Category).Where(s => s != sample).Take(3).Select(s => new SampleLink(s, main))];
        _ = RunAsync();
    }

    public Sample Sample { get; }
    public CategoryInfo Info { get; }
    public IReadOnlyList<ParameterViewModel> Parameters { get; }
    public IReadOnlyList<SampleLink> Related { get; }

    public string Title => T(Sample.Title);
    public string Summary => T(Sample.Summary);
    public string Code => Sample.Code;
    public string LineNumbers => Rendering.Blocks.LineNumbers(Sample.Code);
    public string AboutText => T(Sample.About);
    public string Module => Info.Module;
    public IReadOnlyList<string> Tags => Sample.Tags;
    public string SourcePath => Sample.SourcePath;
    public bool HasInputs => Parameters.Count > 0;

    [ObservableProperty] private string _tab;
    [ObservableProperty] private SampleRun? _run;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _failure;
    [ObservableProperty] private bool _copied;

    public bool IsResultTab => Tab == "result";
    public bool IsCodeTab => Tab == "code";
    public bool IsAboutTab => Tab == "about";
    public bool ShowInputs => HasInputs && IsResultTab;
    public bool HasFailure => Failure is not null;
    public bool IsWaiting => Run is null && Failure is null;
    public double ResultOpacity => IsBusy ? 0.55 : 1;
    public string CopyLabel => T(Copied ? Services.Ui.Copied : Services.Ui.Copy);

    public string RunState => IsBusy
        ? T(Services.Ui.Calculating)
        : Run is { } r ? $"{T(Services.Ui.CalculatedIn)} {(r.Milliseconds < 10 ? Format.Number(r.Milliseconds, 1) : Format.Number(r.Milliseconds, 0))} ms" : "";

    partial void OnTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsResultTab));
        OnPropertyChanged(nameof(IsCodeTab));
        OnPropertyChanged(nameof(IsAboutTab));
        OnPropertyChanged(nameof(ShowInputs));
    }

    partial void OnRunChanged(SampleRun? value) { OnPropertyChanged(nameof(RunState)); OnPropertyChanged(nameof(IsWaiting)); }
    partial void OnIsBusyChanged(bool value) { OnPropertyChanged(nameof(RunState)); OnPropertyChanged(nameof(ResultOpacity)); }
    partial void OnFailureChanged(string? value) { OnPropertyChanged(nameof(HasFailure)); OnPropertyChanged(nameof(IsWaiting)); }
    partial void OnCopiedChanged(bool value) => OnPropertyChanged(nameof(CopyLabel));

    [RelayCommand]
    private void SelectTab(string tab) => Tab = tab;

    [RelayCommand]
    private void Reset()
    {
        foreach (var p in Parameters) p.Reset();
        Schedule(TimeSpan.Zero);
    }

    /// <summary>Completes when no run is pending or in progress.</summary>
    public Task WhenSettled() => _settled.Task;

    /// <summary>An input changed: run after <paramref name="delay"/>, unless another change comes first.</summary>
    public void Schedule(TimeSpan delay)
    {
        _pending?.Cancel();
        if (_settled.Task.IsCompleted) _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var cts = _pending = new CancellationTokenSource();
        _ = Later();

        async Task Later()
        {
            try
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay, cts.Token);
            }
            catch (TaskCanceledException)
            {
                return;
            }
            await RunAsync();
        }
    }

    private async Task RunAsync()
    {
        int request = ++_request;
        var input = Parameters.ToDictionary(p => p.Name, p => p.Value);
        bool valid = SampleArguments.TryCreate(Sample, input, out var arguments, out var errors);
        foreach (var p in Parameters) p.Error = errors.TryGetValue(p.Name, out var e) ? e : null;
        if (!valid)
        {
            IsBusy = false;
            _settled.TrySetResult();
            return;
        }
        IsBusy = true;
        try
        {
            var run = await SampleRunner.RunAsync(Sample, arguments);
            if (request != _request) return;
            Failure = null;
            Run = run;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (request != _request) return;
            Failure = $"{T(Services.Ui.Failed)}\n\n{e.GetType().Name}: {e.Message}";
            Run = null;
        }
        finally
        {
            if (request == _request)
            {
                IsBusy = false;
                _settled.TrySetResult();
            }
        }
    }

    public override void Dispose()
    {
        _pending?.Cancel();
        foreach (var p in Parameters) p.Dispose();
        foreach (var r in Related) r.Dispose();
        base.Dispose();
    }
}

/// <summary>One input of a sample.</summary>
public abstract partial class ParameterViewModel(SampleParameter parameter, SampleViewModel owner) : ViewModelBase
{
    protected SampleViewModel Owner { get; } = owner;
    public string Name => parameter.Name;
    public string Label => T(parameter.Label);

    /// <summary>Current value as text, as <see cref="SampleArguments"/> expects it.</summary>
    public abstract string Value { get; }

    [ObservableProperty] private LocalizedText? _error;

    public string? ErrorText => Error is null ? null : T(Error);
    public bool HasError => Error is not null;

    partial void OnErrorChanged(LocalizedText? value)
    {
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
    }

    public abstract void Reset();
}

/// <summary>A number: a text box, and a slider when the range is not huge.</summary>
public sealed partial class NumberParameterViewModel : ParameterViewModel
{
    private readonly NumberParameter _p;
    private bool _sync;

    public NumberParameterViewModel(NumberParameter p, SampleViewModel owner) : base(p, owner)
    {
        _p = p;
        _text = p.DefaultText;
        _sliderValue = p.Default;
    }

    public double Minimum => _p.Min;
    public double Maximum => _p.Max;
    public double Step => _p.Step;
    public bool HasSlider => _p.Max - _p.Min < 1e6 && (_p.Max - _p.Min) / _p.Step <= 20000;
    public string Unit => T(_p.Unit);
    public bool HasUnit => _p.Unit is not null;
    public override string Value => Text;

    [ObservableProperty] private string _text;
    [ObservableProperty] private double _sliderValue;

    partial void OnTextChanged(string value)
    {
        if (_sync) return;
        if (double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= _p.Min && v <= _p.Max)
        {
            _sync = true;
            SliderValue = v;
            _sync = false;
        }
        Owner.Schedule(TimeSpan.FromMilliseconds(550));
    }

    partial void OnSliderValueChanged(double value)
    {
        // A slider coerces its value while its range is still being bound; only a real move counts.
        if (_sync || value < _p.Min || value > _p.Max) return;
        if (double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double current) && Math.Abs(current - value) < _p.Step / 2) return;
        double snapped = Math.Clamp(_p.Min + Math.Round((value - _p.Min) / _p.Step) * _p.Step, _p.Min, _p.Max);
        int decimals = Math.Clamp((int)Math.Ceiling(-Math.Log10(_p.Step) - 1e-9), 0, 6);
        _sync = true;
        Text = Math.Round(snapped, decimals).ToString("0.######", CultureInfo.InvariantCulture);
        _sync = false;
        Owner.Schedule(TimeSpan.FromMilliseconds(160));
    }

    public override void Reset()
    {
        _sync = true;
        Text = _p.DefaultText;
        SliderValue = _p.Default;
        _sync = false;
    }
}

/// <summary>A choice: two options as a segmented control, more as a drop-down.</summary>
public sealed partial class ChoiceParameterViewModel : ParameterViewModel
{
    private readonly ChoiceParameter _p;

    public ChoiceParameterViewModel(ChoiceParameter p, SampleViewModel owner) : base(p, owner)
    {
        _p = p;
        Options = [.. p.Options.Select(o => new ChoiceOptionViewModel(o, this))];
        _selected = Options.First(o => o.Value == p.Default);
    }

    public IReadOnlyList<ChoiceOptionViewModel> Options { get; }
    public bool IsSegmented => Options.Count <= 2;
    public bool IsDropDown => !IsSegmented;
    public override string Value => Selected.Value;

    [ObservableProperty] private ChoiceOptionViewModel _selected;

    private bool _resetting;

    partial void OnSelectedChanged(ChoiceOptionViewModel value)
    {
        foreach (var o in Options) o.Refresh();
        if (!_resetting) Owner.Schedule(TimeSpan.Zero);
    }

    public override void Reset()
    {
        _resetting = true;
        Selected = Options.First(o => o.Value == _p.Default);
        _resetting = false;
    }

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        foreach (var o in Options) o.Refresh();
    }
}

public sealed partial class ChoiceOptionViewModel(ChoiceOption option, ChoiceParameterViewModel owner) : ObservableObject
{
    public string Value => option.Value;
    public string Label => option.Label.Get(GalleryState.Current.Language);
    public bool IsSelected => owner.Selected == this;

    [RelayCommand]
    private void Choose() => owner.Selected = this;

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsSelected));
        OnPropertyChanged(nameof(Label));
    }

    public override string ToString() => Label;
}

/// <summary>Free text with suggestions to pick from.</summary>
public sealed partial class TextParameterViewModel : ParameterViewModel
{
    private readonly TextParameter _p;

    public TextParameterViewModel(TextParameter p, SampleViewModel owner) : base(p, owner)
    {
        _p = p;
        _text = p.Default;
        Suggestions = [.. p.Suggestions.Select(s => new SuggestionViewModel(s, this))];
    }

    public IReadOnlyList<SuggestionViewModel> Suggestions { get; }
    public override string Value => Text;

    [ObservableProperty] private string _text;

    private bool _resetting;

    partial void OnTextChanged(string value)
    {
        foreach (var s in Suggestions) s.Refresh();
        if (!_resetting) Owner.Schedule(TimeSpan.FromMilliseconds(700));
    }

    public void Choose(string text)
    {
        Text = text;
        Owner.Schedule(TimeSpan.Zero);
    }

    public override void Reset()
    {
        _resetting = true;
        Text = _p.Default;
        _resetting = false;
    }
}

public sealed partial class SuggestionViewModel(string text, TextParameterViewModel owner) : ObservableObject
{
    public string Text => text;
    public bool IsSelected => owner.Text == text;

    [RelayCommand]
    private void Choose() => owner.Choose(text);

    public void Refresh() => OnPropertyChanged(nameof(IsSelected));
}
