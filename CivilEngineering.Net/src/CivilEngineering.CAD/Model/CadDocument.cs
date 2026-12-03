using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.CAD.Model;

/// <summary>Drawing units as coded by the DXF header variable <c>$INSUNITS</c>.</summary>
public enum DrawingUnits
{
    Unitless = 0,
    Inches = 1,
    Feet = 2,
    Miles = 3,
    Millimeters = 4,
    Centimeters = 5,
    Meters = 6,
    Kilometers = 7,
    Microinches = 8,
    Mils = 9,
    Yards = 10,
    Angstroms = 11,
    Nanometers = 12,
    Microns = 13,
    Decimeters = 14,
}

/// <summary>Conversion of <see cref="DrawingUnits"/> to metres.</summary>
public static class DrawingUnitsExtensions
{
    /// <summary>Length of one drawing unit in metres (1 for <see cref="DrawingUnits.Unitless"/>).</summary>
    public static double ToMetres(this DrawingUnits units) => units switch
    {
        DrawingUnits.Inches => 0.0254,
        DrawingUnits.Feet => 0.3048,
        DrawingUnits.Miles => 1609.344,
        DrawingUnits.Millimeters => 0.001,
        DrawingUnits.Centimeters => 0.01,
        DrawingUnits.Meters => 1,
        DrawingUnits.Kilometers => 1000,
        DrawingUnits.Microinches => 0.0254e-6,
        DrawingUnits.Mils => 0.0254e-3,
        DrawingUnits.Yards => 0.9144,
        DrawingUnits.Angstroms => 1e-10,
        DrawingUnits.Nanometers => 1e-9,
        DrawingUnits.Microns => 1e-6,
        DrawingUnits.Decimeters => 0.1,
        _ => 1,
    };
}

/// <summary>AutoCAD Color Index (ACI) helpers.</summary>
public static class AciColor
{
    /// <summary>Colour inherited from the block reference (ACI 0).</summary>
    public const int ByBlock = 0;

    /// <summary>Colour inherited from the layer (ACI 256).</summary>
    public const int ByLayer = 256;

    public const int Red = 1, Yellow = 2, Green = 3, Cyan = 4, Blue = 5, Magenta = 6, White = 7, DarkGray = 8, LightGray = 9;

    private static readonly Rgba[] Table = BuildTable();

    /// <summary>
    /// RGB of an ACI index 1–255. Index 7 is white (drawn black on light backgrounds by
    /// <see cref="Drawing.CadSvgExporter"/>). Indices 10–249 follow the standard hue/shade pattern.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Index outside 1–255.</exception>
    public static Rgba ToRgba(int aci)
    {
        if (aci is < 1 or > 255) throw new ArgumentOutOfRangeException(nameof(aci), aci, "ACI colour must be 1–255.");
        return Table[aci];
    }

    /// <summary>Nearest ACI index (1–255) to an RGB colour, by squared RGB distance.</summary>
    public static int FromRgba(Rgba color)
    {
        int best = 7;
        int bestD = int.MaxValue;
        for (int i = 1; i < 256; i++)
        {
            var c = Table[i];
            int dr = c.R - color.R, dg = c.G - color.G, db = c.B - color.B;
            int d = dr * dr + dg * dg + db * db;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    private static Rgba[] BuildTable()
    {
        var t = new Rgba[256];
        t[0] = Rgba.Black;
        t[1] = new Rgba(255, 0, 0);
        t[2] = new Rgba(255, 255, 0);
        t[3] = new Rgba(0, 255, 0);
        t[4] = new Rgba(0, 255, 255);
        t[5] = new Rgba(0, 0, 255);
        t[6] = new Rgba(255, 0, 255);
        t[7] = new Rgba(255, 255, 255);
        t[8] = new Rgba(128, 128, 128);
        t[9] = new Rgba(192, 192, 192);
        double[] values = [1.0, 0.8, 0.6, 0.5, 0.3];
        for (int i = 10; i < 250; i++)
        {
            double hue = (i / 10 - 1) * 15.0;
            int sub = i % 10;
            double v = values[sub / 2];
            double s = sub % 2 == 0 ? 1.0 : 0.5;
            t[i] = FromHsv(hue, s, v);
        }
        byte[] greys = [51, 80, 105, 130, 190, 255];
        for (int i = 0; i < 6; i++) t[250 + i] = new Rgba(greys[i], greys[i], greys[i]);
        return t;
    }

    private static Rgba FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Rgba.FromFloats(r + m, g + m, b + m);
    }
}

/// <summary>Drawing layer (DXF LAYER table entry).</summary>
/// <param name="Name">Layer name.</param>
/// <param name="Color">ACI colour 1–255.</param>
/// <param name="LineType">Line type name, e.g. "CONTINUOUS", "CENTER", "DASHED".</param>
public sealed record CadLayer(string Name, int Color = AciColor.White, string LineType = "CONTINUOUS")
{
    /// <summary>Off layers are stored with a negative colour in DXF and not drawn.</summary>
    public bool IsOn { get; init; } = true;

    /// <summary>Frozen layers (flag 1) are not drawn.</summary>
    public bool IsFrozen { get; init; }

    /// <summary>True when the layer is visible (on and thawed).</summary>
    public bool IsVisible => IsOn && !IsFrozen;
}

/// <summary>Block definition (DXF BLOCK … ENDBLK).</summary>
public sealed class CadBlock
{
    /// <summary>Creates a block.</summary>
    /// <param name="name">Block name.</param>
    /// <param name="basePoint">Base point in block coordinates (drawing units), mapped onto the insertion point.</param>
    public CadBlock(string name, Vec3 basePoint = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Block name must not be empty.", nameof(name));
        Name = name;
        BasePoint = basePoint;
    }

    public string Name { get; }
    public Vec3 BasePoint { get; set; }
    public List<CadEntity> Entities { get; } = [];

    /// <summary>Adds an entity and returns the block (fluent).</summary>
    public CadBlock Add(CadEntity entity)
    {
        Entities.Add(entity ?? throw new ArgumentNullException(nameof(entity)));
        return this;
    }
}

/// <summary>
/// In-memory CAD drawing: units, layers, block definitions and model-space entities. Read and write
/// with <see cref="Dxf.DxfReader"/> / <see cref="Dxf.DxfWriter"/>; draw with <see cref="Drawing.CadSvgExporter"/>.
/// </summary>
public sealed class CadDocument
{
    private readonly Dictionary<string, CadLayer> _layers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _layerOrder = [];

    public CadDocument(DrawingUnits units = DrawingUnits.Meters)
    {
        Units = units;
        AddLayer(new CadLayer("0"));
    }

    /// <summary>Drawing units ($INSUNITS).</summary>
    public DrawingUnits Units { get; set; }

    /// <summary>Global line-type scale ($LTSCALE): dash lengths of non-continuous line types are multiplied by it.</summary>
    public double LineTypeScale { get; set; } = 1;

    /// <summary>Layers in definition order. Layer "0" always exists.</summary>
    public IReadOnlyList<CadLayer> Layers => [.. _layerOrder.Select(n => _layers[n])];

    /// <summary>Block definitions by name (case-insensitive).</summary>
    public Dictionary<string, CadBlock> Blocks { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Model-space entities in drawing order.</summary>
    public List<CadEntity> Entities { get; } = [];

    /// <summary>Adds or replaces a layer.</summary>
    public CadLayer AddLayer(CadLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (string.IsNullOrWhiteSpace(layer.Name)) throw new ArgumentException("Layer name must not be empty.", nameof(layer));
        if (!_layers.ContainsKey(layer.Name)) _layerOrder.Add(layer.Name);
        else
        {
            int i = _layerOrder.FindIndex(n => string.Equals(n, layer.Name, StringComparison.OrdinalIgnoreCase));
            _layerOrder[i] = layer.Name;
        }
        _layers[layer.Name] = layer;
        return layer;
    }

    /// <summary>Adds a layer by name and colour (replacing an existing definition).</summary>
    public CadLayer AddLayer(string name, int color = AciColor.White, string lineType = "CONTINUOUS") =>
        AddLayer(new CadLayer(name, color, lineType));

    /// <summary>Returns the named layer, or null.</summary>
    public CadLayer? GetLayer(string name) => _layers.GetValueOrDefault(name);

    /// <summary>Returns the named layer, creating it with colour 7 when missing.</summary>
    public CadLayer GetOrAddLayer(string name) => _layers.TryGetValue(name, out var l) ? l : AddLayer(new CadLayer(name));

    /// <summary>Adds an entity to model space (creating its layer if needed) and returns the document.</summary>
    public CadDocument Add(CadEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        GetOrAddLayer(entity.Layer);
        Entities.Add(entity);
        return this;
    }

    /// <summary>Adds several entities.</summary>
    public CadDocument AddRange(IEnumerable<CadEntity> entities)
    {
        foreach (var e in entities) Add(e);
        return this;
    }

    /// <summary>Adds a block definition (replacing one with the same name).</summary>
    public CadBlock AddBlock(CadBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        Blocks[block.Name] = block;
        foreach (var e in block.Entities) GetOrAddLayer(e.Layer);
        return block;
    }

    /// <summary>
    /// Model-space entities with every INSERT replaced by its block's entities transformed to world
    /// coordinates (recursively). Entities on layer "0" or with BYBLOCK colour inside a block take the
    /// insert's layer/colour, following AutoCAD semantics.
    /// </summary>
    /// <exception cref="InvalidDataException">An INSERT references a missing block or blocks nest recursively.</exception>
    public IEnumerable<CadEntity> Explode() => CadGeometry.Explode(this, Entities);

    /// <summary>Visible exploded entities (layer on and thawed).</summary>
    public IEnumerable<CadEntity> VisibleEntities()
    {
        foreach (var e in Explode())
            if (GetLayer(e.Layer) is not { IsVisible: false }) yield return e;
    }

    /// <summary>World bounds of all exploded entities (drawing units).</summary>
    public BoundingBox3 Bounds()
    {
        var box = BoundingBox3.Empty;
        foreach (var e in Explode()) box = box.Union(e.Bounds());
        return box;
    }

    /// <summary>Resolves an entity's effective colour (BYLAYER → layer colour) as ACI 1–255.</summary>
    public int EffectiveColor(CadEntity entity)
    {
        int c = entity.Color;
        if (c is AciColor.ByLayer or AciColor.ByBlock or < 0 or > 256) c = GetLayer(entity.Layer)?.Color ?? AciColor.White;
        return Math.Clamp(Math.Abs(c), 1, 255);
    }

    /// <summary>Reads a DXF file.</summary>
    public static CadDocument Load(string path) => Dxf.DxfReader.Load(path);

    /// <summary>Parses DXF text.</summary>
    public static CadDocument Parse(string dxf) => Dxf.DxfReader.Parse(dxf);

    /// <summary>Writes an R12 (AC1009) DXF file.</summary>
    public void Save(string path) => Dxf.DxfWriter.Save(this, path);

    /// <summary>R12 (AC1009) DXF text.</summary>
    public string ToDxf() => Dxf.DxfWriter.Write(this);

    /// <summary>SVG drawing of the document (see <see cref="Drawing.CadSvgExporter"/>).</summary>
    public string ToSvg(double width = 1000, double height = 700) => Drawing.CadSvgExporter.ToSvg(this, new Drawing.CadSvgOptions { Width = width, Height = height });
}
