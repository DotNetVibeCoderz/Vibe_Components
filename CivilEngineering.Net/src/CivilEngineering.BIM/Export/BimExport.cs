using System.Text;
using System.Text.Json;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Step;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Gltf;
using CivilEngineering.Visualization.Scenes;
using CivilEngineering.Visualization.ThreeJs;

namespace CivilEngineering.BIM.Export;

/// <summary>How element colours are chosen.</summary>
public enum BimColorMode
{
    /// <summary>One colour per IFC type (<see cref="BimSceneBuilder.MaterialForType"/>).</summary>
    ByType,

    /// <summary>IFC surface style (IfcStyledItem / material style) when present, else the type colour.</summary>
    ByIfcStyle,
}

/// <summary>Options for converting an IFC model to a scene.</summary>
public sealed record BimExportOptions
{
    public BimColorMode ColorMode { get; init; } = BimColorMode.ByType;

    /// <summary>Nest element nodes under Project → Site → Building → Storey nodes (otherwise a flat list under the project).</summary>
    public bool GroupBySpatialStructure { get; init; } = true;

    /// <summary>Write property sets and quantities into node metadata ("Pset.Name" keys) in addition to GlobalId, type, name and storey.</summary>
    public bool IncludeProperties { get; init; } = true;

    /// <summary>Geometry extraction options.</summary>
    public GeometryOptions? Geometry { get; init; }

    public static BimExportOptions Default { get; } = new();
}

/// <summary>Builds a renderer-agnostic <see cref="Scene"/> (Z-up, metres) from an IFC model.</summary>
public static class BimSceneBuilder
{
    /// <summary>Scene of every element: one node per element with its world-space mesh and metadata (GlobalId, IfcType, Name, Storey, properties).</summary>
    public static Scene ToScene(IfcModel model, BimExportOptions? options = null, ModelGeometry? geometry = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var o = options ?? BimExportOptions.Default;
        geometry ??= IfcGeometryExtractor.ExtractModel(model, o.Geometry);
        var scene = new Scene(model.ProjectName ?? "IFC model", UpAxis.Z);
        scene.Metadata["schema"] = model.Schema.ToString();
        scene.Metadata["project"] = model.ProjectName;
        scene.Metadata["elements"] = geometry.Elements.Count;
        scene.Metadata["triangles"] = geometry.TriangleCount;
        scene.Metadata["credit"] = Core.FrameworkInfo.CreditEnglish;

        var materials = new Dictionary<string, Material>(StringComparer.Ordinal);
        var nodesBySpatial = new Dictionary<int, SceneNode>();
        var root = scene.Add(new SceneNode(model.ProjectName ?? "Project"));
        root.Metadata["IfcType"] = "IfcProject";
        if (model.Project is { } project) root.Metadata["GlobalId"] = project[0].AsString();

        if (o.GroupBySpatialStructure && model.SpatialTree is { } tree)
            foreach (var child in tree.Children) AddSpatial(child, root);

        foreach (var g in geometry.Elements)
        {
            var e = g.Element;
            var node = new SceneNode(e.Name ?? e.GlobalId, g.Mesh, PickMaterial(e, g));
            foreach (var (k, v) in e.ToMetadata(o.IncludeProperties)) node.Metadata[k] = v;
            if (g.IsApproximate) node.Metadata["GeometryApproximate"] = true;
            var parent = root;
            if (o.GroupBySpatialStructure && e.Container is { } c && nodesBySpatial.TryGetValue(c.Id, out var sn)) parent = sn;
            else if (o.GroupBySpatialStructure && e.Storey is { } s && nodesBySpatial.TryGetValue(s.Id, out var sn2)) parent = sn2;
            parent.Add(node);
        }
        return scene;

        void AddSpatial(SpatialNode s, SceneNode parent)
        {
            var node = parent.AddChild(s.Name ?? s.IfcType);
            node.Metadata["GlobalId"] = s.GlobalId;
            node.Metadata["IfcType"] = s.IfcType;
            if (s.Elevation is double el) node.Metadata["Elevation"] = el;
            nodesBySpatial[s.Id] = node;
            foreach (var c in s.Children) AddSpatial(c, node);
        }

        Material PickMaterial(BimElement e, ElementGeometry g)
        {
            if (o.ColorMode == BimColorMode.ByIfcStyle && g.Color is { } c)
            {
                string key = "style:" + c.ToHex(true);
                if (!materials.TryGetValue(key, out var m))
                    materials[key] = m = new Material(e.Material ?? c.ToHex(), c with { A = 255 }, 0, 0.75, c.Opacity, c.A < 255);
                return m;
            }
            return MaterialForType(e.TypeKey);
        }
    }

    private static readonly Dictionary<string, Material> TypeMaterials = new(StringComparer.Ordinal);
    private static readonly Lock TypeLock = new();

    /// <summary>Display material per IFC type (subtypes inherit; e.g. IfcWallStandardCase uses the IfcWall colour).</summary>
    public static Material MaterialForType(string ifcType)
    {
        string key = IfcTypes.Key(ifcType);
        lock (TypeLock)
        {
            if (TypeMaterials.TryGetValue(key, out var m)) return m;
            m = Resolve(key);
            TypeMaterials[key] = m;
            return m;
        }

        static Material Resolve(string key)
        {
            (string Type, string Hex, double Opacity, double Metal, double Rough)[] table =
            [
                ("IFCWINDOW", "#8ec5e8", 0.35, 0.0, 0.05),
                ("IFCDOOR", "#a8794a", 1, 0, 0.7),
                ("IFCWALL", "#d8cfc2", 1, 0, 0.9),
                ("IFCCURTAINWALL", "#8ec5e8", 0.4, 0.1, 0.1),
                ("IFCSLAB", "#b0aca4", 1, 0, 0.9),
                ("IFCROOF", "#8d6e63", 1, 0, 0.85),
                ("IFCCOLUMN", "#9a9a9a", 1, 0, 0.8),
                ("IFCBEAM", "#7f8c99", 1, 0.1, 0.7),
                ("IFCMEMBER", "#607d8b", 1, 0.5, 0.5),
                ("IFCPLATE", "#90a4ae", 1, 0.5, 0.5),
                ("IFCSTAIR", "#bcaaa4", 1, 0, 0.8),
                ("IFCSTAIRFLIGHT", "#bcaaa4", 1, 0, 0.8),
                ("IFCRAMP", "#bcaaa4", 1, 0, 0.8),
                ("IFCRAILING", "#616161", 1, 0.6, 0.4),
                ("IFCCOVERING", "#e0d7c6", 1, 0, 0.9),
                ("IFCFOOTING", "#8a817c", 1, 0, 0.95),
                ("IFCDEEPFOUNDATION", "#8a817c", 1, 0, 0.95),
                ("IFCBUILDINGELEMENTPROXY", "#b39ddb", 1, 0, 0.8),
                ("IFCDUCTSEGMENT", "#3d8bd4", 1, 0.4, 0.4),
                ("IFCDUCTFITTING", "#3d8bd4", 1, 0.4, 0.4),
                ("IFCPIPESEGMENT", "#2fa36b", 1, 0.5, 0.35),
                ("IFCPIPEFITTING", "#2fa36b", 1, 0.5, 0.35),
                ("IFCCABLECARRIERSEGMENT", "#f2a600", 1, 0.4, 0.5),
                ("IFCDISTRIBUTIONFLOWELEMENT", "#f47230", 1, 0.3, 0.5),
                ("IFCDISTRIBUTIONELEMENT", "#f47230", 1, 0.3, 0.5),
                ("IFCFURNISHINGELEMENT", "#a1887f", 1, 0, 0.8),
                ("IFCSPACE", "#9fd3c7", 0.25, 0, 1),
                ("IFCOPENINGELEMENT", "#ff8a65", 0.3, 0, 1),
                ("IFCGEOGRAPHICELEMENT", "#8aa06b", 1, 0, 1),
                ("IFCCIVILELEMENT", "#a1887f", 1, 0, 0.9),
                ("IFCPAVEMENT", "#5f5f5f", 1, 0, 0.95),
                ("IFCCOURSE", "#6d6d6d", 1, 0, 0.95),
                ("IFCKERB", "#b0aca4", 1, 0, 0.9),
                ("IFCBEARING", "#455a64", 1, 0.6, 0.4),
                ("IFCREINFORCINGELEMENT", "#b71c1c", 1, 0.7, 0.4),
                ("IFCBUILTELEMENT", "#c8c8c8", 1, 0, 0.85),
            ];
            foreach (var (t, hex, op, metal, rough) in table)
                if (IfcTypes.IsSubtypeOf(key, t))
                    return new Material(IfcTypes.CanonicalName(t), Rgba.FromHex(hex), metal, rough, op, op < 1);
            return new Material("IfcElement", Rgba.FromHex("#c8c8c8"), 0, 0.85);
        }
    }
}

/// <summary>One-call exports of IFC models to glTF 2.0, GLB and Three.js JSON (Y-up, per-element metadata in extras/userData).</summary>
public static class BimExport
{
    /// <summary>Binary glTF of the model.</summary>
    public static byte[] ToGlb(IfcModel model, BimExportOptions? options = null, SceneExportOptions? sceneOptions = null) =>
        GltfWriter.WriteGlb(BimSceneBuilder.ToScene(model, options), sceneOptions);

    /// <summary>Self-contained .gltf JSON of the model.</summary>
    public static string ToGltf(IfcModel model, BimExportOptions? options = null, SceneExportOptions? sceneOptions = null) =>
        GltfWriter.WriteGltf(BimSceneBuilder.ToScene(model, options), sceneOptions);

    /// <summary>Three.js ObjectLoader JSON of the model.</summary>
    public static string ToThreeJson(IfcModel model, BimExportOptions? options = null, SceneExportOptions? sceneOptions = null) =>
        ThreeJsExporter.Export(BimSceneBuilder.ToScene(model, options), sceneOptions);

    /// <summary>Saves .glb, .gltf or .json (Three.js) by extension.</summary>
    /// <exception cref="ArgumentException">Unknown extension.</exception>
    public static void Save(IfcModel model, string path, BimExportOptions? options = null, SceneExportOptions? sceneOptions = null)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        var scene = BimSceneBuilder.ToScene(model, options);
        switch (ext)
        {
            case ".glb":
            case ".gltf": GltfWriter.Save(scene, path, sceneOptions); break;
            case ".json": ThreeJsExporter.Save(scene, path, sceneOptions); break;
            default: throw new ArgumentException($"Unsupported export extension '{ext}' (use .glb, .gltf or .json).", nameof(path));
        }
    }
}

/// <summary>Georeference of a tileset: WGS 84 latitude/longitude (degrees) and ellipsoidal height (m) of the model origin.</summary>
public sealed record GeoLocation(double LatitudeDegrees, double LongitudeDegrees, double Height = 0)
{
    /// <summary>Reads IfcSite.RefLatitude/RefLongitude (compound angles) and RefElevation; null when absent.</summary>
    public static GeoLocation? FromIfcSite(IfcModel model)
    {
        var site = model.OfType("IFCSITE").FirstOrDefault();
        if (site is null || !site[9].IsList || !site[10].IsList) return null;
        double lat = Compound(site[9]), lon = Compound(site[10]);
        double h = site[11].AsDouble(0) * model.LengthUnitScale;
        return new GeoLocation(lat, lon, h);

        static double Compound(StepValue v)
        {
            var p = v.AsList();
            double sign = p.Count > 0 && p[0].AsDouble() < 0 ? -1 : 1;
            double d = 0;
            double[] div = [1, 60, 3600, 3600e6];
            for (int i = 0; i < Math.Min(4, p.Count); i++) d += Math.Abs(p[i].AsDouble()) / div[i];
            return sign * d;
        }
    }

    /// <summary>Column-major 4×4 east-north-up → Earth-centred Earth-fixed (WGS 84) transform, as 3D Tiles <c>transform</c> expects.</summary>
    public double[] EnuToEcef()
    {
        const double a = 6378137.0, f = 1 / 298.257223563;
        double e2 = f * (2 - f);
        double phi = LatitudeDegrees * Math.PI / 180, lam = LongitudeDegrees * Math.PI / 180;
        double sp = Math.Sin(phi), cp = Math.Cos(phi), sl = Math.Sin(lam), cl = Math.Cos(lam);
        double n = a / Math.Sqrt(1 - e2 * sp * sp);
        var p = new Vec3((n + Height) * cp * cl, (n + Height) * cp * sl, (n * (1 - e2) + Height) * sp);
        var east = new Vec3(-sl, cl, 0);
        var north = new Vec3(-sp * cl, -sp * sl, cp);
        var up = new Vec3(cp * cl, cp * sl, sp);
        return [east.X, east.Y, east.Z, 0, north.X, north.Y, north.Z, 0, up.X, up.Y, up.Z, 0, p.X, p.Y, p.Z, 1];
    }
}

/// <summary>Options for <see cref="Tiles3D"/>.</summary>
public sealed record Tiles3DOptions
{
    /// <summary>One child tile per storey (otherwise a single content tile).</summary>
    public bool TilePerStorey { get; init; } = true;

    /// <summary>Georeference; read from IfcSite when null; no transform when unavailable.</summary>
    public GeoLocation? Location { get; init; }

    public BimExportOptions? Export { get; init; }
}

/// <summary>Result of writing a tileset.</summary>
/// <param name="TilesetPath">Path of tileset.json.</param>
/// <param name="ContentPaths">Written GLB files.</param>
/// <param name="Bounds">Model bounds (m, Z up, model coordinates).</param>
/// <param name="Location">Georeference used, if any.</param>
public sealed record TilesetResult(string TilesetPath, IReadOnlyList<string> ContentPaths, BoundingBox3 Bounds, GeoLocation? Location);

/// <summary>
/// OGC 3D Tiles 1.1 writer: tileset.json with box bounding volumes, ADD refinement, an optional
/// ENU→ECEF root transform, and GLB tile content (glTF Y-up, rotated to Z-up by the runtime as the
/// specification requires). Loadable in CesiumJS via <c>Cesium3DTileset.fromUrl</c>.
/// </summary>
public static class Tiles3D
{
    /// <summary>Writes tileset.json and GLB content into <paramref name="directory"/>.</summary>
    public static TilesetResult Write(IfcModel model, string directory, Tiles3DOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var o = options ?? new Tiles3DOptions();
        Directory.CreateDirectory(directory);
        var exportOptions = o.Export ?? BimExportOptions.Default;
        var geometry = IfcGeometryExtractor.ExtractModel(model, exportOptions.Geometry);
        var location = o.Location ?? GeoLocation.FromIfcSite(model);
        var sceneOptions = new SceneExportOptions { Recenter = RecenterMode.None, ConvertToYUp = true };

        var groups = o.TilePerStorey
            ? geometry.Elements.GroupBy(g => g.Element.StoreyName ?? "Unassigned").OrderBy(g => g.Min(x => x.Bounds.Min.Z)).ToList()
            : geometry.Elements.GroupBy(_ => "model").ToList();
        var children = new List<(string Uri, BoundingBox3 Box)>();
        var paths = new List<string>();
        int index = 0;
        foreach (var grp in groups)
        {
            var sub = new ModelGeometry(grp.ToList(), []);
            var scene = BimSceneBuilder.ToScene(model, exportOptions with { GroupBySpatialStructure = false }, sub);
            string file = $"tile_{index++:000}_{Sanitize(grp.Key)}.glb";
            string path = Path.Combine(directory, file);
            File.WriteAllBytes(path, GltfWriter.WriteGlb(scene, sceneOptions));
            paths.Add(path);
            children.Add((file, sub.Bounds));
        }
        var bounds = geometry.Bounds;
        string tilesetPath = Path.Combine(directory, "tileset.json");
        File.WriteAllText(tilesetPath, TilesetJson(bounds, children, location, model.ProjectName), Encoding.UTF8);
        return new TilesetResult(tilesetPath, paths, bounds, location);
    }

    /// <summary>tileset.json text for content tiles with the given bounds (m, Z-up model coordinates).</summary>
    public static string TilesetJson(BoundingBox3 bounds, IReadOnlyList<(string Uri, BoundingBox3 Box)> contents, GeoLocation? location = null, string? name = null)
    {
        if (bounds.IsEmpty) bounds = new BoundingBox3(Vec3.Zero, Vec3.One);
        double diag = bounds.Size.Length;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteStartObject("asset");
            w.WriteString("version", "1.1");
            w.WriteString("generator", Core.FrameworkInfo.Generator);
            if (name is not null) w.WriteString("tilesetVersion", name);
            w.WriteEndObject();
            w.WriteNumber("geometricError", Math.Round(diag, 3));
            w.WriteStartObject("root");
            if (location is not null)
            {
                w.WriteStartArray("transform");
                foreach (double v in location.EnuToEcef()) w.WriteNumberValue(v);
                w.WriteEndArray();
            }
            Box(w, bounds);
            w.WriteNumber("geometricError", Math.Round(diag / 2, 3));
            w.WriteString("refine", "ADD");
            w.WriteStartArray("children");
            foreach (var (uri, box) in contents)
            {
                w.WriteStartObject();
                Box(w, box.IsEmpty ? bounds : box);
                w.WriteNumber("geometricError", 0);
                w.WriteStartObject("content");
                w.WriteString("uri", uri);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());

        static void Box(Utf8JsonWriter w, BoundingBox3 b)
        {
            var c = b.Center;
            var h = b.Size * 0.5;
            w.WriteStartObject("boundingVolume");
            w.WriteStartArray("box"); // centre, then x, y, z half-axis vectors (3D Tiles 1.1 §bounding-volume)
            foreach (double v in new[] { c.X, c.Y, c.Z, Math.Max(h.X, 1e-3), 0, 0, 0, Math.Max(h.Y, 1e-3), 0, 0, 0, Math.Max(h.Z, 1e-3) })
                w.WriteNumberValue(Math.Round(v, 6));
            w.WriteEndArray();
            w.WriteEndObject();
        }
    }

    private static string Sanitize(string s)
    {
        var sb = new StringBuilder();
        foreach (char ch in s) sb.Append(char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '_');
        return sb.Length == 0 ? "tile" : sb.ToString();
    }
}
