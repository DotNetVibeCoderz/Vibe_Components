using OilGas.FieldApp.Controls;
using OilGas.FieldApp.Services;
using OilGas.Gallery.Shared;

namespace OilGas.FieldApp.Pages;

/// <summary>Well detail: live readings and 30-minute historian trends drawn from OilGas.Visualization charts.</summary>
[QueryProperty(nameof(WellId), "id")]
public sealed class WellPage : ContentPage
{
    private readonly FieldService _field;
    private readonly FlexLayout _tiles = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start, AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start };
    private readonly VerticalStackLayout _root;
    private string _well = "WELL-01";

    private static readonly (string Suffix, string Label, string Unit, int Digits)[] Signals =
    [
        ("WHP", "Wellhead pressure", "psi", 0), ("WHT", "Wellhead temp", "°F", 1), ("CHOKE", "Choke", "%", 0),
        ("QO", "Oil rate", "bbl/d", 0), ("QW", "Water rate", "bbl/d", 0), ("QG", "Gas rate", "Mscf/d", 0),
        ("ESP.FREQ", "ESP frequency", "Hz", 1), ("ESP.AMPS", "ESP current", "A", 1), ("ESP.PIP", "Pump intake", "psi", 0),
        ("ESP.TEMP", "Motor temp", "°F", 0), ("ESP.VIB", "ESP vibration", "mm/s", 2),
    ];

    public WellPage(FieldService field)
    {
        _field = field;
        BackgroundColor = Hmi.Console;
        Shell.SetTabBarIsVisible(this, false);
        _root = new VerticalStackLayout { Padding = new Thickness(16, 12, 16, 32), Spacing = 14 };
        Content = new ScrollView { Content = _root };
        Loaded += (_, _) => { _field.Updated += OnUpdated; Render(); };
        Unloaded += (_, _) => _field.Updated -= OnUpdated;
    }

    // Shell route construction needs a parameterless path; resolve the service from the app container.
    public WellPage() : this(IPlatformApplication.Current!.Services.GetRequiredService<FieldService>()) { }

    private void OnUpdated(LiveFrame _) => MainThread.BeginInvokeOnMainThread(Render);

    public string WellId
    {
        get => _well;
        set { _well = value; Title = value; Render(); }
    }

    private void Render()
    {
        var f = _field.Latest;
        var w = f?.Wells.FirstOrDefault(x => x.Name == _well);
        string health = w?.Health ?? "Normal";

        _root.Children.Clear();
        _root.Children.Add(Hmi.Header(_well.Replace("WELL", "WL"), "Well detail · ESP lifted", _well, Hmi.LithoSand, "reservoir"));
        _root.Children.Add(new Label
        {
            Text = $"HEALTH {health.ToUpperInvariant()}" + (f is null ? "" : $" · SIM {f.SimulationTime:HH:mm}"),
            FontFamily = Hmi.MonoBold, FontSize = 13, TextColor = health == "Normal" ? Hmi.Graphite : Hmi.ForHealth(health)
        });

        _tiles.Children.Clear();
        foreach (var (suffix, label, unit, digits) in Signals)
        {
            double v = _field.Value($"{_well}.{suffix}");
            var state = suffix switch
            {
                "ESP.VIB" => v >= 11 ? ReadoutState.Alarm : v >= 7 ? ReadoutState.Warn : ReadoutState.Normal,
                "ESP.AMPS" => v >= 88 ? ReadoutState.Alarm : v >= 78 || v <= 15 ? ReadoutState.Warn : ReadoutState.Normal,
                "WHP" => v >= 1900 ? ReadoutState.Alarm : v >= 1500 || v <= 150 ? ReadoutState.Warn : ReadoutState.Normal,
                _ => ReadoutState.Normal,
            };
            var tile = Hmi.Tile(label, Hmi.N(v, digits), unit, state);
            tile.WidthRequest = 200;
            tile.Margin = new Thickness(0, 0, 8, 8);
            _tiles.Children.Add(tile);
        }
        _root.Children.Add(_tiles);

        var charts = _field.WellTrends(_well, TimeSpan.FromMinutes(30));
        foreach (var chart in charts) _root.Children.Add(Hmi.Plate(new ChartView { Chart = chart }));
        _root.Children.Add(Hmi.Text("Trends: OilGas.Historian ReadPlot → OilGas.Visualization Chart → Microsoft.Maui.Graphics.", 11, Hmi.Graphite, Hmi.Mono));
    }
}
