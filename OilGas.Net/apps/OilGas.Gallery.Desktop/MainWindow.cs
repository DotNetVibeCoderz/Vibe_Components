using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Svg.Skia;
using Avalonia.Threading;
using OilGas.Core;
using OilGas.Gallery.Shared;
using OilGas.Interop.Rust;
using OilGas.Visualization;
using ThreeNet.Avalonia;

namespace OilGas.Gallery.Desktop;

/// <summary>
/// The desktop Gallery window: a stratigraphic depth rail on the left (surface → basement) and the
/// selected use case on the right. Every <see cref="Demo"/> from OilGas.Gallery.Shared renders here.
/// </summary>
public sealed class MainWindow : Window
{
    private static readonly SvgRenderer Svg = new(ChartTheme.Hmi);
    private readonly ContentControl _content = new();
    private readonly Dictionary<string, Button> _navButtons = [];
    private readonly LaunchOptions _options;
    private OrbitController? _orbit;

    public MainWindow(LaunchOptions options)
    {
        _options = options;
        Title = "OilGas.Net Gallery";
        Width = 1440; Height = 920; MinWidth = 960; MinHeight = 640;
        Background = Ui.Console;
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://OilGas.Gallery.Desktop/Assets/icon.png"))); } catch (Exception) { }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("260,*") };
        var rail = BuildRail();
        Grid.SetColumn(rail, 0);
        var scroller = new ScrollViewer { Content = new Border { Padding = new Thickness(32, 26, 36, 48), Child = _content } };
        Grid.SetColumn(scroller, 1);
        grid.Children.Add(rail);
        grid.Children.Add(scroller);
        Content = grid;

        var start = options.Demo is { } tag ? Catalog.Find(tag) : null;
        if (start is not null) ShowDemo(start);
        else if (options.Page == "live") ShowLive();
        else ShowHome();

        if (options.Screenshot is { } path)
            Opened += async (_, _) =>
            {
                await Task.Delay(2500);
                await Dispatcher.UIThread.InvokeAsync(() => SaveScreenshot(path));
                Close();
            };
    }

    private void SaveScreenshot(string path)
    {
        var size = new PixelSize((int)Bounds.Width, (int)Bounds.Height);
        using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
        bmp.Render(this);
#pragma warning disable CS0618
        bmp.Save(path);
#pragma warning restore CS0618
    }

    // ---------------------------------------------------------------- rail
    private Control BuildRail()
    {
        var stack = new StackPanel { Spacing = 0 };
        var brand = new Button
        {
            Background = Brushes.Transparent, Padding = new Thickness(14, 14, 14, 10), HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10,
                Children =
                {
                    new Image { Width = 34, Height = 34, Source = LoadIcon() },
                    new StackPanel { Children = { Ui.Heading("OilGas.Net", 22), Ui.Text($"Gallery · v{OilGasInfo.Version}", 11, Ui.Graphite) } }
                }
            }
        };
        brand.Click += (_, _) => ShowHome();
        stack.Children.Add(brand);

        foreach (var s in Catalog.Strata)
        {
            var band = new StackPanel { Spacing = 1 };
            band.Children.Add(new TextBlock { Text = s.Name.ToUpperInvariant(), FontFamily = Ui.Mono, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Ui.Graphite, Margin = new Thickness(0, 2, 0, 4) });
            if (s.Stratum == Stratum.Surface) band.Children.Add(NavButton("live", "Live field (SCADA)", ShowLive));
            foreach (var d in Catalog.In(s.Stratum))
            {
                var demo = d;
                band.Children.Add(NavButton(d.Slug, d.Title, () => ShowDemo(demo)));
            }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("34,8,*") };
            var depth = new TextBlock { Text = s.Depth, FontFamily = Ui.Mono, FontSize = 10, Foreground = Ui.Graphite, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 4, 0) };
            var bar = new Border { Background = BandBrush(s.Stratum) };
            var body = new Border { Padding = new Thickness(10, 6, 10, 8), Background = LithoBrush(s.Stratum), Child = band };
            Grid.SetColumn(depth, 0); Grid.SetColumn(bar, 1); Grid.SetColumn(body, 2);
            row.Children.Add(depth); row.Children.Add(bar); row.Children.Add(body);
            stack.Children.Add(row);
        }
        stack.Children.Add(new Border
        {
            Padding = new Thickness(14, 14), Child = new StackPanel
            {
                Children = { Ui.Text(OilGasInfo.CreditEn, 11, Ui.Graphite), Ui.Text(OilGasInfo.CreditId, 11, Ui.Graphite) }
            }
        });
        return new Border
        {
            Background = Ui.Panel, BorderBrush = new SolidColorBrush(Color.Parse("#22000000")), BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { Content = stack }
        };
    }

    private Button NavButton(string key, string text, Action onClick)
    {
        var b = new Button { Content = text, Classes = { "nav" } };
        b.Click += (_, _) => onClick();
        _navButtons[key] = b;
        return b;
    }

    private void Highlight(string? key)
    {
        foreach (var (k, b) in _navButtons) b.Classes.Set("active", k == key);
    }

    private static IBrush BandBrush(Stratum s) => Brush.Parse(s switch
    {
        Stratum.Surface => "#8A9AA1", Stratum.Midstream => "#9C8C6C", Stratum.Downstream => "#7E7468",
        Stratum.Overburden => "#6F7B6A", Stratum.Reservoir => "#C9A54B", Stratum.Deep => "#8DA2B0", _ => "#5C4E58"
    });

    private static IBrush LithoBrush(Stratum s) => s switch
    {
        Stratum.Reservoir => Brush.Parse("#1AC9A54B"),
        Stratum.Overburden => Brush.Parse("#126F7B6A"),
        Stratum.Deep => Brush.Parse("#148DA2B0"),
        Stratum.Basement => Brush.Parse("#145C4E58"),
        _ => Brushes.Transparent
    };

    private static Bitmap? LoadIcon()
    {
        try { return new Bitmap(AssetLoader.Open(new Uri("avares://OilGas.Gallery.Desktop/Assets/icon.png"))); }
        catch (Exception) { return null; }
    }

    // ---------------------------------------------------------------- home
    private void ShowHome()
    {
        Highlight(null);
        DisposeOrbit();
        LiveFieldView.StopAll();
        var page = new StackPanel { Spacing = 18, MaxWidth = 1180, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(Ui.Tag("OG-000", ".NET 10 + Rust · open source"));
        page.Children.Add(Ui.Heading("From wellhead to reservoir, in one .NET library", 46));
        page.Children.Add(Ui.Text("OilGas.Net brings petrophysics, PVT, nodal analysis, reservoir simulation, drilling engineering, pipelines, refineries and live SCADA into one typed C# API, with a Rust engine for the heavy numerics. Every use case here runs live on the library. Change the inputs and copy the code.", 15));
        page.Children.Add(Ui.Text("Setiap use case di galeri ini berjalan langsung di atas library: ubah input dan salin kodenya.", 13, Ui.Graphite));

        var readouts = new WrapPanel();
        readouts.Children.Add(ReadoutTile(new Readout("Use cases", Catalog.Demos.Count, "", "N0")));
        readouts.Children.Add(ReadoutTile(new Readout("Rust engine", NativeEngine.IsAvailable ? 1 : 0, NativeEngine.IsAvailable ? "loaded" : "managed", "0",
            NativeEngine.IsAvailable ? ReadoutState.Good : ReadoutState.Warn)));
        page.Children.Add(readouts);

        // the value chain as a borehole through strata (signature)
        var column = new StackPanel();
        foreach (var s in Catalog.Strata)
        {
            var first = Catalog.In(s.Stratum).FirstOrDefault();
            var layer = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(((ISolidColorBrush)BandBrush(s.Stratum)).Color, 0.22), CornerRadius = new CornerRadius(0),
                Padding = new Thickness(14, 12), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Brush.Parse("#1F000000"),
                Content = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("70,*,Auto"),
                    Children =
                    {
                        new TextBlock { Text = s.Depth + " m", FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.Graphite, VerticalAlignment = VerticalAlignment.Center },
                        Col(new StackPanel { Children = { Ui.Heading(s.Name, 21), Ui.Text(s.Description, 12, Ui.Graphite) } }, 1),
                        Col(new TextBlock { Text = $"{Catalog.In(s.Stratum).Count()} cases", FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.Graphite, VerticalAlignment = VerticalAlignment.Center }, 2)
                    }
                }
            };
            if (s.Stratum == Stratum.Surface) layer.Click += (_, _) => ShowLive();
            else if (first is not null) layer.Click += (_, _) => ShowDemo(first);
            column.Children.Add(layer);
        }
        page.Children.Add(new Border { BorderBrush = Brush.Parse("#33000000"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = column });
        page.Children.Add(Ui.Text($"{OilGasInfo.Name} v{OilGasInfo.Version} — {OilGasInfo.CreditEn} · {OilGasInfo.CreditId}", 11, Ui.Graphite));
        _content.Content = page;
    }

    private static T Col<T>(T c, int col) where T : Control { Grid.SetColumn(c, col); return c; }

    // ---------------------------------------------------------------- demo
    private void ShowDemo(Demo demo)
    {
        Highlight(demo.Slug);
        DisposeOrbit();
        LiveFieldView.StopAll();
        var values = demo.Defaults();
        var results = new StackPanel { Spacing = 14 };
        var status = Ui.Text("", 11, Ui.Graphite);

        void Run()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            results.Children.Clear();
            DisposeOrbit();
            try
            {
                RenderResult(demo.Run(values), results);
                status.Text = $"Computed in {sw.Elapsed.TotalMilliseconds:N1} ms";
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ArithmeticException)
            {
                results.Children.Add(Ui.Plate(Ui.Text(ex.Message + " Adjust the inputs and run again.", 13, Ui.Alarm), "Calculation stopped"));
            }
            results.Children.Add(Ui.Plate(new SelectableTextBlock
            {
                Text = demo.Code, FontFamily = Ui.Mono, FontSize = 12, Foreground = Brush.Parse("#D7E3E6"), Background = Ui.Screen,
                Padding = new Thickness(14), TextWrapping = TextWrapping.NoWrap
            }, "Sample code · C#"));
        }

        var inputs = new StackPanel { Spacing = 6 };
        foreach (var prm in demo.Parameters)
        {
            var label = new TextBlock { Inlines = [new Run(prm.Label), new Run(prm.Unit.Length > 0 ? "  " + prm.Unit : "") { FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.Graphite }], VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            Control editor;
            if (prm.Options is { } opts)
            {
                var cb = new ComboBox { ItemsSource = opts, SelectedIndex = (int)values[prm.Key], Width = 130, FontSize = 12 };
                var key = prm.Key;
                cb.SelectionChanged += (_, _) => values[key] = cb.SelectedIndex;
                editor = cb;
            }
            else
            {
                var tb = new TextBox { Text = values[prm.Key].ToString(CultureInfo.InvariantCulture), Width = 130, FontFamily = Ui.Mono, FontSize = 12, TextAlignment = TextAlignment.Right, Background = Ui.Sunk };
                var key = prm.Key;
                tb.TextChanged += (_, _) => { if (double.TryParse(tb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) values[key] = v; };
                editor = tb;
            }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(label);
            row.Children.Add(Col(editor, 1));
            inputs.Children.Add(row);
        }
        var runBtn = new Button { Content = "Run calculation", Classes = { "attention" }, Margin = new Thickness(0, 10, 0, 0) };
        runBtn.Click += (_, _) => Run();
        inputs.Children.Add(runBtn);
        inputs.Children.Add(status);

        var header = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 0, 0, 18),
            Children =
            {
                Ui.Tag(demo.Tag, $"{Catalog.Info(demo.Stratum).Name} · {demo.Module}"),
                Ui.Heading(demo.Title, 40),
                Ui.Text(demo.Summary, 14),
                Ui.Text(demo.SummaryId, 12, Ui.Graphite)
            }
        };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("340,18,*") };
        body.Children.Add(Ui.Plate(inputs, $"Inputs · {demo.Parameters.Count}"));
        body.Children.Add(Col(results, 2));
        _content.Content = new StackPanel { Children = { header, body } };
        Run();
    }

    private void RenderResult(DemoResult r, Panel target)
    {
        if (r.Readouts.Count > 0)
        {
            var wrap = new WrapPanel();
            foreach (var ro in r.Readouts) wrap.Children.Add(ReadoutTile(ro));
            target.Children.Add(Ui.Plate(wrap, "Results"));
        }
        if (r.Scene is { } scene) target.Children.Add(SceneView(scene));
        foreach (var l in r.Logs) target.Children.Add(SvgPlate(Svg.Render(l)));
        foreach (var c in r.Charts) target.Children.Add(SvgPlate(Svg.Render(c)));
        foreach (var h in r.Heatmaps) target.Children.Add(SvgPlate(Svg.Render(h)));
        if (r.Wiggle is { } w) target.Children.Add(SvgPlate(Svg.RenderWiggle(w.Data, w.Traces, w.Samples, w.DtMs, "Seismic section (wiggle)")));
        foreach (var t in r.Tables) target.Children.Add(TablePlate(t));
        foreach (var n in r.Notes) target.Children.Add(Ui.Text(n, 12, Ui.Graphite));
    }

    private static Control ReadoutTile(Readout r)
    {
        var bar = r.State switch { ReadoutState.Good => Ui.Ok, ReadoutState.Warn => Ui.Amber, ReadoutState.Alarm => Ui.Alarm, _ => Ui.Process };
        return new Border
        {
            Width = 172, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10, 7), Background = r.State == ReadoutState.Alarm ? Brush.Parse("#F3D9DC") : Ui.Sunk,
            BorderBrush = bar, BorderThickness = new Thickness(4, 0, 0, 0), CornerRadius = new CornerRadius(2),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = r.Label.ToUpperInvariant(), FontFamily = Ui.Mono, FontSize = 10, Foreground = Ui.Graphite, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Inlines = [ new Run(r.Text) { FontSize = 21, FontWeight = FontWeight.SemiBold }, new Run("  " + r.Unit) { FontSize = 11, Foreground = Ui.Graphite } ], FontFamily = Ui.Mono }
                }
            }
        };
    }

    private static Control SvgPlate(string svg)
    {
        var img = new Image { Source = new SvgImage { Source = SvgSource.LoadFromSvg(svg) }, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both };
        return new Border { Background = Ui.Panel, CornerRadius = new CornerRadius(3), Padding = new Thickness(6), Child = img, MaxHeight = 900 };
    }

    private static Control TablePlate(ResultTable t)
    {
        var g = new Grid();
        for (int c = 0; c < t.Headers.Length; c++) g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (int r = 0; r <= t.Rows.Count; r++) g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int c = 0; c < t.Headers.Length; c++)
        {
            var h = new TextBlock { Text = t.Headers[c].ToUpperInvariant(), FontFamily = Ui.Mono, FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = Ui.Graphite, Margin = new Thickness(6, 4) };
            Grid.SetColumn(h, c);
            g.Children.Add(h);
        }
        for (int r = 0; r < t.Rows.Count; r++)
            for (int c = 0; c < t.Rows[r].Length && c < t.Headers.Length; c++)
            {
                var cell = new TextBlock { Text = t.Rows[r][c], FontFamily = Ui.Mono, FontSize = 12, Margin = new Thickness(6, 3), HorizontalAlignment = c == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right };
                Grid.SetRow(cell, r + 1); Grid.SetColumn(cell, c);
                g.Children.Add(cell);
            }
        return Ui.Plate(new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = g }, t.Title);
    }

    private Control SceneView(Scene3D scene)
    {
        var host = new Border { Background = Ui.Screen, CornerRadius = new CornerRadius(3), Height = 520, ClipToBounds = true };
        try
        {
            var (tnScene, cam, bounds) = ThreeNetSceneBuilder.Build(scene);
            var view = new ThreeNetView { Scene = tnScene, Camera = cam, MaxFramesPerSecond = 60 };
            var center = (bounds.Min + bounds.Max) / 2;
            float extent = System.Numerics.Vector3.Distance(bounds.Min, bounds.Max);
            var orbit = new OrbitController(view, cam)
            {
                AutoRotate = true, AutoRotateSpeed = 0.15f,
                Target = center, Distance = extent * 1.25f, Yaw = 0.8f, Pitch = 0.55f,
                MinDistance = extent * 0.05f, MaxDistance = extent * 10f
            };
            orbit.Apply();
            // Re-apply once the GPU renderer exists (the view may reset the camera when it is created/resized).
            view.RendererCreated += (_, _) => orbit.Apply();
            _orbit = orbit;
            host.Child = new Panel
            {
                Children =
                {
                    view,
                    new TextBlock { Text = $"{scene.Title} · ThreeNet · drag to orbit", FontFamily = Ui.Mono, FontSize = 11, Foreground = Brush.Parse("#CFDADE"), Margin = new Thickness(12, 10), IsHitTestVisible = false }
                }
            };
        }
        catch (Exception ex) when (ex is DllNotFoundException or ThreeNet.ThreeNetException or InvalidOperationException)
        {
            host.Child = Ui.Text($"3D view unavailable on this machine ({ex.Message}). The same scene renders in the web Gallery with Three.js.", 12, Brush.Parse("#CFDADE"));
            host.Padding = new Thickness(16);
        }
        return host;
    }

    private void DisposeOrbit()
    {
        _orbit?.Dispose();
        _orbit = null;
    }

    // ---------------------------------------------------------------- live
    private void ShowLive()
    {
        Highlight("live");
        DisposeOrbit();
        _content.Content = LiveFieldView.Create();
    }

    protected override void OnClosed(EventArgs e)
    {
        DisposeOrbit();
        LiveFieldView.StopAll();
        base.OnClosed(e);
    }
}
