using System.Buffers.Binary;

namespace OilGas.Exploration;

/// <summary>Sample type codes stored in a ZGY InfoHeader (OpenZGY <c>RawDataType</c>; the numbers are on disk).</summary>
public enum ZgyDataType : byte
{
    Int8 = 0,
    UInt8 = 1,
    Int16 = 2,
    UInt16 = 3,
    Int32 = 4,
    UInt32 = 5,
    Float32 = 6,
    IbmFloat32 = 7,
}

/// <summary>Horizontal unit dimension (OpenZGY <c>RawHorizontalDimension</c>).</summary>
public enum ZgyHorizontalDimension : byte { Unknown = 0, Length = 1, ArcAngle = 2 }

/// <summary>Vertical unit dimension (OpenZGY <c>RawVerticalDimension</c>).</summary>
public enum ZgyVerticalDimension : byte { Unknown = 0, Depth = 1, SeismicTwt = 2, SeismicOwt = 3 }

/// <summary>State of one brick as encoded in the brick lookup table.</summary>
public enum ZgyBrickStatus
{
    /// <summary>Entry 0: never written; reads return the default (≈0) value.</summary>
    Missing,
    /// <summary>Entry 1 (v1 all-zero) or top byte 0x80: constant value in the low 1/2/4 bytes, no file space.</summary>
    Constant,
    /// <summary>Plain uncompressed brick at the given file offset.</summary>
    Normal,
    /// <summary>Top byte 0xC0: ZFP-compressed brick (ZGY v4) — not decoded by OilGas.Net.</summary>
    Compressed,
}

/// <summary>Decoded brick lookup entry.</summary>
/// <param name="Status">Brick state.</param>
/// <param name="FileOffset">File offset of a Normal/Compressed brick (0 otherwise).</param>
/// <param name="ConstantStorage">Storage value of a Constant brick (0 otherwise).</param>
/// <param name="RawEntry">The raw 64-bit lookup table entry.</param>
public readonly record struct ZgyBrickInfo(ZgyBrickStatus Status, long FileOffset, double ConstantStorage, ulong RawEntry);

/// <summary>
/// ZGY v2/v3/v4 InfoHeader (337 bytes, little endian, no padding) plus the five strings of the StringList that
/// logically belong to it. Field names follow OpenZGY <c>InfoHeaderV2POD</c> (native/src/impl/meta.cpp).
/// </summary>
public sealed class ZgyInfoHeader
{
    /// <summary>On-disk size of the v2/v3/v4 InfoHeader.</summary>
    public const int Size = 337;

    public int[] BrickSize { get; set; } = [64, 64, 64];
    public ZgyDataType DataType { get; set; } = ZgyDataType.Float32;
    /// <summary>Raw coding range: float values that the lowest/highest integer storage values map to.</summary>
    public float[] CodingRange { get; set; } = [0, 0];
    public byte[] DataId { get; set; } = new byte[16];
    public byte[] VersionId { get; set; } = new byte[16];
    public byte[] PreviousId { get; set; } = new byte[16];
    public ZgyDataType SourceType { get; set; } = ZgyDataType.Float32;
    /// <summary>First inline, crossline annotation and first time/depth.</summary>
    public float[] Origin { get; set; } = [0, 0, 0];
    /// <summary>Inline, crossline annotation increments and vertical sample interval.</summary>
    public float[] Increment { get; set; } = [1, 1, 1];
    /// <summary>Survey size (inlines, crosslines, samples).</summary>
    public int[] SurveySize { get; set; } = [0, 0, 0];
    public int[] CurOrigin { get; set; } = [0, 0, 0];
    public int[] CurSize { get; set; } = [0, 0, 0];
    public long StatCount { get; set; }
    public double StatSum { get; set; }
    public double StatSumSquares { get; set; }
    public float StatMin { get; set; }
    public float StatMax { get; set; }
    public float[] SrvOrigin { get; set; } = [0, 0, 0];
    public float[] SrvSize { get; set; } = [0, 0, 0];
    /// <summary>Grid definition (3 = FourPoint, written by OpenZGY; ignored on read).</summary>
    public byte GridDefinition { get; set; } = 3;
    public double[] GridAzimuth { get; set; } = [0, 0];
    public double[] GridBinSize { get; set; } = [0, 0];
    /// <summary>Inline annotation of the 4 control points.</summary>
    public float[] ControlInline { get; set; } = new float[4];
    /// <summary>Crossline annotation of the 4 control points.</summary>
    public float[] ControlCrossline { get; set; } = new float[4];
    /// <summary>World X of the 4 control points.</summary>
    public double[] ControlX { get; set; } = new double[4];
    /// <summary>World Y of the 4 control points.</summary>
    public double[] ControlY { get; set; } = new double[4];
    public ZgyHorizontalDimension HorizontalDimension { get; set; }
    public double HorizontalUnitFactor { get; set; } = 1;
    public ZgyVerticalDimension VerticalDimension { get; set; }
    public double VerticalUnitFactor { get; set; } = 1;
    /// <summary>Size in bytes of the StringList section that follows the InfoHeader.</summary>
    public uint StringListSize { get; set; }

    // StringList (5 NUL-terminated strings).
    public string SourceName { get; set; } = "";
    public string SourceDescription { get; set; } = "";
    public string ProjectionSystem { get; set; } = "";
    public string HorizontalUnitName { get; set; } = "";
    public string VerticalUnitName { get; set; } = "";

    /// <summary>Parse the 337-byte InfoHeader.</summary>
    public static ZgyInfoHeader Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < Size) throw new InvalidDataException($"ZGY InfoHeader needs {Size} bytes.");
        return new ZgyInfoHeader
        {
            BrickSize = I32(b, 0, 3),
            DataType = (ZgyDataType)b[12],
            CodingRange = F32(b, 13, 2),
            DataId = b.Slice(21, 16).ToArray(),
            VersionId = b.Slice(37, 16).ToArray(),
            PreviousId = b.Slice(53, 16).ToArray(),
            SourceType = (ZgyDataType)b[69],
            Origin = F32(b, 70, 3),
            Increment = F32(b, 82, 3),
            SurveySize = I32(b, 94, 3),
            CurOrigin = I32(b, 106, 3),
            CurSize = I32(b, 118, 3),
            StatCount = BinaryPrimitives.ReadInt64LittleEndian(b[130..]),
            StatSum = BinaryPrimitives.ReadDoubleLittleEndian(b[138..]),
            StatSumSquares = BinaryPrimitives.ReadDoubleLittleEndian(b[146..]),
            StatMin = BinaryPrimitives.ReadSingleLittleEndian(b[154..]),
            StatMax = BinaryPrimitives.ReadSingleLittleEndian(b[158..]),
            SrvOrigin = F32(b, 162, 3),
            SrvSize = F32(b, 174, 3),
            GridDefinition = b[186],
            GridAzimuth = F64(b, 187, 2),
            GridBinSize = F64(b, 203, 2),
            ControlInline = F32(b, 219, 4),
            ControlCrossline = F32(b, 235, 4),
            ControlX = F64(b, 251, 4),
            ControlY = F64(b, 283, 4),
            HorizontalDimension = (ZgyHorizontalDimension)b[315],
            HorizontalUnitFactor = BinaryPrimitives.ReadDoubleLittleEndian(b[316..]),
            VerticalDimension = (ZgyVerticalDimension)b[324],
            VerticalUnitFactor = BinaryPrimitives.ReadDoubleLittleEndian(b[325..]),
            StringListSize = BinaryPrimitives.ReadUInt32LittleEndian(b[333..]),
        };
    }

    /// <summary>Serialize the 337-byte InfoHeader.</summary>
    public void WriteTo(Span<byte> b)
    {
        if (b.Length < Size) throw new ArgumentException($"Needs {Size} bytes.", nameof(b));
        b[..Size].Clear();
        PutI32(b, 0, BrickSize, 3);
        b[12] = (byte)DataType;
        PutF32(b, 13, CodingRange, 2);
        DataId.AsSpan(0, 16).CopyTo(b[21..]);
        VersionId.AsSpan(0, 16).CopyTo(b[37..]);
        PreviousId.AsSpan(0, 16).CopyTo(b[53..]);
        b[69] = (byte)SourceType;
        PutF32(b, 70, Origin, 3);
        PutF32(b, 82, Increment, 3);
        PutI32(b, 94, SurveySize, 3);
        PutI32(b, 106, CurOrigin, 3);
        PutI32(b, 118, CurSize, 3);
        BinaryPrimitives.WriteInt64LittleEndian(b[130..], StatCount);
        BinaryPrimitives.WriteDoubleLittleEndian(b[138..], StatSum);
        BinaryPrimitives.WriteDoubleLittleEndian(b[146..], StatSumSquares);
        BinaryPrimitives.WriteSingleLittleEndian(b[154..], StatMin);
        BinaryPrimitives.WriteSingleLittleEndian(b[158..], StatMax);
        PutF32(b, 162, SrvOrigin, 3);
        PutF32(b, 174, SrvSize, 3);
        b[186] = GridDefinition;
        PutF64(b, 187, GridAzimuth, 2);
        PutF64(b, 203, GridBinSize, 2);
        PutF32(b, 219, ControlInline, 4);
        PutF32(b, 235, ControlCrossline, 4);
        PutF64(b, 251, ControlX, 4);
        PutF64(b, 283, ControlY, 4);
        b[315] = (byte)HorizontalDimension;
        BinaryPrimitives.WriteDoubleLittleEndian(b[316..], HorizontalUnitFactor);
        b[324] = (byte)VerticalDimension;
        BinaryPrimitives.WriteDoubleLittleEndian(b[325..], VerticalUnitFactor);
        BinaryPrimitives.WriteUInt32LittleEndian(b[333..], StringListSize);
    }

    /// <summary>Decode the StringList (up to 5 NUL-terminated UTF-8 strings; missing ones become empty).</summary>
    public void ApplyStringList(ReadOnlySpan<byte> sl)
    {
        var s = new string[5];
        int pos = 0;
        for (int n = 0; n < 5; n++)
        {
            if (pos >= sl.Length) { s[n] = ""; continue; }
            int end = sl[pos..].IndexOf((byte)0);
            int len = end < 0 ? sl.Length - pos : end;
            s[n] = System.Text.Encoding.UTF8.GetString(sl.Slice(pos, len));
            pos += len + 1;
        }
        (SourceName, SourceDescription, ProjectionSystem, HorizontalUnitName, VerticalUnitName) = (s[0], s[1], s[2], s[3], s[4]);
    }

    /// <summary>Encode the StringList (also updates <see cref="StringListSize"/>), as OpenZGY <c>calculate_write</c>.</summary>
    public byte[] BuildStringList()
    {
        var ms = new MemoryStream();
        foreach (var s in new[] { SourceName, SourceDescription, ProjectionSystem, HorizontalUnitName, VerticalUnitName })
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(s ?? "");
            ms.Write(bytes);
            ms.WriteByte(0);
        }
        var r = ms.ToArray();
        StringListSize = (uint)r.Length;
        return r;
    }

    private static int[] I32(ReadOnlySpan<byte> b, int o, int n) { var r = new int[n]; for (int i = 0; i < n; i++) r[i] = BinaryPrimitives.ReadInt32LittleEndian(b[(o + 4 * i)..]); return r; }
    private static float[] F32(ReadOnlySpan<byte> b, int o, int n) { var r = new float[n]; for (int i = 0; i < n; i++) r[i] = BinaryPrimitives.ReadSingleLittleEndian(b[(o + 4 * i)..]); return r; }
    private static double[] F64(ReadOnlySpan<byte> b, int o, int n) { var r = new double[n]; for (int i = 0; i < n; i++) r[i] = BinaryPrimitives.ReadDoubleLittleEndian(b[(o + 8 * i)..]); return r; }
    private static void PutI32(Span<byte> b, int o, int[] v, int n) { for (int i = 0; i < n; i++) BinaryPrimitives.WriteInt32LittleEndian(b[(o + 4 * i)..], v[i]); }
    private static void PutF32(Span<byte> b, int o, float[] v, int n) { for (int i = 0; i < n; i++) BinaryPrimitives.WriteSingleLittleEndian(b[(o + 4 * i)..], v[i]); }
    private static void PutF64(Span<byte> b, int o, double[] v, int n) { for (int i = 0; i < n; i++) BinaryPrimitives.WriteDoubleLittleEndian(b[(o + 8 * i)..], v[i]); }
}

/// <summary>ZGY v2/v3/v4 HistHeader (2064 bytes): sample count, centre of first/last bin, 256 int64 bins.</summary>
public sealed class ZgyHistogram
{
    public const int Size = 8 + 4 + 4 + 256 * 8;
    public long SampleCount { get; set; }
    /// <summary>Centre value of the first bin.</summary>
    public float Min { get; set; }
    /// <summary>Centre value of the last bin.</summary>
    public float Max { get; set; }
    public long[] Bins { get; set; } = new long[256];

    public static ZgyHistogram Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < Size) throw new InvalidDataException($"ZGY HistHeader needs {Size} bytes.");
        var h = new ZgyHistogram
        {
            SampleCount = BinaryPrimitives.ReadInt64LittleEndian(b),
            Min = BinaryPrimitives.ReadSingleLittleEndian(b[8..]),
            Max = BinaryPrimitives.ReadSingleLittleEndian(b[12..]),
        };
        for (int i = 0; i < 256; i++) h.Bins[i] = BinaryPrimitives.ReadInt64LittleEndian(b[(16 + 8 * i)..]);
        return h;
    }

    public void WriteTo(Span<byte> b)
    {
        BinaryPrimitives.WriteInt64LittleEndian(b, SampleCount);
        BinaryPrimitives.WriteSingleLittleEndian(b[8..], Min);
        BinaryPrimitives.WriteSingleLittleEndian(b[12..], Max);
        for (int i = 0; i < 256; i++) BinaryPrimitives.WriteInt64LittleEndian(b[(16 + 8 * i)..], Bins[i]);
    }
}

/// <summary>
/// Pure layout arithmetic of ZGY v2/v3 (ports of OpenZGY <c>calcLodSizes</c>, <c>calcLutOffsets</c>,
/// <c>LookupTable::_getLookupIndex</c>, <c>getBrickFilePositionFromIndex</c>, <c>decodeConstant</c>, <c>storagetofloat</c>).
/// <para>File layout (v2/v3): FileHeader (8: "VBS\0" + uint32 version) · OffsetHeader (1 byte, unused) · InfoHeader (337)
/// · StringList (InfoHeader.slbufsize) · HistHeader (2064) · AlphaLUP (8 × entries) · BrickLUP (8 × entries) ·
/// zero padding up to a multiple of the brick byte size · bricks. All little endian.</para>
/// </summary>
public static class ZgyLayout
{
    public const int FileHeaderSize = 8;
    public const int OffsetHeaderSize = 1;
    public static ReadOnlySpan<byte> Magic => "VBS\0"u8;

    /// <summary>Bytes per sample of a ZGY data type.</summary>
    public static int BytesPerSample(ZgyDataType t) => t switch
    {
        ZgyDataType.Int8 or ZgyDataType.UInt8 => 1,
        ZgyDataType.Int16 or ZgyDataType.UInt16 => 2,
        _ => 4,
    };

    /// <summary>Storage range (lowest, highest) of an integer type; (0,0) for float types.</summary>
    public static (double Lowest, double Highest, bool IsInteger) Range(ZgyDataType t) => t switch
    {
        ZgyDataType.Int8 => (sbyte.MinValue, sbyte.MaxValue, true),
        ZgyDataType.UInt8 => (byte.MinValue, byte.MaxValue, true),
        ZgyDataType.Int16 => (short.MinValue, short.MaxValue, true),
        ZgyDataType.UInt16 => (ushort.MinValue, ushort.MaxValue, true),
        ZgyDataType.Int32 => (int.MinValue, int.MaxValue, true),
        ZgyDataType.UInt32 => (uint.MinValue, uint.MaxValue, true),
        _ => (0, 0, false),
    };

    /// <summary>Brick counts per LOD (LOD 0 first); the last level is always 1×1×1.</summary>
    public static IReadOnlyList<int[]> LodBrickCounts(IReadOnlyList<int> size, IReadOnlyList<int> brickSize)
    {
        var r = new List<int[]>();
        if (size[0] < 1 || size[1] < 1 || size[2] < 1) { r.Add([0, 0, 0]); return r; }
        var s = new int[3];
        for (int d = 0; d < 3; d++) s[d] = (size[d] + brickSize[d] - 1) / brickSize[d];
        r.Add((int[])s.Clone());
        while (s[0] > 1 || s[1] > 1 || s[2] > 1)
        {
            for (int d = 0; d < 3; d++) s[d] = (s[d] + 1) / 2;
            r.Add((int[])s.Clone());
        }
        return r;
    }

    /// <summary>
    /// First lookup-table entry of each LOD, plus the total entry count appended at the end. The lowest-resolution
    /// LOD comes first in the table, so <c>offsets[nlods-1] == 0</c>.
    /// </summary>
    public static long[] LutOffsets(IReadOnlyList<int[]> lods, bool alpha)
    {
        var r = new long[lods.Count + 1];
        long pos = 0;
        for (int l = lods.Count - 1; l >= 0; l--)
        {
            r[l] = pos;
            pos += (long)lods[l][0] * lods[l][1] * (alpha ? 1 : lods[l][2]);
        }
        r[lods.Count] = pos;
        return r;
    }

    /// <summary>Lookup-table index of brick (i, j, k) in LOD <paramref name="lod"/>; i varies fastest.</summary>
    public static long LookupIndex(int i, int j, int k, int lod, IReadOnlyList<int[]> lods, long[] offsets)
    {
        if (lod < 0 || lod >= lods.Count) throw new ArgumentOutOfRangeException(nameof(lod));
        var s = lods[lod];
        if (i < 0 || j < 0 || k < 0 || i >= s[0] || j >= s[1] || k >= s[2])
            throw new ArgumentOutOfRangeException(nameof(i), $"Brick ({i},{j},{k}) outside LOD {lod} ({s[0]}×{s[1]}×{s[2]}).");
        return offsets[lod] + i + (long)s[0] * j + (long)s[0] * s[1] * k;
    }

    /// <summary>Survey size (samples) at a given LOD: ceil(size / 2^lod).</summary>
    public static int[] LodSurveySize(IReadOnlyList<int> size, int lod)
    {
        int f = 1 << lod;
        return [(size[0] + f - 1) / f, (size[1] + f - 1) / f, (size[2] + f - 1) / f];
    }

    /// <summary>Decode a v2+ brick lookup entry.</summary>
    public static ZgyBrickInfo DecodeEntry(ulong e, ZgyDataType dt)
    {
        byte type = (byte)(e >> 56);
        if (e == 0) return new(ZgyBrickStatus.Missing, 0, 0, e);
        if (e == 1) return new(ZgyBrickStatus.Constant, 0, 0, e);
        if (type == 0x80) return new(ZgyBrickStatus.Constant, 0, DecodeConstant((uint)(e & 0xFFFFFFFF), dt), e);
        if (type == 0xC0) return new(ZgyBrickStatus.Compressed, (long)(e & 0x00FFFFFFFFFFFFFFUL), 0, e);
        if ((type & 0x80) != 0) throw new InvalidDataException($"Unknown ZGY brick type 0x{type:X2}.");
        return new(ZgyBrickStatus.Normal, (long)e, 0, e);
    }

    /// <summary>Encode a constant-value brick entry: 0x80 in the top byte, the storage value in the low 1/2/4 bytes.</summary>
    public static ulong EncodeConstant(double storage, ZgyDataType dt)
    {
        uint low = dt switch
        {
            ZgyDataType.Int8 => (byte)(sbyte)ClampRound(storage, sbyte.MinValue, sbyte.MaxValue),
            ZgyDataType.UInt8 => (byte)ClampRound(storage, 0, 255),
            ZgyDataType.Int16 => (ushort)(short)ClampRound(storage, short.MinValue, short.MaxValue),
            ZgyDataType.UInt16 => (ushort)ClampRound(storage, 0, ushort.MaxValue),
            ZgyDataType.Int32 => (uint)(int)ClampRound(storage, int.MinValue, int.MaxValue),
            ZgyDataType.UInt32 => (uint)ClampRound(storage, 0, uint.MaxValue),
            ZgyDataType.Float32 => BitConverter.SingleToUInt32Bits((float)storage),
            _ => throw new NotSupportedException($"ZGY data type {dt} not supported."),
        };
        return 0x8000000000000000UL | low;
    }

    /// <summary>Decode the storage value held in the low 32 bits of a constant entry.</summary>
    public static double DecodeConstant(uint low, ZgyDataType dt) => dt switch
    {
        ZgyDataType.Int8 => (sbyte)(byte)low,
        ZgyDataType.UInt8 => (byte)low,
        ZgyDataType.Int16 => (short)(ushort)low,
        ZgyDataType.UInt16 => (ushort)low,
        ZgyDataType.Int32 => (int)low,
        ZgyDataType.UInt32 => low,
        ZgyDataType.Float32 => BitConverter.UInt32BitsToSingle(low),
        _ => throw new NotSupportedException($"ZGY data type {dt} not supported."),
    };

    /// <summary>
    /// Linear storage→float transform (slope, intercept): lowest storage → codingrange[0], highest → codingrange[1].
    /// Identity for float data, or when the coding range is non-finite or empty (OpenZGY <c>_fix_codingrange</c>).
    /// </summary>
    public static (double Slope, double Intercept) StorageToFloat(ZgyDataType dt, float lo, float hi)
    {
        var (lowest, highest, isInt) = Range(dt);
        if (!isInt) return (1, 0);
        if (!float.IsFinite(lo) || !float.IsFinite(hi) || hi <= lo) { lo = (float)lowest; hi = (float)highest; }
        double slope = ((double)hi - lo) / (highest - lowest);
        return (slope, lo - slope * lowest);
    }

    /// <summary>Storage value whose float value is closest to zero (OpenZGY <c>defaultstorage</c>).</summary>
    public static double DefaultStorage(ZgyDataType dt, double slope, double intercept)
    {
        var (lowest, highest, isInt) = Range(dt);
        if (!isInt) return 0;
        double v = (0 - intercept) / slope;
        if (v <= lowest) return lowest;
        if (v >= highest) return highest;
        return v < 0 ? (long)(v - 0.5) : (long)(v + 0.5);
    }

    private static double ClampRound(double v, double lo, double hi) => System.Math.Max(lo, System.Math.Min(hi, System.Math.Round(v)));
}
