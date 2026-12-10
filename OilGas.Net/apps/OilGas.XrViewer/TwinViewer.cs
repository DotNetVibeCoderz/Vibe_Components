using System.Numerics;
using OilGas.DigitalTwin;
using OilGas.Gallery.Desktop;
using OilGas.Visualization;
using ThreeNet;

namespace OilGas.XrViewer;

/// <summary>
/// Loads a twin scene into ThreeNet and presents it either in a desktop window (orbit camera) or through a
/// <see cref="StereoRig"/> (two off-axis eye cameras at the headset's recommended per-eye resolution).
/// With a headset and ThreeNet 0.13+, <see cref="TryRunHeadset"/> renders straight into the OpenXR swapchain
/// (<see cref="XrSession"/>); otherwise the stereo path shows a side-by-side mirror in the window.
/// </summary>
internal sealed class TwinViewer : IDisposable
{
    private const float FovY = MathF.PI / 4;
    private readonly ViewerOptions _opt;
    private readonly XrProbe _xr;
    private readonly LiveFeed _feed = new();
    private ViewMode _mode;

    private string _key;
    private Scene3D? _src;
    private Scene? _scene;
    private Node _camera = null!;
    private Node _head = null!;
    private StereoRig? _rig;
    private Hud? _hud;
    private BoundingBox _bounds;
    private float _ve = 1, _extent = 1;
    private readonly OrbitRig _orbit = new();
    private int _hudVersion = -1;
    private readonly Dictionary<string, Material> _healthMaterials = new(StringComparer.OrdinalIgnoreCase);
    private Task<Scene3D>? _pending;
    private string? _pendingKey;

    // stereo mirror presentation
    private Renderer? _eyeRenderer;
    private Scene? _present;
    private Node _presentCam = null!;
    private Texture _presentTex = null!;
    private int _width, _height;

    public TwinViewer(ViewerOptions options, XrProbe xr, ViewMode mode)
    {
        _opt = options; _xr = xr; _mode = mode;
        _key = TwinScenes.Normalize(options.Scene);
        _width = options.Width; _height = options.Height;
        if (options.Fault is { } f && !_feed.Inject(f)) Console.Error.WriteLine($"Unknown fault scenario '{f}'.");
    }

    private int EyeWidth => _mode == ViewMode.Stereo ? Math.Max(320, _width / 2) : _width;

    // ------------------------------------------------------------------ scene
    private void LoadScene(Scene3D src)
    {
        _src = src;
        _healthMaterials.Clear();
        _scene?.Dispose();
        (_scene, _camera, _bounds) = ThreeNetSceneBuilder.Build(src);
        _ve = (float)src.VerticalExaggeration;
        _extent = MathF.Max(1, Vector3.Distance(_bounds.Min, _bounds.Max));
        _orbit.Frame(_bounds, _key == "field" ? 0.62f : 1.25f);
        if (_key == "field") _orbit.Pitch = 0.62f;

        // StereoRig: treat the model as a ~2 m tabletop hologram, so the IPD scales with the scene.
        _head = _scene.CreateNode(null!, "xr-head");
        _rig = new StereoRig(_scene, _head, interpupillaryDistance: 0.064f * _extent / 2f, verticalFieldOfView: FovY, focalDistance: _orbit.Distance)
        {
            Near = _extent / 1000f,
            Far = _extent * 20f,
        };

        foreach (var (id, _) in FacilityLayout.LabelAnchors(_feed.WellCount))
        {
            var node = _scene.FindByName(id);
            if (_key == "field" && node is { IsNull: false } && node.Material is { IsNull: false } m) _healthMaterials[id] = m;
        }

        _hud = new Hud(_scene.Overlay, HudFonts.Load(_scene.Overlay), 0, compact: _mode == ViewMode.Stereo);
        _hud.Build(_key, src.Title, _xr, _mode, EyeWidth, _height);
        _hudVersion = -1;
        ApplyCamera();
    }

    private void ApplyCamera()
    {
        if (_mode == ViewMode.Stereo && _rig is not null)
        {
            _orbit.Apply(_head);
            _rig.FocalDistance = _orbit.Distance;
            _rig.Apply((float)EyeWidth / _height);
        }
        else _orbit.Apply(_camera);
    }

    /// <summary>Push the newest live snapshot into the HUD and the equipment colours (render thread).</summary>
    private void Refresh()
    {
        if (_hud is null) return;
        var snap = _feed.Latest;
        if (snap is not null && snap.Version != _hudVersion)
        {
            _hudVersion = snap.Version;
            _hud.Update(snap);
            foreach (var (id, mat) in _healthMaterials)
                mat.BaseColor = Hmi.Linear(Hmi.ForHealth(snap.Health.GetValueOrDefault(id, NodeHealth.Normal)));
        }
        if (_key == "field" && _mode == ViewMode.Desktop && snap is not null)
        {
            _hud.Labels(FacilityLayout.LabelAnchors(_feed.WellCount).Select(a =>
            {
                var world = new Vector3((float)a.Position.X, (float)a.Position.Y * _ve, (float)a.Position.Z);
                var screen = _orbit.Project(world, FovY, _width, _height, _extent / 1000f, _extent * 20f);
                return (a.Id, snap.Labels.GetValueOrDefault(a.Id, a.Id), screen, snap.Health.GetValueOrDefault(a.Id, NodeHealth.Normal));
            }));
        }
        else _hud.HideLabels();
    }

    // ------------------------------------------------------------------ screenshot (offscreen, no window)
    public void SaveScreenshot(string path)
    {
        _feed.WarmUpAsync().GetAwaiter().GetResult();
        _orbitAutoOff();
        LoadScene(TwinScenes.Build(_key, _feed.WellCount));
        var opts = RendererOptions.Default with { Width = EyeWidth, Height = _height, VSync = false };
        using var renderer = Renderer.CreateOffscreen(opts);
        byte[] pixels = [];
        for (int i = 0; i < 6; i++)          // a few frames so streamed resources and the overlay atlas settle
        {
            _scene!.PollStreaming();
            ApplyCamera();
            Refresh();
            if (_mode == ViewMode.Stereo) pixels = _rig!.RenderSideBySide(renderer);
            else { renderer.Render(_scene, _camera); }
        }
        int w = EyeWidth;
        if (_mode == ViewMode.Stereo) w = EyeWidth * 2;
        else pixels = renderer.ReadPixels();
        Png.Save(path, pixels, w, _height, opts.BgraOutput);
    }

    private void _orbitAutoOff() => _orbit.AutoRotate = false;

    // ------------------------------------------------------------------ headset (ThreeNet >= 0.13 XrSession)
    /// <summary>
    /// Renders the twin to an OpenXR headset (D3D12 or Vulkan swapchain). Returns false, without side effects
    /// beyond a console message, when no session can be created, so the caller can fall back to a window.
    /// </summary>
    public bool TryRunHeadset()
    {
        _feed.WarmUpAsync().GetAwaiter().GetResult();
        LoadScene(TwinScenes.Build(_key, _feed.WellCount));
        if (!XrSession.TryCreate(_scene!, new XrSessionOptions(), out var session, out var message) || session is null)
        {
            Console.WriteLine($"Headset session unavailable ({message}); falling back to the window.");
            return false;
        }

        using (session)
        {
            var info = session.Info;
            Console.WriteLine($"Headset: {info.RuntimeName} / {info.SystemName}, {info.Graphics}, {info.EyeWidth}x{info.EyeHeight} per eye, {info.BlendMode} blend");
            Console.WriteLine("Rendering to the headset. Press Ctrl+C to quit.");
            _feed.Start(TimeSpan.FromSeconds(2));
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; session.RequestExit(); };

            // The reference-space origin sits where the desktop orbit camera would be, so the user starts
            // with the same overview and walks/looks around at real-world scale from there.
            var origin = _scene!.CreateNode(null!, "xr-origin");
            _orbit.AutoRotate = false;
            _orbit.Apply(origin);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!session.ShouldExit)
            {
                var state = session.PollEvents();
                if (!session.IsRunning)
                {
                    Thread.Sleep(state == XrSessionState.Idle ? 100 : 10);
                    continue;
                }
                _scene.PollStreaming();
                Refresh();
                session.TryRenderFrame(origin);   // blocks in xrWaitFrame, so this loop runs at the display rate
                if (clock.Elapsed.TotalSeconds >= 30)
                {
                    clock.Restart();
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] session {state}");
                }
            }
        }
        return true;
    }

    // ------------------------------------------------------------------ window
    public void RunWindow()
    {
        _feed.Start(TimeSpan.FromSeconds(2));
        var window = new AppWindow(WindowOptions.Default with
        {
            Title = $"OilGas.Net XR twin viewer — {TwinScenes.Caption(_key)}",
            Width = _width, Height = _height,
        });

        window.Load += renderer =>
        {
            _width = Math.Max(1, renderer.Width); _height = Math.Max(1, renderer.Height);
            LoadScene(TwinScenes.Build(_key, _feed.WellCount));
            if (_mode == ViewMode.Stereo) CreateMirror();
        };

        window.Input += (renderer, e) =>
        {
            switch (e.Kind)
            {
                case InputEventKind.Resized:
                    _width = Math.Max(1, e.Size.Item1); _height = Math.Max(1, e.Size.Item2);
                    if (_src is not null) LoadScene(_src);
                    if (_mode == ViewMode.Stereo) CreateMirror();
                    return;
                case InputEventKind.KeyDown when !e.IsRepeat:
                    OnKey(e.Key, window);
                    return;
                default:
                    if (_orbit.Handle(e)) _orbit.AutoRotate = false;
                    return;
            }
        };

        window.Render += (renderer, dt) =>
        {
            if (_pending is { IsCompleted: true } done)
            {
                _pending = null;
                if (done.IsCompletedSuccessfully) { _key = _pendingKey!; LoadScene(done.Result); }
                else Console.Error.WriteLine($"Scene load failed: {done.Exception?.GetBaseException().Message}");
            }
            if (_scene is null) return;
            _orbit.Step(dt);
            ApplyCamera();
            Refresh();
            if (_mode == ViewMode.Stereo && _eyeRenderer is not null && _present is not null)
            {
                var sbs = _rig!.RenderSideBySide(_eyeRenderer);
                _presentTex.Update(sbs.AsSpan());
                renderer.Render(_present, _presentCam);
            }
            else renderer.Render(_scene, _camera);
        };

        window.Closing += _ => { };
        window.Run();
    }

    private void OnKey(Key key, AppWindow window)
    {
        switch (key)
        {
            case Key.Space: _orbit.AutoRotate = !_orbit.AutoRotate; break;
            case Key.R: _orbit.Reset(); break;
            case Key.S:
                _mode = _mode == ViewMode.Stereo ? ViewMode.Desktop : ViewMode.Stereo;
                if (_src is not null) LoadScene(_src);
                if (_mode == ViewMode.Stereo) CreateMirror(); else DisposeMirror();
                break;
            case Key.Digit1 or Key.Digit2 or Key.Digit3 or Key.Digit4:
                {
                    var next = TwinScenes.Keys[key - Key.Digit1];
                    if (_pending is null && next != _key)
                    {
                        _pendingKey = next;
                        int wells = _feed.WellCount;
                        _pending = Task.Run(() => TwinScenes.Build(next, wells));
                    }
                    break;
                }
            case Key.Escape:
                Environment.Exit(0);
                break;
        }
    }

    private void CreateMirror()
    {
        DisposeMirror();
        int eye = EyeWidth;
        _eyeRenderer = Renderer.CreateOffscreen(RendererOptions.Default with { Width = eye, Height = _height, VSync = false });
        _present = new Scene();
        var env = _present.Environment;
        env.Background = Hmi.Linear(Hmi.Screen);
        _present.Environment = env;
        _presentCam = _present.AddCamera(Camera.Orthographic(1), new Vector3(0, 0, 5), null!, true);
        var blank = new byte[eye * 2 * _height * 4];
        _presentTex = _present.CreateTexture(eye * 2, _height, blank);
        _present.Overlay.AddImage(_presentTex, Vector2.Zero, new Vector2(eye * 2, _height));
    }

    private void DisposeMirror()
    {
        _present?.Dispose(); _present = null;
        _eyeRenderer?.Dispose(); _eyeRenderer = null;
    }

    public void Dispose()
    {
        DisposeMirror();
        _scene?.Dispose();
        _feed.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
