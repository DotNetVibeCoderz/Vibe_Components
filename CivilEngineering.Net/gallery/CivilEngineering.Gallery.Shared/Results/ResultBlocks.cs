namespace CivilEngineering.Gallery.Shared;

/// <summary>
/// One piece of a sample's output. The set of kinds is closed: <see cref="MetricsBlock"/>, <see cref="TableBlock"/>,
/// <see cref="LineChartBlock"/>, <see cref="BarChartBlock"/>, <see cref="SvgBlock"/>, <see cref="ImageBlock"/>,
/// <see cref="Model3DBlock"/>, <see cref="GeoJsonBlock"/>, <see cref="MarkdownBlock"/>, <see cref="AnimationBlock"/>
/// and <see cref="FileBlock"/>.
/// </summary>
public abstract record ResultBlock
{
    private protected ResultBlock() { }

    /// <summary>Heading above the block, or null.</summary>
    public LocalizedText? Title { get; init; }

    /// <summary>Explanatory line under the block, or null.</summary>
    public LocalizedText? Caption { get; init; }

    /// <summary>True when the block may share a row with the next one on a wide screen.</summary>
    public bool Half { get; init; }
}

/// <summary>State of a value against a limit. Show it with an icon or word, not with colour alone.</summary>
public enum Status
{
    None,
    Good,
    Warning,
    Critical,
}

/// <summary>A headline number.</summary>
/// <param name="Label">What the value is.</param>
/// <param name="Value">Formatted value.</param>
/// <param name="Unit">Unit; null or empty when the value has none.</param>
/// <param name="Status">Check result, if the value was checked.</param>
/// <param name="Detail">Short context such as the limit or the clause.</param>
public sealed record Metric(LocalizedText Label, LocalizedText Value, LocalizedText? Unit = null, Status Status = Status.None, LocalizedText? Detail = null)
{
    /// <summary>Formats <paramref name="value"/> with thousands separators and <paramref name="decimals"/> decimals.</summary>
    public Metric(LocalizedText label, double value, int decimals, LocalizedText? unit = null, Status status = Status.None, LocalizedText? detail = null)
        : this(label, Format.Number(value, decimals), unit, status, detail) { }
}

/// <summary>Row of metric cards.</summary>
public sealed record MetricsBlock(IReadOnlyList<Metric> Metrics) : ResultBlock;

/// <summary>Table of formatted cells. Columns whose cells are all numeric are right-aligned (<see cref="NumericColumns"/>).</summary>
/// <param name="Headers">Column headers, units included.</param>
/// <param name="Rows">Cells, one array per row.</param>
public sealed record TableBlock(IReadOnlyList<LocalizedText> Headers, IReadOnlyList<IReadOnlyList<LocalizedText>> Rows) : ResultBlock
{
    /// <summary>True for each column that holds numbers only.</summary>
    public IReadOnlyList<bool> NumericColumns { get; } =
        [.. Headers.Select((_, c) => Rows.Count > 0 && Rows.All(r => Format.IsNumeric(r[c].En)))];
}

/// <summary>How a chart series is drawn.</summary>
public enum SeriesStyle
{
    Line,
    Dashed,
    /// <summary>Line with the area to zero filled.</summary>
    Area,
    /// <summary>Markers only.</summary>
    Points,
    /// <summary>Line with markers.</summary>
    LinePoints,
    /// <summary>Held values (staircase).</summary>
    Step,
}

/// <summary>A series of (x, y) points. NaN in <paramref name="Y"/> breaks the line.</summary>
/// <param name="Name">Legend name.</param>
/// <param name="X">X values.</param>
/// <param name="Y">Y values, same length.</param>
/// <param name="Style">Drawing style.</param>
/// <param name="Slot">Index in <see cref="SeriesPalette"/>; null = position in the chart.</param>
public sealed record ChartSeries(LocalizedText Name, double[] X, double[] Y, SeriesStyle Style = SeriesStyle.Line, int? Slot = null);

/// <summary>A labelled line across the plot at a fixed value.</summary>
public sealed record ReferenceMark(double Value, LocalizedText Label, bool Vertical = false);

/// <summary>Chart with numeric axes.</summary>
public sealed record LineChartBlock(LocalizedText XLabel, LocalizedText YLabel, IReadOnlyList<ChartSeries> Series) : ResultBlock
{
    public bool LogX { get; init; }
    public bool LogY { get; init; }

    /// <summary>Draws Y increasing downwards (hyetographs, some moment diagrams).</summary>
    public bool InvertY { get; init; }

    /// <summary>Same scale on both axes (plans, sections).</summary>
    public bool EqualAspect { get; init; }
    public IReadOnlyList<ReferenceMark> Marks { get; init; } = [];
}

/// <summary>Values of one bar series, aligned with the chart's categories.</summary>
public sealed record BarValues(LocalizedText Name, double[] Values, int? Slot = null);

/// <summary>Grouped or stacked bars per category.</summary>
public sealed record BarChartBlock(IReadOnlyList<LocalizedText> Categories, LocalizedText ValueLabel, IReadOnlyList<BarValues> Series) : ResultBlock
{
    public bool Stacked { get; init; }

    /// <summary>Horizontal bars, for long category names.</summary>
    public bool Horizontal { get; init; }
    public IReadOnlyList<ReferenceMark> Marks { get; init; } = [];
}

/// <summary>A drawing as a complete SVG document on a white sheet.</summary>
/// <param name="Svg">SVG markup.</param>
/// <param name="LineArt">True when the drawing has no photographic content, so a dark theme may invert it.</param>
public sealed record SvgBlock(string Svg, bool LineArt = true) : ResultBlock;

/// <summary>Colour scale legend: <paramref name="Colors"/> are evenly spaced from <paramref name="Min"/> to <paramref name="Max"/>.</summary>
public sealed record ColorScale(LocalizedText Label, string Unit, double Min, double Max, IReadOnlyList<string> Colors);

/// <summary>A named colour in a legend.</summary>
public sealed record LegendItem(LocalizedText Label, string Color);

/// <summary>A raster image.</summary>
/// <param name="Png">PNG file.</param>
/// <param name="Width">Pixel width.</param>
/// <param name="Height">Pixel height.</param>
public sealed record ImageBlock(byte[] Png, int Width, int Height) : ResultBlock
{
    public ColorScale? Scale { get; init; }
    public IReadOnlyList<LegendItem> Legend { get; init; } = [];
}

/// <summary>
/// Initial view of a 3D model. Angles refer to the Z-up engineering frame (X east, Y north); GLB files are Y-up with
/// glTF x = east, y = up, z = south, so the camera sits at target + distance × (sin az · cos el, sin el, −cos az · cos el).
/// </summary>
/// <param name="AzimuthDegrees">Direction from the target to the camera, clockwise from north.</param>
/// <param name="ElevationDegrees">Height of the camera above the horizon.</param>
/// <param name="Zoom">1 fits the bounding sphere; larger is closer.</param>
public sealed record CameraHint(double AzimuthDegrees = 215, double ElevationDegrees = 28, double Zoom = 1);

/// <summary>
/// A 3D model as binary glTF 2.0, in metres. Node names identify elements and node <c>extras</c> hold their properties
/// (read them in .NET with <c>CivilEngineering.Visualization.Gltf.GltfReader</c>).
/// </summary>
public sealed record Model3DBlock(byte[] Glb, CameraHint Camera) : ResultBlock
{
    public IReadOnlyList<LegendItem> Legend { get; init; } = [];
    public ColorScale? Scale { get; init; }
}

/// <summary>Map features as GeoJSON.</summary>
/// <param name="GeoJson">FeatureCollection text.</param>
/// <param name="Geographic">True for longitude/latitude, false for projected metres.</param>
public sealed record GeoJsonBlock(string GeoJson, bool Geographic) : ResultBlock
{
    /// <summary>Property holding the label of a feature.</summary>
    public string? LabelProperty { get; init; }

    /// <summary>Property holding each feature's hex colour.</summary>
    public string? ColorProperty { get; init; }

    /// <summary>Optional image under the features, covering <see cref="BackgroundBounds"/>.</summary>
    public byte[]? BackgroundPng { get; init; }

    /// <summary>MinX, MinY, MaxX, MaxY of the background in map coordinates.</summary>
    public double[]? BackgroundBounds { get; init; }
    public IReadOnlyList<LegendItem> Legend { get; init; } = [];
}

/// <summary>Text in Markdown (headings, paragraphs, lists, bold, italic, code, tables, quotes).</summary>
public sealed record MarkdownBlock(LocalizedText Markdown) : ResultBlock;

/// <summary>Kind of a <see cref="FrameShape"/>.</summary>
public enum ShapeKind
{
    /// <summary>Points: x, y, width, height.</summary>
    Rectangle,
    /// <summary>Points: x1, y1, x2, y2, …</summary>
    Polyline,
    /// <summary>Points: centre x, centre y, radius.</summary>
    Circle,
}

/// <summary>A flat-coloured shape in the animation's coordinate system (x right, y down).</summary>
/// <param name="Kind">Meaning of <paramref name="Points"/>.</param>
/// <param name="Points">Coordinates.</param>
/// <param name="Color">Hex colour: fill of rectangles and circles, stroke of polylines.</param>
/// <param name="StrokeWidth">Stroke width of a polyline.</param>
public sealed record FrameShape(ShapeKind Kind, double[] Points, string Color, double StrokeWidth = 2);

/// <summary>One animation frame: an image filling the stage, shapes over it, or both.</summary>
/// <param name="Time">Model time in seconds.</param>
/// <param name="Shapes">Shapes in drawing order.</param>
/// <param name="Png">Optional image stretched over the stage.</param>
public sealed record AnimationFrame(double Time, IReadOnlyList<FrameShape> Shapes, byte[]? Png = null);

/// <summary>Playable frames over an optional static background.</summary>
/// <param name="Width">Stage width in stage units.</param>
/// <param name="Height">Stage height in stage units.</param>
/// <param name="Frames">Frames in time order.</param>
/// <param name="FramesPerSecond">Playback rate at normal speed.</param>
public sealed record AnimationBlock(double Width, double Height, IReadOnlyList<AnimationFrame> Frames, double FramesPerSecond) : ResultBlock
{
    /// <summary>Static shapes under every frame.</summary>
    public IReadOnlyList<FrameShape> Background { get; init; } = [];

    /// <summary>Static image under every frame.</summary>
    public byte[]? BackgroundPng { get; init; }

    /// <summary>Unit for the time readout: "s", "min", "h" or "clock" (time of day, hh:mm).</summary>
    public string TimeUnit { get; init; } = "s";
    public IReadOnlyList<LegendItem> Legend { get; init; } = [];
    public ColorScale? Scale { get; init; }

    /// <summary>Time readout of a frame.</summary>
    public string TimeText(AnimationFrame frame) => TimeUnit switch
    {
        "min" => Format.Number(frame.Time / 60, 0) + " min",
        "h" => Format.Number(frame.Time / 3600, 1) + " h",
        "clock" => TimeSpan.FromSeconds(frame.Time).ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture),
        _ => Format.Number(frame.Time, 1) + " s",
    };
}

/// <summary>A file the user can download.</summary>
public sealed record FileBlock(string FileName, string ContentType, byte[] Content, LocalizedText Description) : ResultBlock;
