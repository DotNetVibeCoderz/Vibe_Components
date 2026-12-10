using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using OilGas.Exploration;
using Xunit;

namespace OilGas.Subsurface.Tests;

public class ZgyTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"oilgas-zgy-{Guid.NewGuid():N}.zgy");

    private static SeismicVolume MakeVolume(int ni, int nj, int nk, int seed = 7)
    {
        var v = new SeismicVolume(ni, nj, nk) { SampleIntervalMs = 4, StartTimeMs = 100 };
        var rng = new Random(seed);
        for (int i = 0; i < ni; i++)
            for (int j = 0; j < nj; j++)
                for (int k = 0; k < nk; k++)
                    v[i, j, k] = (float)(1000 * Math.Sin(0.07 * i + 0.11 * j) * Math.Cos(0.05 * k) + rng.NextDouble());
        for (int i = 0; i < ni; i++) v.Inlines[i] = 1000 + 2 * i;
        for (int j = 0; j < nj; j++) v.Crosslines[j] = 500 + j;
        v.Geometry = SurveyGeometry.FromParameters(500_000, 9_900_000, 1000, 500, 30, 25, 12.5);
        return v;
    }

    [Fact]
    public void Layout_LodSizes_LutOffsets_And_LookupIndex_Match_OpenZgy()
    {
        // Empty-v3.zgy (OpenZGY test data): 181×241×169 → bricks (3,4,3), (2,2,2), (1,1,1); 45 bricks, 17 alpha tiles.
        var lods = ZgyLayout.LodBrickCounts([181, 241, 169], [64, 64, 64]);
        Assert.Equal(3, lods.Count);
        Assert.Equal([3, 4, 3], lods[0]);
        Assert.Equal([2, 2, 2], lods[1]);
        Assert.Equal([1, 1, 1], lods[2]);
        var b = ZgyLayout.LutOffsets(lods, alpha: false);
        Assert.Equal([9L, 1, 0, 45], b);
        var a = ZgyLayout.LutOffsets(lods, alpha: true);
        Assert.Equal([5L, 1, 0, 17], a);
        // i fastest, then j, then k (OpenZGY LookupTable::_getLookupIndex)
        Assert.Equal(9 + 1 + 3 * 2 + 12 * 1, ZgyLayout.LookupIndex(1, 2, 1, 0, lods, b));
        Assert.Equal(0, ZgyLayout.LookupIndex(0, 0, 0, 2, lods, b));
        Assert.Throws<ArgumentOutOfRangeException>(() => ZgyLayout.LookupIndex(3, 0, 0, 0, lods, b));
        Assert.Equal([91, 121, 85], ZgyLayout.LodSurveySize([181, 241, 169], 1));
    }

    [Fact]
    public void ConstantEntries_Encode_Decode_And_Scaling()
    {
        ulong e = ZgyLayout.EncodeConstant(-5, ZgyDataType.Int8);
        Assert.Equal(0x80000000000000FBUL, e);
        var info = ZgyLayout.DecodeEntry(e, ZgyDataType.Int8);
        Assert.Equal(ZgyBrickStatus.Constant, info.Status);
        Assert.Equal(-5, info.ConstantStorage);
        Assert.Equal(-1234, ZgyLayout.DecodeEntry(ZgyLayout.EncodeConstant(-1234, ZgyDataType.Int16), ZgyDataType.Int16).ConstantStorage);
        Assert.Equal(2.5, ZgyLayout.DecodeEntry(ZgyLayout.EncodeConstant(2.5, ZgyDataType.Float32), ZgyDataType.Float32).ConstantStorage);
        Assert.Equal(ZgyBrickStatus.Constant, ZgyLayout.DecodeEntry(1, ZgyDataType.Int8).Status); // v1 "all zero"
        Assert.Equal(ZgyBrickStatus.Missing, ZgyLayout.DecodeEntry(0, ZgyDataType.Int8).Status);
        Assert.Equal(ZgyBrickStatus.Compressed, ZgyLayout.DecodeEntry(0xC000000000001000UL, ZgyDataType.Int8).Status);
        Assert.Equal(ZgyBrickStatus.Normal, ZgyLayout.DecodeEntry(0x40000, ZgyDataType.Int8).Status);
        // storagetofloat: -128 → lo, 127 → hi
        var (s, c) = ZgyLayout.StorageToFloat(ZgyDataType.Int8, -28, 227);
        Assert.Equal(-28, -128 * s + c, 4);
        Assert.Equal(227, 127 * s + c, 4);
        Assert.Equal((1.0, 0.0), ZgyLayout.StorageToFloat(ZgyDataType.Float32, -1, 1));
        Assert.Equal((1.0, 0.0), ZgyLayout.StorageToFloat(ZgyDataType.Int16, 5, 5)); // bad range → identity (_fix_codingrange)
        Assert.Equal(0, ZgyLayout.DefaultStorage(ZgyDataType.Int8, 1, 0));
    }

    [Fact]
    public void Writer_Header_Bytes_Follow_OpenZgy_Structs()
    {
        var vol = MakeVolume(70, 65, 66);
        var path = TempFile();
        try
        {
            ZgyWriter.Write(path, vol, new ZgyWriterOptions { DataType = ZgyDataType.Int16, CodingRange = (-1100, 1100) });
            var b = File.ReadAllBytes(path);
            Assert.True(b.AsSpan(0, 4).SequenceEqual("VBS\0"u8));
            Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4)));
            Assert.Equal(0, b[8]);                                       // 1-byte OffsetHeader
            const int ih = 9;
            Assert.Equal(64, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(ih)));
            Assert.Equal(2, b[ih + 12]);                                  // datatype int16
            Assert.Equal(-1100f, BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(ih + 13)));
            Assert.Equal(1000f, BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(ih + 70))); // orig[0]
            Assert.Equal(2f, BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(ih + 82)));    // inc[0]
            Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(ih + 78)));  // orig[2]
            Assert.Equal(70, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(ih + 94)));
            Assert.Equal(66, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(ih + 102)));
            Assert.Equal(70, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(ih + 118)));  // cursize = size
            Assert.Equal(70L * 65 * 66, BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(ih + 130))); // scnt
            Assert.Equal(3, b[ih + 186]);                                 // gdef FourPoint
            Assert.Equal(1000f, BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(ih + 219))); // gpiline[0]
            Assert.Equal(1138f, BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(ih + 223))); // gpiline[1] = last inline
            Assert.Equal(500_000.0, BinaryPrimitives.ReadDoubleLittleEndian(b.AsSpan(ih + 251)), 6);
            Assert.Equal(2, b[ih + 324]);                                 // vdim SeismicTWT
            uint sl = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(ih + 333));
            Assert.Equal(1u + 1 + 1 + 2 + 3, sl);                         // "", "", "", "m", "ms"
            int hist = ih + ZgyInfoHeader.Size + (int)sl;
            Assert.Equal(70L * 65 * 66, BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(hist)));
            // LODs (2,2,2),(1,1,1): alpha 4+1, bricks 8+1
            int lut = hist + ZgyHistogram.Size + 5 * 8;
            ulong first = BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(lut + 8)); // brick (0,0,0) LOD 0
            long brickBytes = 64L * 64 * 64 * 2;
            Assert.Equal(brickBytes, (long)first);                        // header padded to one brick
            Assert.Equal(0, b.Length % brickBytes);
            Assert.Equal(brickBytes * (1 + 9), b.Length);
            Assert.All(b.AsSpan(lut + 9 * 8, (int)brickBytes - (lut + 9 * 8)).ToArray(), x => Assert.Equal(0, x));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RoundTrip_Float32_ThreeBricksPerAxis_Volume_Slices_Geometry()
    {
        var vol = MakeVolume(150, 140, 130); // 3 bricks per axis with partial edge bricks
        var path = TempFile();
        try
        {
            ZgyWriter.Write(path, vol);
            using var r = new ZgyReader(path);
            Assert.Equal(3u, r.Version);
            Assert.Equal(ZgyDataType.Float32, r.DataType);
            Assert.Equal((150, 140, 130), (r.InlineCount, r.CrosslineCount, r.SampleCount));
            Assert.Equal([3, 3, 3], r.LodBrickCounts[0]);
            Assert.Equal(3, r.LodCount);
            Assert.Equal("ms", r.Info.VerticalUnitName);
            Assert.False(r.HasCompressedBricks);
            var back = r.ReadVolume();
            Assert.Equal(vol.Data, back.Data);
            Assert.Equal(vol.Inlines, back.Inlines);
            Assert.Equal(vol.Crosslines, back.Crosslines);
            Assert.Equal(4, back.SampleIntervalMs);
            Assert.Equal(100, back.StartTimeMs);
            // slices vs full volume
            Assert.Equal(vol.InlineSlice(77), r.ReadInline(77));
            Assert.Equal(vol.CrosslineSlice(129), r.ReadCrossline(129));
            Assert.Equal(vol.TimeSlice(64), r.ReadTimeSlice(64));
            Assert.Equal(vol.Trace(149, 0).ToArray(), r.ReadTrace(149, 0));
            var box = r.ReadRegion(60, 60, 60, 10, 9, 8);
            for (int i = 0; i < 10; i++) for (int j = 0; j < 9; j++) for (int k = 0; k < 8; k++)
                Assert.Equal(vol[60 + i, 60 + j, 60 + k], box[(i * 9 + j) * 8 + k]);
            // statistics in the header
            Assert.Equal(vol.Data.Length, r.Info.StatCount);
            Assert.Equal(vol.Data.Min(), r.Info.StatMin);
            Assert.Equal(vol.Data.Max(), r.Info.StatMax);
            Assert.Equal(vol.Data.Length, r.Histogram.Bins.Sum());
            // geometry: corners and transform
            var g = r.Geometry!;
            Assert.NotNull(g);
            var (x, y) = vol.Geometry!.ToWorld(1010, 520);
            var (x2, y2) = g.ToWorld(1010, 520);
            Assert.Equal(x, x2, 3);
            Assert.Equal(y, y2, 3);
            Assert.Equal(vol.Geometry.InlineAzimuthDeg, g.InlineAzimuthDeg, 6);
            Assert.Equal((1000.0, 500.0), r.AnnotationCorners[0]);
            Assert.Equal((1298.0, 500.0), r.AnnotationCorners[1]);
            Assert.Equal((1000.0, 639.0), r.AnnotationCorners[2]);
            var wc = vol.Geometry.ToWorld(1298, 639);
            Assert.Equal(wc.X, r.WorldCorners[3].X, 3);
            Assert.Equal(wc.Y, r.WorldCorners[3].Y, 3);
            Assert.NotNull(back.Geometry);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(ZgyDataType.Int8)]
    [InlineData(ZgyDataType.Int16)]
    public void RoundTrip_Integer_Storage_Scales_To_Float(ZgyDataType dt)
    {
        var vol = MakeVolume(66, 70, 65);
        var path = TempFile();
        try
        {
            ZgyWriter.Write(path, vol, new ZgyWriterOptions { DataType = dt, CodingRange = (-1200, 1200) });
            using var r = new ZgyReader(path);
            Assert.Equal(dt, r.DataType);
            double step = 2400.0 / (dt == ZgyDataType.Int8 ? 255 : 65535);
            Assert.Equal(step, r.StorageSlope, 9);
            Assert.Equal(-1200, r.StorageToFloat(dt == ZgyDataType.Int8 ? -128 : -32768), 3);
            Assert.Equal(1200, r.StorageToFloat(dt == ZgyDataType.Int8 ? 127 : 32767), 3);
            var back = r.ReadVolume();
            double maxErr = 0;
            for (int n = 0; n < vol.Data.Length; n++) maxErr = Math.Max(maxErr, Math.Abs(vol.Data[n] - back.Data[n]));
            Assert.True(maxErr <= step / 2 + 1e-3, $"max error {maxErr} > half step {step / 2}");
            // every value lies on the quantization grid
            double q = (back.Data[123] - r.StorageIntercept) / r.StorageSlope;
            Assert.Equal(Math.Round(q), q, 3);
            Assert.Equal(r.ReadInline(5), back.InlineSlice(5));
            Assert.Equal(r.ReadTimeSlice(64), back.TimeSlice(64));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Constant_And_Missing_Bricks()
    {
        var vol = MakeVolume(130, 70, 70);
        // Brick (1,*,*) region (inlines 64..127) set to constant 42; brick (2,0,0) covers only inlines 128..129.
        for (int i = 64; i < 128; i++) for (int j = 0; j < 70; j++) for (int k = 0; k < 70; k++) vol[i, j, k] = 42f;
        var path = TempFile();
        try
        {
            ZgyWriter.Write(path, vol, new ZgyWriterOptions { WriteLods = false });
            using (var r = new ZgyReader(path))
            {
                for (int bj = 0; bj < 2; bj++)
                    for (int bk = 0; bk < 2; bk++)
                    {
                        var info = r.GetBrickInfo(1, bj, bk);
                        Assert.Equal(ZgyBrickStatus.Constant, info.Status);
                        Assert.Equal(42, info.ConstantStorage);
                    }
                Assert.Equal(ZgyBrickStatus.Normal, r.GetBrickInfo(0, 0, 0).Status);
                Assert.Equal(ZgyBrickStatus.Missing, r.GetBrickInfo(0, 0, 0, lod: 1).Status); // LODs not written
                Assert.Equal(vol.Data, r.ReadVolume().Data);
                Assert.All(r.ReadInline(100), v => Assert.Equal(42f, v));
                Assert.All(r.ReadRegion(0, 0, 0, 33, 35, 35, lod: 1), v => Assert.Equal((float)r.DefaultValue, v));
                // 4 constant bricks take no space: 1 header + 12 - 4 bricks
                Assert.Equal((1 + 8) * 64L * 64 * 64 * 4, r.FileLength);
            }

            // Patch brick (0,0,0) of LOD 0 to "missing" → reads return the default value (0 for float).
            var bytes = File.ReadAllBytes(path);
            using (var r = new ZgyReader(new MemoryStream(bytes)))
            {
                long lut = r.HeaderSize - r.BrickLookup.Count * 8L;
                long lodsBefore = r.BrickLookup.Count - 3 * 2 * 2; // entries of LODs > 0 come first
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan((int)(lut + lodsBefore * 8)), 0);
            }
            using (var r = new ZgyReader(new MemoryStream(bytes), leaveOpen: false))
            {
                Assert.Equal(ZgyBrickStatus.Missing, r.GetBrickInfo(0, 0, 0).Status);
                Assert.All(r.ReadRegion(0, 0, 0, 64, 64, 64), v => Assert.Equal(0f, v));
                Assert.Equal(vol[64, 3, 3], r.ReadTrace(64, 3)[3]);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Lods_Are_Average_Decimations_And_Readable()
    {
        var vol = MakeVolume(130, 66, 65);
        var path = TempFile();
        try
        {
            ZgyWriter.Write(path, vol);
            using var r = new ZgyReader(path);
            Assert.Equal(3, r.LodCount); // (3,2,2) → (2,1,1) → (1,1,1)
            Assert.Equal([65, 33, 33], r.SizeAtLod(1));
            var l1 = r.ReadVolume(lod: 1);
            Assert.Equal(8, l1.SampleIntervalMs);
            Assert.Equal(1004, l1.Inlines[1]);
            double expect = 0;
            for (int a = 0; a < 2; a++) for (int b = 0; b < 2; b++) for (int c = 0; c < 2; c++) expect += vol[2 + a, 4 + b, 6 + c];
            Assert.Equal(expect / 8, l1[1, 2, 3], 3);
            var l2 = r.ReadVolume(lod: 2);
            Assert.Equal([33, 17, 17], r.SizeAtLod(2));
            Assert.Equal(33, l2.InlineCount);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ZgyVolumeSource_And_Errors()
    {
        var vol = MakeVolume(10, 12, 14);
        var path = TempFile();
        try
        {
            ZgyWriter.Write(path, vol);
            using (var src = new ZgyVolumeSource(path))
            {
                Assert.Equal(12, src.CrosslineCount);
                Assert.Equal(4, src.SampleIntervalMs);
                Assert.Equal(vol.Trace(3, 4).ToArray(), src.ReadTrace(3, 4));
                Assert.Equal(vol.InlineSlice(9), src.ReadInline(9));
                Assert.Equal(vol.Data, src.ReadVolume().Data);
                Assert.Equal(vol.InlineSlice(2), src.ReadInline(2)); // cached path
                Assert.Throws<ArgumentOutOfRangeException>(() => src.Reader.ReadRegion(0, 0, 0, 11, 1, 1));
            }
            var bytes = File.ReadAllBytes(path);
            bytes[4] = 1; // version 1
            Assert.Throws<NotSupportedException>(() => new ZgyReader(new MemoryStream(bytes)));
            bytes[1] = (byte)'C'; // "VCS"
            Assert.Throws<NotSupportedException>(() => new ZgyReader(new MemoryStream(bytes)));
            bytes[0] = (byte)'X';
            Assert.Throws<InvalidDataException>(() => new ZgyReader(new MemoryStream(bytes)));
        }
        finally { File.Delete(path); }
    }

    private sealed class FakeBridge(SeismicVolume v) : IVdsBridge
    {
        public bool Disposed;
        public int InlineCount => v.InlineCount;
        public int CrosslineCount => v.CrosslineCount;
        public int SampleCount => v.SampleCount;
        public double SampleIntervalMs => v.SampleIntervalMs;
        public double StartTimeMs => v.StartTimeMs;
        public (double First, double Step) InlineAnnotation => (v.Inlines[0], 2);
        public (double First, double Step) CrosslineAnnotation => (v.Crosslines[0], 1);
        public SurveyGeometry? Geometry => v.Geometry;
        public void ReadSubset(int i0, int j0, int k0, int ni, int nj, int nk, Span<float> d)
        {
            for (int i = 0; i < ni; i++) for (int j = 0; j < nj; j++) for (int k = 0; k < nk; k++)
                d[(i * nj + j) * nk + k] = v[i0 + i, j0 + j, k0 + k];
        }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void OpenVds_Guidance_Bridge_And_SegyExport()
    {
        var ex = Assert.Throws<NotSupportedException>(() => new OpenVdsVolumeSource("s3://bucket/vol.vds"));
        Assert.Contains("SEGYExport", ex.Message);
        Assert.Contains("IVdsBridge", ex.Message);
        var vol = MakeVolume(4, 5, 6);
        var bridge = new FakeBridge(vol);
        using (var src = new OpenVdsVolumeSource(bridge, "fake"))
        {
            Assert.Equal(vol.Trace(1, 2).ToArray(), src.ReadTrace(1, 2));
            Assert.Equal(vol.InlineSlice(3), src.ReadInline(3));
            var v = src.ReadVolume();
            Assert.Equal(vol.Data, v.Data);
            Assert.Equal(vol.Inlines, v.Inlines);
        }
        Assert.True(bridge.Disposed);
        var segy = Path.Combine(Path.GetTempPath(), $"oilgas-vds-export-{Guid.NewGuid():N}.sgy");
        try
        {
            SegyWriter.WriteVolume(segy, vol, new SegyWriterOptions(SegySampleFormat.IeeeFloat32));
            using var s = OpenVdsVolumeSource.FromSegyExport(segy);
            Assert.Equal(vol.Data, s.ReadVolume().Data);
        }
        finally { File.Delete(segy); }
    }
}

/// <summary>
/// Validation against the public OpenZGY test files (Apache-2.0, OSDU open-zgy repository <c>testdata/</c>), downloaded
/// on demand (~16 KB of .tar.gz) and cached in the temp folder. Skipped when offline.
/// </summary>
public sealed class ZgyNetworkFactAttribute : FactAttribute
{
    public ZgyNetworkFactAttribute()
    {
        if (OpenZgyTestData.Folder == null) Skip = "OpenZGY test data could not be downloaded (offline?): " + OpenZgyTestData.Error;
    }
}

internal static class OpenZgyTestData
{
    private const string Base = "https://community.opengroup.org/api/v4/projects/183/repository/files/testdata%2F{0}.tar.gz/raw?ref=master";
    private static readonly Lazy<(string? Folder, string? Error)> Data = new(Fetch);
    public static string? Folder => Data.Value.Folder;
    public static string? Error => Data.Value.Error;

    private static (string?, string?) Fetch()
    {
        if (Environment.GetEnvironmentVariable("OILGAS_OFFLINE") == "1") return (null, "OILGAS_OFFLINE=1");
        var dir = Path.Combine(Path.GetTempPath(), "oilgas-openzgy-testdata");
        try
        {
            Directory.CreateDirectory(dir);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            foreach (var name in new[] { "Fancy-int8.zgy", "Empty-v3.zgy" })
            {
                var target = Path.Combine(dir, name);
                if (File.Exists(target)) continue;
                var gz = http.GetByteArrayAsync(string.Format(Base, name)).GetAwaiter().GetResult();
                using var tar = new TarReader(new GZipStream(new MemoryStream(gz), CompressionMode.Decompress));
                TarEntry? e;
                while ((e = tar.GetNextEntry()) != null)
                {
                    if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                    if (Path.GetFileName(e.Name) != name || e.DataStream == null) continue; // only the expected file, never a path from the archive
                    var tmp = target + ".part";
                    using (var fs = File.Create(tmp)) e.DataStream.CopyTo(fs);
                    File.Move(tmp, target, overwrite: true);
                    break; // stop here: these archives lack a complete end-of-archive trailer
                }
                if (!File.Exists(target)) return (null, $"{name} not found in archive");
            }
            return (dir, null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }
}

[Trait("Category", "Network")]
public class ZgyOpenZgyValidationTests
{
    [ZgyNetworkFact]
    public void FancyInt8_Metadata_LookupTable_And_Transform_Match_OpenZgy_Tests()
    {
        using var r = new ZgyReader(Path.Combine(OpenZgyTestData.Folder!, "Fancy-int8.zgy"));
        // Expectations from OpenZGY native/src/test/test_api.cpp (test_filestats, do_test_transform).
        Assert.Equal(3u, r.Version);
        Assert.Equal(1310720, r.FileLength);
        Assert.Equal(2569, r.HeaderSize);
        // Parse → serialize of the reference InfoHeader is byte-exact (field offsets match InfoHeaderV2POD).
        var raw = File.ReadAllBytes(Path.Combine(OpenZgyTestData.Folder!, "Fancy-int8.zgy"));
        var buf = new byte[ZgyInfoHeader.Size];
        r.Info.WriteTo(buf);
        Assert.Equal(raw.AsSpan(9, ZgyInfoHeader.Size).ToArray(), buf);
        Assert.Equal(55, r.Info.BuildStringList().Length);
        var hbuf = new byte[ZgyHistogram.Size];
        r.Histogram.WriteTo(hbuf);
        Assert.Equal(raw.AsSpan(9 + ZgyInfoHeader.Size + 55, ZgyHistogram.Size).ToArray(), hbuf);
        // Conventions of this OpenZGY-written file that ZgyWriter reproduces.
        Assert.Equal(3, r.Info.GridDefinition);
        Assert.Equal(r.Info.SurveySize, r.Info.CurSize);
        Assert.Equal(r.Info.Origin, r.Info.SrvOrigin);
        Assert.Equal(112 * 5f, r.Info.SrvSize[0]);
        Assert.Equal(r.Info.CodingRange, new[] { r.Histogram.Min, r.Histogram.Max });
        Assert.Equal(112L * 64 * 176, r.Histogram.SampleCount);
        Assert.Equal(0.001, r.Info.VerticalUnitFactor);
        Assert.Equal(ZgyDataType.Int8, r.DataType);
        Assert.Equal(112, r.InlineCount);
        Assert.Equal(64, r.CrosslineCount);
        Assert.Equal((1234.0, 5678.0), (r.InlineStart, r.CrosslineStart));
        Assert.Equal((5.0, 2.0), (r.InlineIncrement, r.CrosslineIncrement));
        Assert.Equal("ft", r.Info.HorizontalUnitName);
        Assert.Equal("ms", r.Info.VerticalUnitName);
        Assert.Equal((1000.0, 1000.0), r.WorldCorners[0]);
        Assert.Equal(3775, r.WorldCorners[1].X, 6);
        Assert.Equal(2890, r.WorldCorners[2].Y, 6);
        Assert.Equal(3775, r.WorldCorners[3].X, 6);
        // indexToWorld(1,2) = (1025,1060) → annotation (1239, 5682)
        var (x, y) = r.Geometry!.ToWorld(1239, 5682);
        Assert.Equal(1025, x, 6);
        Assert.Equal(1060, y, 6);
        var statuses = r.BrickLookup.Select(e => ZgyLayout.DecodeEntry(e, r.DataType).Status).ToList();
        Assert.Equal(4, statuses.Count(s => s == ZgyBrickStatus.Normal));
        Assert.Equal(2, statuses.Count(s => s == ZgyBrickStatus.Missing));
        Assert.Equal(3, statuses.Count(s => s == ZgyBrickStatus.Constant));
        Assert.All(r.AlphaLookup, e => Assert.Equal(0UL, e)); // 4 missing alpha tiles
        Assert.Equal(4, r.AlphaLookup.Count);
        // full volume = slices; header statistics reproduced from the decoded samples
        var vol = r.ReadVolume();
        Assert.Equal(vol.InlineSlice(50), r.ReadInline(50));
        Assert.Equal(vol.TimeSlice(7), r.ReadTimeSlice(7));
        Assert.Equal(vol.CrosslineSlice(63), r.ReadCrossline(63));
        AssertStatsMatch(r, vol);
        Assert.True(r.LodCount > 1);
        var lod1 = r.ReadVolume(1);
        Assert.Equal(56, lod1.InlineCount);

        // Re-write the reference data with ZgyWriter (same type, coding range, corners): identical LOD 0 samples,
        // identical header layout sizes.
        var copy = Path.Combine(Path.GetTempPath(), $"oilgas-zgy-copy-{Guid.NewGuid():N}.zgy");
        try
        {
            ZgyWriter.Write(copy, vol, new ZgyWriterOptions
            {
                DataType = ZgyDataType.Int8, CodingRange = (r.Info.CodingRange[0], r.Info.CodingRange[1]),
                InlineStart = r.InlineStart, InlineIncrement = r.InlineIncrement,
                CrosslineStart = r.CrosslineStart, CrosslineIncrement = r.CrosslineIncrement,
                WorldCorners = r.WorldCorners, HorizontalUnitName = "ft", HorizontalUnitFactor = 0.3048,
                SourceName = r.Info.SourceName, SourceDescription = r.Info.SourceDescription, ProjectionSystem = r.Info.ProjectionSystem,
            });
            using var c = new ZgyReader(copy);
            Assert.Equal(r.HeaderSize, c.HeaderSize);
            Assert.Equal(vol.Data, c.ReadVolume().Data);
            Assert.Equal(r.WorldCorners, c.WorldCorners);
            Assert.Equal(r.Info.StatCount, c.Info.StatCount);
            Assert.Equal(r.Info.StatSum, c.Info.StatSum, Math.Abs(r.Info.StatSum) * 1e-6 + 1e-3);
        }
        finally { File.Delete(copy); }
    }

    [ZgyNetworkFact]
    public void EmptyV3_Metadata_Corners_And_PatchedFirstBrick_Match_OpenZgy_Tests()
    {
        using var r = new ZgyReader(Path.Combine(OpenZgyTestData.Folder!, "Empty-v3.zgy"));
        // Expectations from OpenZGY test_api.cpp do_test_readmeta / test_readsubtiles.
        Assert.Equal((181, 241, 169), (r.InlineCount, r.CrosslineCount, r.SampleCount));
        Assert.Equal(ZgyDataType.Int8, r.DataType);
        Assert.Equal([3, 4, 3], r.LodBrickCounts[0]);
        Assert.Equal(3, r.LodCount);
        Assert.Equal(-10038.5, r.Info.CodingRange[0], 0.5);
        Assert.Equal(9761.62, r.Info.CodingRange[1], 0.5);
        Assert.Equal(7371949, r.Info.StatCount);
        Assert.Equal(7371949, r.Histogram.SampleCount);
        Assert.Equal((640.0, 920.0, 648.0), (r.InlineStart, r.CrosslineStart, r.ZStart));
        Assert.Equal((2.0, 2.0, 6.0), (r.InlineIncrement, r.CrosslineIncrement, r.ZIncrement));
        Assert.Equal(12320768, r.FileLength);
        Assert.Equal(45, r.BrickLookup.Count(e => ZgyLayout.DecodeEntry(e, r.DataType).Status == ZgyBrickStatus.Normal));
        double[,] world = { { 564344.97, 5917369.23 }, { 568209.86, 5915035.21 }, { 567457.07, 5922522.52 }, { 571321.95, 5920188.49 } };
        for (int c = 0; c < 4; c++)
        {
            Assert.Equal(world[c, 0], r.WorldCorners[c].X, 0.1);
            Assert.Equal(world[c, 1], r.WorldCorners[c].Y, 0.1);
        }
        // First brick was hand-patched: storage 0..9 at [0,0,0..9], 10..19 at [0,8,0..], 20..29 at [1,0,0..]
        var b = r.ReadRegion(0, 0, 0, 2, 9, 10);
        for (int n = 0; n < 3; n++)
        {
            Assert.Equal(r.StorageToFloat(n), b[n], 2);
            Assert.Equal(r.StorageToFloat(10 + n), b[(0 * 9 + 8) * 10 + n], 2);
            Assert.Equal(r.StorageToFloat(20 + n), b[(1 * 9 + 0) * 10 + n], 2);
        }
        var vol = r.ReadVolume();
        Assert.Equal(vol.InlineSlice(100), r.ReadInline(100));
        Assert.Equal(vol.TimeSlice(168), r.ReadTimeSlice(168));
        // "Empty": every brick holds storage 0 except the patched test pattern (max storage 29); header stats are from the original data.
        Assert.Equal(r.StorageToFloat(0), vol.Data.Min(), 2);
        Assert.Equal(r.StorageToFloat(29), vol.Data.Max(), 2);
        Assert.Equal(-21.9657, r.DefaultValue, 3); // storage 1 is closest to 0.0 (OpenZGY defaultstorage)
    }

    private static void AssertStatsMatch(ZgyReader r, SeismicVolume vol)
    {
        double sum = 0;
        foreach (var v in vol.Data) sum += v;
        Assert.Equal(r.Info.StatCount, vol.Data.Length);
        Assert.Equal(r.Info.StatSum, sum, Math.Max(1e-3, Math.Abs(r.Info.StatSum) * 1e-5));
        Assert.Equal(r.Info.StatMin, vol.Data.Min(), 1e-3);
        Assert.Equal(r.Info.StatMax, vol.Data.Max(), 1e-3);
    }
}
