using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Visualization.Gltf;

/// <summary>
/// glTF 2.0 writer (Khronos glTF 2.0 specification, 2021 revision). Produces either a <c>.gltf</c>
/// JSON document with the binary buffer embedded as a base64 data URI, or a binary <c>.glb</c>
/// container (§4.4). Positions and normals are float32 VEC3, indices UNSIGNED_SHORT or UNSIGNED_INT;
/// every buffer view is 4-byte aligned and POSITION accessors carry exact min/max (§3.6.2.5).
/// A synthetic root node holds the Z-up → Y-up rotation and the recentering offset as its
/// translation; node metadata is written to <c>extras</c>.
/// </summary>
public static class GltfWriter
{
    private const int ArrayBuffer = 34962;
    private const int ElementArrayBuffer = 34963;
    private const int Float = 5126;
    private const int UnsignedShort = 5123;
    private const int UnsignedInt = 5125;
    private const uint GlbMagic = 0x46546C67; // "glTF"
    private const uint ChunkJson = 0x4E4F534A; // "JSON"
    private const uint ChunkBin = 0x004E4942; // "BIN\0"

    /// <summary>Writes a binary glTF (GLB) container.</summary>
    public static byte[] WriteGlb(Scene scene, SceneExportOptions? options = null)
    {
        var prepared = PreparedScene.Prepare(scene, options ?? SceneExportOptions.Default);
        var bin = BuildBuffer(prepared, out var layout);
        byte[] json = BuildJson(prepared, layout, bin.Length, dataUri: null);

        int jsonPadded = Align4(json.Length);
        int binPadded = Align4(bin.Length);
        int total = 12 + 8 + jsonPadded + (bin.Length > 0 ? 8 + binPadded : 0);
        var glb = new byte[total];
        var span = glb.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, GlbMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)total);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)jsonPadded);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], ChunkJson);
        json.CopyTo(span[20..]);
        span.Slice(20 + json.Length, jsonPadded - json.Length).Fill((byte)' '); // JSON chunk padded with spaces (§4.4.3.1)
        if (bin.Length > 0)
        {
            int o = 20 + jsonPadded;
            BinaryPrimitives.WriteUInt32LittleEndian(span[o..], (uint)binPadded);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(o + 4)..], ChunkBin);
            bin.CopyTo(span[(o + 8)..]); // BIN chunk padded with zeros (already zeroed)
        }
        return glb;
    }

    /// <summary>Writes a self-contained <c>.gltf</c> JSON document with an embedded base64 buffer.</summary>
    public static string WriteGltf(Scene scene, SceneExportOptions? options = null)
    {
        var prepared = PreparedScene.Prepare(scene, options ?? SceneExportOptions.Default);
        var bin = BuildBuffer(prepared, out var layout);
        string? uri = bin.Length > 0 ? "data:application/octet-stream;base64," + Convert.ToBase64String(bin) : null;
        return System.Text.Encoding.UTF8.GetString(BuildJson(prepared, layout, bin.Length, uri));
    }

    /// <summary>Saves the scene as <c>.glb</c> or <c>.gltf</c> depending on the file extension.</summary>
    /// <exception cref="ArgumentException">The extension is neither .glb nor .gltf.</exception>
    public static void Save(Scene scene, string path, SceneExportOptions? options = null)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".glb": File.WriteAllBytes(path, WriteGlb(scene, options)); break;
            case ".gltf": File.WriteAllText(path, WriteGltf(scene, options)); break;
            default: throw new ArgumentException($"Unsupported glTF extension '{ext}' (use .glb or .gltf).", nameof(path));
        }
    }

    private readonly record struct GeometryLayout(int PositionAccessor, int NormalAccessor, int IndexAccessor);

    private sealed class BufferLayout
    {
        public List<(int Offset, int Length, int Target)> Views { get; } = [];
        public List<(int View, int ComponentType, int Count, string Type, float[]? Min, float[]? Max)> Accessors { get; } = [];
        public GeometryLayout[] Geometries { get; set; } = [];
    }

    private static byte[] BuildBuffer(PreparedScene scene, out BufferLayout layout)
    {
        layout = new BufferLayout { Geometries = new GeometryLayout[scene.Geometries.Count] };
        long size = 0;
        foreach (var g in scene.Geometries)
        {
            size += Align4(g.Positions.Length * 4) + Align4(g.Normals.Length * 4);
            size += Align4(g.Indices.Length * (g.VertexCount <= ushort.MaxValue ? 2 : 4));
        }
        if (size > int.MaxValue) throw new InvalidOperationException("Scene is too large for a single glTF buffer (2 GiB).");
        var buffer = new byte[size];
        int offset = 0;
        for (int i = 0; i < scene.Geometries.Count; i++)
        {
            var g = scene.Geometries[i];
            int pos = AddView(layout, buffer, ref offset, MemoryMarshal.AsBytes(g.Positions.AsSpan()), ArrayBuffer);
            layout.Accessors.Add((pos, Float, g.VertexCount, "VEC3", g.Min, g.Max));
            int nrm = AddView(layout, buffer, ref offset, MemoryMarshal.AsBytes(g.Normals.AsSpan()), ArrayBuffer);
            layout.Accessors.Add((nrm, Float, g.VertexCount, "VEC3", null, null));
            int idxView;
            int componentType;
            if (g.VertexCount <= ushort.MaxValue)
            {
                var shorts = new ushort[g.Indices.Length];
                for (int k = 0; k < shorts.Length; k++) shorts[k] = (ushort)g.Indices[k];
                idxView = AddView(layout, buffer, ref offset, MemoryMarshal.AsBytes(shorts.AsSpan()), ElementArrayBuffer);
                componentType = UnsignedShort;
            }
            else
            {
                idxView = AddView(layout, buffer, ref offset, MemoryMarshal.AsBytes(g.Indices.AsSpan()), ElementArrayBuffer);
                componentType = UnsignedInt;
            }
            layout.Accessors.Add((idxView, componentType, g.Indices.Length, "SCALAR", null, null));
            int a = layout.Accessors.Count;
            layout.Geometries[i] = new GeometryLayout(a - 3, a - 2, a - 1);
        }
        return buffer;
    }

    private static int AddView(BufferLayout layout, byte[] buffer, ref int offset, ReadOnlySpan<byte> data, int target)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("glTF buffers are little-endian.");
        data.CopyTo(buffer.AsSpan(offset));
        layout.Views.Add((offset, data.Length, target));
        offset += Align4(data.Length);
        return layout.Views.Count - 1;
    }

    private static byte[] BuildJson(PreparedScene scene, BufferLayout layout, int bufferLength, string? dataUri)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartObject("asset");
            w.WriteString("version", "2.0");
            w.WriteString("generator", Core.FrameworkInfo.Generator);
            w.WriteString("copyright", Core.FrameworkInfo.CreditEnglish);
            w.WriteEndObject();

            w.WriteNumber("scene", 0);
            w.WriteStartArray("scenes");
            w.WriteStartObject();
            w.WriteString("name", scene.Name);
            w.WriteStartArray("nodes");
            w.WriteNumberValue(scene.Root);
            w.WriteEndArray();
            if (scene.SceneMetadata is { Count: > 0 } sm)
            {
                w.WritePropertyName("extras");
                MetadataJson.WriteObject(w, sm);
            }
            w.WriteEndObject();
            w.WriteEndArray();

            // Meshes: one glTF mesh per (geometry, material) pair.
            var meshIndex = new Dictionary<(int, int), int>();
            var meshList = new List<(int Geometry, int Material, string Name)>();
            var nodeMesh = new int[scene.Nodes.Count];
            for (int i = 0; i < scene.Nodes.Count; i++)
            {
                var n = scene.Nodes[i];
                nodeMesh[i] = -1;
                if (n.Geometry < 0) continue;
                var key = (n.Geometry, n.Material);
                if (!meshIndex.TryGetValue(key, out int mi))
                {
                    mi = meshList.Count;
                    meshList.Add((n.Geometry, n.Material, n.Name));
                    meshIndex[key] = mi;
                }
                nodeMesh[i] = mi;
            }

            w.WriteStartArray("nodes");
            for (int i = 0; i < scene.Nodes.Count; i++)
            {
                var n = scene.Nodes[i];
                w.WriteStartObject();
                if (n.Name.Length > 0) w.WriteString("name", n.Name);
                if (i == scene.Root)
                {
                    Vec3 t = (scene.RotatedToYUp ? PreparedScene.ZUpToYUp : Mat4.Identity).TransformPoint(scene.Offset);
                    if (t != Vec3.Zero)
                    {
                        w.WriteStartArray("translation");
                        w.WriteNumberValue(t.X); w.WriteNumberValue(t.Y); w.WriteNumberValue(t.Z);
                        w.WriteEndArray();
                    }
                    if (scene.RotatedToYUp)
                    {
                        double s = Math.Sqrt(0.5);
                        w.WriteStartArray("rotation"); // unit quaternion (x, y, z, w): −90° about X
                        w.WriteNumberValue(-s); w.WriteNumberValue(0); w.WriteNumberValue(0); w.WriteNumberValue(s);
                        w.WriteEndArray();
                    }
                }
                else if (n.Matrix != Mat4.Identity)
                {
                    w.WriteStartArray("matrix");
                    foreach (double v in ColumnMajor(n.Matrix)) w.WriteNumberValue(v);
                    w.WriteEndArray();
                }
                if (nodeMesh[i] >= 0) w.WriteNumber("mesh", nodeMesh[i]);
                if (n.Children.Count > 0)
                {
                    w.WriteStartArray("children");
                    foreach (int c in n.Children) w.WriteNumberValue(c);
                    w.WriteEndArray();
                }
                if (n.Metadata is { Count: > 0 } || !n.Visible)
                {
                    w.WritePropertyName("extras");
                    w.WriteStartObject();
                    if (n.Metadata is not null)
                        foreach (var (k, v) in n.Metadata)
                        {
                            w.WritePropertyName(k);
                            MetadataJson.WriteValue(w, v, 0);
                        }
                    if (!n.Visible) w.WriteBoolean("visible", false);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();

            if (meshList.Count > 0)
            {
                w.WriteStartArray("meshes");
                foreach (var (geometry, material, name) in meshList)
                {
                    var gl = layout.Geometries[geometry];
                    w.WriteStartObject();
                    w.WriteString("name", name);
                    w.WriteStartArray("primitives");
                    w.WriteStartObject();
                    w.WriteStartObject("attributes");
                    w.WriteNumber("POSITION", gl.PositionAccessor);
                    w.WriteNumber("NORMAL", gl.NormalAccessor);
                    w.WriteEndObject();
                    w.WriteNumber("indices", gl.IndexAccessor);
                    w.WriteNumber("material", material);
                    w.WriteNumber("mode", 4); // TRIANGLES
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();

                w.WriteStartArray("materials");
                foreach (var m in scene.Materials)
                {
                    var (r, g, b, _) = m.BaseColor.ToLinear();
                    w.WriteStartObject();
                    w.WriteString("name", m.Name);
                    w.WriteStartObject("pbrMetallicRoughness");
                    w.WriteStartArray("baseColorFactor");
                    w.WriteNumberValue(Math.Round(r, 6)); w.WriteNumberValue(Math.Round(g, 6)); w.WriteNumberValue(Math.Round(b, 6));
                    w.WriteNumberValue(Math.Round(m.EffectiveOpacity, 6));
                    w.WriteEndArray();
                    w.WriteNumber("metallicFactor", Math.Clamp(m.Metallic, 0, 1));
                    w.WriteNumber("roughnessFactor", Math.Clamp(m.Roughness, 0, 1));
                    w.WriteEndObject();
                    if (m.IsTransparent) w.WriteString("alphaMode", "BLEND");
                    if (m.DoubleSided) w.WriteBoolean("doubleSided", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray();

                w.WriteStartArray("accessors");
                foreach (var a in layout.Accessors)
                {
                    w.WriteStartObject();
                    w.WriteNumber("bufferView", a.View);
                    w.WriteNumber("componentType", a.ComponentType);
                    w.WriteNumber("count", a.Count);
                    w.WriteString("type", a.Type);
                    if (a.Min is not null && a.Max is not null)
                    {
                        w.WriteStartArray("min");
                        foreach (float v in a.Min) w.WriteNumberValue(v);
                        w.WriteEndArray();
                        w.WriteStartArray("max");
                        foreach (float v in a.Max) w.WriteNumberValue(v);
                        w.WriteEndArray();
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();

                w.WriteStartArray("bufferViews");
                foreach (var v in layout.Views)
                {
                    w.WriteStartObject();
                    w.WriteNumber("buffer", 0);
                    w.WriteNumber("byteOffset", v.Offset);
                    w.WriteNumber("byteLength", v.Length);
                    w.WriteNumber("target", v.Target);
                    w.WriteEndObject();
                }
                w.WriteEndArray();

                w.WriteStartArray("buffers");
                w.WriteStartObject();
                w.WriteNumber("byteLength", bufferLength);
                if (dataUri is not null) w.WriteString("uri", dataUri);
                w.WriteEndObject();
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    internal static double[] ColumnMajor(Mat4 m) =>
    [
        m.M11, m.M21, m.M31, m.M41,
        m.M12, m.M22, m.M32, m.M42,
        m.M13, m.M23, m.M33, m.M43,
        m.M14, m.M24, m.M34, m.M44,
    ];

    private static int Align4(int n) => (n + 3) & ~3;
}
