using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using OilGas.FieldApp.Services;
using OilGas.Gallery.Shared;

namespace OilGas.FieldApp.Pages;

/// <summary>
/// Operator rounds: a checklist per equipment item with limits; out-of-range readings turn amber (Lo/Hi) or red
/// (LoLo/HiHi). Completing the round saves it to local JSON and raises corrective work orders through
/// OilGas.AssetManagement for every abnormal reading.
/// </summary>
public sealed class RoundsPage : ContentPage
{
    private readonly FieldService _field;
    private readonly RoundsStore _store;
    private readonly IReadOnlyList<EquipmentRound> _template;
    private readonly Dictionary<(string Asset, string Key), (CheckPoint Point, Entry Entry, Label State, Label Scada, Border Frame)> _inputs = [];
    private readonly Label _summary = Hmi.Caps("");
    private readonly VerticalStackLayout _orders = new() { Spacing = 6 };
    private readonly VerticalStackLayout _history = new() { Spacing = 6 };
    private RoundRecord _round = new();
    private readonly Dictionary<string, View> _plates = [];

    public RoundsPage(FieldService field, RoundsStore store)
    {
        _field = field; _store = store;
        Title = "Rounds";
        BackgroundColor = Hmi.Console;
        Shell.SetNavBarIsVisible(this, false);
        _template = RoundTemplates.Facility(field.WellCount);

        var root = new VerticalStackLayout { Padding = new Thickness(16, 20, 16, 32), Spacing = 16 };
        root.Add(Hmi.Header("OR-02", "Operator rounds", "Daily facility round", Hmi.LithoMidstream, "midstream"));
        root.Add(_summary);
        root.Add(new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start, AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start,
            Children = { WithMargin(Hmi.Button("Fill from SCADA", FillFromScada)), WithMargin(Hmi.Button("New round", NewRound)) }
        });

        foreach (var eq in _template) root.Add(_plates[eq.AssetId] = EquipmentPlate(eq));

        root.Add(Hmi.Button("Complete round · raise work orders", Complete, primary: true));
        root.Add(Hmi.Plate(_orders, "Work orders from rounds"));
        root.Add(Hmi.Plate(_history, "Saved rounds"));
        root.Add(Hmi.Text($"Stored offline in {_store.FilePath}", 11, Hmi.Graphite, Hmi.Mono));
        Content = new ScrollView { Content = root };

        Loaded += (_, _) => { RefreshSide(); UpdateScada(); };
        _field.Updated += _ => MainThread.BeginInvokeOnMainThread(UpdateScada);
        UpdateSummary();
    }

    private static View WithMargin(View v) { v.Margin = new Thickness(0, 0, 8, 8); return v; }

    private View EquipmentPlate(EquipmentRound eq)
    {
        var stack = new VerticalStackLayout { Spacing = 10 };
        stack.Add(new HorizontalStackLayout { Spacing = 8, Children = { Hmi.Tag(eq.AssetId, eq.Area) } });
        foreach (var p in eq.Points)
        {
            var entry = new Entry
            {
                Placeholder = "—", Keyboard = Keyboard.Numeric, FontFamily = Hmi.MonoBold, FontSize = 20, TextColor = Hmi.Ink,
                BackgroundColor = Hmi.Sunk, MinimumHeightRequest = Hmi.Touch, WidthRequest = 120, HorizontalTextAlignment = TextAlignment.End
            };
            var state = Hmi.Caps("", 11);
            var scada = Hmi.Caps("", 10);
            var grid = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 10,
            };
            grid.Add(new VerticalStackLayout
            {
                Spacing = 2, VerticalOptions = LayoutOptions.Center,
                Children = { new Label { Text = $"{p.Label} ({p.Unit})", FontFamily = Hmi.BodyBold, FontSize = 15, TextColor = Hmi.Ink }, Hmi.Caps(p.LimitText, 10), scada, state }
            }, 0);
            grid.Add(entry, 1);
            var frame = new Border
            {
                BackgroundColor = Hmi.Panel, Stroke = Hmi.Rule, StrokeThickness = 1, Padding = new Thickness(10, 8),
                StrokeShape = new RoundRectangle { CornerRadius = 3 }, Content = grid
            };
            var key = (eq.AssetId, p.Key);
            _inputs[key] = (p, entry, state, scada, frame);
            entry.TextChanged += (_, _) => Evaluate(key);
            stack.Add(frame);
        }
        return Hmi.Plate(stack, eq.Name);
    }

    private void Evaluate((string Asset, string Key) key)
    {
        var (p, entry, label, _, frame) = _inputs[key];
        _round.Readings.RemoveAll(r => r.AssetId == key.Asset && r.Key == key.Key);
        if (!Hmi.TryRead(entry, out var v))
        {
            label.Text = ""; frame.Stroke = Hmi.Rule; frame.StrokeThickness = 1; entry.TextColor = Hmi.Ink;
            UpdateSummary();
            return;
        }
        var s = p.Evaluate(v);
        _round.Readings.Add(new RoundReading(key.Asset, key.Key, v, s));
        var c = Hmi.For(s);
        entry.TextColor = c;
        frame.Stroke = s == ReadoutState.Normal ? Hmi.Rule : c;
        frame.StrokeThickness = s == ReadoutState.Normal ? 1 : 2;
        label.Text = s switch { ReadoutState.Alarm => "▲ OUTSIDE HH/LL — CRITICAL", ReadoutState.Warn => "▲ OUTSIDE H/L — ATTENTION", _ => "WITHIN LIMITS" };
        label.TextColor = s == ReadoutState.Normal ? Hmi.Ok : c;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int total = _inputs.Count, done = _round.Readings.Count, warn = _round.Readings.Count(r => r.State == ReadoutState.Warn),
            alarm = _round.Readings.Count(r => r.State == ReadoutState.Alarm);
        _summary.Text = $"{_round.Id} · {done}/{total} READINGS · {warn} ATTENTION · {alarm} CRITICAL";
        _summary.TextColor = alarm > 0 ? Hmi.Alarm : warn > 0 ? Hmi.Amber : Hmi.Graphite;
    }

    private void UpdateScada()
    {
        foreach (var (p, _, _, scada, _) in _inputs.Values)
            if (p.ScadaTag is { } tag) scada.Text = $"DCS {tag} = {Hmi.N(_field.Value(tag), 1)} {p.Unit}";
    }

    /// <summary>Pre-fill every SCADA-backed point with the live DCS value (the operator then corrects from the field gauge).</summary>
    private void FillFromScada()
    {
        foreach (var (p, entry, _, _, _) in _inputs.Values)
            if (p.ScadaTag is { } tag && double.IsFinite(_field.Value(tag)))
                entry.Text = _field.Value(tag).ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>Screenshot/demo helper: a round with two abnormal field readings.</summary>
    internal void FillDemo()
    {
        FillFromScada();
        Set("ESP-01", "LEAK", 2); Set("ESP-02", "VIB", 8.4); Set("ESP-02", "LEAK", 3);
        Set("COMP-01", "LUBE", 31); Set("COMP-01", "LUBET", 168); Set("PIPE-01", "CP", 1290);
        if (Content is ScrollView sv && _plates.TryGetValue("COMP-01", out var comp)) _ = sv.ScrollToAsync(comp, ScrollToPosition.Start, false);
        void Set(string a, string k, double v) { if (_inputs.TryGetValue((a, k), out var i)) i.Entry.Text = v.ToString(CultureInfo.InvariantCulture); }
    }

    private void NewRound()
    {
        _round = new RoundRecord();
        foreach (var i in _inputs.Values) i.Entry.Text = "";
        UpdateSummary();
    }

    private async void Complete()
    {
        _round.CompletedUtc = DateTime.UtcNow;
        var raised = new List<string>();
        for (int i = 0; i < _round.Readings.Count; i++)
        {
            var r = _round.Readings[i];
            if (r.State == ReadoutState.Normal || r.WorkOrderId is not null) continue;
            var p = _inputs[(r.AssetId, r.Key)].Point;
            bool critical = r.State == ReadoutState.Alarm;
            try
            {
                var wo = _field.CreateWorkOrder(r.AssetId, $"Round: {p.Label} {(critical ? "critical" : "abnormal")} ({Hmi.N(r.Value, 1)} {p.Unit})",
                    $"Operator round {_round.Id}: {p.Label} = {r.Value} {p.Unit}; limits {p.LimitText}.", critical);
                _round.Readings[i] = r with { WorkOrderId = wo.Id };
                raised.Add(wo.Id);
            }
            catch (KeyNotFoundException) { /* asset not in registry: keep the reading, no WO */ }
        }
        _store.Save(_round);
        RefreshSide();
        await DisplayAlertAsync("Round saved",
            raised.Count == 0 ? "All readings within limits. No work orders needed." : $"{raised.Count} work order(s) raised: {string.Join(", ", raised)}", "OK");
        NewRound();
    }

    private void RefreshSide()
    {
        _orders.Children.Clear();
        var wos = _field.RoundWorkOrders();
        if (wos.Count == 0) _orders.Children.Add(Hmi.Text("None yet. Abnormal readings raise corrective work orders on completion.", 13, Hmi.Graphite));
        foreach (var w in wos.Take(10))
        {
            var high = w.Priority >= AssetManagement.WorkOrderPriority.High;
            _orders.Children.Add(new VerticalStackLayout
            {
                Spacing = 1,
                Children =
                {
                    new Label { Text = $"{w.Id} · {w.AssetId} · {w.Priority.ToString().ToUpperInvariant()}", FontFamily = Hmi.MonoBold, FontSize = 12, TextColor = high ? Hmi.Alarm : Hmi.Ink },
                    Hmi.Text(w.Title, 13),
                    Hmi.Caps($"{w.Status} · due {w.DueDate:yyyy-MM-dd}", 10),
                }
            });
        }
        _history.Children.Clear();
        if (_store.All.Count == 0) _history.Children.Add(Hmi.Text("No rounds saved on this device.", 13, Hmi.Graphite));
        foreach (var r in _store.All.Take(8))
            _history.Children.Add(new Label
            {
                Text = $"{r.Id} · {r.Readings.Count} readings · {r.Abnormal} abnormal",
                FontFamily = Hmi.Mono, FontSize = 12, TextColor = r.Abnormal > 0 ? Hmi.Amber : Hmi.Ink
            });
    }
}
