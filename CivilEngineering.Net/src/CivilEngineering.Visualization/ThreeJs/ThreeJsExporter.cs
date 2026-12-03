using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Visualization.Gltf;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Visualization.ThreeJs;

/// <summary>
/// Exports a <see cref="Scene"/> as Three.js "JSON Object Scene format 4" (the format written by
/// <c>Object3D.toJSON()</c> and read by <c>THREE.ObjectLoader.parse()</c>): <c>BufferGeometry</c> with
/// float32 position/normal attributes and an index, <c>MeshStandardMaterial</c>, and an
/// <c>Object3D</c>/<c>Group</c>/<c>Mesh</c> hierarchy whose node metadata becomes <c>userData</c>.
/// UUIDs are deterministic so repeated exports are byte-identical.
/// </summary>
public static class ThreeJsExporter
{
    /// <summary>Returns the ObjectLoader JSON document as a string.</summary>
    /// <param name="scene">Scene to export.</param>
    /// <param name="options">Export options (Y-up conversion, recentering, crease angle).</param>
    /// <param name="indented">Pretty-print the JSON (larger output).</param>
    public static string Export(Scene scene, SceneExportOptions? options = null, bool indented = false) =>
        Encoding.UTF8.GetString(ExportUtf8(scene, options, indented));

    /// <summary>Returns the ObjectLoader JSON document as UTF-8 bytes.</summary>
    public static byte[] ExportUtf8(Scene scene, SceneExportOptions? options = null, bool indented = false)
    {
        var p = PreparedScene.Prepare(scene, options ?? SceneExportOptions.Default);
        string seed = scene.Name;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
        {
            w.WriteStartObject();
            w.WriteStartObject("metadata");
            w.WriteNumber("version", 4.6);
            w.WriteString("type", "Object");
            w.WriteString("generator", Core.FrameworkInfo.Generator);
            w.WriteEndObject();

            w.WriteStartArray("geometries");
            for (int g = 0; g < p.Geometries.Count; g++)
            {
                var geo = p.Geometries[g];
                w.WriteStartObject();
                w.WriteString("uuid", Uuid(seed, "geometry", g));
                w.WriteString("type", "BufferGeometry");
                w.WriteStartObject("data");
                w.WriteStartObject("attributes");
                WriteFloatAttribute(w, "position", geo.Positions);
                WriteFloatAttribute(w, "normal", geo.Normals);
                w.WriteEndObject();
                w.WriteStartObject("index");
                bool small = geo.VertexCount <= ushort.MaxValue;
                w.WriteString("type", small ? "Uint16Array" : "Uint32Array");
                w.WriteStartArray("array");
                foreach (uint i in geo.Indices) w.WriteNumberValue(i);
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteStartObject("boundingSphere");
                var c = new Vec3((geo.Min[0] + geo.Max[0]) * 0.5, (geo.Min[1] + geo.Max[1]) * 0.5, (geo.Min[2] + geo.Max[2]) * 0.5);
                w.WriteStartArray("center");
                w.WriteNumberValue(c.X); w.WriteNumberValue(c.Y); w.WriteNumberValue(c.Z);
                w.WriteEndArray();
                w.WriteNumber("radius", Vec3.Distance(c, new Vec3(geo.Max[0], geo.Max[1], geo.Max[2])));
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("materials");
            for (int m = 0; m < p.Materials.Count; m++)
            {
                var mat = p.Materials[m];
                w.WriteStartObject();
                w.WriteString("uuid", Uuid(seed, "material", m));
                w.WriteString("type", "MeshStandardMaterial");
                w.WriteString("name", mat.Name);
                w.WriteNumber("color", mat.BaseColor.ToRgbInt());
                w.WriteNumber("roughness", Math.Clamp(mat.Roughness, 0, 1));
                w.WriteNumber("metalness", Math.Clamp(mat.Metallic, 0, 1));
                w.WriteNumber("emissive", 0);
                w.WriteNumber("opacity", Math.Round(mat.EffectiveOpacity, 6));
                w.WriteBoolean("transparent", mat.IsTransparent);
                w.WriteBoolean("depthWrite", !mat.IsTransparent);
                w.WriteNumber("side", mat.DoubleSided ? 2 : 0); // THREE.FrontSide = 0, DoubleSide = 2
                w.WriteBoolean("flatShading", false);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WritePropertyName("object");
            WriteObject(w, p, p.Root, seed, isScene: true);
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    /// <summary>Writes the ObjectLoader JSON to a file.</summary>
    public static void Save(Scene scene, string path, SceneExportOptions? options = null, bool indented = false) =>
        File.WriteAllBytes(path, ExportUtf8(scene, options, indented));

    private static void WriteObject(Utf8JsonWriter w, PreparedScene p, int index, string seed, bool isScene)
    {
        var n = p.Nodes[index];
        w.WriteStartObject();
        w.WriteString("uuid", Uuid(seed, "object", index));
        w.WriteString("type", isScene ? "Scene" : n.Geometry >= 0 ? "Mesh" : "Group");
        w.WriteString("name", n.Name);
        if (!n.Visible) w.WriteBoolean("visible", false);
        w.WriteStartArray("matrix"); // Matrix4.elements, column-major
        foreach (double v in GltfWriter.ColumnMajor(index == p.Root ? p.RootMatrix : n.Matrix)) w.WriteNumberValue(v);
        w.WriteEndArray();
        w.WriteBoolean("matrixAutoUpdate", true);
        if (n.Geometry >= 0)
        {
            w.WriteString("geometry", Uuid(seed, "geometry", n.Geometry));
            w.WriteString("material", Uuid(seed, "material", n.Material));
            w.WriteBoolean("castShadow", true);
            w.WriteBoolean("receiveShadow", true);
        }
        var meta = isScene ? Merge(p.SceneMetadata, n.Metadata) : n.Metadata;
        if (meta is { Count: > 0 })
        {
            w.WritePropertyName("userData");
            MetadataJson.WriteObject(w, meta);
        }
        if (n.Children.Count > 0)
        {
            w.WriteStartArray("children");
            foreach (int c in n.Children) WriteObject(w, p, c, seed, isScene: false);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static IReadOnlyDictionary<string, object?>? Merge(IReadOnlyDictionary<string, object?>? a, IReadOnlyDictionary<string, object?>? b)
    {
        if (a is not { Count: > 0 }) return b;
        if (b is not { Count: > 0 }) return a;
        var d = new Dictionary<string, object?>(b);
        foreach (var (k, v) in a) d[k] = v;
        return d;
    }

    private static void WriteFloatAttribute(Utf8JsonWriter w, string name, float[] data)
    {
        w.WriteStartObject(name);
        w.WriteNumber("itemSize", 3);
        w.WriteString("type", "Float32Array");
        w.WriteStartArray("array");
        foreach (float f in data) w.WriteNumberValue(f);
        w.WriteEndArray();
        w.WriteBoolean("normalized", false);
        w.WriteEndObject();
    }

    /// <summary>Deterministic RFC 4122-shaped (version 5 style) UUID from a seed, kind and index.</summary>
    private static string Uuid(string seed, string kind, int index)
    {
        Span<byte> hash = stackalloc byte[20];
        SHA1.HashData(Encoding.UTF8.GetBytes($"{seed}/{kind}/{index}"), hash);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash[..16], bigEndian: true).ToString().ToUpperInvariant();
    }
}
