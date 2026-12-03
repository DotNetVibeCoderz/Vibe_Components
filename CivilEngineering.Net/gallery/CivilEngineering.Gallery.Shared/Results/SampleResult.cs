using System.Text;
using CivilEngineering.GIS.Features;
using CivilEngineering.Visualization.Gltf;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared;

/// <summary>Output of a sample: an ordered list of blocks, built fluently.</summary>
public sealed class SampleResult
{
    private readonly List<ResultBlock> _blocks = [];

    /// <summary>Blocks in display order.</summary>
    public IReadOnlyList<ResultBlock> Blocks => _blocks;

    /// <summary>Adds any block.</summary>
    public SampleResult Add(ResultBlock block) { _blocks.Add(block); return this; }

    /// <summary>Adds a row of metric cards.</summary>
    public SampleResult Metrics(params Metric[] metrics) => Add(new MetricsBlock(metrics));

    /// <summary>Adds a table.</summary>
    public SampleResult Table(LocalizedText title, LocalizedText[] headers, IEnumerable<LocalizedText[]> rows, LocalizedText? caption = null, bool half = false) =>
        Add(new TableBlock(headers, rows.ToArray()) { Title = title, Caption = caption, Half = half });

    /// <summary>Adds a chart with numeric axes.</summary>
    public SampleResult Chart(LocalizedText title, LocalizedText xLabel, LocalizedText yLabel, ChartSeries[] series, ReferenceMark[]? marks = null,
        LocalizedText? caption = null, bool half = false, bool logX = false, bool logY = false, bool invertY = false, bool equalAspect = false) =>
        Add(new LineChartBlock(xLabel, yLabel, series)
        {
            Title = title, Caption = caption, Half = half, Marks = marks ?? [], LogX = logX, LogY = logY, InvertY = invertY, EqualAspect = equalAspect,
        });

    /// <summary>Adds a bar chart.</summary>
    public SampleResult Bars(LocalizedText title, LocalizedText valueLabel, IEnumerable<LocalizedText> categories, BarValues[] series,
        ReferenceMark[]? marks = null, LocalizedText? caption = null, bool half = false, bool stacked = false, bool horizontal = false) =>
        Add(new BarChartBlock(categories.ToArray(), valueLabel, series)
        {
            Title = title, Caption = caption, Half = half, Stacked = stacked, Horizontal = horizontal, Marks = marks ?? [],
        });

    /// <summary>Adds a drawing.</summary>
    public SampleResult Svg(LocalizedText title, string svg, LocalizedText? caption = null, bool half = false) =>
        Add(new SvgBlock(svg, !svg.Contains("<image", StringComparison.Ordinal)) { Title = title, Caption = caption, Half = half });

    /// <summary>Adds a raster image.</summary>
    public SampleResult Image(LocalizedText title, RasterImage image, ColorScale? scale = null, LegendItem[]? legend = null, LocalizedText? caption = null, bool half = false) =>
        Add(new ImageBlock(image.ToPng(), image.Width, image.Height) { Title = title, Caption = caption, Half = half, Scale = scale, Legend = legend ?? [] });

    /// <summary>Adds a 3D scene, exported to GLB.</summary>
    public SampleResult Model(LocalizedText title, Scene scene, CameraHint? camera = null, LegendItem[]? legend = null, ColorScale? scale = null, LocalizedText? caption = null) =>
        Model(title, GltfWriter.WriteGlb(scene), camera, legend, scale, caption);

    /// <summary>Adds a 3D model that is already GLB.</summary>
    public SampleResult Model(LocalizedText title, byte[] glb, CameraHint? camera = null, LegendItem[]? legend = null, ColorScale? scale = null, LocalizedText? caption = null) =>
        Add(new Model3DBlock(glb, camera ?? new CameraHint()) { Title = title, Caption = caption, Legend = legend ?? [], Scale = scale });

    /// <summary>Adds map features. Give features a "color" property to colour them and a "name" property to label them.</summary>
    public SampleResult Map(LocalizedText title, FeatureCollection features, bool geographic, LegendItem[]? legend = null,
        RasterImage? background = null, double[]? backgroundBounds = null, LocalizedText? caption = null) =>
        Add(new GeoJsonBlock(GeoJson.Write(features), geographic)
        {
            Title = title, Caption = caption, LabelProperty = "name", ColorProperty = "color", Legend = legend ?? [],
            BackgroundPng = background?.ToPng(), BackgroundBounds = backgroundBounds,
        });

    /// <summary>Adds Markdown text.</summary>
    public SampleResult Note(LocalizedText markdown, LocalizedText? title = null) => Add(new MarkdownBlock(markdown) { Title = title });

    /// <summary>Adds a text file for download.</summary>
    public SampleResult File(string fileName, string contentType, string text, LocalizedText description) =>
        Add(new FileBlock(fileName, contentType, Encoding.UTF8.GetBytes(text), description));

    /// <summary>Adds a binary file for download.</summary>
    public SampleResult File(string fileName, string contentType, byte[] content, LocalizedText description) =>
        Add(new FileBlock(fileName, contentType, content, description));
}
