using System.Globalization;
using System.Numerics;
using OilGas.DigitalTwin;
using OilGas.Gallery.Shared;
using ThreeNet;

namespace OilGas.XrViewer;

/// <summary>ISA-101 HMI tokens (same as the Gallery's app.css), as overlay colours (sRGB, straight alpha).</summary>
internal static class Hmi
{
    public static readonly Vector4 Console = Hex("#D3D7D5"), Panel = Hex("#E8EBE9"), Sunk = Hex("#C6CBC9"), Ink = Hex("#1D2326"),
        Graphite = Hex("#59646A"), Process = Hex("#3D5D6C"), Amber = Hex("#E39B12"), Alarm = Hex("#C3122C"), Ok = Hex("#2F7D4F"),
        Screen = Hex("#0E1A1F"), ScreenInk = Hex("#CFDADE");

    public static Vector4 Hex(string hex, float alpha = 1)
    {
        hex = hex.TrimStart('#');
        return new Vector4(Convert.ToByte(hex[..2], 16) / 255f, Convert.ToByte(hex[2..4], 16) / 255f, Convert.ToByte(hex[4..6], 16) / 255f, alpha);
    }

    public static Vector4 A(this Vector4 c, float alpha) => c with { W = alpha };

    public static Vector4 For(ReadoutState s) => s switch
    {
        ReadoutState.Alarm => Alarm,
        ReadoutState.Warn => Amber,
        _ => Ink,
    };

    /// <summary>sRGB hex/colour → linear (ThreeNet materials shade in linear space).</summary>
    public static Vector4 Linear(Vector4 c)
    {
        static float L(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
        return new Vector4(L(c.X), L(c.Y), L(c.Z), c.W);
    }

    public static Vector4 ForHealth(NodeHealth h) => h switch
    {
        NodeHealth.Alarm => Alarm,
        NodeHealth.Warning => Amber,
        NodeHealth.Offline => Graphite,
        _ => Hex(FacilityLayout.Equipment),
    };
}

/// <summary>Fonts loaded into an overlay (Barlow Condensed display, IBM Plex Mono data); 0 = built-in Inter.</summary>
internal readonly record struct HudFonts(int Display, int Mono, int MonoBold)
{
    public static HudFonts Load(Overlay overlay)
    {
        int Try(string file)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Fonts", file);
            try { return File.Exists(path) ? overlay.LoadFont(path) : 0; }
            catch (ThreeNetException) { return 0; }
        }
        return new HudFonts(Try("BarlowCondensed-SemiBold.ttf"), Try("IBMPlexMono-Regular.ttf"), Try("IBMPlexMono-SemiBold.ttf"));
    }
}

/// <summary>
/// The viewer's heads-up display drawn with ThreeNet's <see cref="Overlay"/>: an equipment-tag faceplate (scene),
/// a live-field KPI faceplate, an alarm banner, OpenXR status and controls. Colour is reserved for abnormal states.
/// </summary>
internal sealed class Hud
{
    private const int MaxKpis = 9;
    private readonly Overlay _o;
    private readonly HudFonts _f;
    private readonly float _x0;   // horizontal origin (stereo mirror draws one HUD per eye)
    private float _w, _h;

    private OverlayElement _title = null!, _sceneTitle = null!, _sceneSub = null!;
    private OverlayElement _kpiPanel = null!, _kpiTime = null!;
    private readonly List<(OverlayElement Bar, OverlayElement Label, OverlayElement Value)> _rows = [];
    private OverlayElement _alarmPanel = null!, _alarmText = null!, _alarmSub = null!;
    private OverlayElement _xrPanel = null!, _xrMode = null!, _xrText = null!;
    private OverlayElement _helpPanel = null!;
    private OverlayElement _left = null!;
    private readonly Dictionary<string, (OverlayElement Chip, OverlayElement Text)> _labels = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _compact;

    public Hud(Overlay overlay, HudFonts fonts, float x0 = 0, bool compact = false)
    {
        _o = overlay; _f = fonts; _x0 = x0; _compact = compact;
    }

    private OverlayElement Text(string s, Vector2 at, float size, Vector4 color, int font, OverlayElement? parent = null, Vector2 box = default, OverlayTextAlign align = OverlayTextAlign.Start)
    {
        var e = _o.AddText(s, at, size, color, OverlayAnchor.TopLeft, parent!, box, align);
        if (font != 0) e.Update(o => o with { Font = font });
        return e;
    }

    private OverlayElement Panel(Vector2 at, Vector2 size, Vector4 fill, Vector4 border, OverlayElement? parent = null, float radius = 3, float borderWidth = 1)
    {
        var e = _o.AddPanel(at, size, fill, OverlayAnchor.TopLeft, parent!, radius);
        e.Update(o => o with { BorderColor = border, BorderWidth = borderWidth });
        return e;
    }

    public void Build(string sceneKey, string sceneTitle, XrProbe xr, ViewMode mode, float width, float height)
    {
        _o.Clear();
        _rows.Clear();
        _labels.Clear();
        _w = width; _h = height;

        // ---- scene faceplate (equipment-tag eyebrow + title)
        _left = Panel(new Vector2(_x0 + 20, 20), new Vector2(_compact ? 330 : 440, 112), Hmi.Panel.A(0.94f), Hmi.Graphite.A(0.55f));
        var tag = Panel(new Vector2(14, 14), new Vector2(64, 22), Hmi.Panel, Hmi.Graphite, _left, 2);
        Text("XR-01", new Vector2(9, 3), 13, Hmi.Ink, _f.MonoBold, tag);
        Text("OILGAS.NET · TWIN VIEWER", new Vector2(88, 17), 12, Hmi.Graphite, _f.Mono, _left);
        _title = Text(TwinScenes.Caption(sceneKey).ToUpperInvariant(), new Vector2(14, 42), _compact ? 26 : 32, Hmi.Ink, _f.Display, _left);
        _sceneTitle = Text($"{TwinScenes.Normalize(sceneKey)} · {sceneTitle}", new Vector2(14, 84), 12, Hmi.Graphite, _f.Mono, _left);
        _sceneSub = _sceneTitle;

        // ---- live KPI faceplate
        float kw = _compact ? 300 : 350;
        _kpiPanel = Panel(new Vector2(_x0 + width - kw - 20, 20), new Vector2(kw, 54 + MaxKpis * 30 + 8), Hmi.Panel.A(0.94f), Hmi.Graphite.A(0.55f));
        Text("LIVE FIELD", new Vector2(14, 12), 22, Hmi.Ink, _f.Display, _kpiPanel);
        _kpiTime = Text("warming up…", new Vector2(14, 18), 12, Hmi.Graphite, _f.Mono, _kpiPanel, new Vector2(kw - 28, 16), OverlayTextAlign.End);
        Panel(new Vector2(14, 46), new Vector2(kw - 28, 1), Hmi.Graphite.A(0.45f), Hmi.Graphite.A(0), _kpiPanel, 0, 0);
        for (int i = 0; i < MaxKpis; i++)
        {
            float y = 54 + i * 30;
            var bar = Panel(new Vector2(10, y + 3), new Vector2(4, 20), Hmi.Amber.A(0), Hmi.Amber.A(0), _kpiPanel, 1, 0);
            var label = Text("", new Vector2(22, y + 6), 12, Hmi.Graphite, _f.Mono, _kpiPanel);
            var value = Text("", new Vector2(22, y + 3), 16, Hmi.Ink, _f.MonoBold, _kpiPanel, new Vector2(kw - 36, 20), OverlayTextAlign.End);
            _rows.Add((bar, label, value));
        }

        // ---- alarm banner (hidden while there are no active alarms)
        _alarmPanel = Panel(new Vector2(_x0 + width - kw - 20, 20 + 54 + MaxKpis * 30 + 8 + 10), new Vector2(kw, 62), Hmi.Panel.A(0.96f), Hmi.Alarm, null, 3, 2);
        _alarmText = Text("", new Vector2(14, 9), 20, Hmi.Alarm, _f.Display, _alarmPanel);
        _alarmSub = Text("", new Vector2(14, 36), 11, Hmi.Ink, _f.Mono, _alarmPanel, new Vector2(kw - 28, 16));
        _alarmPanel.Visible = false;

        // ---- OpenXR status (bottom right)
        float xw = _compact ? 330 : 470;
        _xrPanel = Panel(new Vector2(_x0 + width - xw - 20, height - 82), new Vector2(xw, 62), Hmi.Screen.A(0.82f), Hmi.ScreenInk.A(0.35f));
        bool fallback = mode == ViewMode.Desktop;
        string chipText = fallback ? "DESKTOP FALLBACK" : xr.HeadsetFound ? "STEREO · OPENXR HMD" : "STEREO PREVIEW";
        var chip = Panel(new Vector2(12, 10), new Vector2(_o.MeasureText(chipText, 11, _f.MonoBold).X + 18, 20), fallback ? Hmi.Amber.A(0.18f) : Hmi.Ok.A(0.25f), fallback ? Hmi.Amber : Hmi.Ok, _xrPanel, 2);
        _xrMode = Text(chipText, new Vector2(8, 3), 11, fallback ? Hmi.Amber : Hmi.Hex("#7FD19B"), _f.MonoBold, chip);
        string xrLine = _compact ? (xr.HeadsetFound ? $"{xr.Runtime} · {xr.EyeWidth}×{xr.EyeHeight}/eye" : xr.RuntimeFound ? "OpenXR runtime, no headset" : "OpenXR: no loader / runtime") : $"OpenXR: {xr.Summary}";
        _xrText = Text(xrLine, new Vector2(12, 37), 11, Hmi.ScreenInk, _f.Mono, _xrPanel, new Vector2(xw - 24, 16));

        // ---- controls (bottom left)
        if (!_compact)
        {
            _helpPanel = Panel(new Vector2(_x0 + 20, height - 82), new Vector2(560, 62), Hmi.Screen.A(0.82f), Hmi.ScreenInk.A(0.35f));
            Text("DRAG orbit · RIGHT-DRAG pan · WHEEL zoom · SPACE auto-rotate · R reset", new Vector2(12, 12), 12, Hmi.ScreenInk, _f.Mono, _helpPanel);
            Text("1 RS-220 · 2 DR-110 · 3 EX-440 · 4 FIELD · S stereo mirror · ESC quit", new Vector2(12, 34), 12, Hmi.ScreenInk.A(0.75f), _f.Mono, _helpPanel);
        }
    }

    /// <summary>Refresh the KPI faceplate and alarm banner from a feed snapshot.</summary>
    public void Update(FeedSnapshot snap)
    {
        _kpiTime.Text = $"SIM {snap.SimulationTime:HH:mm} · {snap.Kpis.Count} KPI";
        for (int i = 0; i < _rows.Count; i++)
        {
            var (bar, label, value) = _rows[i];
            if (i >= snap.Kpis.Count) { label.Text = ""; value.Text = ""; bar.Color = Hmi.Amber.A(0); continue; }
            var k = snap.Kpis[i];
            label.Text = Shorten(k.Label.ToUpperInvariant(), _compact ? 16 : 20);
            value.Text = string.IsNullOrEmpty(k.Unit) ? k.Text : $"{k.Text} {k.Unit}";
            value.Color = Hmi.For(k.State);
            bar.Color = k.State switch { ReadoutState.Alarm => Hmi.Alarm, ReadoutState.Warn => Hmi.Amber, _ => Hmi.Amber.A(0) };
        }
        _alarmPanel.Visible = snap.ActiveAlarms > 0;
        if (snap.ActiveAlarms > 0)
        {
            _alarmText.Text = $"{snap.ActiveAlarms} ACTIVE ALARM{(snap.ActiveAlarms == 1 ? "" : "S")} · {snap.UnackedAlarms} UNACK";
            _alarmSub.Text = Shorten(snap.TopAlarm ?? "", _compact ? 44 : 52);
        }
    }

    /// <summary>Equipment labels at projected screen positions (null = hide).</summary>
    public void Labels(IEnumerable<(string Id, string Text, Vector2? Screen, NodeHealth Health)> labels)
    {
        foreach (var (id, text, screen, health) in labels)
        {
            if (!_labels.TryGetValue(id, out var l))
            {
                var chip = Panel(Vector2.Zero, new Vector2(10, 22), Hmi.Screen.A(0.78f), Hmi.ScreenInk.A(0.4f), null, 2);
                var t = Text("", new Vector2(7, 4), 11, Hmi.ScreenInk, _f.Mono, chip);
                _labels[id] = l = (chip, t);
            }
            if (screen is not { } p || p.X < 0 || p.Y < 40 || p.X > _w || p.Y > _h - 100) { l.Chip.Visible = false; continue; }
            l.Chip.Visible = true;
            l.Text.Text = text;
            float tw = _o.MeasureText(text, 11, _f.Mono).X + 14;
            l.Chip.Offset = new Vector2(_x0 + p.X - tw / 2, p.Y - 30);
            l.Chip.Size = new Vector2(tw, 22);
            var c = health switch { NodeHealth.Alarm => Hmi.Alarm, NodeHealth.Warning => Hmi.Amber, _ => Hmi.ScreenInk.A(0.4f) };
            l.Chip.Update(o => o with { BorderColor = c, BorderWidth = health is NodeHealth.Alarm or NodeHealth.Warning ? 2 : 1 });
        }
    }

    public void HideLabels()
    {
        foreach (var l in _labels.Values) l.Chip.Visible = false;
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string Fmt(double v, string f = "N0") => double.IsFinite(v) ? v.ToString(f, CultureInfo.InvariantCulture) : "—";
}
