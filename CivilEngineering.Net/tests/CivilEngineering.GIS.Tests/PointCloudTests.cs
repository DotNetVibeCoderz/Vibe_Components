using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.PointClouds;

namespace CivilEngineering.GIS.Tests;

public class PointCloudTests
{
    private static PointCloud Sample(int n = 1000)
    {
        var pos = new Vec3[n];
        var inten = new ushort[n];
        var cls = new byte[n];
        var rn = new byte[n];
        var nr = new byte[n];
        var gps = new double[n];
        var r = new ushort[n]; var g = new ushort[n]; var b = new ushort[n];
        for (int i = 0; i < n; i++)
        {
            pos[i] = new Vec3(700000 + i * 0.137, 9300000 + (i % 37) * 0.251, 12.345 + (i % 11) * 0.5);
            inten[i] = (ushort)(i * 13 % 65535);
            cls[i] = (byte)(i % 3 == 0 ? 2 : 5);
            rn[i] = (byte)(1 + i % 3);
            nr[i] = 3;
            gps[i] = 1000.5 + i * 1e-4;
            r[i] = (ushort)i; g[i] = (ushort)(2 * i); b[i] = (ushort)(3 * i);
        }
        return new PointCloud(pos, inten, cls, rn, nr, gps, (r, g, b));
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    [InlineData((byte)3)]
    public void Las_RoundTripAllPointFormats(byte format)
    {
        var src = Sample();
        using var ms = new MemoryStream();
        LasFile.Write(ms, src, format);
        int recLen = format switch { 0 => 20, 1 => 28, 2 => 26, _ => 34 };
        Assert.Equal(227 + src.Count * recLen, ms.Length); // LAS 1.2: 227-byte header, no VLRs
        ms.Position = 0;
        var dst = LasFile.Read(ms, out var h);
        Assert.Equal(1, h.VersionMajor);
        Assert.Equal(2, h.VersionMinor);
        Assert.Equal(format, h.PointFormat);
        Assert.Equal(src.Count, dst.Count);
        for (int i = 0; i < src.Count; i += 37)
        {
            Assert.True(src.Positions[i].ApproximatelyEquals(dst.Positions[i], 0.0005 + 1e-9));
            Assert.Equal(src.Intensity[i], dst.Intensity[i]);
            Assert.Equal(src.Classification[i], dst.Classification[i]);
            Assert.Equal(src.ReturnNumber[i], dst.ReturnNumber[i]);
            Assert.Equal(src.NumberOfReturns[i], dst.NumberOfReturns[i]);
        }
        Assert.Equal(format is 1 or 3, dst.GpsTime is not null);
        Assert.Equal(format is 2 or 3, dst.Colors is not null);
        if (dst.GpsTime is not null) Assert.Equal(src.GpsTime![500], dst.GpsTime[500]);
        if (dst.Colors is { } c) Assert.Equal((ushort)1500, c.Blue[500]);
        Assert.Equal(src.Bounds.Max.X, h.Max.X, 1e-9);
    }

    [Fact]
    public void Las_File_AndBadSignature()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ce_gis_{Guid.NewGuid():N}.las");
        try
        {
            LasFile.Write(path, Sample(50));
            var pc = LasFile.Read(path);
            Assert.Equal(50, pc.Count);
        }
        finally { File.Delete(path); }
        using var bad = new MemoryStream(new byte[300]);
        Assert.Throws<FormatException>(() => LasFile.Read(bad, out _));
    }

    [Fact]
    public void Xyz_ParseAndFormat()
    {
        const string text = "# survey\nX Y Z\n1 2 3\n4,5,6,100\n7\t8\t9\t200\t2\n";
        var pc = XyzFile.Parse(text);
        Assert.Equal(3, pc.Count);
        Assert.Equal(new Vec3(4, 5, 6), pc.Positions[1]);
        Assert.Equal((ushort)200, pc.Intensity[2]);
        Assert.Equal(LasClass.Ground, pc.Classification[2]);
        Assert.Equal(LasClass.Unclassified, pc.Classification[0]);
        var round = XyzFile.Parse(XyzFile.Format(pc));
        Assert.Equal(pc.Positions, round.Positions);
        Assert.Throws<FormatException>(() => XyzFile.Parse("1 2 3\n4 5\n"));
    }

    [Fact]
    public void VoxelDownsample_ReturnsCentroids()
    {
        var pts = new List<Vec3>();
        for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) for (int k = 0; k < 2; k++) pts.Add(new Vec3(0.1 + 0.2 * i, 0.1 + 0.2 * j, 0.1 + 0.2 * k));
        pts.Add(new Vec3(5.5, 5.5, 5.5));
        var down = PointCloudProcessing.VoxelDownsample(new PointCloud([.. pts]), 1.0);
        Assert.Equal(2, down.Count);
        Assert.Contains(down.Positions, p => p.ApproximatelyEquals(new Vec3(0.2, 0.2, 0.2), 1e-12));
    }

    /// <summary>A gently sloping 60 m × 60 m terrain sampled every 0.5 m with a 10 m × 10 m, 8 m high building and a few tree points.</summary>
    private static (PointCloud Cloud, bool[] IsGround) Scene()
    {
        var pos = new List<Vec3>();
        var truth = new List<bool>();
        for (double x = 0.25; x < 60; x += 0.5)
            for (double y = 0.25; y < 60; y += 0.5)
            {
                double ground = 50 + 0.02 * x + 0.01 * y + 0.03 * Math.Sin(x * 1.7) * Math.Cos(y * 1.3);
                bool inBuilding = x is > 20 and < 30 && y is > 20 and < 30;
                if (inBuilding) { pos.Add(new Vec3(x, y, ground + 8)); truth.Add(false); }
                else { pos.Add(new Vec3(x, y, ground)); truth.Add(true); }
                if (!inBuilding && (int)(x * 2) % 23 == 0 && (int)(y * 2) % 17 == 0)
                {
                    pos.Add(new Vec3(x + 0.1, y + 0.1, ground + 6)); // tree canopy return
                    truth.Add(false);
                }
            }
        return (new PointCloud([.. pos]), [.. truth]);
    }

    [Fact]
    public void Pmf_SeparatesBuildingAndTreesFromGround()
    {
        var (cloud, truth) = Scene();
        var classified = PointCloudProcessing.ClassifyGroundPmf(cloud, new PmfOptions(CellSize: 1, MaxWindowSize: 20, Slope: 0.15, InitialDistance: 0.3, MaxDistance: 2.5));
        int groundOk = 0, groundTotal = 0, objectOk = 0, objectTotal = 0;
        for (int i = 0; i < cloud.Count; i++)
        {
            bool g = classified.Classification[i] == LasClass.Ground;
            if (truth[i]) { groundTotal++; if (g) groundOk++; }
            else { objectTotal++; if (!g) objectOk++; }
        }
        Assert.True(groundOk > 0.97 * groundTotal, $"ground recall {groundOk}/{groundTotal}");
        Assert.Equal(objectTotal, objectOk); // every roof and canopy point rejected
    }

    [Fact]
    public void GridMinimum_RejectsSmallObjectsButNotLargeRoofs()
    {
        var (cloud, truth) = Scene();
        var classified = PointCloudProcessing.ClassifyGroundGridMinimum(cloud, 2.0, 0.3);
        int treeCorrect = 0, trees = 0;
        for (int i = 0; i < cloud.Count; i++)
        {
            var p = cloud.Positions[i];
            bool roof = p.X is > 20 and < 30 && p.Y is > 20 and < 30;
            if (!truth[i] && !roof) { trees++; if (classified.Classification[i] != LasClass.Ground) treeCorrect++; }
        }
        Assert.True(trees > 0);
        Assert.Equal(trees, treeCorrect);
    }

    [Fact]
    public void DsmDtmAndHeightAboveGround()
    {
        var (cloud, _) = Scene();
        var classified = PointCloudProcessing.ClassifyGroundPmf(cloud, new PmfOptions(CellSize: 1, MaxWindowSize: 20, Slope: 0.15));
        var dsm = PointCloudProcessing.ToDsm(classified, 1);
        var dtm = PointCloudProcessing.ToDtm(classified, 1);
        Assert.Equal(60, dsm.Columns);
        double groundAtCentre = 50 + 0.02 * 25 + 0.01 * 25;
        Assert.Equal(groundAtCentre + 8, dsm.Sample(25, 25)!.Value, 0.1);
        Assert.Equal(groundAtCentre, dtm.Sample(25, 25)!.Value, 0.15); // interpolated under the roof
        var ndsm = PointCloudProcessing.HeightAboveGround(classified, 1);
        Assert.Equal(8, ndsm.Sample(25, 25)!.Value, 0.2);
        var density = PointCloudProcessing.Rasterize(cloud, 1, CellAggregation.Count);
        Assert.Equal(4f, density[5, 5]);
        Assert.Throws<ArgumentException>(() => PointCloudProcessing.ToDtm(new PointCloud([new Vec3(0, 0, 0)]), 1));
    }

    [Fact]
    public void Subset_WhereClass_AndHistogram()
    {
        var pc = Sample(30);
        var ground = pc.WhereClass(LasClass.Ground);
        Assert.Equal(10, ground.Count);
        Assert.NotNull(ground.GpsTime);
        Assert.Equal(10, pc.ClassHistogram()[LasClass.Ground]);
        Assert.Throws<ArgumentException>(() => new PointCloud(new Vec3[2], new ushort[3]));
    }
}
