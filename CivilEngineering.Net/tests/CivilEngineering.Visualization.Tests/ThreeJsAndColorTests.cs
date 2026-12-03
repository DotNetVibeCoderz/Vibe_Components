using System.Text.Json;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Scenes;
using CivilEngineering.Visualization.ThreeJs;

namespace CivilEngineering.Visualization.Tests;

public class ThreeJsTests
{
    [Fact]
    public void Export_IsObjectLoaderFormat4()
    {
        var scene = new Scene("Office");
        scene.Metadata["project"] = "Demo";
        var storey = scene.Add(new SceneNode("Level 1"));
        storey.AddChild("Wall", MeshBuilder.Box(Vec3.Zero, new Vec3(5, 0.2, 3)), Material.Concrete).WithMetadata("ifcType", "IfcWall");
        storey.AddChild("Column", MeshBuilder.Cylinder(0.2, 3), Material.Steel);

        using var doc = JsonDocument.Parse(ThreeJsExporter.Export(scene));
        var root = doc.RootElement;
        Assert.Equal("Object", root.GetProperty("metadata").GetProperty("type").GetString());
        Assert.StartsWith("4.", root.GetProperty("metadata").GetProperty("version").GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture));

        var geoIds = root.GetProperty("geometries").EnumerateArray().Select(g => g.GetProperty("uuid").GetString()).ToHashSet();
        var matIds = root.GetProperty("materials").EnumerateArray().Select(g => g.GetProperty("uuid").GetString()).ToHashSet();
        Assert.Equal(2, geoIds.Count);
        foreach (var m in root.GetProperty("materials").EnumerateArray())
            Assert.Equal("MeshStandardMaterial", m.GetProperty("type").GetString());
        foreach (var g in root.GetProperty("geometries").EnumerateArray())
        {
            Assert.Equal("BufferGeometry", g.GetProperty("type").GetString());
            var data = g.GetProperty("data");
            var pos = data.GetProperty("attributes").GetProperty("position");
            Assert.Equal(3, pos.GetProperty("itemSize").GetInt32());
            Assert.Equal(0, pos.GetProperty("array").GetArrayLength() % 3);
            Assert.Equal("Uint16Array", data.GetProperty("index").GetProperty("type").GetString());
        }

        var obj = root.GetProperty("object");
        Assert.Equal("Scene", obj.GetProperty("type").GetString());
        Assert.Equal("Demo", obj.GetProperty("userData").GetProperty("project").GetString());
        int meshes = 0;
        bool sawUserData = false;
        void Walk(JsonElement o)
        {
            Assert.Equal(16, o.GetProperty("matrix").GetArrayLength());
            if (o.GetProperty("type").GetString() == "Mesh")
            {
                meshes++;
                Assert.Contains(o.GetProperty("geometry").GetString(), geoIds);
                Assert.Contains(o.GetProperty("material").GetString(), matIds);
            }
            if (o.TryGetProperty("userData", out var ud) && ud.TryGetProperty("ifcType", out var t))
            {
                Assert.Equal("IfcWall", t.GetString());
                sawUserData = true;
            }
            if (o.TryGetProperty("children", out var ch)) foreach (var c in ch.EnumerateArray()) Walk(c);
        }
        Walk(obj);
        Assert.Equal(2, meshes);
        Assert.True(sawUserData);
    }

    [Fact]
    public void Export_IsDeterministic_AndUsesUint32ForLargeMeshes()
    {
        var scene = new Scene("Terrain");
        scene.Add("dem", MeshBuilder.HeightField(300, 300, 1, (i, j) => i * 0.01), Material.Ground);
        string a = ThreeJsExporter.Export(scene, new SceneExportOptions { CreaseAngleDegrees = 180 });
        string b = ThreeJsExporter.Export(scene, new SceneExportOptions { CreaseAngleDegrees = 180 });
        Assert.Equal(a, b);
        using var doc = JsonDocument.Parse(a);
        Assert.Equal("Uint32Array", doc.RootElement.GetProperty("geometries")[0].GetProperty("data").GetProperty("index").GetProperty("type").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("materials")[0].GetProperty("side").GetInt32());
    }
}

public class ColorMapTests
{
    [Fact]
    public void Viridis_Endpoints_AndMonotonicLuminance()
    {
        Assert.Equal(Rgba.FromHex("#440154"), ColorMap.Viridis.Map(0));
        Assert.Equal(Rgba.FromHex("#fde725"), ColorMap.Viridis.Map(1));
        Assert.Equal(ColorMap.Viridis.Map(1), ColorMap.Viridis.Map(7)); // clamped
        double prev = -1;
        for (int i = 0; i <= 100; i++)
        {
            double l = ColorMap.Viridis.Map(i / 100.0).Luminance;
            Assert.True(l >= prev - 1e-3, $"luminance not monotonic at {i}");
            prev = l;
        }
    }

    [Fact]
    public void CoolWarm_MidpointIsNeutral()
    {
        var mid = ColorMap.CoolWarm.Map(0.5);
        Assert.True(Math.Abs(mid.R - mid.G) < 12 && Math.Abs(mid.G - mid.B) < 12, mid.ToString());
        Assert.True(ColorMap.CoolWarm.IsDiverging);
        Assert.True(ColorMap.CoolWarm.Map(0).B > ColorMap.CoolWarm.Map(0).R);
        Assert.True(ColorMap.CoolWarm.Map(1).R > ColorMap.CoolWarm.Map(1).B);
    }

    [Fact]
    public void Turbo_And_Terrain_AreValid()
    {
        var lo = ColorMap.Turbo.Map(0);
        var hi = ColorMap.Turbo.Map(1);
        Assert.True(lo.B > lo.R || lo.R < 80);
        Assert.True(hi.R > hi.B);
        Assert.Equal(Rgba.White, ColorMap.Terrain.Map(1));
        Assert.Equal(33, ColorMap.Turbo.Stops.Count);
    }

    [Fact]
    public void ValueMapping_LegendStops_ByName()
    {
        Assert.Equal(ColorMap.Viridis.Map(0.5), ColorMap.Viridis.Map(15, 10, 20));
        var stops = ColorMap.Viridis.LegendStops(0, 100, 5);
        Assert.Equal([0, 25, 50, 75, 100], stops.Select(s => s.Value).ToArray());
        Assert.Equal(ColorMap.Viridis.Map(1), stops[^1].Color);
        Assert.Same(ColorMap.Turbo, ColorMap.ByName("TURBO"));
        Assert.Same(ColorMap.CoolWarm, ColorMap.ByName("coolwarm"));
        Assert.Throws<ArgumentException>(() => ColorMap.ByName("jet"));
        Assert.Equal(Rgba.Transparent, ColorMap.Viridis.Map(double.NaN));
        Assert.Equal(ColorMap.Viridis.Map(0), ColorMap.Viridis.Reversed().Map(1));
    }

    [Fact]
    public void Rgba_HexParsing()
    {
        Assert.Equal(new Rgba(255, 0, 0), Rgba.FromHex("#f00"));
        Assert.Equal(new Rgba(0x12, 0x34, 0x56, 0x78), Rgba.FromHex("12345678"));
        Assert.Equal("#123456", new Rgba(0x12, 0x34, 0x56).ToHex());
        Assert.Equal(0x123456, Rgba.FromRgbInt(0x123456).ToRgbInt());
        Assert.Throws<FormatException>(() => Rgba.FromHex("#12"));
        Assert.Throws<FormatException>(() => Rgba.FromHex("#zzzzzz"));
        Assert.Throws<ArgumentException>(() => new ColorMap("x", [new ColorStop(0, Rgba.Black)]));
        Assert.Equal(8, Palette.Categorical.Count);
    }
}

public class RasterTests
{
    [Fact]
    public void Png_RoundTrip()
    {
        var img = new RasterImage(37, 19);
        var rnd = new Random(42);
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
                img[x, y] = new Rgba((byte)rnd.Next(256), (byte)(x * 7), (byte)(y * 13), (byte)rnd.Next(256));
        var png = img.ToPng();
        Assert.Equal([137, 80, 78, 71, 13, 10, 26, 10], png[..8]);
        var back = RasterImage.DecodePng(png);
        Assert.Equal(img.Width, back.Width);
        Assert.Equal(img.Height, back.Height);
        Assert.True(img.Pixels.SequenceEqual(back.Pixels));
    }

    [Fact]
    public void Crc32_KnownValue()
    {
        Assert.Equal(0xAE426082u, RasterImage.Crc32("IEND"u8));
        Assert.Equal(0xCBF43926u, RasterImage.Crc32("123456789"u8));
        var png = new RasterImage(1, 1).ToPng();
        Assert.Equal([0xAE, 0x42, 0x60, 0x82], png[^4..]);
    }

    [Fact]
    public void Decode_RejectsCorruption()
    {
        var png = new RasterImage(4, 4).ToPng();
        png[20] ^= 0xFF; // inside IHDR data
        Assert.Throws<InvalidDataException>(() => RasterImage.DecodePng(png));
        Assert.Throws<InvalidDataException>(() => RasterImage.DecodePng(new byte[] { 1, 2, 3 }));
    }

    [Fact]
    public void FromGrid_MapsValues_NaNTransparent()
    {
        double[] v = [0, 1, double.NaN, -9999];
        var img = RasterImage.FromGrid(v, 2, 2, ColorMap.Viridis, noData: -9999);
        Assert.Equal(ColorMap.Viridis.Map(0), img[0, 0]);
        Assert.Equal(ColorMap.Viridis.Map(1), img[1, 0]);
        Assert.Equal(0, img[0, 1].A);
        Assert.Equal(0, img[1, 1].A);
        Assert.Throws<ArgumentException>(() => RasterImage.FromGrid(v, 3, 2));

        var shaded = img.ApplyShade([0, 0.5, 1, 1], 1);
        Assert.Equal(0, shaded[0, 0].R);
        var up = img.Upscale(3);
        Assert.Equal(6, up.Width);
        Assert.Equal(img[1, 0], up[5, 2]);
        Assert.StartsWith("data:image/png;base64,", img.ToPngDataUri());
    }

    [Fact]
    public void FromGrid2D_RowZeroIsTop()
    {
        var g = new double[,] { { 1, 1 }, { 0, 0 } };
        var img = RasterImage.FromGrid(g, ColorMap.Grayscale);
        Assert.Equal(Rgba.White, img[0, 0]);
        Assert.Equal(Rgba.Black, img[0, 1]);
    }
}
