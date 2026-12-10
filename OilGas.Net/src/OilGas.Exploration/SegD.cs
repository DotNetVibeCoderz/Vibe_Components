using System.Buffers.Binary;

namespace OilGas.Exploration;

/// <summary>SEG-D general header (blocks #1 and #2).</summary>
public sealed record SegDGeneralHeader(
    int FileNumber, int FormatCode, int Year, int JulianDay, int Hour, int Minute, int Second,
    int ManufacturerCode, int ManufacturerSerial, int BytesPerScan, double BaseScanIntervalMs,
    int RecordType, double RecordLengthMs, int ScanTypesPerRecord, int ChannelSetsPerScanType,
    int SkewBlocks, int ExtendedHeaderBlocks, int ExternalHeaderBlocks, int AdditionalGeneralHeaderBlocks,
    int RevisionMajor, int RevisionMinor, int GeneralTrailerBlocks);

/// <summary>SEG-D scan type header / channel set descriptor (32 bytes).</summary>
public sealed record SegDChannelSet(
    int ScanType, int ChannelSetNumber, double StartTimeMs, double EndTimeMs, double DescaleMultiplier,
    int ChannelCount, int ChannelType, int SubscansExponent, int GainControl,
    double AliasFilterHz, double AliasFilterSlopeDbOct, double LowCutHz, double LowCutSlopeDbOct);

/// <summary>SEG-D demultiplexed trace header (20 bytes) plus decoded extension fields.</summary>
public sealed record SegDTraceHeader(
    int FileNumber, int ScanType, int ChannelSet, int TraceNumber, double FirstTimingWordMs,
    int ExtensionCount, int SampleSkew, int TraceEdit, int SampleCount, long DataOffset);

/// <summary>A decoded SEG-D trace.</summary>
public sealed record SegDTrace(SegDTraceHeader Header, float[] Samples);

/// <summary>
/// SEG-D (rev 1/2/2.1/3 general layout) header-level reader for demultiplexed field records: general header blocks
/// (#1, #2), scan type headers / channel set descriptors, skipping of skew, extended and external headers, and
/// demultiplexed trace headers with trace-header extensions.
/// <para>Sample decoding is provided for demux formats 8058 (32-bit IEEE), 8038 (32-bit integer) and
/// 8036 (24-bit integer). Limitations: multiplexed formats (0xxx), 8015 (20-bit packed) and 8022/8024/8042/8044/8048
/// samples are not decoded (headers are still read); rev3 extended (variable) header records and general trailers are
/// not interpreted; only the first record in the file is parsed.</para>
/// </summary>
public sealed class SegDReader
{
    public SegDGeneralHeader General { get; private set; } = null!;
    public List<SegDChannelSet> ChannelSets { get; } = new();
    public List<SegDTraceHeader> Traces { get; } = new();
    private byte[] _data = Array.Empty<byte>();

    public static SegDReader Read(string path) => Read(File.ReadAllBytes(path));

    public static SegDReader Read(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return Read(ms.ToArray());
    }

    public static SegDReader Read(byte[] data)
    {
        var r = new SegDReader { _data = data };
        r.Parse();
        return r;
    }

    /// <summary>True when sample decoding is supported for this file's format code.</summary>
    public bool CanDecodeSamples => General.FormatCode is 8058 or 8038 or 8036;

    private void Parse()
    {
        var b = _data.AsSpan();
        if (b.Length < 32) throw new InvalidDataException("Too short for a SEG-D general header.");
        int fileNo = Bcd(b, 0, 4);
        int format = Bcd(b, 2, 4);
        int year = Bcd(b, 10, 2);
        int addGh = b[11] >> 4;
        int jday = (b[11] & 0x0F) * 100 + Bcd(b, 12, 2);
        int hour = Bcd(b, 13, 2), minute = Bcd(b, 14, 2), second = Bcd(b, 15, 2);
        int manuf = Bcd(b, 16, 2), serial = Bcd(b, 17, 4);
        int bytesPerScan = Bcd(b, 19, 6);
        double baseScanMs = b[22] / 16.0;
        int recordType = b[25] >> 4;
        int recLenRaw = (b[25] & 0x0F) * 100 + Bcd(b, 26, 2);
        double recLenMs = recLenRaw * 0.5 * 1.024 * 1000;
        int scanTypes = Bcd(b, 27, 2);
        int chanSets = b[28] == 0xFF ? -1 : Bcd(b, 28, 2);
        int skew = Bcd(b, 29, 2);
        int extHdr = b[30] == 0xFF ? -1 : Bcd(b, 30, 2);
        int extern_ = b[31] == 0xFF ? -1 : Bcd(b, 31, 2);
        int revMaj = 0, revMin = 0, trailers = 0;
        if (addGh >= 1 && b.Length >= 64)
        {
            var g2 = b.Slice(32, 32);
            if (b[0] == 0xFF && b[1] == 0xFF) fileNo = (g2[0] << 16) | (g2[1] << 8) | g2[2];
            if (chanSets < 0) chanSets = BinaryPrimitives.ReadUInt16BigEndian(g2[3..]);
            if (extHdr < 0) extHdr = BinaryPrimitives.ReadUInt16BigEndian(g2[5..]);
            if (extern_ < 0) extern_ = BinaryPrimitives.ReadUInt16BigEndian(g2[7..]);
            revMaj = g2[10]; revMin = g2[11];
            trailers = BinaryPrimitives.ReadUInt16BigEndian(g2[12..]);
            if (recLenRaw == 0xFFF || (b[25] & 0x0F) == 0xF) recLenMs = (g2[14] << 16) | (g2[15] << 8) | g2[16];
        }
        General = new SegDGeneralHeader(fileNo, format, year < 70 ? 2000 + year : 1900 + year, jday, hour, minute, second, manuf, serial,
            bytesPerScan, baseScanMs, recordType, recLenMs, scanTypes, System.Math.Max(0, chanSets), skew,
            System.Math.Max(0, extHdr), System.Math.Max(0, extern_), addGh, revMaj, revMin, trailers);

        int p = 32 * (1 + addGh);
        for (int st = 0; st < scanTypes; st++)
        {
            for (int cs = 0; cs < General.ChannelSetsPerScanType; cs++)
            {
                if (p + 32 > b.Length) throw new InvalidDataException("Truncated channel set descriptor.");
                var c = b.Slice(p, 32);
                ChannelSets.Add(new SegDChannelSet(
                    Bcd(c, 0, 2), Bcd(c, 1, 2),
                    BinaryPrimitives.ReadUInt16BigEndian(c[2..]) * 2.0, BinaryPrimitives.ReadUInt16BigEndian(c[4..]) * 2.0,
                    BinaryPrimitives.ReadInt16BigEndian(c[6..]) / 1024.0, // descale multiplier (rev1: MP factor, binary with 2^-10 scaling)
                    Bcd(c, 8, 4), c[10] >> 4, c[11] >> 4, c[11] & 0x0F,
                    Bcd(c, 12, 4), Bcd(c, 14, 4), Bcd(c, 16, 4), Bcd(c, 18, 4)));
                p += 32;
            }
            p += 32 * skew;
        }
        p += 32 * (General.ExtendedHeaderBlocks + General.ExternalHeaderBlocks);

        int bps = format switch { 8058 or 8038 => 4, 8036 => 3, 8022 => 1, 8024 or 8042 => 2, 8044 => 2, 8048 => 4, _ => 0 };
        while (p + 20 <= b.Length)
        {
            var t = b.Slice(p, 20);
            int tf = Bcd(t, 0, 4);
            int scan = Bcd(t, 2, 2), cset = Bcd(t, 3, 2), trace = Bcd(t, 4, 4);
            double ftw = ((t[6] << 16) | (t[7] << 8) | t[8]) / 256.0;
            int ext = t[9], skewS = t[10], edit = t[11];
            if (t[3] == 0xFF) cset = BinaryPrimitives.ReadUInt16BigEndian(t[15..]);
            p += 20;
            int ns = 0;
            if (ext > 0 && p + 32 * ext <= b.Length)
            {
                var e1 = b.Slice(p, 32);
                ns = (e1[7] << 16) | (e1[8] << 8) | e1[9];
            }
            p += 32 * ext;
            if (ns <= 0)
            {
                var csd = ChannelSets.FirstOrDefault(c => c.ScanType == scan && c.ChannelSetNumber == cset);
                if (csd != null && baseScanMs > 0) ns = (int)System.Math.Round((csd.EndTimeMs - csd.StartTimeMs) / baseScanMs) + 1;
            }
            if (bps == 0 || ns <= 0) break; // cannot size samples → stop at headers decoded so far
            Traces.Add(new SegDTraceHeader(tf, scan, cset, trace, ftw, ext, skewS, edit, ns, p));
            p += ns * bps;
        }
    }

    /// <summary>Decode the samples of trace <paramref name="index"/> (formats 8058, 8038, 8036).</summary>
    public SegDTrace ReadTrace(int index)
    {
        var h = Traces[index];
        var s = new float[h.SampleCount];
        var d = _data.AsSpan((int)h.DataOffset);
        switch (General.FormatCode)
        {
            case 8058: for (int i = 0; i < s.Length; i++) s[i] = BinaryPrimitives.ReadSingleBigEndian(d[(i * 4)..]); break;
            case 8038: for (int i = 0; i < s.Length; i++) s[i] = BinaryPrimitives.ReadInt32BigEndian(d[(i * 4)..]); break;
            case 8036:
                for (int i = 0; i < s.Length; i++)
                {
                    int v = (d[i * 3] << 16) | (d[i * 3 + 1] << 8) | d[i * 3 + 2];
                    if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                    s[i] = v;
                }
                break;
            default: throw new NotSupportedException($"SEG-D format {General.FormatCode} sample decoding is not supported (headers only).");
        }
        return new SegDTrace(h, s);
    }

    /// <summary>Decode packed BCD digits starting at a byte (high nibble first).</summary>
    public static int Bcd(ReadOnlySpan<byte> b, int byteOffset, int digits)
    {
        int v = 0;
        for (int d = 0; d < digits; d++)
        {
            byte x = b[byteOffset + d / 2];
            int nib = d % 2 == 0 ? x >> 4 : x & 0x0F;
            v = v * 10 + (nib > 9 ? 9 : nib);
        }
        return v;
    }
}

/// <summary>Abstraction over seismic volume storage (SEG-Y, in-memory, OpenVDS, ZGY…).</summary>
public interface ISeismicVolumeSource : IDisposable
{
    string Name { get; }
    int InlineCount { get; }
    int CrosslineCount { get; }
    int SampleCount { get; }
    double SampleIntervalMs { get; }
    /// <summary>Read a single trace by inline/crossline index.</summary>
    float[] ReadTrace(int inlineIndex, int crosslineIndex);
    /// <summary>Read an inline section [crossline][sample].</summary>
    float[] ReadInline(int inlineIndex);
    /// <summary>Load the full volume into memory.</summary>
    SeismicVolume ReadVolume();
}

/// <summary>Volume source over an in-memory <see cref="SeismicVolume"/>.</summary>
public sealed class InMemoryVolumeSource(SeismicVolume volume, string name = "memory") : ISeismicVolumeSource
{
    public string Name => name;
    public int InlineCount => volume.InlineCount;
    public int CrosslineCount => volume.CrosslineCount;
    public int SampleCount => volume.SampleCount;
    public double SampleIntervalMs => volume.SampleIntervalMs;
    public float[] ReadTrace(int i, int j) => volume.Trace(i, j).ToArray();
    public float[] ReadInline(int i) => volume.InlineSlice(i);
    public SeismicVolume ReadVolume() => volume;
    public void Dispose() { }
}

/// <summary>Volume source over a 3D SEG-Y file (volume is scanned and cached on first access).</summary>
public sealed class SegyVolumeSource(string path, SegyHeaderMapping? mapping = null) : ISeismicVolumeSource
{
    private SeismicVolume? _vol;
    private SeismicVolume Vol
    {
        get
        {
            if (_vol != null) return _vol;
            using var r = new SegyReader(path);
            return _vol = r.ReadVolume(mapping);
        }
    }
    public string Name => Path.GetFileName(path);
    public int InlineCount => Vol.InlineCount;
    public int CrosslineCount => Vol.CrosslineCount;
    public int SampleCount => Vol.SampleCount;
    public double SampleIntervalMs => Vol.SampleIntervalMs;
    public float[] ReadTrace(int i, int j) => Vol.Trace(i, j).ToArray();
    public float[] ReadInline(int i) => Vol.InlineSlice(i);
    public SeismicVolume ReadVolume() => Vol;
    public void Dispose() => _vol = null;
}

/// <summary>
/// OpenVDS (Bluware Volume Data Store) source — placeholder. Reading VDS requires the native OpenVDS SDK
/// (C++ with compressed brick storage); it is not bundled with OilGas.Net. Convert to SEG-Y (e.g. with the SDK's
/// <c>VDSCopy</c>/<c>SEGYExport</c>) or plug in a native binding implementing <see cref="ISeismicVolumeSource"/>.
/// </summary>
public sealed class OpenVdsVolumeSource : ISeismicVolumeSource
{
    private const string Msg = "OpenVDS requires the native OpenVDS SDK, which is not bundled with OilGas.Net. Export to SEG-Y or provide a native ISeismicVolumeSource implementation.";
    public OpenVdsVolumeSource(string url) => throw new NotSupportedException(Msg);
    public string Name => throw new NotSupportedException(Msg);
    public int InlineCount => throw new NotSupportedException(Msg);
    public int CrosslineCount => throw new NotSupportedException(Msg);
    public int SampleCount => throw new NotSupportedException(Msg);
    public double SampleIntervalMs => throw new NotSupportedException(Msg);
    public float[] ReadTrace(int i, int j) => throw new NotSupportedException(Msg);
    public float[] ReadInline(int i) => throw new NotSupportedException(Msg);
    public SeismicVolume ReadVolume() => throw new NotSupportedException(Msg);
    public void Dispose() { }
}

/// <summary>
/// ZGY (Petrel compressed/uncompressed brick format) source — placeholder. Reading ZGY requires the native OpenZGY
/// library; it is not bundled with OilGas.Net. Export to SEG-Y or provide a native <see cref="ISeismicVolumeSource"/>.
/// </summary>
public sealed class ZgyVolumeSource : ISeismicVolumeSource
{
    private const string Msg = "ZGY requires the native OpenZGY library, which is not bundled with OilGas.Net. Export to SEG-Y or provide a native ISeismicVolumeSource implementation.";
    public ZgyVolumeSource(string path) => throw new NotSupportedException(Msg);
    public string Name => throw new NotSupportedException(Msg);
    public int InlineCount => throw new NotSupportedException(Msg);
    public int CrosslineCount => throw new NotSupportedException(Msg);
    public int SampleCount => throw new NotSupportedException(Msg);
    public double SampleIntervalMs => throw new NotSupportedException(Msg);
    public float[] ReadTrace(int i, int j) => throw new NotSupportedException(Msg);
    public float[] ReadInline(int i) => throw new NotSupportedException(Msg);
    public SeismicVolume ReadVolume() => throw new NotSupportedException(Msg);
    public void Dispose() { }
}
