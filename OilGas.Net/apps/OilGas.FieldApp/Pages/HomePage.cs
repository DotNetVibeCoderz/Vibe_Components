using Microsoft.Maui.Controls.Shapes;
using OilGas.FieldApp.Services;
using OilGas.Gallery.Shared;
using OilGas.SCADA;

namespace OilGas.FieldApp.Pages;

/// <summary>Field status: KPIs, wells with health, active alarms with acknowledge. Auto-refreshes from the twin.</summary>
public sealed class HomePage : ContentPage
{
    private readonly FieldService _field;
    private readonly Label _time = Hmi.Caps("connecting…");
    private readonly FlexLayout _kpis = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start, AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start, JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start };
    private readonly VerticalStackLayout _wells = new() { Spacing = 0 };
    private readonly VerticalStackLayout _alarms = new() { Spacing = 8 };
    private readonly Label _alarmTitle = new() { FontFamily = Hmi.Display, FontSize = 20, TextColor = Hmi.Ink };

    public HomePage(FieldService field)
    {
        _field = field;
        Title = "Field";
        BackgroundColor = Hmi.Console;
        Shell.SetNavBarIsVisible(this, false);

        var ackAll = Hmi.Button("Ack all", () => _field.AcknowledgeAll());
        var alarmHead = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        alarmHead.Add(_alarmTitle, 0);
        alarmHead.Add(ackAll, 1);
        _alarmTitle.VerticalOptions = LayoutOptions.Center;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(16, 20, 16, 32), Spacing = 16,
                Children =
                {
                    Hmi.Header("FA-01", "Field status", "Demo oilfield", Hmi.LithoSurface, "surface"),
                    _time,
                    // Alarms first: the operator's attention goes to abnormal conditions before KPIs.
                    Hmi.Plate(new VerticalStackLayout { Spacing = 10, Children = { alarmHead, _alarms } }),
                    _kpis,
                    Hmi.Plate(_wells, "Wells"),
                    Hmi.Text($"{Core.OilGasInfo.Name} Field · {Core.OilGasInfo.CreditEn}", 11, Hmi.Graphite, Hmi.Mono),
                }
            }
        };

        _field.Updated += OnUpdated;
        if (_field.Latest is { } f) Render(f);
    }

    private void OnUpdated(LiveFrame f) => MainThread.BeginInvokeOnMainThread(() => Render(f));

    private void Render(LiveFrame f)
    {
        _time.Text = $"LIVE · SIM {f.SimulationTime:yyyy-MM-dd HH:mm} · AUTO-REFRESH 3 S";

        _kpis.Children.Clear();
        foreach (var k in f.Kpis)
        {
            var tile = Hmi.Tile(k.Label, k.Text, k.Unit, k.State);
            tile.WidthRequest = 210;
            tile.Margin = new Thickness(0, 0, 8, 8);
            _kpis.Children.Add(tile);
        }

        _wells.Children.Clear();
        foreach (var w in f.Wells)
        {
            var color = Hmi.ForHealth(w.Health);
            var row = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(14), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(24) },
                ColumnSpacing = 10, MinimumHeightRequest = 60, Padding = new Thickness(0, 8),
            };
            row.Add(new Ellipse { Fill = color, WidthRequest = 12, HeightRequest = 12, VerticalOptions = LayoutOptions.Center }, 0);
            row.Add(new VerticalStackLayout
            {
                Spacing = 1, VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = w.Name, FontFamily = Hmi.MonoBold, FontSize = 16, TextColor = Hmi.Ink },
                    Hmi.Caps(w.Health == "Normal" ? "health normal" : $"health {w.Health}", 11, w.Health == "Normal" ? Hmi.Graphite : color),
                }
            }, 1);
            row.Add(new VerticalStackLayout
            {
                Spacing = 1, VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = $"{Hmi.N(w.OilRate)} bbl/d", FontFamily = Hmi.MonoBold, FontSize = 15, TextColor = Hmi.Ink, HorizontalTextAlignment = TextAlignment.End },
                    new Label { Text = $"WHP {Hmi.N(w.Whp)} psi · {Hmi.N(w.EspAmps, 1)} A", FontFamily = Hmi.Mono, FontSize = 11, TextColor = Hmi.Graphite, HorizontalTextAlignment = TextAlignment.End },
                }
            }, 2);
            row.Add(new Label { Text = "›", FontSize = 26, TextColor = Hmi.Graphite, VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.End }, 3);
            string id = w.Name;
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await Shell.Current.GoToAsync($"well?id={id}");
            row.GestureRecognizers.Add(tap);
            if (_wells.Children.Count > 0) _wells.Children.Add(new BoxView { HeightRequest = 1, Color = Hmi.Rule });
            _wells.Children.Add(row);
        }

        int unacked = f.Alarms.Count(a => a.State is AlarmState.ActiveUnacked or AlarmState.ReturnedUnacked);
        _alarmTitle.Text = f.Alarms.Count == 0 ? "ACTIVE ALARMS · NONE" : $"ACTIVE ALARMS · {f.Alarms.Count} ({unacked} UNACK)";
        _alarmTitle.TextColor = f.Alarms.Count == 0 ? Hmi.Ink : Hmi.Alarm;
        _alarms.Children.Clear();
        if (f.Alarms.Count == 0) _alarms.Children.Add(Hmi.Text("No active alarms. Process within limits.", 14, Hmi.Graphite));
        foreach (var a in f.Alarms) _alarms.Children.Add(AlarmRow(a));
    }

    private View AlarmRow(AlarmSnapshot a)
    {
        bool high = a.Priority >= AlarmPriority.High;
        bool unacked = a.State is AlarmState.ActiveUnacked or AlarmState.ReturnedUnacked;
        var c = high ? Hmi.Alarm : Hmi.Amber;
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 10 };
        grid.Add(new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                new HorizontalStackLayout { Spacing = 8, Children =
                {
                    new Border { BackgroundColor = c, StrokeThickness = 0, Padding = new Thickness(6, 1), StrokeShape = new RoundRectangle { CornerRadius = 2 },
                        Content = new Label { Text = a.Priority.ToString().ToUpperInvariant(), FontFamily = Hmi.MonoBold, FontSize = 11, TextColor = high ? Colors.White : Hmi.Ink } },
                    new Label { Text = a.TagName, FontFamily = Hmi.MonoBold, FontSize = 13, TextColor = Hmi.Ink, VerticalOptions = LayoutOptions.Center },
                } },
                Hmi.Text(a.Message, 13),
                Hmi.Caps($"{a.Timestamp:HH:mm:ss} · {(unacked ? "unacknowledged" : "acknowledged")}", 10),
            }
        }, 0);
        if (unacked)
        {
            string id = a.Id;
            grid.Add(Hmi.Button("Ack", () => _field.Acknowledge(id), stroke: c), 1);
        }
        return new Border
        {
            BackgroundColor = unacked ? Hmi.Panel : Hmi.Console, Stroke = c, StrokeThickness = unacked ? 2 : 1, Padding = new Thickness(12, 10),
            StrokeShape = new RoundRectangle { CornerRadius = 3 }, Content = grid
        };
    }
}
