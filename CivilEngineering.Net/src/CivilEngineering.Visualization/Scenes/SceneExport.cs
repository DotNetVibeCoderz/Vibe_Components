using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;

namespace CivilEngineering.Visualization.Scenes;

/// <summary>How exporters move large coordinates (UTM, national grids) near the origin before converting to float32.</summary>
public enum RecenterMode
{
    /// <summary>Never recentre; coordinates are written as-is.</summary>
    None,

    /// <summary>Recentre only when any coordinate exceeds <see cref="SceneExportOptions.RecenterThreshold"/>.</summary>
    Auto,

    /// <summary>Always recentre on the scene's bounding-box centre.</summary>
    Always,
}

/// <summary>Options shared by the glTF and Three.js exporters.</summary>
public sealed record SceneExportOptions
{
    /// <summary>
    /// Convert a Z-up scene to the Y-up convention of glTF 2.0 (§3.4) and Three.js by a root-node
    /// rotation of −90° about X: (x, y, z) → (x, z, −y). Ignored for scenes already Y-up.
    /// </summary>
    public bool ConvertToYUp { get; init; } = true;

    /// <summary>Recentering policy. The offset is written as the root node's translation, so world positions are preserved.</summary>
    public RecenterMode Recenter { get; init; } = RecenterMode.Auto;

    /// <summary>Coordinate magnitude (metres) above which <see cref="RecenterMode.Auto"/> recentres. float32 has ≈1 mm resolution at 10 km.</summary>
    public double RecenterThreshold { get; init; } = 10_000;

    /// <summary>
    /// Normals are averaged across triangles whose faces differ by less than this angle (degrees) and
    /// split otherwise: 0 gives faceted shading, 180 fully smooth. 30° keeps boxes crisp and cylinders smooth.
    /// </summary>
    public double CreaseAngleDegrees { get; init; } = 30;

    /// <summary>
    /// Bake world transforms into vertex positions (node matrices become identity). Always applied when
    /// recentering is active so that large coordinates never reach float32.
    /// </summary>
    public bool BakeTransforms { get; init; }

    /// <summary>Skip nodes whose <see cref="SceneNode.Visible"/> is false.</summary>
    public bool SkipHiddenNodes { get; init; }

    public static SceneExportOptions Default { get; } = new();
}

/// <summary>A mesh converted to render buffers: float32 positions and normals, 32-bit indices.</summary>
internal sealed class PreparedGeometry
{
    public required float[] Positions { get; init; }
    public required float[] Normals { get; init; }
    public required uint[] Indices { get; init; }
    public required float[] Min { get; init; }
    public required float[] Max { get; init; }
    public int VertexCount => Positions.Length / 3;
}

internal sealed class PreparedNode
{
    public required string Name { get; init; }
    public Mat4 Matrix { get; init; } = Mat4.Identity;
    public int Geometry { get; init; } = -1;
    public int Material { get; init; } = -1;
    public bool Visible { get; init; } = true;
    public IReadOnlyDictionary<string, object?>? Metadata { get; init; }
    public List<int> Children { get; } = [];
}

/// <summary>Flattened, exporter-ready form of a <see cref="Scene"/>.</summary>
internal sealed class PreparedScene
{
    public required string Name { get; init; }
    public List<PreparedNode> Nodes { get; } = [];
    public List<PreparedGeometry> Geometries { get; } = [];
    public List<Material> Materials { get; } = [];

    /// <summary>Index of the synthetic root node that carries the up-axis rotation and recentering offset.</summary>
    public int Root { get; set; }

    /// <summary>Offset subtracted from world positions, in the scene's own axes (metres).</summary>
    public Vec3 Offset { get; init; }

    public bool RotatedToYUp { get; init; }

    public IReadOnlyDictionary<string, object?>? SceneMetadata { get; init; }

    /// <summary>Root transform: rotation to Y-up (if any) times translation by <see cref="Offset"/>.</summary>
    public Mat4 RootMatrix => (RotatedToYUp ? ZUpToYUp : Mat4.Identity) * Mat4.Translation(Offset);

    /// <summary>(x, y, z) → (x, z, −y): rotation of −90° about +X.</summary>
    public static readonly Mat4 ZUpToYUp = new(
        1, 0, 0, 0,
        0, 0, 1, 0,
        0, -1, 0, 0,
        0, 0, 0, 1);

    public static PreparedScene Prepare(Scene scene, SceneExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(options);
        var bounds = scene.Bounds;
        Vec3 offset = Vec3.Zero;
        if (!bounds.IsEmpty && options.Recenter != RecenterMode.None)
        {
            double extent = Math.Max(
                Math.Max(Math.Abs(bounds.Min.X), Math.Abs(bounds.Max.X)),
                Math.Max(Math.Max(Math.Abs(bounds.Min.Y), Math.Abs(bounds.Max.Y)), Math.Max(Math.Abs(bounds.Min.Z), Math.Abs(bounds.Max.Z))));
            if (options.Recenter == RecenterMode.Always || extent > options.RecenterThreshold)
            {
                var c = bounds.Center;
                offset = new Vec3(Math.Round(c.X), Math.Round(c.Y), Math.Round(c.Z));
            }
        }

        bool bake = options.BakeTransforms || offset != Vec3.Zero;
        var result = new PreparedScene
        {
            Name = scene.Name,
            Offset = offset,
            RotatedToYUp = options.ConvertToYUp && scene.UpAxis == UpAxis.Z,
            SceneMetadata = scene.Metadata,
        };
        var rootMeta = new Dictionary<string, object?>
        {
            ["generator"] = Core.FrameworkInfo.Generator,
            ["sourceUpAxis"] = scene.UpAxis.ToString(),
            ["recenterOffset"] = new[] { offset.X, offset.Y, offset.Z },
        };
        var root = new PreparedNode { Name = scene.Name, Matrix = result.RootMatrix, Metadata = rootMeta };
        result.Nodes.Add(root);
        result.Root = 0;

        var geometryCache = new Dictionary<Mesh, int>(ReferenceEqualityComparer.Instance);
        var materialIndex = new Dictionary<Material, int>();
        double crease = options.CreaseAngleDegrees * Math.PI / 180.0;

        foreach (var r in scene.Roots)
            AddNode(r, Mat4.Identity, root);

        return result;

        void AddNode(SceneNode node, Mat4 parentWorld, PreparedNode parent)
        {
            if (options.SkipHiddenNodes && !node.Visible) return;
            Mat4 world = parentWorld * node.Transform;
            int geom = -1, mat = -1;
            if (node.Mesh is { TriangleCount: > 0 } mesh)
            {
                if (bake)
                {
                    geom = result.Geometries.Count;
                    result.Geometries.Add(BuildGeometry(mesh, world, offset, crease));
                }
                else if (!geometryCache.TryGetValue(mesh, out geom))
                {
                    geom = result.Geometries.Count;
                    result.Geometries.Add(BuildGeometry(mesh, null, Vec3.Zero, crease));
                    geometryCache[mesh] = geom;
                }
                var m = node.Material ?? Material.Default;
                if (!materialIndex.TryGetValue(m, out mat))
                {
                    mat = result.Materials.Count;
                    result.Materials.Add(m);
                    materialIndex[m] = mat;
                }
            }

            var pn = new PreparedNode
            {
                Name = node.Name,
                Matrix = bake ? Mat4.Identity : node.Transform,
                Geometry = geom,
                Material = mat,
                Visible = node.Visible,
                Metadata = node.Metadata.Count > 0 ? node.Metadata : null,
            };
            int index = result.Nodes.Count;
            result.Nodes.Add(pn);
            parent.Children.Add(index);
            foreach (var c in node.Children) AddNode(c, world, pn);
        }
    }

    /// <summary>
    /// Converts a mesh to float buffers, splitting vertices whose adjacent face normals differ by more
    /// than the crease angle so hard edges shade crisply.
    /// </summary>
    internal static PreparedGeometry BuildGeometry(Mesh mesh, Mat4? transform, Vec3 offset, double creaseAngle)
    {
        var src = mesh.Vertices;
        var idx = mesh.Indices;
        int vCount = src.Count, tCount = mesh.TriangleCount;

        var pos = new Vec3[vCount];
        for (int i = 0; i < vCount; i++)
            pos[i] = (transform is { } m ? m.TransformPoint(src[i]) : src[i]) - offset;

        // Face normals (area weighted, raw) and unit normals.
        var faceRaw = new Vec3[tCount];
        var faceUnit = new Vec3[tCount];
        for (int t = 0; t < tCount; t++)
        {
            Vec3 a = pos[idx[3 * t]], b = pos[idx[3 * t + 1]], c = pos[idx[3 * t + 2]];
            faceRaw[t] = Vec3.Cross(b - a, c - a);
            faceUnit[t] = faceRaw[t].Normalized();
        }

        // Vertex → incident triangles (CSR).
        var start = new int[vCount + 1];
        for (int k = 0; k < idx.Count; k++) start[idx[k] + 1]++;
        for (int i = 0; i < vCount; i++) start[i + 1] += start[i];
        var fill = new int[vCount];
        var adj = new int[idx.Count];
        for (int k = 0; k < idx.Count; k++)
        {
            int v = idx[k];
            adj[start[v] + fill[v]++] = k / 3;
        }

        double cosCrease = Math.Cos(Math.Clamp(creaseAngle, 0, Math.PI));
        var outPos = new List<float>(vCount * 3);
        var outNrm = new List<float>(vCount * 3);
        var outIdx = new uint[idx.Count];
        var lookup = new Dictionary<(int V, int Nx, int Ny, int Nz), uint>(vCount);
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;

        for (int t = 0; t < tCount; t++)
        {
            Vec3 fn = faceUnit[t];
            for (int k = 0; k < 3; k++)
            {
                int v = idx[3 * t + k];
                Vec3 n = Vec3.Zero;
                for (int j = start[v]; j < start[v + 1]; j++)
                {
                    int u = adj[j];
                    if (u == t || Vec3.Dot(faceUnit[u], fn) >= cosCrease) n += faceRaw[u];
                }
                n = n.Normalized();
                if (n == Vec3.Zero) n = fn == Vec3.Zero ? Vec3.UnitZ : fn;
                var key = (v, (int)Math.Round(n.X * 1e4), (int)Math.Round(n.Y * 1e4), (int)Math.Round(n.Z * 1e4));
                if (!lookup.TryGetValue(key, out uint ni))
                {
                    ni = (uint)(outPos.Count / 3);
                    lookup[key] = ni;
                    float x = (float)pos[v].X, y = (float)pos[v].Y, z = (float)pos[v].Z;
                    outPos.Add(x); outPos.Add(y); outPos.Add(z);
                    outNrm.Add((float)n.X); outNrm.Add((float)n.Y); outNrm.Add((float)n.Z);
                    if (x < minX) minX = x; if (y < minY) minY = y; if (z < minZ) minZ = z;
                    if (x > maxX) maxX = x; if (y > maxY) maxY = y; if (z > maxZ) maxZ = z;
                }
                outIdx[3 * t + k] = ni;
            }
        }

        return new PreparedGeometry
        {
            Positions = [.. outPos],
            Normals = [.. outNrm],
            Indices = outIdx,
            Min = [minX, minY, minZ],
            Max = [maxX, maxY, maxZ],
        };
    }
}
