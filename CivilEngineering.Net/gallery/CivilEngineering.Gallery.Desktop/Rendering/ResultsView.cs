using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Rendering;

/// <summary>
/// Lays out the blocks of a run: full-width cards, and pairs of half blocks side by side. Rebuilds on a language or theme
/// change, but keeps 3D views and animation players (and their camera and frame) across rebuilds of the same run.
/// </summary>
public sealed class ResultsView : StackPanel
{
    public static readonly StyledProperty<SampleRun?> RunProperty = AvaloniaProperty.Register<ResultsView, SampleRun?>(nameof(Run));

    private readonly Dictionary<ResultBlock, Control> _kept = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _errors = [];

    public ResultsView()
    {
        Spacing = 18;
    }

    public SampleRun? Run
    {
        get => GetValue(RunProperty);
        set => SetValue(RunProperty, value);
    }

    /// <summary>Blocks that could not be shown in the last build, with the reason.</summary>
    public IReadOnlyList<string> Errors => _errors;

    public IEnumerable<ModelViewer> Models => _kept.Values.OfType<ModelViewer>();
    public IEnumerable<AnimationPlayer> Animations => _kept.Values.OfType<AnimationPlayer>();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RunProperty) Rebuild(newRun: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GalleryState.Current.Changed += Refresh;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        GalleryState.Current.Changed -= Refresh;
        Release(_kept.Keys.ToList());
        Children.Clear();
    }

    private void Refresh() => Rebuild(newRun: false);

    private void Release(IEnumerable<ResultBlock> blocks)
    {
        foreach (var b in blocks)
        {
            if (_kept.Remove(b, out var c) && c is IDisposable d) d.Dispose();
        }
    }

    private void Rebuild(bool newRun)
    {
        var run = Run;
        var blocks = run?.Result.Blocks ?? [];
        if (newRun) Release(_kept.Keys.Where(k => !blocks.Contains(k)).ToList());
        // Detach kept controls from their old cards before they are placed again.
        foreach (var c in _kept.Values) if (c.Parent is Panel p) p.Children.Remove(c); else if (c.Parent is Decorator d) d.Child = null; else if (c.Parent is ContentControl cc) cc.Content = null;
        Children.Clear();
        _errors.Clear();
        if (run is null) return;

        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.Half && i + 1 < blocks.Count && blocks[i + 1].Half)
            {
                var pair = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 18 };
                var a = Build(block, run);
                var b = Build(blocks[i + 1], run);
                Grid.SetColumn(b, 1);
                pair.Children.Add(a);
                pair.Children.Add(b);
                Children.Add(pair);
                i++;
            }
            else Children.Add(Build(block, run));
        }
    }

    private Control Build(ResultBlock block, SampleRun run)
    {
        try
        {
            var lang = GalleryState.Current.Language;
            switch (block)
            {
                case MetricsBlock m: return Blocks.Metrics(m);
                case TableBlock t: return Blocks.Card(block, Blocks.Table(t));
                case LineChartBlock c:
                    var lineLegend = Blocks.SeriesLegend(c.Series.Select((s, i) => (s.Name.Get(lang), s.Slot ?? i, (SeriesStyle?)s.Style)));
                    return Blocks.Card(block, Stack(lineLegend, new LineChart(c, lang)));
                case BarChartBlock b:
                    var barLegend = Blocks.SeriesLegend(b.Series.Select((s, i) => (s.Name.Get(lang), s.Slot ?? i, (SeriesStyle?)null)));
                    return Blocks.Card(block, Stack(barLegend, new BarChart(b, lang)));
                case SvgBlock s: return Blocks.Card(block, new SvgView(s));
                case ImageBlock img: return Blocks.Card(block, Blocks.Raster(img.Png), Blocks.Legend(img.Legend, img.Scale));
                case GeoJsonBlock g: return Blocks.Card(block, new MapView(g), Blocks.Legend(g.Legend, null));
                case MarkdownBlock md: return Blocks.Card(block, Blocks.Markdown(md.Markdown.Get(lang)));
                case FileBlock f: return Blocks.File(f);
                case Model3DBlock m:
                    var viewer = (ModelViewer)Keep(m, () => new ModelViewer(m));
                    viewer.Relocalize();
                    return Blocks.Card(block, viewer, Blocks.Legend(m.Legend, m.Scale));
                case AnimationBlock a:
                    var player = (AnimationPlayer)Keep(a, () => new AnimationPlayer(a));
                    player.Relocalize();
                    return Blocks.Card(block, player, Blocks.Legend(a.Legend, a.Scale));
                default:
                    throw new NotSupportedException($"No view for {block.GetType().Name}.");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _errors.Add($"{block.GetType().Name} '{block.Title?.En}': {e.GetType().Name}: {e.Message}");
            var text = new TextBlock { Text = $"{GalleryState.Current.T(Ui.BlockFailed)} {e.Message}" };
            return new Border { Classes = { "failure" }, Child = text };
        }
    }

    private Control Keep(ResultBlock block, Func<Control> create) => _kept.TryGetValue(block, out var c) ? c : _kept[block] = create();

    private static Control Stack(Control? head, Control body)
    {
        if (head is null) return body;
        var s = new StackPanel();
        s.Children.Add(head);
        s.Children.Add(body);
        return s;
    }
}
