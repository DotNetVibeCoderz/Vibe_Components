using System.Collections;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;
using CivilEngineering.Visualization.Gltf;
using ThreeNet;
using ThreeNet.Avalonia;
using AColor = Avalonia.Media.Color;

namespace CivilEngineering.Gallery.Desktop.Rendering;

/// <summary>
/// A <see cref="Model3DBlock"/> in ThreeNet: orbit, pan and zoom with <see cref="OrbitController"/>, fit to the model,
/// and element picking by raycasting the loaded GLB, with the element's properties read from the node extras.
/// Without a usable GPU it says so in place of the view.
/// </summary>
public sealed class ModelViewer : Grid, IDisposable
{
    private const float FieldOfView = 32f * MathF.PI / 180f;
    private static readonly Vector3 Highlight = new(1f, 0.31f, 0.6f);

    private readonly Model3DBlock _block;
    private readonly Border _frame;
    private readonly TextBlock _state, _hint;
    private readonly Button _fit, _spin;
    private readonly Border _info;
    private readonly TextBlock _infoTitle;
    private readonly Grid _infoRows;
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private ThreeNetView? _view;
    private ThreeNet.Scene? _scene;
    private Node? _camera, _model, _floor, _sun;
    private OrbitController? _orbit;
    private BoundingBox _bounds;
    private Dictionary<string, IReadOnlyDictionary<string, object?>> _extras = [];
    private (List<(Node Node, Material Original, Material Lit)> Parts, string Name)? _selected;
    private Point? _down;
    private DateTime _active = DateTime.UtcNow;
    private int _frames;
    private bool _disposed, _touched;
    private string? _problem;

    public ModelViewer(Model3DBlock block)
    {
        _block = block;
        Height = 520;
        _frame = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true };
        Children.Add(_frame);

        _state = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, MaxWidth = 520, Margin = new Thickness(24) };
        _state.Bind(TextBlock.ForegroundProperty, _state.GetResourceObservable("Ink2"));
        Children.Add(_state);

        _hint = new TextBlock { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(14, 0, 200, 12), IsHitTestVisible = false };
        _hint.Bind(TextBlock.ForegroundProperty, _hint.GetResourceObservable("Ink2"));
        Children.Add(_hint);

        _fit = new Button { Classes = { "small" } };
        _fit.Click += (_, _) => Fit();
        _spin = new Button { Classes = { "small" } };
        _spin.Click += (_, _) =>
        {
            if (_orbit is null) return;
            _orbit.AutoRotate = !_orbit.AutoRotate;
            _spin.Classes.Set("on", _orbit.AutoRotate);
            Wake();
        };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10) };
        tools.Children.Add(_spin);
        tools.Children.Add(_fit);
        Children.Add(tools);

        _infoTitle = new TextBlock { FontWeight = FontWeight.Bold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        var close = new Button { Classes = { "icon" }, Width = 30, Height = 30, Content = Icons.Make(Icons.Close, 16) };
        close.Click += (_, _) => Select(null);
        ToolTip.SetTip(close, GalleryState.Current.T(Ui.ClosePanel));
        var head = new DockPanel { Margin = new Thickness(12, 4, 4, 4) };
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(_infoTitle);
        _infoRows = new Grid { ColumnDefinitions = new ColumnDefinitions("1.05*,*"), Margin = new Thickness(12, 4, 12, 10) };
        var infoBody = new DockPanel();
        var rule = new Border { Height = 1 };
        rule.Bind(Border.BackgroundProperty, rule.GetResourceObservable("Line"));
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(rule, Dock.Top);
        infoBody.Children.Add(head);
        infoBody.Children.Add(rule);
        infoBody.Children.Add(new ScrollViewer { Content = _infoRows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        _info = new Border
        {
            Width = 284, Margin = new Thickness(10, 10, 10, 56), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = infoBody, IsVisible = false,
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 6, Blur = 18, Color = AColor.FromArgb(40, 23, 24, 59) }),
        };
        _info.Bind(Border.BackgroundProperty, _info.GetResourceObservable("Sheet"));
        _info.Bind(Border.BorderBrushProperty, _info.GetResourceObservable("Line2"));
        Children.Add(_info);

        _idle.Tick += (_, _) =>
        {
            if (_view is null) return;
            bool busy = _orbit?.AutoRotate == true || (DateTime.UtcNow - _active).TotalSeconds < 1.5 || _frames < 4;
            if (_view.IsRendering != busy) _view.IsRendering = busy;
        };
        AttachedToVisualTree += (_, _) => { ApplyTheme(); Wake(); _idle.Start(); };
        DetachedFromVisualTree += (_, _) => _idle.Stop();
        if (Application.Current is { } app) app.ActualThemeVariantChanged += ThemeChanged;
        Relocalize();
        _state.Text = GalleryState.Current.T(Ui.LoadingModel);
        _ = LoadAsync();
    }

    /// <summary>Completes once the model has been drawn a few times, or once it is clear it cannot be.</summary>
    public Task Ready => _ready.Task;

    /// <summary>Why there is no 3D view, or null.</summary>
    public string? Problem => _problem;

    /// <summary>Name of the selected element, or null.</summary>
    public string? SelectedName => _selected?.Name;

    public void Relocalize()
    {
        var s = GalleryState.Current;
        _hint.Text = s.T(Ui.Orbit);
        _fit.Content = s.T(Ui.Fit);
        _spin.Content = s.T(Ui.Spin);
        if (_problem is not null) _state.Text = _problem;
        else if (_scene is null) _state.Text = s.T(Ui.LoadingModel);
    }

    private void ThemeChanged(object? sender, EventArgs e) => ApplyTheme();

    private void ApplyTheme()
    {
        _frame.Background = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.2, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.2, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(1.2, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.9, RelativeUnit.Relative),
            GradientStops = [new GradientStop(Palette.Color("ViewerA"), 0), new GradientStop(Palette.Color("ViewerB"), 1)],
        };
        if (_scene is null) return;
        var env = _scene.Environment;
        env.Background = Linear(Mix(Palette.Color("ViewerA"), Palette.Color("ViewerB"), 0.55), 1);
        _scene.Environment = env;
        if (_floor?.Material is { } floor) floor.BaseColor = Floor();
        Wake();
    }

    private async Task LoadAsync()
    {
        try
        {
            if (await Gpu.Problem is { } gpu)
            {
                Fail(GalleryState.Current.T(Ui.NoGpu), gpu);
                return;
            }
            var gltf = await Task.Run(() => GltfReader.Read(_block.Glb));
            if (_disposed) return;
            foreach (var n in gltf.Nodes)
                if (n.Name.Length > 0 && n.Extras.Count > 0) _extras.TryAdd(n.Name, n.Extras);
            Build();
        }
        catch (Exception e) when (e is ThreeNetException or InvalidDataException or FormatException or DllNotFoundException or TypeInitializationException or System.Text.Json.JsonException)
        {
            Fail(GalleryState.Current.T(Ui.ModelFailed) + " " + e.Message, e.Message);
        }
    }

    private void Build()
    {
        var scene = new ThreeNet.Scene();
        _scene = scene;
        var import = scene.LoadGltf(_block.Glb);
        _model = import.Root;
        _model.SetShadowsRecursive(true, true);
        _bounds = scene.GetBounds(_model);
        float r = Math.Max(_bounds.Radius, 0.01f);
        var center = _bounds.Center;

        var env = scene.Environment;
        env.AmbientColor = new Vector3(1f, 1f, 1f);
        env.AmbientIntensity = 0.05f;
        env.Sky = SkyMode.Color;
        scene.Environment = env;
        scene.AddLight(Light.Hemisphere(new Vector3(1f, 1f, 1f), new Vector3(0.55f, 0.57f, 0.68f), 0.9f), null, "sky");

        // Light from the viewer's left, so the faces in view are lit and shadows fall away from the camera.
        double a = (_block.Camera.AzimuthDegrees + 38) * Math.PI / 180;
        var sun = Light.Directional(new Vector3(1f, 0.965f, 0.91f), 1.8f);
        sun.CastShadow = true;
        sun.ShadowStrength = 0.7f;
        _sun = scene.AddLight(sun, null, "sun");
        _sun.Position = center + new Vector3((float)Math.Sin(a) * r * 1.5f, r * 1.9f, -(float)Math.Cos(a) * r * 1.5f);
        _sun.LookAt(center);

        // A quiet ground disc that catches the shadow and fades into the background colour.
        var disc = scene.CreateCircleGeometry(r * 3.2f, 72);
        var floorMaterial = scene.CreateMaterial(Floor(), 0f, 1f);
        _floor = scene.AddMesh(disc, floorMaterial, null, "ground");
        _floor.EulerAngles = new Vector3(-MathF.PI / 2, 0, 0);
        _floor.Position = new Vector3(center.X, _bounds.Min.Y - r * 0.003f, center.Z);
        _floor.CastShadow = false;

        _camera = scene.AddCamera(Camera.Perspective(FieldOfView, r / 200f, r * 40f), center + new Vector3(0, 0, r * 3), null, true);

        var options = RendererOptions.Default;
        options.BgraOutput = true;
        options.VSync = false;
        options.MsaaSamples = 4;
        options.Shadows = true;
        options.ShadowMapSize = 2048;
        options.ShadowDistance = r * 8f;
        options.ShadowSoftness = 2;
        // No tone mapping: material colours come out as the sample chose them, like the web viewer's neutral mapping.
        options.ToneMapping = ToneMapping.None;
        options.Exposure = 1.0f;

        _view = new ThreeNetView { RendererOptions = options, MaxFramesPerSecond = 60, EnableInteraction = false, Focusable = true, Cursor = new Cursor(StandardCursorType.SizeAll) };
        _view.Scene = scene;
        _view.Camera = _camera;
        _view.RenderFailed += (_, message) => Dispatcher.UIThread.Post(() => Fail(GalleryState.Current.T(Ui.NoGpu), message));
        _view.Frame += (_, _) =>
        {
            if (++_frames == 4) Dispatcher.UIThread.Post(() => _ready.TrySetResult(true), DispatcherPriority.Background);
        };
        _view.AddHandler(PointerPressedEvent, (_, e) => { _down = e.GetPosition(_view); _touched = true; Wake(); }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        _view.AddHandler(PointerReleasedEvent, Released, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        _view.AddHandler(PointerMovedEvent, (_, e) => { if (e.GetCurrentPoint(_view).Properties.IsLeftButtonPressed || e.GetCurrentPoint(_view).Properties.IsRightButtonPressed) Wake(); }, RoutingStrategies.Bubble, true);
        _view.AddHandler(PointerWheelChangedEvent, (_, _) => { _touched = true; Wake(); }, RoutingStrategies.Tunnel, true);
        _view.SizeChanged += (_, _) => { if (!_touched) Fit(); };
        _frame.Child = _view;

        _orbit = new OrbitController(_view, _camera) { AutoRotateSpeed = 0.25f, RotateSpeed = 0.007f, ZoomSpeed = 0.1f };
        _state.IsVisible = false;
        ApplyTheme();
        Fit();
    }

    /// <summary>Puts the camera where the sample asked for, at a distance that shows the whole model.</summary>
    public void Fit()
    {
        if (_orbit is null || _camera is null || _view is null) return;
        float r = Math.Max(_bounds.Radius, 0.01f);
        double w = Math.Max(1, _view.Bounds.Width), h = Math.Max(1, _view.Bounds.Height);
        double aspect = w / h, narrow = Math.Min(1, aspect);
        var hint = _block.Camera;
        float distance = (float)(r / Math.Sin(FieldOfView / 2) / narrow / Math.Max(0.05, hint.Zoom));
        _orbit.MinDistance = r * 0.05f;
        _orbit.MaxDistance = r * 12f;
        {
            _orbit.Target = _bounds.Center;
            // CameraHint: camera at target + d·(sin az·cos el, sin el, −cos az·cos el); the controller uses (sin yaw·cos p, sin p, cos yaw·cos p).
            _orbit.Yaw = (float)(Math.PI - hint.AzimuthDegrees * Math.PI / 180);
            _orbit.Pitch = (float)(hint.ElevationDegrees * Math.PI / 180);
            _orbit.Distance = distance;
        }
        _orbit.Apply();
        Wake();
    }

    private void Wake()
    {
        _active = DateTime.UtcNow;
        if (_view is not null && !_view.IsRendering) _view.IsRendering = true;
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (_view is null || _down is not { } down) return;
        var up = e.GetPosition(_view);
        _down = null;
        if (e.InitialPressMouseButton != Avalonia.Input.MouseButton.Left || Math.Abs(up.X - down.X) + Math.Abs(up.Y - down.Y) > 5) return;
        PickAt(up.X / _view.Bounds.Width, up.Y / _view.Bounds.Height);
    }

    /// <summary>Selects the element under a point given as fractions of the view's size.</summary>
    public string? PickAt(double fx, double fy)
    {
        if (_scene is null || _camera is null || _view is null || _model is null) return null;
        double w = _view.Bounds.Width, h = _view.Bounds.Height;
        var ray = _scene.CreateCameraRay(_camera, (float)(fx * 2 - 1), (float)(1 - fy * 2), (float)(w / Math.Max(1, h)));
        var hits = _scene.Raycast(ray, null, 24).Where(x => !x.Node.IsNull && !x.Node.Equals(_floor)).ToList();
        // A solid element wins over a ghosted one in front of it.
        var hit = hits.FirstOrDefault(x => x.Node.Material is { } m && m.Options.BaseColor.W > 0.3f);
        if (hit.Node is null || hit.Node.IsNull) hit = hits.FirstOrDefault();
        Select(hit.Node is { IsNull: false } ? hit.Node : null);
        return _selected?.Name;
    }

    private void Select(Node? node)
    {
        if (_selected is { } old)
        {
            foreach (var (n, original, lit) in old.Parts)
            {
                if (n.Geometry is { } g) n.AttachMesh(g, original);
                lit.Destroy();
            }
            _selected = null;
        }
        _info.IsVisible = false;
        if (node is null || _scene is null) { Wake(); return; }

        // The element is the nearest node (itself or an ancestor) that carries properties.
        Node element = node;
        IReadOnlyDictionary<string, object?>? facts = null;
        for (Node? n = node; n is not null && !n.IsNull && !n.Equals(_model?.Parent); n = n.Parent)
            if (_extras.TryGetValue(n.Name ?? "", out var x)) { element = n; facts = x; break; }

        var parts = new List<(Node, Material, Material)>();
        foreach (var part in Subtree(element))
        {
            if (part.Material is not { } original || part.Geometry is not { } geometry) continue;
            var o = original.Options;
            var c = o.BaseColor;
            o.BaseColor = new Vector4(Vector3.Lerp(new Vector3(c.X, c.Y, c.Z), Highlight, 0.75f), Math.Max(c.W, 0.85f));
            o.Emissive = Highlight * 0.25f;
            o.EmissiveIntensity = 1f;
            var lit = _scene.CreateMaterial(in o);
            part.AttachMesh(geometry, lit);
            parts.Add((part, original, lit));
        }
        string name = facts is not null && (facts.TryGetValue("Name", out var nm) || facts.TryGetValue("name", out nm)) && nm is not null ? Text(nm) : element.Name ?? "";
        _selected = (parts, name);
        ShowFacts(name, facts);
        Wake();
    }

    private static IEnumerable<Node> Subtree(Node n)
    {
        yield return n;
        foreach (var c in n.Children)
            foreach (var d in Subtree(c)) yield return d;
    }

    private void ShowFacts(string name, IReadOnlyDictionary<string, object?>? facts)
    {
        _infoTitle.Text = name;
        _infoRows.Children.Clear();
        _infoRows.RowDefinitions.Clear();
        int row = 0;
        string group = "";
        void Add(Control c, int column, int span = 1)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            Grid.SetColumnSpan(c, span);
            _infoRows.Children.Add(c);
        }
        foreach (var (key, value) in facts ?? new Dictionary<string, object?>())
        {
            if (key is "name" or "Name" || value is null || value is string { Length: 0 }) continue;
            int dot = key.IndexOf('.');
            string set = dot > 0 ? key[..dot] : "", label = dot > 0 ? key[(dot + 1)..] : key;
            if (set != group)
            {
                group = set;
                if (set.Length > 0)
                {
                    _infoRows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    Add(new TextBlock { Text = set, FontWeight = FontWeight.Bold, FontSize = 13.5, Margin = new Thickness(0, 12, 0, 3) }, 0, 2);
                    row++;
                }
            }
            _infoRows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var k = new TextBlock { Text = label, FontSize = 13.5, Margin = new Thickness(0, 4, 10, 3) };
            k.Bind(TextBlock.ForegroundProperty, k.GetResourceObservable("Ink2"));
            var v = new SelectableTextBlock { Text = Text(value), FontSize = 13.5, Margin = new Thickness(0, 4, 0, 3), TextWrapping = TextWrapping.Wrap };
            var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };
            line.Bind(Border.BackgroundProperty, line.GetResourceObservable("Line"));
            Add(k, 0);
            Add(v, 1);
            Add(line, 0, 2);
            row++;
        }
        if (row == 0)
        {
            _infoRows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Add(new TextBlock { Text = "—", Margin = new Thickness(0, 4) }, 0, 2);
        }
        _info.IsVisible = true;
    }

    private static string Text(object? value) => value switch
    {
        null => "",
        string s => s,
        bool b => b ? "true" : "false",
        double d => (Math.Round(d * 1000) / 1000).ToString(CultureInfo.InvariantCulture),
        float f => (Math.Round(f * 1000) / 1000).ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable e => string.Join(", ", e.Cast<object?>().Select(Text)),
        _ => value.ToString() ?? "",
    };

    private void Fail(string message, string detail)
    {
        _problem = message;
        _state.Text = message;
        _state.IsVisible = true;
        _state.Bind(TextBlock.ForegroundProperty, _state.GetResourceObservable("Bad"));
        _state.FontWeight = FontWeight.SemiBold;
        ToolTip.SetTip(_state, detail);
        if (_view is not null) { _frame.Child = null; _view = null; }
        _hint.IsVisible = false;
        _fit.IsVisible = _spin.IsVisible = false;
        _ready.TrySetResult(false);
    }

    private static AColor Mix(AColor a, AColor b, double t) =>
        AColor.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static Vector4 Floor()
    {
        var c = Linear(Mix(Palette.Color("ViewerA"), Palette.Color("ViewerB"), 0.55), 1);
        // Lit by sky and sun, the ground ends up near the background colour, so only its shadow stands out.
        float k = Palette.IsDark ? 0.42f : 0.7f;
        return new Vector4(c.X * k, c.Y * k, c.Z * k, 1);
    }

    private static Vector4 Linear(AColor c, float alpha)
    {
        static float L(byte v) { double s = v / 255.0; return (float)(s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4)); }
        return new Vector4(L(c.R), L(c.G), L(c.B), alpha);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _idle.Stop();
        if (Application.Current is { } app) app.ActualThemeVariantChanged -= ThemeChanged;
        _orbit?.Dispose();
        if (_view is not null) { _view.IsRendering = false; _view.Scene = null; }
        _frame.Child = null;
        _scene?.Dispose();
        _scene = null;
        _ready.TrySetResult(false);
    }
}
