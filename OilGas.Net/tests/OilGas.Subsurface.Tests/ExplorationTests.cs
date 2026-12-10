using System.Buffers.Binary;
using OilGas.Exploration;
using OilGas.Seismic;
using Xunit;

namespace OilGas.Subsurface.Tests;

public class ExplorationTests
{
    [Fact]
    public void IbmFloat_KnownValues_And_RoundTrip()
    {
        Assert.Equal(0x4276A000u, IbmFloat.FromIeee(118.625f));
        Assert.Equal(0xC276A000u, IbmFloat.FromIeee(-118.625f));
        Assert.Equal(0x41100000u, IbmFloat.FromIeee(1.0f));
        Assert.Equal(118.625f, IbmFloat.ToIeee(0x4276A000u));
        Assert.Equal(-118.625f, IbmFloat.ToIeee(0xC276A000u));
        Assert.Equal(0f, IbmFloat.ToIeee(0));
        var rng = new Random(1);
        for (int i = 0; i < 10000; i++)
        {
            float v = (float)((rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-20, 20)));
            float back = IbmFloat.ToIeee(IbmFloat.FromIeee(v));
            Assert.True(Math.Abs(back - v) <= Math.Abs(v) * 1e-6, $"{v} -> {back}");
        }
    }

    [Fact]
    public void Ebcdic_RoundTrip()
    {
        string s = "C 1 CLIENT: GRAVICODE  LINE 12-B {X=500000.0; Y=9900000.0} [ok] #@$%&*()_-+=<>?/\\|~^`'\"!,.:;";
        var e = Ebcdic.Encode(s);
        Assert.Equal(0xC3, e[0]);
        Assert.Equal(s, Ebcdic.Decode(e));
        Assert.True(Ebcdic.LooksLikeEbcdic(e));
    }

    [Theory]
    [InlineData(SegySampleFormat.IbmFloat32, false)]
    [InlineData(SegySampleFormat.IeeeFloat32, false)]
    [InlineData(SegySampleFormat.IeeeFloat32, true)]
    [InlineData(SegySampleFormat.Int32, false)]
    [InlineData(SegySampleFormat.Int16, true)]
    [InlineData(SegySampleFormat.Int8, false)]
    public void Segy_2D_RoundTrip_AllFormats(SegySampleFormat format, bool littleEndian)
    {
        int nt = 12, ns = 64;
        var data = new float[nt * ns];
        for (int i = 0; i < data.Length; i++) data[i] = (float)Math.Round(100 * Math.Sin(i * 0.1));
        using var ms = new MemoryStream();
        using (var w = new SegyWriter(ms, ns, 2.0, SegyTextHeader.Create("ROUND TRIP TEST"), new SegyWriterOptions(format, littleEndian, !littleEndian, (byte)(littleEndian ? 2 : 1)), leaveOpen: true))
            for (int t = 0; t < nt; t++)
                w.WriteTrace(new SegyTraceHeader { Inline = 5, Crossline = 100 + t, CdpX = 12345 + t, CdpY = 67890, CoordinateScalar = -10, Offset = 25 * t }, data.AsSpan(t * ns, ns));
        ms.Position = 0;
        using var r = new SegyReader(ms, leaveOpen: true);
        Assert.Equal(littleEndian, r.IsLittleEndian);
        Assert.Equal(format, r.SampleFormat);
        Assert.Equal(nt, r.TraceCount);
        Assert.Equal(ns, r.SamplesPerTrace);
        Assert.Equal(2.0, r.SampleIntervalMs);
        Assert.Equal(!littleEndian, r.TextHeaderIsEbcdic);
        Assert.Contains("ROUND TRIP TEST", r.TextHeader);
        var h = r.ReadTraceHeader(7);
        Assert.Equal(107, h.Crossline);
        Assert.Equal(1235.2, h.CdpXScaled, 6);
        Assert.Equal(175, h.Offset);
        var tr = r.ReadTrace(7);
        float tol = format == SegySampleFormat.Int8 ? 1f : 1e-3f;
        for (int k = 0; k < ns; k++)
        {
            float expected = format == SegySampleFormat.Int8 ? Math.Clamp(data[7 * ns + k], -128, 127) : data[7 * ns + k];
            Assert.InRange(tr[k], expected - tol, expected + tol);
        }
        Assert.Equal(nt, r.EnumerateTraces().Count());
    }

    [Fact]
    public void Segy_3D_VolumeScan_RecoversGeometry()
    {
        var vol = SyntheticSeismic.Volume3D(12, 15, 100);
        string path = Path.Combine(Path.GetTempPath(), $"ogn_{Guid.NewGuid():N}.sgy");
        try
        {
            SegyWriter.WriteVolume(path, vol);
            using var r = new SegyReader(path);
            Assert.False(r.IsLittleEndian);
            Assert.True(r.TextHeaderIsEbcdic);
            var stats = r.ScanHeaders();
            Assert.True(stats.IsRegular3D);
            Assert.Equal(1000, stats.InlineMin);
            Assert.Equal(2014, stats.CrosslineMax);
            var v2 = r.ReadVolume();
            Assert.Equal(12, v2.InlineCount);
            Assert.Equal(15, v2.CrosslineCount);
            Assert.Equal(1003, v2.Inlines[3]);
            for (int k = 0; k < 100; k++) Assert.Equal(vol[5, 7, k], v2[5, 7, k], 4);
            Assert.NotNull(v2.Geometry);
            Assert.Equal(30, v2.Geometry!.InlineAzimuthDeg, 2);
            Assert.Equal(25, v2.Geometry.CrosslineSpacing, 2);
            Assert.Equal(25, v2.Geometry.InlineSpacing, 2);
            // random access == volume trace
            var t = r.ReadTrace(5 * 15 + 7);
            Assert.Equal(v2[5, 7, 50], t[50]);
            // source abstraction
            using var src = new SegyVolumeSource(path);
            Assert.Equal(12, src.InlineCount);
            Assert.Equal(15 * 100, src.ReadInline(2).Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SurveyGeometry_ForwardInverse_AndFit()
    {
        var g = SurveyGeometry.FromParameters(500000, 9900000, 100, 200, 45, 12.5, 25);
        var (x, y) = g.ToWorld(110, 220);
        var (il, xl) = g.ToGrid(x, y);
        Assert.Equal(110, il, 9);
        Assert.Equal(220, xl, 9);
        Assert.Equal(45, g.InlineAzimuthDeg, 9);
        Assert.False(g.IsLeftHanded);
        Assert.Equal(12.5 * 25, g.BinArea, 6);
        var pts = new List<(double, double, double, double)>();
        foreach (var (a, b) in new[] { (100, 200), (130, 200), (100, 260), (140, 250) })
        {
            var (px, py) = g.ToWorld(a, b);
            pts.Add((a, b, px, py));
        }
        var f = SurveyGeometry.Fit(pts);
        var (fx, fy) = f.ToWorld(123, 234);
        var (ex, ey) = g.ToWorld(123, 234);
        Assert.Equal(ex, fx, 4);
        Assert.Equal(ey, fy, 4);
    }

    [Fact]
    public void SegD_HeaderReader_Parses8058DemuxRecord()
    {
        var b = new List<byte>();
        // General header #1 (32 bytes)
        var g1 = new byte[32];
        g1[0] = 0x01; g1[1] = 0x23;           // file 0123
        g1[2] = 0x80; g1[3] = 0x58;           // format 8058
        g1[10] = 0x26;                        // year 26
        g1[11] = 0x13; g1[12] = 0x44;         // 1 additional GH block, julian day 344
        g1[13] = 0x10; g1[14] = 0x30; g1[15] = 0x05; // 10:30:05
        g1[16] = 0x20;                        // manufacturer 20
        g1[22] = 32;                          // base scan interval 32/16 = 2 ms
        g1[25] = 0x80;                        // record type 8, record length (low nibble) 0
        g1[26] = 0x02;                        // ... record length 002 → 1.024 s
        g1[27] = 0x01;                        // 1 scan type
        g1[28] = 0x01;                        // 1 channel set
        b.AddRange(g1);
        var g2 = new byte[32]; g2[10] = 2; g2[11] = 1; // rev 2.1
        b.AddRange(g2);
        // channel set descriptor
        var cs = new byte[32];
        cs[0] = 0x01; cs[1] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(cs.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(cs.AsSpan(4), 10);  // end 20 ms
        cs[8] = 0x00; cs[9] = 0x02;            // 2 channels
        cs[10] = 0x10;                         // seismic
        b.AddRange(cs);
        int ns = 11;
        for (int tr = 1; tr <= 2; tr++)
        {
            var th = new byte[20];
            th[0] = 0x01; th[1] = 0x23; th[2] = 0x01; th[3] = 0x01; th[4] = 0x00; th[5] = (byte)tr;
            th[9] = 1; // one extension
            b.AddRange(th);
            var ext = new byte[32]; ext[9] = (byte)ns;
            b.AddRange(ext);
            var s = new byte[4 * ns];
            for (int k = 0; k < ns; k++) BinaryPrimitives.WriteSingleBigEndian(s.AsSpan(4 * k), tr * 100 + k);
            b.AddRange(s);
        }
        var r = SegDReader.Read(b.ToArray());
        Assert.Equal(123, r.General.FileNumber);
        Assert.Equal(8058, r.General.FormatCode);
        Assert.Equal(2026, r.General.Year);
        Assert.Equal(344, r.General.JulianDay);
        Assert.Equal(2.0, r.General.BaseScanIntervalMs);
        Assert.Equal(2, r.General.RevisionMajor);
        Assert.Single(r.ChannelSets);
        Assert.Equal(2, r.ChannelSets[0].ChannelCount);
        Assert.Equal(20, r.ChannelSets[0].EndTimeMs);
        Assert.Equal(2, r.Traces.Count);
        Assert.True(r.CanDecodeSamples);
        var t2 = r.ReadTrace(1);
        Assert.Equal(2, t2.Header.TraceNumber);
        Assert.Equal(205f, t2.Samples[5]);
    }

    [Fact]
    public void NativeFormatSources_ThrowNotSupported()
    {
        Assert.Throws<NotSupportedException>(() => new OpenVdsVolumeSource("s3://bucket/vol.vds"));
        Assert.Throws<FileNotFoundException>(() => new ZgyVolumeSource("does-not-exist.zgy")); // ZGY is now read natively
        var mem = new InMemoryVolumeSource(new SeismicVolume(2, 3, 4));
        Assert.Equal(3, mem.CrosslineCount);
    }

    [Fact]
    public void SeismicVolume_Slices()
    {
        var v = new SeismicVolume(3, 4, 5);
        for (int i = 0; i < v.Data.Length; i++) v.Data[i] = i;
        Assert.Equal(v[1, 2, 3], v.InlineSlice(1)[2 * 5 + 3]);
        Assert.Equal(v[2, 3, 1], v.CrosslineSlice(3)[2 * 5 + 1]);
        Assert.Equal(v[2, 1, 4], v.TimeSlice(4)[2 * 4 + 1]);
        var (min, max, _) = v.Statistics();
        Assert.Equal(0, min);
        Assert.Equal(59, max);
    }
}
