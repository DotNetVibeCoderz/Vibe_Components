using System.Buffers.Binary;
using System.Text.Json;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Gltf;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Visualization.Tests;

public class GltfTests
{
    private static Scene BoxScene(Vec3 min, Vec3 size, SceneNode? extra = null)
    {
        var scene = new Scene("Test");
        var node = scene.Add("Wall-1", MeshBuilder.Box(min, size), Material.Concrete);
        node.WithMetadata("GlobalId", "2O2Fr$t4X7Zf8NOew3FLOH").WithMetadata("Storey", 2).WithMetadata("IsExternal", true);
        if (extra is not null) scene.Add(extra);
        return scene;
    }

    [Fact]
    public void Glb_RoundTrip_PreservesVolumeAndMetadata()
    {
        var scene = BoxScene(new Vec3(1, 2, 3), new Vec3(2, 3, 4));
        var glb = GltfWriter.WriteGlb(scene);
        var model = GltfReader.Read(glb);

        Assert.Equal("2.0", model.Version);
        var meshes = model.WorldMeshes().ToList();
        Assert.Single(meshes);
        Assert.Equal(24.0, meshes[0].WorldMesh.Volume, 4);
        var extras = meshes[0].Node.Extras;
        Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", extras["GlobalId"]);
        Assert.Equal(2L, extras["Storey"]);
        Assert.Equal(true, extras["IsExternal"]);
    }

    [Fact]
    public void Gltf_EmbeddedBuffer_RoundTrip()
    {
        var scene = BoxScene(Vec3.Zero, new Vec3(1, 1, 1));
        string json = GltfWriter.WriteGltf(scene);
        Assert.Contains("data:application/octet-stream;base64,", json);
        var model = GltfReader.ReadGltf(json);
        Assert.Equal(1.0, model.WorldMeshes().Single().WorldMesh.Volume, 5);
        Assert.Equal(model.BufferLengths[0], Convert.FromBase64String(JsonDocument.Parse(json).RootElement.GetProperty("buffers")[0].GetProperty("uri").GetString()!.Split(',')[1]).Length);
    }

    [Fact]
    public void Glb_HeaderAndChunks_AreSpecValid()
    {
        var glb = GltfWriter.WriteGlb(BoxScene(Vec3.Zero, new Vec3(1, 2, 3)));
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(glb));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(4)));
        Assert.Equal((uint)glb.Length, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(8)));
        int jsonLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12));
        Assert.Equal(0x4E4F534Au, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(16)));
        Assert.Equal(0, jsonLen % 4);
        int binHeader = 20 + jsonLen;
        int binLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(binHeader));
        Assert.Equal(0x004E4942u, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(binHeader + 4)));
        Assert.Equal(0, binLen % 4);
        Assert.Equal(glb.Length, binHeader + 8 + binLen);
        // JSON chunk is parseable including trailing space padding.
        using var doc = JsonDocument.Parse(glb.AsMemory(20, jsonLen));
        Assert.Equal("2.0", doc.RootElement.GetProperty("asset").GetProperty("version").GetString());
    }

    [Fact]
    public void Accessors_MinMax_Alignment_AndByteLength()
    {
        var scene = BoxScene(new Vec3(-1, -2, -3), new Vec3(2, 4, 6));
        scene.Add("Sphere", MeshBuilder.Sphere(new Vec3(5, 5, 5), 1), Material.Steel);
        var model = GltfReader.Read(GltfWriter.WriteGlb(scene));

        foreach (var v in model.BufferViews)
        {
            Assert.Equal(0, v.ByteOffset % 4);
            Assert.True(v.ByteOffset + v.ByteLength <= model.BufferLengths[v.Buffer]);
        }
        int maxEnd = model.BufferViews.Max(v => v.ByteOffset + ((v.ByteLength + 3) & ~3));
        Assert.Equal(model.BufferLengths[0], maxEnd);

        foreach (var mesh in model.Meshes)
            foreach (var prim in mesh.Primitives)
            {
                // Locate the POSITION accessor for this primitive by matching count among VEC3 accessors with min/max.
                var acc = model.Accessors.First(a => a.Min is not null && a.Count == prim.Positions.Count &&
                    Math.Abs(a.Min![0] - prim.Positions.Min(p => p.X)) < 1e-6);
                Assert.Equal(prim.Positions.Min(p => p.X), acc.Min![0], 6);
                Assert.Equal(prim.Positions.Min(p => p.Y), acc.Min[1], 6);
                Assert.Equal(prim.Positions.Min(p => p.Z), acc.Min[2], 6);
                Assert.Equal(prim.Positions.Max(p => p.X), acc.Max![0], 6);
                Assert.Equal(prim.Positions.Max(p => p.Y), acc.Max[1], 6);
                Assert.Equal(prim.Positions.Max(p => p.Z), acc.Max[2], 6);
            }
    }

    [Fact]
    public void YUpConversion_MapsZUpPointToXZNegY()
    {
        var scene = new Scene("Y");
        var mesh = new Mesh([new Vec3(1, 2, 3), new Vec3(2, 2, 3), new Vec3(1, 3, 3)], [0, 1, 2]);
        scene.Add("tri", mesh);
        var model = GltfReader.Read(GltfWriter.WriteGlb(scene));
        var world = model.WorldMeshes().Single().WorldMesh;
        Assert.Contains(world.Vertices, v => v.ApproximatelyEquals(new Vec3(1, 3, -2), 1e-5));
        Assert.Contains(world.Vertices, v => v.ApproximatelyEquals(new Vec3(1, 3, -3), 1e-5));

        var noConvert = GltfReader.Read(GltfWriter.WriteGlb(scene, new SceneExportOptions { ConvertToYUp = false }));
        Assert.Contains(noConvert.WorldMeshes().Single().WorldMesh.Vertices, v => v.ApproximatelyEquals(new Vec3(1, 2, 3), 1e-5));
    }

    [Fact]
    public void AutoRecenter_UtmCoordinates_PreservesWorldPositions()
    {
        var min = new Vec3(500_123.456, 9_200_456.789, 12.345);
        var scene = new Scene("UTM");
        scene.Add("box", MeshBuilder.Box(min, new Vec3(10, 20, 5)));
        var opts = new SceneExportOptions { ConvertToYUp = false };
        var glb = GltfWriter.WriteGlb(scene, opts);
        var model = GltfReader.Read(glb);

        using var doc = JsonDocument.Parse(model.Json);
        var root = doc.RootElement.GetProperty("nodes")[model.SceneRoots[0]];
        var t = root.GetProperty("translation");
        Assert.True(t[0].GetDouble() > 500_000);
        Assert.True(t[1].GetDouble() > 9_000_000);

        // Positions stored in floats are small.
        foreach (var acc in model.Accessors.Where(a => a.Max is not null))
            Assert.True(acc.Max!.All(v => Math.Abs(v) < 100));

        var world = model.WorldMeshes().Single().WorldMesh;
        var b = world.Bounds;
        Assert.True(b.Min.ApproximatelyEquals(min, 0.01), b.Min.ToString());
        Assert.True(b.Max.ApproximatelyEquals(min + new Vec3(10, 20, 5), 0.01));
    }

    [Fact]
    public void Recenter_None_KeepsCoordinates()
    {
        var scene = new Scene("UTM");
        scene.Add("box", MeshBuilder.Box(new Vec3(500_000, 0, 0), new Vec3(1, 1, 1)));
        var model = GltfReader.Read(GltfWriter.WriteGlb(scene, new SceneExportOptions { Recenter = RecenterMode.None, ConvertToYUp = false }));
        Assert.Contains(model.Accessors, a => a.Max is not null && a.Max[0] > 499_999);
    }

    [Fact]
    public void Instancing_ReusesMesh_WhenNotBaked()
    {
        var mesh = MeshBuilder.Box(Vec3.Zero, new Vec3(1, 1, 1));
        var scene = new Scene("Inst");
        for (int i = 0; i < 5; i++)
            scene.Add(new SceneNode($"c{i}", mesh, Material.Steel) { Transform = Mat4.Translation(new Vec3(i * 3, 0, 0)) });
        var model = GltfReader.Read(GltfWriter.WriteGlb(scene));
        Assert.Single(model.Meshes);
        Assert.Equal(5, model.WorldMeshes().Count());
        var xs = model.WorldMeshes().Select(m => m.WorldMesh.Bounds.Min.X).OrderBy(x => x).ToArray();
        Assert.Equal([0, 3, 6, 9, 12], xs.Select(x => Math.Round(x, 4)).ToArray());

        var baked = GltfReader.Read(GltfWriter.WriteGlb(scene, new SceneExportOptions { BakeTransforms = true }));
        Assert.Equal(5, baked.Meshes.Count);
    }

    [Fact]
    public void Indices_Uint16_Or_Uint32()
    {
        var small = GltfReader.Read(GltfWriter.WriteGlb(BoxScene(Vec3.Zero, Vec3.One)));
        Assert.Contains(small.Accessors, a => a.ComponentType == 5123);

        var big = MeshBuilder.HeightField(300, 300, 1, (i, j) => Math.Sin(i * 0.1) * Math.Cos(j * 0.1));
        var scene = new Scene("Big");
        scene.Add("terrain", big);
        var model = GltfReader.Read(GltfWriter.WriteGlb(scene, new SceneExportOptions { CreaseAngleDegrees = 180 }));
        Assert.Contains(model.Accessors, a => a.ComponentType == 5125);
        Assert.Equal(big.TriangleCount, model.Meshes[0].Primitives[0].Indices.Count / 3);
    }

    [Fact]
    public void CreaseNormals_BoxIsFaceted_SphereIsSmooth()
    {
        var boxModel = GltfReader.Read(GltfWriter.WriteGlb(BoxScene(Vec3.Zero, Vec3.One)));
        var prim = boxModel.Meshes[0].Primitives[0];
        Assert.Equal(24, prim.Positions.Count);
        Assert.NotNull(prim.Normals);
        foreach (var n in prim.Normals!) Assert.Equal(1.0, n.Length, 4);

        var sphere = MeshBuilder.Sphere(Vec3.Zero, 1, 24, 12);
        var scene = new Scene("S");
        scene.Add("s", sphere);
        var sModel = GltfReader.Read(GltfWriter.WriteGlb(scene));
        Assert.True(sModel.Meshes[0].Primitives[0].Positions.Count <= sphere.Vertices.Count);
    }

    [Fact]
    public void Materials_TransparentAndDoubleSided()
    {
        var scene = new Scene("M");
        scene.Add("glass", MeshBuilder.Box(Vec3.Zero, Vec3.One), Material.Glass);
        var model = GltfReader.Read(GltfWriter.WriteGlb(scene));
        var m = model.Materials.Single();
        Assert.Equal("BLEND", m.AlphaMode);
        Assert.True(m.DoubleSided);
        Assert.Equal(0.35, m.BaseColorFactor[3], 4);
    }

    [Fact]
    public void Hierarchy_Transforms_Compose()
    {
        var scene = new Scene("H");
        var group = scene.Add(new SceneNode("storey") { Transform = Mat4.Translation(new Vec3(0, 0, 3)) });
        group.AddChild("box", MeshBuilder.Box(Vec3.Zero, Vec3.One)).Transform = Mat4.Translation(new Vec3(10, 0, 0));
        var model = GltfReader.Read(GltfWriter.WriteGlb(scene, new SceneExportOptions { ConvertToYUp = false }));
        var b = model.WorldMeshes().Single().WorldMesh.Bounds;
        Assert.True(b.Min.ApproximatelyEquals(new Vec3(10, 0, 3), 1e-5));
        var back = model.ToScene();
        Assert.Equal(1, back.Statistics.MeshNodes);
    }

    [Fact]
    public void EmptyScene_WritesValidGlb()
    {
        var model = GltfReader.Read(GltfWriter.WriteGlb(new Scene("Empty")));
        Assert.Empty(model.Meshes);
        Assert.Single(model.SceneRoots);
    }

    [Fact]
    public void Save_ByExtension()
    {
        var dir = Directory.CreateTempSubdirectory("cevis");
        var scene = BoxScene(Vec3.Zero, Vec3.One);
        GltfWriter.Save(scene, Path.Combine(dir.FullName, "a.glb"));
        GltfWriter.Save(scene, Path.Combine(dir.FullName, "a.gltf"));
        Assert.Equal(1.0, GltfReader.Load(Path.Combine(dir.FullName, "a.glb")).WorldMeshes().Single().WorldMesh.Volume, 5);
        Assert.Equal(1.0, GltfReader.Load(Path.Combine(dir.FullName, "a.gltf")).WorldMeshes().Single().WorldMesh.Volume, 5);
        Assert.Throws<ArgumentException>(() => GltfWriter.Save(scene, Path.Combine(dir.FullName, "a.obj")));
    }

    [Fact]
    public void Reader_RejectsCorruptGlb()
    {
        var glb = GltfWriter.WriteGlb(BoxScene(Vec3.Zero, Vec3.One));
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(8), 5);
        Assert.Throws<InvalidDataException>(() => GltfReader.Read(glb));
    }

    [Fact]
    public void SceneNode_RejectsCyclesAndDoubleParent()
    {
        var a = new SceneNode("a");
        var b = a.AddChild("b");
        Assert.Throws<InvalidOperationException>(() => b.Add(a));
        var c = new SceneNode("c");
        Assert.Throws<InvalidOperationException>(() => c.Add(b));
    }

    [Fact]
    public void Rgba_LinearRoundTrip()
    {
        var c = Rgba.FromHex("#3d85c6");
        var (r, g, b, a) = c.ToLinear();
        Assert.Equal(c, Rgba.FromLinear(r, g, b, a));
    }
}
