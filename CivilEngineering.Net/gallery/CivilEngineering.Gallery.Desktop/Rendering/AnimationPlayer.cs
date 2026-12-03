using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Rendering;

using Geometry = Avalonia.Media.Geometry;

/// <summary>Plays an <see cref="AnimationBlock"/>: play and pause, a time slider to scrub, and a speed button.</summary>
public sealed class AnimationPlayer : Grid, IDisposable
{
    private static readonly string PlayIcon = "M6 4l10 6-10 6z", PauseIcon = "M5 4h4v12H5zM11 4h4v12h-4z";
    private static readonly double[] Speeds = [1, 2, 4, 0.5];

    private readonly AnimationBlock _block;
    private readonly Stage _stage;
    private readonly Slider _slider;
    private readonly TextBlock _time;
    private readonly Button _play, _speed;
    private readonly Avalonia.Controls.Shapes.Path _icon;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    private readonly Stopwatch _clock = new();
    private double _carry;
    private int _speedIndex;
    private bool _playing, _syncing;

    public AnimationPlayer(AnimationBlock block)
    {
        _block = block;
        RowDefinitions = new RowDefinitions("Auto,Auto");
        _stage = new Stage(block);
        Children.Add(_stage);

        _icon = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(PlayIcon), Width = 20, Height = 20, Stretch = Stretch.None };
        _icon.Bind(Shape.FillProperty, _icon.GetResourceObservable("AccentInk"));
        _play = new Button { Content = _icon, Classes = { "solid" }, Width = 38, Height = 38, Padding = new Thickness(0), CornerRadius = new CornerRadius(19),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        _play.Click += (_, _) => Play(!_playing);
        _slider = new Slider { Minimum = 0, Maximum = Math.Max(1, block.Frames.Count - 1), SmallChange = 1, LargeChange = 5, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        _slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty || _syncing) return;
            Play(false);
            Show((int)Math.Round(_slider.Value));
        };
        _time = new TextBlock { FontWeight = FontWeight.SemiBold, MinWidth = 74, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        _speed = new Button { Content = "1×", Classes = { "small" }, MinWidth = 46, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _speed.Click += (_, _) =>
        {
            _speedIndex = (_speedIndex + 1) % Speeds.Length;
            _speed.Content = Speeds[_speedIndex] == 0.5 ? "½×" : $"{Speeds[_speedIndex]:0}×";
        };
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 12, Margin = new Thickness(0, 10, 0, 0) };
        bar.Children.Add(_play);
        bar.Children.Add(_slider);
        bar.Children.Add(_time);
        bar.Children.Add(_speed);
        SetColumn(_slider, 1);
        SetColumn(_time, 2);
        SetColumn(_speed, 3);
        SetRow(bar, 1);
        Children.Add(bar);

        _timer.Tick += Tick;
        Relocalize();
        // A person sees it move; an automated capture shows a settled, representative moment instead.
        Show(GalleryState.Current.IsAutomated ? (int)Math.Round((block.Frames.Count - 1) * 0.62) : 0);
        AttachedToVisualTree += (_, _) => { if (!GalleryState.Current.IsAutomated && !_started) { _started = true; Play(true); } };
        DetachedFromVisualTree += (_, _) => Play(false);
    }

    private bool _started;

    /// <summary>True once every frame image is decoded.</summary>
    public Task Ready => _stage.Ready;

    public int Frame { get; private set; }

    public void Relocalize()
    {
        var lang = GalleryState.Current;
        ToolTip.SetTip(_play, lang.T(_playing ? Ui.Pause : Ui.Play));
        ToolTip.SetTip(_speed, lang.T(Ui.Speed));
        Avalonia.Automation.AutomationProperties.SetName(_play, lang.T(_playing ? Ui.Pause : Ui.Play));
    }

    public void Play(bool on)
    {
        _playing = on && _block.Frames.Count > 1;
        _icon.Data = Geometry.Parse(_playing ? PauseIcon : PlayIcon);
        Relocalize();
        if (_playing) { _carry = 0; _clock.Restart(); _timer.Start(); }
        else _timer.Stop();
    }

    private void Tick(object? sender, EventArgs e)
    {
        double seconds = _clock.Elapsed.TotalSeconds;
        _clock.Restart();
        _carry += seconds * _block.FramesPerSecond * Speeds[_speedIndex];
        int whole = Math.Min((int)Math.Floor(_carry), 30);
        if (whole <= 0) return;
        _carry -= Math.Floor(_carry);
        Show((Frame + whole) % _block.Frames.Count);
    }

    public void Show(int index)
    {
        if (_block.Frames.Count == 0) return;
        Frame = Math.Clamp(index, 0, _block.Frames.Count - 1);
        _syncing = true;
        _slider.Value = Frame;
        _syncing = false;
        _time.Text = _block.TimeText(_block.Frames[Frame]);
        _stage.Frame = Frame;
    }

    public void Dispose()
    {
        _timer.Stop();
        _stage.Dispose();
    }

    /// <summary>The picture: background shapes and image, then the frame's image and shapes.</summary>
    private sealed class Stage : Control, IDisposable
    {
        private readonly AnimationBlock _block;
        private readonly Bitmap?[] _frames;
        private Bitmap? _background;
        private int _frame;
        private readonly Dictionary<string, IBrush> _brushes = [];

        public Stage(AnimationBlock block)
        {
            _block = block;
            _frames = new Bitmap?[block.Frames.Count];
            ClipToBounds = true;
            Ready = Task.Run(Decode);
        }

        public Task Ready { get; }

        private void Decode()
        {
            static Bitmap? Read(byte[]? png)
            {
                if (png is null) return null;
                using var s = new MemoryStream(png);
                return new Bitmap(s);
            }
            _background = Read(_block.BackgroundPng);
            // The frame on screen first, then the rest in order.
            int first = Volatile.Read(ref _frame);
            foreach (int i in Enumerable.Range(0, _frames.Length).OrderBy(i => i == first ? -1 : i))
            {
                if (_disposed) return;
                _frames[i] = Read(_block.Frames[i].Png);
                if (i == Volatile.Read(ref _frame)) Dispatcher.UIThread.Post(InvalidateVisual);
            }
            Dispatcher.UIThread.Post(InvalidateVisual);
        }

        private volatile bool _disposed;

        public int Frame
        {
            get => _frame;
            set { Volatile.Write(ref _frame, value); InvalidateVisual(); }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = double.IsInfinity(availableSize.Width) ? 720 : availableSize.Width;
            double h = w * _block.Height / _block.Width;
            if (h > 560) { h = 560; }
            return new Size(w, h);
        }

        private IBrush Brush(string color) => _brushes.TryGetValue(color, out var b) ? b : _brushes[color] = Palette.Solid(Palette.Parse(color));

        public override void Render(DrawingContext g)
        {
            double k = Math.Min(Bounds.Width / _block.Width, Bounds.Height / _block.Height);
            double ox = (Bounds.Width - _block.Width * k) / 2;
            var stage = new Rect(ox, 0, _block.Width * k, _block.Height * k);
            g.DrawRectangle(Palette.Well, null, stage, 4, 4);
            using var _ = g.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation(ox, 0));
            var area = new Rect(0, 0, _block.Width, _block.Height);
            Shapes(g, _block.Background);
            using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            {
                if (_background is { } back) g.DrawImage(back, new Rect(back.Size), area);
                if (_frame < _frames.Length && _frames[_frame] is { } img) g.DrawImage(img, new Rect(img.Size), area);
            }
            if (_frame < _block.Frames.Count) Shapes(g, _block.Frames[_frame].Shapes);
        }

        private void Shapes(DrawingContext g, IReadOnlyList<FrameShape> shapes)
        {
            foreach (var s in shapes)
            {
                var brush = Brush(s.Color);
                var p = s.Points;
                switch (s.Kind)
                {
                    case ShapeKind.Rectangle when p.Length >= 4:
                        g.DrawRectangle(brush, null, new Rect(p[0], p[1], p[2], p[3]));
                        break;
                    case ShapeKind.Circle when p.Length >= 3:
                        g.DrawEllipse(brush, null, new Point(p[0], p[1]), p[2], p[2]);
                        break;
                    case ShapeKind.Polyline when p.Length >= 4:
                        var geo = new StreamGeometry();
                        using (var c = geo.Open())
                        {
                            c.BeginFigure(new Point(p[0], p[1]), false);
                            for (int i = 2; i + 1 < p.Length; i += 2) c.LineTo(new Point(p[i], p[i + 1]));
                            c.EndFigure(false);
                        }
                        g.DrawGeometry(null, new Pen(brush, s.StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
                        break;
                }
            }
        }

        public void Dispose()
        {
            _disposed = true;
        }
    }
}
