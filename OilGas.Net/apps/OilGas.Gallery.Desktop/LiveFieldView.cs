using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Svg.Skia;
using Avalonia.Threading;
using OilGas.DigitalTwin;
using OilGas.Gallery.Shared;
using OilGas.Visualization;

namespace OilGas.Gallery.Desktop;

/// <summary>Live SCADA / digital-twin dashboard driven by <see cref="LiveField"/>.</summary>
internal static class LiveFieldView
{
    private static LiveField? _live;
    private static DispatcherTimer? _timer;
    private static readonly SvgRenderer Svg = new(ChartTheme.Hmi);

    public static Control Create()
    {
        StopAll();
        _live = new LiveField();
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Tag("OF-001", "Digital oilfield · SCADA · Historian · DigitalTwin · AI"));
        root.Children.Add(Ui.Heading("Live field", 40));
        root.Children.Add(Ui.Text("A simulated offshore field running end to end: SCADA scan → ISA-18.2 alarms → swinging-door historian → digital twin → streaming anomaly detection → automatic work orders. Inject a fault and watch the chain react.", 14));

        var status = Ui.Text("", 12, Ui.Graphite);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        void Btn(string text, Action a, bool attention = false)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
            if (attention) b.Classes.Add("attention");
            b.Click += (_, _) => a();
            buttons.Children.Add(b);
        }
        Btn("ESP degradation · W02", () => _live?.Inject(DemoScenario.EspDegradation, 1), true);
        Btn("Pipeline leak", () => _live?.Inject(DemoScenario.PipelineLeak));
        Btn("Compressor trip", () => _live?.Inject(DemoScenario.CompressorTrip));
        Btn("Slugging · W03", () => _live?.Inject(DemoScenario.WellSlugging, 2));
        Btn("Clear faults", () => _live?.ClearFaults());
        Btn("Acknowledge alarms", () => _live?.AcknowledgeAll());
        root.Children.Add(buttons);
        root.Children.Add(status);

        var kpis = new WrapPanel();
        root.Children.Add(Ui.Plate(kpis, "Field KPIs"));
        var tables = new Grid { ColumnDefinitions = new ColumnDefinitions("*,14,*") };
        var wells = new StackPanel { Spacing = 2 };
        var alarms = new StackPanel { Spacing = 2 };
        tables.Children.Add(Ui.Plate(wells, "Wells"));
        var ap = Ui.Plate(alarms, "Alarms");
        Grid.SetColumn(ap, 2);
        tables.Children.Add(ap);
        root.Children.Add(tables);
        var trends = new UniformGrid { Columns = 2 };
        root.Children.Add(trends);

        async void Tick()
        {
            if (_live is null) return;
            await _live.StepAsync(TimeSpan.FromSeconds(30));
            var f = _live.Frame(TimeSpan.FromMinutes(30));
            status.Text = $"Simulation time {f.SimulationTime:yyyy-MM-dd HH:mm} · 30 s per tick" + (f.ActiveFaults.Count > 0 ? $" · injected: {string.Join(", ", f.ActiveFaults)}" : "");
            kpis.Children.Clear();
            foreach (var k in f.Kpis) kpis.Children.Add(Tile(k));
            wells.Children.Clear();
            wells.Children.Add(Row(["WELL", "HEALTH", "WHP psi", "OIL STB/d", "ESP A", "VIB mm/s"], true));
            foreach (var w in f.Wells)
                wells.Children.Add(Row([w.Name, w.Health, Fmt.N(w.Whp, 0), Fmt.N(w.OilRate, 0), Fmt.N(w.EspAmps, 1), Fmt.N(w.EspVibration, 2)], false,
                    w.Health == "Alarm" ? "#F3D9DC" : w.Health == "Warning" ? "#F7E9C9" : null));
            alarms.Children.Clear();
            if (f.Alarms.Count == 0) alarms.Children.Add(Ui.Text("No active alarms. The process is within limits.", 12, Ui.Graphite));
            foreach (var a in f.Alarms)
                alarms.Children.Add(Row([a.Timestamp.ToString("HH:mm:ss"), a.TagName, $"{a.Type} {a.Value:N1}", a.State.ToString()], false,
                    a.Priority.ToString() is "Critical" or "High" ? "#F3D9DC" : "#F7E9C9"));
            trends.Children.Clear();
            foreach (var c in f.Trends)
                trends.Children.Add(new Border { Margin = new Thickness(0, 0, 10, 10), Background = Ui.Panel, CornerRadius = new CornerRadius(3), Padding = new Thickness(6),
                    Child = new Image { Source = new SvgImage { Source = SvgSource.LoadFromSvg(Svg.Render(c)) }, Height = 250 } });
        }

        _ = Init();
        async Task Init()
        {
            await _live!.WarmUpAsync(TimeSpan.FromMinutes(30));
            Tick();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        }
        return root;
    }

    private static Control Tile(Readout r)
    {
        var bar = r.State switch { ReadoutState.Good => Ui.Ok, ReadoutState.Warn => Ui.Amber, ReadoutState.Alarm => Ui.Alarm, _ => Ui.Process };
        return new Border
        {
            Width = 180, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10, 7), Background = Ui.Sunk,
            BorderBrush = bar, BorderThickness = new Thickness(4, 0, 0, 0),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = r.Label.ToUpperInvariant(), FontFamily = Ui.Mono, FontSize = 10, Foreground = Ui.Graphite, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = $"{r.Text} {r.Unit}", FontFamily = Ui.Mono, FontSize = 18, FontWeight = FontWeight.SemiBold }
                }
            }
        };
    }

    private static Control Row(string[] cells, bool header, string? bg = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", cells.Select(_ => "*"))), Background = bg is null ? Brushes.Transparent : Brush.Parse(bg) };
        for (int i = 0; i < cells.Length; i++)
        {
            var t = new TextBlock { Text = cells[i], FontFamily = Ui.Mono, FontSize = header ? 10 : 12, Foreground = header ? Ui.Graphite : Ui.Ink, Margin = new Thickness(4, 2) };
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        return g;
    }

    public static void StopAll()
    {
        _timer?.Stop();
        _timer = null;
        if (_live is { } l) { _live = null; _ = l.DisposeAsync().AsTask(); }
    }
}
