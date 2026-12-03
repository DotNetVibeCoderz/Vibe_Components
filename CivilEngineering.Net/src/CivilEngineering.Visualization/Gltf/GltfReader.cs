using System.Buffers.Binary;
using System.Text.Json;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Visualization.Gltf;

/// <summary>A triangle primitive decoded from a glTF mesh.</summary>
/// <param name="Positions">Vertex positions in the mesh's local space.</param>
/// <param name="Normals">Vertex normals, or null when absent.</param>
/// <param name="Indices">Triangle indices (generated 0..n−1 for non-indexed primitives).</param>
/// <param name="Material">Material index, or −1.</param>
public sealed record GltfPrimitive(IReadOnlyList<Vec3> Positions, IReadOnlyList<Vec3>? Normals, IReadOnlyList<int> Indices, int Material);

/// <summary>A decoded glTF mesh.</summary>
public sealed record GltfMesh(string Name, IReadOnlyList<GltfPrimitive> Primitives);

/// <summary>A decoded glTF node.</summary>
/// <param name="Name">Node name (empty when absent).</param>
/// <param name="LocalMatrix">Local transform from <c>matrix</c> or composed T·R·S.</param>
/// <param name="Mesh">Mesh index or −1.</param>
/// <param name="Children">Child node indices.</param>
/// <param name="Extras">Node <c>extras</c> converted to CLR values (empty when absent).</param>
public sealed record GltfNode(string Name, Mat4 LocalMatrix, int Mesh, IReadOnlyList<int> Children, IReadOnlyDictionary<string, object?> Extras);

/// <summary>A decoded glTF metallic–roughness material.</summary>
public sealed record GltfMaterial(string Name, double[] BaseColorFactor, double Metallic, double Roughness, string AlphaMode, bool DoubleSided);

/// <summary>Accessor summary kept for validation (count, component type, declared min/max).</summary>
public sealed record GltfAccessorInfo(int BufferView, int ByteOffset, int ComponentType, int Count, string Type, double[]? Min, double[]? Max);

/// <summary>Buffer-view summary kept for validation.</summary>
public sealed record GltfBufferViewInfo(int Buffer, int ByteOffset, int ByteLength, int ByteStride);

/// <summary>An in-memory glTF 2.0 asset decoded by <see cref="GltfReader"/>.</summary>
public sealed class GltfModel
{
    public required string Version { get; init; }
    public string? Generator { get; init; }
    public required IReadOnlyList<GltfNode> Nodes { get; init; }
    public required IReadOnlyList<GltfMesh> Meshes { get; init; }
    public required IReadOnlyList<GltfMaterial> Materials { get; init; }
    public required IReadOnlyList<GltfAccessorInfo> Accessors { get; init; }
    public required IReadOnlyList<GltfBufferViewInfo> BufferViews { get; init; }
    public required IReadOnlyList<int> BufferLengths { get; init; }

    /// <summary>Root node indices of the default scene.</summary>
    public required IReadOnlyList<int> SceneRoots { get; init; }

    /// <summary>Raw JSON of the asset (the JSON chunk for GLB).</summary>
    public required string Json { get; init; }

    /// <summary>
    /// Every mesh node of the default scene with its geometry transformed to world space
    /// (all primitives merged). Use to compare volumes or bounds after a round trip.
    /// </summary>
    public IEnumerable<(GltfNode Node, Mesh WorldMesh)> WorldMeshes()
    {
        var stack = new Stack<(int, Mat4)>();
        for (int i = SceneRoots.Count - 1; i >= 0; i--) stack.Push((SceneRoots[i], Mat4.Identity));
        while (stack.Count > 0)
        {
            var (ni, parent) = stack.Pop();
            var node = Nodes[ni];
            var world = parent * node.LocalMatrix;
            if (node.Mesh >= 0)
            {
                var mesh = new Mesh();
                foreach (var p in Meshes[node.Mesh].Primitives)
                {
                    int baseIndex = mesh.Vertices.Count;
                    foreach (var v in p.Positions) mesh.AddVertex(world.TransformPoint(v));
                    for (int k = 0; k < p.Indices.Count; k += 3)
                        mesh.AddTriangle(baseIndex + p.Indices[k], baseIndex + p.Indices[k + 1], baseIndex + p.Indices[k + 2]);
                }
                yield return (node, mesh);
            }
            for (int c = node.Children.Count - 1; c >= 0; c--) stack.Push((node.Children[c], world));
        }
    }

    /// <summary>
    /// Converts back to a <see cref="Scene"/> (Y-up, as stored). Node transforms, meshes, materials and
    /// extras are preserved.
    /// </summary>
    public Scene ToScene(string name = "glTF")
    {
        var scene = new Scene(name, UpAxis.Y);
        var materials = Materials.Select(m =>
            new Material(m.Name,
                Rgba.FromLinear(m.BaseColorFactor[0], m.BaseColorFactor[1], m.BaseColorFactor[2]),
                m.Metallic, m.Roughness, m.BaseColorFactor[3], m.DoubleSided)).ToArray();
        foreach (int r in SceneRoots) scene.Add(Build(r));
        return scene;

        SceneNode Build(int index)
        {
            var n = Nodes[index];
            Mesh? mesh = null;
            Material? material = null;
            if (n.Mesh >= 0)
            {
                mesh = new Mesh();
                foreach (var p in Meshes[n.Mesh].Primitives)
                {
                    int b = mesh.Vertices.Count;
                    foreach (var v in p.Positions) mesh.AddVertex(v);
                    for (int k = 0; k < p.Indices.Count; k += 3) mesh.AddTriangle(b + p.Indices[k], b + p.Indices[k + 1], b + p.Indices[k + 2]);
                    if (material is null && p.Material >= 0 && p.Material < materials.Length) material = materials[p.Material];
                }
            }
            var sn = new SceneNode(n.Name, mesh, material) { Transform = n.LocalMatrix };
            foreach (var (k, v) in n.Extras) sn.Metadata[k] = v;
            foreach (int c in n.Children) sn.Add(Build(c));
            return sn;
        }
    }
}

/// <summary>
/// Minimal glTF 2.0 reader for <c>.gltf</c> (embedded data URIs or external <c>.bin</c> files next to
/// the document) and <c>.glb</c>. Decodes nodes, triangle meshes (float POSITION/NORMAL, indexed or not),
/// metallic–roughness materials and extras. Textures, skins and animations are ignored.
/// </summary>
public static class GltfReader
{
    /// <summary>Reads a <c>.gltf</c> or <c>.glb</c> file.</summary>
    public static GltfModel Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Read(bytes, Path.GetDirectoryName(Path.GetFullPath(path)));
    }

    /// <summary>Reads glTF JSON text (buffers must be data URIs unless <paramref name="baseDirectory"/> is given).</summary>
    public static GltfModel ReadGltf(string json, string? baseDirectory = null) =>
        Parse(json, null, baseDirectory);

    /// <summary>Reads GLB or glTF JSON bytes (detected by the GLB magic).</summary>
    /// <exception cref="InvalidDataException">The data is not a valid glTF 2.0 asset.</exception>
    public static GltfModel Read(byte[] data, string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(data) == 0x46546C67)
            return ReadGlb(data, baseDirectory);
        return Parse(System.Text.Encoding.UTF8.GetString(data), null, baseDirectory);
    }

    private static GltfModel ReadGlb(byte[] data, string? baseDirectory)
    {
        var span = data.AsSpan();
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
        if (version != 2) throw new InvalidDataException($"Unsupported GLB version {version}.");
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(span[8..]);
        if (length != data.Length) throw new InvalidDataException($"GLB header length {length} does not match data length {data.Length}.");
        int offset = 12;
        string? json = null;
        byte[]? bin = null;
        while (offset + 8 <= data.Length)
        {
            int chunkLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(span[(offset + 4)..]);
            if (chunkLength % 4 != 0) throw new InvalidDataException("GLB chunk length is not 4-byte aligned.");
            if (offset + 8 + chunkLength > data.Length) throw new InvalidDataException("GLB chunk exceeds file length.");
            var chunk = span.Slice(offset + 8, chunkLength);
            if (type == 0x4E4F534A) json = System.Text.Encoding.UTF8.GetString(chunk);
            else if (type == 0x004E4942) bin = chunk.ToArray();
            offset += 8 + chunkLength;
        }
        if (json is null) throw new InvalidDataException("GLB has no JSON chunk.");
        return Parse(json, bin, baseDirectory);
    }

    private static GltfModel Parse(string json, byte[]? glbBin, string? baseDirectory)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("asset", out var asset) || !asset.TryGetProperty("version", out var ver))
            throw new InvalidDataException("glTF asset.version is missing.");
        string version = ver.GetString() ?? "";
        if (!version.StartsWith("2.", StringComparison.Ordinal)) throw new InvalidDataException($"Unsupported glTF version '{version}'.");

        // Buffers
        var buffers = new List<byte[]>();
        var bufferLengths = new List<int>();
        if (root.TryGetProperty("buffers", out var bufs))
        {
            int bi = 0;
            foreach (var b in bufs.EnumerateArray())
            {
                int byteLength = b.GetProperty("byteLength").GetInt32();
                bufferLengths.Add(byteLength);
                byte[] data;
                if (b.TryGetProperty("uri", out var uriEl))
                {
                    string uri = uriEl.GetString()!;
                    if (uri.StartsWith("data:", StringComparison.Ordinal))
                    {
                        int comma = uri.IndexOf(',');
                        if (comma < 0 || !uri.AsSpan(0, comma).EndsWith(";base64")) throw new InvalidDataException("Only base64 data URIs are supported.");
                        data = Convert.FromBase64String(uri[(comma + 1)..]);
                    }
                    else
                    {
                        if (baseDirectory is null) throw new InvalidDataException($"External buffer '{uri}' needs a base directory.");
                        data = File.ReadAllBytes(Path.Combine(baseDirectory, Uri.UnescapeDataString(uri)));
                    }
                }
                else if (bi == 0 && glbBin is not null) data = glbBin;
                else throw new InvalidDataException($"Buffer {bi} has no data.");
                if (data.Length < byteLength) throw new InvalidDataException($"Buffer {bi} is shorter ({data.Length}) than its byteLength ({byteLength}).");
                buffers.Add(data);
                bi++;
            }
        }

        var views = new List<GltfBufferViewInfo>();
        if (root.TryGetProperty("bufferViews", out var bvs))
            foreach (var v in bvs.EnumerateArray())
                views.Add(new GltfBufferViewInfo(
                    v.GetProperty("buffer").GetInt32(),
                    v.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0,
                    v.GetProperty("byteLength").GetInt32(),
                    v.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 0));

        var accessors = new List<GltfAccessorInfo>();
        if (root.TryGetProperty("accessors", out var accs))
            foreach (var a in accs.EnumerateArray())
                accessors.Add(new GltfAccessorInfo(
                    a.TryGetProperty("bufferView", out var bv) ? bv.GetInt32() : -1,
                    a.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0,
                    a.GetProperty("componentType").GetInt32(),
                    a.GetProperty("count").GetInt32(),
                    a.GetProperty("type").GetString()!,
                    a.TryGetProperty("min", out var mn) ? mn.EnumerateArray().Select(x => x.GetDouble()).ToArray() : null,
                    a.TryGetProperty("max", out var mx) ? mx.EnumerateArray().Select(x => x.GetDouble()).ToArray() : null));

        var materials = new List<GltfMaterial>();
        if (root.TryGetProperty("materials", out var mats))
            foreach (var m in mats.EnumerateArray())
            {
                double[] bc = [1, 1, 1, 1];
                double metal = 1, rough = 1;
                if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    if (pbr.TryGetProperty("baseColorFactor", out var f)) bc = f.EnumerateArray().Select(x => x.GetDouble()).ToArray();
                    if (pbr.TryGetProperty("metallicFactor", out var mf)) metal = mf.GetDouble();
                    if (pbr.TryGetProperty("roughnessFactor", out var rf)) rough = rf.GetDouble();
                }
                materials.Add(new GltfMaterial(
                    m.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "",
                    bc, metal, rough,
                    m.TryGetProperty("alphaMode", out var am) ? am.GetString() ?? "OPAQUE" : "OPAQUE",
                    m.TryGetProperty("doubleSided", out var ds) && ds.GetBoolean()));
            }

        var meshes = new List<GltfMesh>();
        if (root.TryGetProperty("meshes", out var mshs))
            foreach (var m in mshs.EnumerateArray())
            {
                var prims = new List<GltfPrimitive>();
                foreach (var p in m.GetProperty("primitives").EnumerateArray())
                {
                    int mode = p.TryGetProperty("mode", out var md) ? md.GetInt32() : 4;
                    if (mode != 4) continue; // only TRIANGLES
                    var attrs = p.GetProperty("attributes");
                    var positions = ReadVec3(attrs.GetProperty("POSITION").GetInt32());
                    var normals = attrs.TryGetProperty("NORMAL", out var na) ? ReadVec3(na.GetInt32()) : null;
                    int[] indices = p.TryGetProperty("indices", out var ia) ? ReadIndices(ia.GetInt32()) : Enumerable.Range(0, positions.Length).ToArray();
                    foreach (int i in indices)
                        if ((uint)i >= (uint)positions.Length) throw new InvalidDataException($"Index {i} is out of range ({positions.Length} vertices).");
                    prims.Add(new GltfPrimitive(positions, normals, indices, p.TryGetProperty("material", out var mi) ? mi.GetInt32() : -1));
                }
                meshes.Add(new GltfMesh(m.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "", prims));
            }

        var nodes = new List<GltfNode>();
        if (root.TryGetProperty("nodes", out var nds))
            foreach (var n in nds.EnumerateArray())
            {
                Mat4 local = Mat4.Identity;
                if (n.TryGetProperty("matrix", out var mat))
                {
                    var c = mat.EnumerateArray().Select(x => x.GetDouble()).ToArray();
                    if (c.Length != 16) throw new InvalidDataException("Node matrix must have 16 elements.");
                    local = new Mat4(c[0], c[4], c[8], c[12], c[1], c[5], c[9], c[13], c[2], c[6], c[10], c[14], c[3], c[7], c[11], c[15]);
                }
                else
                {
                    var t = n.TryGetProperty("translation", out var te) ? te.EnumerateArray().Select(x => x.GetDouble()).ToArray() : [0, 0, 0];
                    var r = n.TryGetProperty("rotation", out var re) ? re.EnumerateArray().Select(x => x.GetDouble()).ToArray() : [0, 0, 0, 1];
                    var s = n.TryGetProperty("scale", out var se) ? se.EnumerateArray().Select(x => x.GetDouble()).ToArray() : [1, 1, 1];
                    local = Mat4.Translation(new Vec3(t[0], t[1], t[2])) * FromQuaternion(r[0], r[1], r[2], r[3]) * Mat4.Scale(s[0], s[1], s[2]);
                }
                var extras = n.TryGetProperty("extras", out var ex) && ex.ValueKind == JsonValueKind.Object
                    ? (IReadOnlyDictionary<string, object?>)MetadataJson.ToClr(ex)!
                    : new Dictionary<string, object?>();
                nodes.Add(new GltfNode(
                    n.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "",
                    local,
                    n.TryGetProperty("mesh", out var me) ? me.GetInt32() : -1,
                    n.TryGetProperty("children", out var ch) ? ch.EnumerateArray().Select(x => x.GetInt32()).ToArray() : [],
                    extras));
            }

        int sceneIndex = root.TryGetProperty("scene", out var sc) ? sc.GetInt32() : 0;
        int[] sceneRoots = [];
        if (root.TryGetProperty("scenes", out var scs) && scs.GetArrayLength() > sceneIndex)
        {
            var s = scs[sceneIndex];
            if (s.TryGetProperty("nodes", out var sn)) sceneRoots = sn.EnumerateArray().Select(x => x.GetInt32()).ToArray();
        }

        return new GltfModel
        {
            Version = version,
            Generator = asset.TryGetProperty("generator", out var gen) ? gen.GetString() : null,
            Nodes = nodes,
            Meshes = meshes,
            Materials = materials,
            Accessors = accessors,
            BufferViews = views,
            BufferLengths = bufferLengths,
            SceneRoots = sceneRoots,
            Json = json,
        };

        Vec3[] ReadVec3(int accessor)
        {
            var a = accessors[accessor];
            if (a.ComponentType != 5126 || a.Type != "VEC3") throw new InvalidDataException("Only float VEC3 vertex attributes are supported.");
            var (data, offset, stride) = Locate(a, 12);
            var result = new Vec3[a.Count];
            for (int i = 0; i < a.Count; i++)
            {
                var s = data.AsSpan(offset + i * stride, 12);
                result[i] = new Vec3(
                    BinaryPrimitives.ReadSingleLittleEndian(s),
                    BinaryPrimitives.ReadSingleLittleEndian(s[4..]),
                    BinaryPrimitives.ReadSingleLittleEndian(s[8..]));
            }
            return result;
        }

        int[] ReadIndices(int accessor)
        {
            var a = accessors[accessor];
            int size = a.ComponentType switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw new InvalidDataException($"Invalid index component type {a.ComponentType}.") };
            var (data, offset, stride) = Locate(a, size);
            var result = new int[a.Count];
            for (int i = 0; i < a.Count; i++)
            {
                int o = offset + i * stride;
                result[i] = size switch
                {
                    1 => data[o],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o)),
                    _ => (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(o)),
                };
            }
            return result;
        }

        (byte[] Data, int Offset, int Stride) Locate(GltfAccessorInfo a, int elementSize)
        {
            if (a.BufferView < 0) throw new InvalidDataException("Sparse or view-less accessors are not supported.");
            var v = views[a.BufferView];
            int stride = v.ByteStride > 0 ? v.ByteStride : elementSize;
            int offset = v.ByteOffset + a.ByteOffset;
            if (a.Count > 0 && a.ByteOffset + (long)stride * (a.Count - 1) + elementSize > v.ByteLength)
                throw new InvalidDataException("Accessor exceeds its buffer view.");
            if (v.ByteOffset + v.ByteLength > bufferLengths[v.Buffer]) throw new InvalidDataException("Buffer view exceeds its buffer.");
            return (buffers[v.Buffer], offset, stride);
        }
    }

    private static Mat4 FromQuaternion(double x, double y, double z, double w)
    {
        double xx = x * x, yy = y * y, zz = z * z, xy = x * y, xz = x * z, yz = y * z, wx = w * x, wy = w * y, wz = w * z;
        return new Mat4(
            1 - 2 * (yy + zz), 2 * (xy - wz), 2 * (xz + wy), 0,
            2 * (xy + wz), 1 - 2 * (xx + zz), 2 * (yz - wx), 0,
            2 * (xz - wy), 2 * (yz + wx), 1 - 2 * (xx + yy), 0,
            0, 0, 0, 1);
    }
}
