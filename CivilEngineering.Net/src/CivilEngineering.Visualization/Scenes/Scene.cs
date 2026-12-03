using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.Visualization.Scenes;

/// <summary>
/// Physically based (metallic–roughness) surface material, mapped one-to-one onto glTF 2.0
/// <c>pbrMetallicRoughness</c> and Three.js <c>MeshStandardMaterial</c>.
/// </summary>
/// <param name="Name">Material name.</param>
/// <param name="BaseColor">Base colour (sRGB). Its alpha is multiplied by <paramref name="Opacity"/>.</param>
/// <param name="Metallic">Metalness factor in [0, 1].</param>
/// <param name="Roughness">Roughness factor in [0, 1].</param>
/// <param name="Opacity">Opacity in [0, 1]; values below 1 are exported with alpha blending.</param>
/// <param name="DoubleSided">Render back faces too (for open surfaces such as terrain or glazing panes).</param>
public sealed record Material(
    string Name,
    Rgba BaseColor,
    double Metallic = 0.0,
    double Roughness = 0.8,
    double Opacity = 1.0,
    bool DoubleSided = false)
{
    /// <summary>Effective opacity: <see cref="Opacity"/> × base-colour alpha.</summary>
    public double EffectiveOpacity => Math.Clamp(Opacity, 0, 1) * BaseColor.Opacity;

    /// <summary>True when the material needs alpha blending.</summary>
    public bool IsTransparent => EffectiveOpacity < 0.999;

    public static Material Default { get; } = new("Default", Rgba.FromHex("#c8c8c8"));
    public static Material Concrete { get; } = new("Concrete", Rgba.FromHex("#b9b5ad"), 0.0, 0.9);
    public static Material Steel { get; } = new("Steel", Rgba.FromHex("#8a9299"), 0.85, 0.35);
    public static Material Timber { get; } = new("Timber", Rgba.FromHex("#a8794a"), 0.0, 0.7);
    public static Material Glass { get; } = new("Glass", Rgba.FromHex("#9fc7e0"), 0.0, 0.05, 0.35, true);
    public static Material Masonry { get; } = new("Masonry", Rgba.FromHex("#c97b5a"), 0.0, 0.85);
    public static Material Water { get; } = new("Water", Rgba.FromHex("#3d85c6"), 0.0, 0.1, 0.7, true);
    public static Material Ground { get; } = new("Ground", Rgba.FromHex("#8aa06b"), 0.0, 1.0, 1.0, true);

    /// <summary>Simple matte material from a colour.</summary>
    public static Material FromColor(string name, Rgba color, double opacity = 1.0) =>
        new(name, color, 0.0, 0.8, opacity, opacity < 1);
}

/// <summary>
/// Node in a scene hierarchy. Each node carries a local transform relative to its parent,
/// an optional mesh with a material, and free-form metadata (exported as glTF <c>extras</c>
/// and Three.js <c>userData</c>).
/// </summary>
public sealed class SceneNode
{
    private readonly List<SceneNode> _children = [];

    /// <summary>Creates a node.</summary>
    /// <param name="name">Node name (e.g. an IFC element name or GlobalId).</param>
    /// <param name="mesh">Optional geometry in the node's local coordinates (metres).</param>
    /// <param name="material">Material for <paramref name="mesh"/>; <see cref="Material.Default"/> when null.</param>
    public SceneNode(string name, Mesh? mesh = null, Material? material = null)
    {
        Name = name ?? string.Empty;
        Mesh = mesh;
        Material = material;
    }

    public string Name { get; set; }

    /// <summary>Local-to-parent transform (column-vector convention, translation in metres).</summary>
    public Mat4 Transform { get; set; } = Mat4.Identity;

    /// <summary>Geometry in local coordinates, or null for grouping nodes.</summary>
    public Mesh? Mesh { get; set; }

    public Material? Material { get; set; }

    /// <summary>When false the node and its subtree are hidden by viewers that honour it.</summary>
    public bool Visible { get; set; } = true;

    /// <summary>
    /// Metadata. Values may be null, string, bool, any numeric type, nested
    /// <see cref="IDictionary{TKey,TValue}"/> with string keys, or sequences of those.
    /// </summary>
    public Dictionary<string, object?> Metadata { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<SceneNode> Children => _children;

    public SceneNode? Parent { get; private set; }

    /// <summary>Adds a child and returns it (for fluent building).</summary>
    /// <exception cref="InvalidOperationException">The child already has a parent, or would form a cycle.</exception>
    public SceneNode Add(SceneNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child.Parent is not null) throw new InvalidOperationException($"Node '{child.Name}' already has a parent.");
        for (var p = this; p is not null; p = p.Parent)
            if (ReferenceEquals(p, child)) throw new InvalidOperationException("Adding this node would create a cycle.");
        child.Parent = this;
        _children.Add(child);
        return child;
    }

    /// <summary>Creates, adds and returns a child node.</summary>
    public SceneNode AddChild(string name, Mesh? mesh = null, Material? material = null) => Add(new SceneNode(name, mesh, material));

    /// <summary>Removes a direct child; returns false when it is not a child.</summary>
    public bool Remove(SceneNode child)
    {
        if (!_children.Remove(child)) return false;
        child.Parent = null;
        return true;
    }

    /// <summary>Sets a metadata entry and returns the node (fluent).</summary>
    public SceneNode WithMetadata(string key, object? value)
    {
        Metadata[key] = value;
        return this;
    }

    /// <summary>Transform from this node's local space to world space (product of ancestors' transforms).</summary>
    public Mat4 WorldTransform
    {
        get
        {
            var m = Transform;
            for (var p = Parent; p is not null; p = p.Parent) m = p.Transform * m;
            return m;
        }
    }

    /// <summary>Depth-first pre-order enumeration of this node and its descendants with their world transforms.</summary>
    public IEnumerable<(SceneNode Node, Mat4 World)> Traverse() => Traverse(Parent?.WorldTransform ?? Mat4.Identity);

    internal IEnumerable<(SceneNode Node, Mat4 World)> Traverse(Mat4 parentWorld)
    {
        var stack = new Stack<(SceneNode, Mat4)>();
        stack.Push((this, parentWorld));
        while (stack.Count > 0)
        {
            var (n, pw) = stack.Pop();
            var w = pw * n.Transform;
            yield return (n, w);
            for (int i = n._children.Count - 1; i >= 0; i--) stack.Push((n._children[i], w));
        }
    }

    public override string ToString() => $"SceneNode '{Name}' ({_children.Count} children{(Mesh is null ? "" : $", {Mesh.TriangleCount} triangles")})";
}

/// <summary>Vertical axis convention of a scene's coordinates.</summary>
public enum UpAxis
{
    /// <summary>Z is up (IFC, CAD, GIS, surveying). The default for engineering models.</summary>
    Z,

    /// <summary>Y is up (glTF, Three.js).</summary>
    Y,
}

/// <summary>
/// Renderer-agnostic scene: a list of root nodes in a common coordinate system (metres).
/// Export with <see cref="Gltf.GltfWriter"/> or <see cref="ThreeJs.ThreeJsExporter"/>.
/// </summary>
public sealed class Scene
{
    private readonly List<SceneNode> _roots = [];

    public Scene(string name = "Scene", UpAxis upAxis = UpAxis.Z)
    {
        Name = name;
        UpAxis = upAxis;
    }

    public string Name { get; set; }

    /// <summary>Up axis of the coordinates stored in this scene.</summary>
    public UpAxis UpAxis { get; set; }

    public IReadOnlyList<SceneNode> Roots => _roots;

    /// <summary>Scene-level metadata (exported as glTF scene <c>extras</c> / Three.js scene <c>userData</c>).</summary>
    public Dictionary<string, object?> Metadata { get; } = new(StringComparer.Ordinal);

    /// <summary>Adds a root node and returns it.</summary>
    public SceneNode Add(SceneNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Parent is not null) throw new InvalidOperationException($"Node '{node.Name}' already has a parent.");
        _roots.Add(node);
        return node;
    }

    /// <summary>Creates, adds and returns a root node.</summary>
    public SceneNode Add(string name, Mesh? mesh = null, Material? material = null) => Add(new SceneNode(name, mesh, material));

    /// <summary>All nodes, depth-first, with world transforms.</summary>
    public IEnumerable<(SceneNode Node, Mat4 World)> Traverse()
    {
        foreach (var r in _roots)
            foreach (var x in r.Traverse(Mat4.Identity)) yield return x;
    }

    /// <summary>Finds the first node with the given name (depth-first), or null.</summary>
    public SceneNode? Find(string name)
    {
        foreach (var (n, _) in Traverse())
            if (n.Name == name) return n;
        return null;
    }

    /// <summary>World-space bounds of all meshes (metres), or <see cref="BoundingBox3.Empty"/>.</summary>
    public BoundingBox3 Bounds
    {
        get
        {
            var box = BoundingBox3.Empty;
            foreach (var (n, w) in Traverse())
            {
                if (n.Mesh is null || n.Mesh.Vertices.Count == 0) continue;
                box = box.Union(n.Mesh.Bounds.Transform(w));
            }
            return box;
        }
    }

    /// <summary>Counts of nodes, mesh nodes, triangles and vertices.</summary>
    public SceneStatistics Statistics
    {
        get
        {
            int nodes = 0, meshes = 0;
            long tris = 0, verts = 0;
            foreach (var (n, _) in Traverse())
            {
                nodes++;
                if (n.Mesh is null) continue;
                meshes++;
                tris += n.Mesh.TriangleCount;
                verts += n.Mesh.Vertices.Count;
            }
            return new SceneStatistics(nodes, meshes, tris, verts);
        }
    }
}

/// <summary>Scene size summary.</summary>
public readonly record struct SceneStatistics(int Nodes, int MeshNodes, long Triangles, long Vertices);
