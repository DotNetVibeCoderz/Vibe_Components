using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace OilGas.Exploration;

/// <summary>
/// Native-SDK-free reader for <b>uncompressed</b> ZGY files (Schlumberger/OSDU OpenZGY format, versions 2 and 3, plus
/// the uncompressed bricks of version 4). Implements the on-disk layout of the OpenZGY reference implementation
/// (Apache-2.0, <c>native/src/impl/meta.cpp</c>, <c>lookuptable.cpp</c>, <c>bulk.cpp</c>): headers, brick lookup table
/// incl. missing and constant-value bricks, int8/int16/int32/float32 samples with coding-range scaling to float, every
/// level of detail, and annotation/world-corner geometry.
/// <para>Bricks are 64³ by default; samples inside a brick are ordered [inline][crossline][sample] with the sample
/// index fastest — the same order as <see cref="SeismicVolume"/> — while bricks in the lookup table vary inline fastest.</para>
/// <para>Not supported: ZFP-compressed bricks (v4, <see cref="NotSupportedException"/> when touched), v1 files
/// (sub-tiled bricks and split-endian lookup tables), the legacy "VCS" compressed format and alpha tiles (dead-trace
/// flags) which are exposed only as raw lookup entries. Files opened by path use positional reads and are thread-safe.</para>
/// </summary>
public sealed class ZgyReader : IDisposable
{
    private readonly SafeFileHandle? _handle;
    private readonly Stream? _stream;
    private readonly bool _leaveOpen;
    private readonly object _lock = new();
    private long[] _brickOffsets = [];

    /// <summary>Open a ZGY file for random access (positional reads, safe for parallel use).</summary>
    public ZgyReader(string path)
    {
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        FileLength = RandomAccess.GetLength(_handle);
        Init();
    }

    /// <summary>Read ZGY from a seekable stream.</summary>
    public ZgyReader(Stream stream, bool leaveOpen = false)
    {
        if (!stream.CanSeek) throw new ArgumentException("A seekable stream is required.", nameof(stream));
        _stream = stream;
        _leaveOpen = leaveOpen;
        FileLength = stream.Length;
        Init();
    }

    public long FileLength { get; }
    /// <summary>File format version from the FileHeader (2, 3 or 4).</summary>
    public uint Version { get; private set; }
    public ZgyInfoHeader Info { get; private set; } = null!;
    public ZgyHistogram Histogram { get; private set; } = null!;
    public ZgyDataType DataType => Info.DataType;
    public int InlineCount => Info.SurveySize[0];
    public int CrosslineCount => Info.SurveySize[1];
    public int SampleCount => Info.SurveySize[2];
    public IReadOnlyList<int> BrickSize => Info.BrickSize;
    public int BytesPerSample { get; private set; }
    public long BytesPerBrick { get; private set; }
    /// <summary>Number of levels of detail (1 = full resolution only).</summary>
    public int LodCount => LodBrickCounts.Count;
    /// <summary>Brick counts per LOD (LOD 0 first).</summary>
    public IReadOnlyList<int[]> LodBrickCounts { get; private set; } = [];
    /// <summary>Raw alpha-tile lookup table (dead-trace flags; not interpreted).</summary>
    public IReadOnlyList<ulong> AlphaLookup { get; private set; } = [];
    /// <summary>Raw brick lookup table (all LODs, lowest resolution first).</summary>
    public IReadOnlyList<ulong> BrickLookup { get; private set; } = [];
    /// <summary>Byte size of all headers and tables (before the alignment padding).</summary>
    public long HeaderSize { get; private set; }
    /// <summary>Storage → float transform: value = storage × slope + intercept (identity for float32).</summary>
    public double StorageSlope { get; private set; } = 1;
    public double StorageIntercept { get; private set; }
    /// <summary>Float value returned for missing bricks (storage value closest to 0, scaled).</summary>
    public double DefaultValue { get; private set; }
    /// <summary>True when at least one brick is ZFP-compressed (those bricks cannot be read).</summary>
    public bool HasCompressedBricks { get; private set; }

    public double InlineStart => Info.Origin[0];
    public double InlineIncrement => Info.Increment[0];
    public double CrosslineStart => Info.Origin[1];
    public double CrosslineIncrement => Info.Increment[1];
    /// <summary>First time (ms) or depth of the vertical axis, in file units.</summary>
    public double ZStart => Info.Origin[2];
    public double ZIncrement => Info.Increment[2];

    /// <summary>Annotation (inline, crossline) of the corners ordered (first,first), (last,first), (first,last), (last,last).</summary>
    public (double Inline, double Crossline)[] AnnotationCorners { get; private set; } = [];
    /// <summary>World (X, Y) of the same four corners (from the three first control points), or zeros when degenerate.</summary>
    public (double X, double Y)[] WorldCorners { get; private set; } = [];
    /// <summary>Annotation ↔ world affine transform, or null when the control points are degenerate.</summary>
    public SurveyGeometry? Geometry { get; private set; }

    private void Init()
    {
        var fh = new byte[ZgyLayout.FileHeaderSize + ZgyLayout.OffsetHeaderSize + ZgyInfoHeader.Size];
        if (ReadAt(0, fh) < fh.Length) throw new InvalidDataException("File too short to be ZGY.");
        if (fh.AsSpan(0, 4).SequenceEqual("VCS\0"u8))
            throw new NotSupportedException("Legacy compressed ZGY (\"VCS\") is not supported (OpenZGY does not read it either).");
        if (!fh.AsSpan(0, 4).SequenceEqual(ZgyLayout.Magic)) throw new InvalidDataException("Not a ZGY file (magic \"VBS\\0\" missing).");
        Version = BinaryPrimitives.ReadUInt32LittleEndian(fh.AsSpan(4));
        if (Version == 1)
            throw new NotSupportedException("ZGY v1 files (sub-tiled bricks, split-endian lookup tables) are not supported; re-save as v3 with OpenZGY or Petrel.");
        if (Version < 2 || Version > 4) throw new InvalidDataException($"Unsupported ZGY version {Version}.");

        long pos = ZgyLayout.FileHeaderSize + ZgyLayout.OffsetHeaderSize;
        Info = ZgyInfoHeader.Parse(fh.AsSpan((int)pos));
        pos += ZgyInfoHeader.Size;
        var bs = Info.BrickSize;
        var sz = Info.SurveySize;
        for (int d = 0; d < 3; d++)
        {
            if (bs[d] < 4 || bs[d] > 1024) throw new InvalidDataException($"Implausible ZGY brick size {bs[0]}×{bs[1]}×{bs[2]}.");
            if (sz[d] < 0) throw new InvalidDataException("Negative ZGY survey size.");
        }
        if (Info.DataType is ZgyDataType.IbmFloat32 || (byte)Info.DataType > 7)
            throw new NotSupportedException($"ZGY sample type {Info.DataType} is not supported.");
        BytesPerSample = ZgyLayout.BytesPerSample(Info.DataType);
        BytesPerBrick = (long)bs[0] * bs[1] * bs[2] * BytesPerSample;

        if (Info.StringListSize > 1 << 20) throw new InvalidDataException("Implausible ZGY StringList size.");
        var sl = new byte[Info.StringListSize];
        if (sl.Length > 0 && ReadAt(pos, sl) < sl.Length) throw new InvalidDataException("ZGY file truncated in StringList.");
        Info.ApplyStringList(sl);
        pos += sl.Length;

        var hh = new byte[ZgyHistogram.Size];
        if (ReadAt(pos, hh) < hh.Length) throw new InvalidDataException("ZGY file truncated in HistHeader.");
        Histogram = ZgyHistogram.Parse(hh);
        pos += hh.Length;

        LodBrickCounts = ZgyLayout.LodBrickCounts(sz, bs);
        var alphaOffsets = ZgyLayout.LutOffsets(LodBrickCounts, alpha: true);
        _brickOffsets = ZgyLayout.LutOffsets(LodBrickCounts, alpha: false);
        AlphaLookup = ReadLut(ref pos, alphaOffsets[^1]);
        BrickLookup = ReadLut(ref pos, _brickOffsets[^1]);
        HeaderSize = pos;

        foreach (var e in BrickLookup)
        {
            var info = ZgyLayout.DecodeEntry(e, Info.DataType);
            if (info.Status == ZgyBrickStatus.Compressed) HasCompressedBricks = true;
            else if (info.Status == ZgyBrickStatus.Normal && info.FileOffset + BytesPerBrick > FileLength)
                throw new InvalidDataException("The ZGY file is truncated (brick past end of file).");
        }

        (StorageSlope, StorageIntercept) = ZgyLayout.StorageToFloat(Info.DataType, Info.CodingRange[0], Info.CodingRange[1]);
        DefaultValue = ZgyLayout.DefaultStorage(Info.DataType, StorageSlope, StorageIntercept) * StorageSlope + StorageIntercept;
        ComputeCorners();
    }

    private ulong[] ReadLut(ref long pos, long entries)
    {
        if (entries < 0 || entries * 8 > FileLength) throw new InvalidDataException("ZGY lookup table larger than the file.");
        var bytes = new byte[entries * 8];
        if (ReadAt(pos, bytes) < bytes.Length) throw new InvalidDataException("ZGY file truncated in lookup table.");
        pos += bytes.Length;
        var r = new ulong[entries];
        for (long i = 0; i < entries; i++) r[i] = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)(i * 8)));
        return r;
    }

    private void ComputeCorners()
    {
        double il0 = Info.Origin[0], xl0 = Info.Origin[1];
        double il1 = il0 + Info.Increment[0] * (System.Math.Max(InlineCount, 1) - 1);
        double xl1 = xl0 + Info.Increment[1] * (System.Math.Max(CrosslineCount, 1) - 1);
        AnnotationCorners = [(il0, xl0), (il1, xl0), (il0, xl1), (il1, xl1)];
        Geometry = GeometryFromControlPoints(Info);
        WorldCorners = Geometry is { } g
            ? AnnotationCorners.Select(c => g.ToWorld(c.Inline, c.Crossline)).ToArray()
            : [(0, 0), (0, 0), (0, 0), (0, 0)];
    }

    /// <summary>
    /// Affine annotation → world transform through the first three control points (OpenZGY treats FourPoint and
    /// ThreePoint grids alike and ignores the fourth point). Null when the points are collinear.
    /// </summary>
    public static SurveyGeometry? GeometryFromControlPoints(ZgyInfoHeader h)
    {
        double i0 = h.ControlInline[0], j0 = h.ControlCrossline[0];
        double di1 = h.ControlInline[1] - i0, dj1 = h.ControlCrossline[1] - j0;
        double di2 = h.ControlInline[2] - i0, dj2 = h.ControlCrossline[2] - j0;
        double det = di1 * dj2 - di2 * dj1;
        if (System.Math.Abs(det) < 1e-12 || !double.IsFinite(det)) return null;
        double dx1 = h.ControlX[1] - h.ControlX[0], dx2 = h.ControlX[2] - h.ControlX[0];
        double dy1 = h.ControlY[1] - h.ControlY[0], dy2 = h.ControlY[2] - h.ControlY[0];
        // [dx] = [a b][di]  → solve for a (per inline) and b (per crossline)
        double ax = (dx1 * dj2 - dx2 * dj1) / det, bx = (di1 * dx2 - di2 * dx1) / det;
        double ay = (dy1 * dj2 - dy2 * dj1) / det, by = (di1 * dy2 - di2 * dy1) / det;
        if (ax == 0 && bx == 0 && ay == 0 && by == 0) return null;
        var g0 = new SurveyGeometry(h.ControlX[0], h.ControlY[0], i0, j0, ax, bx, ay, by);
        // Re-anchor at the survey origin for readability.
        var (ox, oy) = g0.ToWorld(h.Origin[0], h.Origin[1]);
        return new SurveyGeometry(ox, oy, h.Origin[0], h.Origin[1], ax, bx, ay, by);
    }

    /// <summary>Decoded lookup entry of brick (bi, bj, bk) — brick indices, not sample indices.</summary>
    public ZgyBrickInfo GetBrickInfo(int bi, int bj, int bk, int lod = 0)
    {
        long ix = ZgyLayout.LookupIndex(bi, bj, bk, lod, LodBrickCounts, _brickOffsets);
        return ZgyLayout.DecodeEntry(BrickLookup[(int)ix], Info.DataType);
    }

    /// <summary>Convert a storage value to float with the file's coding range.</summary>
    public double StorageToFloat(double storage) => storage * StorageSlope + StorageIntercept;

    /// <summary>Survey size (inlines, crosslines, samples) at a level of detail.</summary>
    public int[] SizeAtLod(int lod)
    {
        if (lod < 0 || lod >= LodCount) throw new ArgumentOutOfRangeException(nameof(lod));
        return ZgyLayout.LodSurveySize(Info.SurveySize, lod);
    }

    /// <summary>
    /// Read the box [i0, i0+ni) × [j0, j0+nj) × [k0, k0+nk) at <paramref name="lod"/> as float into
    /// <paramref name="dest"/> (layout [i][j][k], k fastest). Missing bricks yield <see cref="DefaultValue"/>.
    /// </summary>
    public void ReadRegion(int i0, int j0, int k0, int ni, int nj, int nk, Span<float> dest, int lod = 0)
    {
        var size = SizeAtLod(lod);
        if (ni <= 0 || nj <= 0 || nk <= 0) throw new ArgumentOutOfRangeException(nameof(ni), "Region size must be positive.");
        if (i0 < 0 || j0 < 0 || k0 < 0 || i0 + ni > size[0] || j0 + nj > size[1] || k0 + nk > size[2])
            throw new ArgumentOutOfRangeException(nameof(i0), $"Region outside the LOD {lod} survey {size[0]}×{size[1]}×{size[2]}.");
        if (dest.Length < (long)ni * nj * nk) throw new ArgumentException("Destination too small.", nameof(dest));
        int b0 = BrickSize[0], b1 = BrickSize[1], b2 = BrickSize[2];
        int bps = BytesPerSample;
        byte[]? buffer = null;
        try
        {
            for (int bi = i0 / b0; bi <= (i0 + ni - 1) / b0; bi++)
            for (int bj = j0 / b1; bj <= (j0 + nj - 1) / b1; bj++)
            for (int bk = k0 / b2; bk <= (k0 + nk - 1) / b2; bk++)
            {
                // Overlap of the brick with the request, in survey sample indices.
                int ia = System.Math.Max(i0, bi * b0), ib = System.Math.Min(i0 + ni, (bi + 1) * b0);
                int ja = System.Math.Max(j0, bj * b1), jb = System.Math.Min(j0 + nj, (bj + 1) * b1);
                int ka = System.Math.Max(k0, bk * b2), kb = System.Math.Min(k0 + nk, (bk + 1) * b2);
                var info = GetBrickInfo(bi, bj, bk, lod);
                switch (info.Status)
                {
                    case ZgyBrickStatus.Missing:
                    case ZgyBrickStatus.Constant:
                        float c = (float)(info.Status == ZgyBrickStatus.Missing ? DefaultValue : StorageToFloat(info.ConstantStorage));
                        for (int i = ia; i < ib; i++)
                            for (int j = ja; j < jb; j++)
                                dest.Slice((int)(((long)(i - i0) * nj + (j - j0)) * nk + (ka - k0)), kb - ka).Fill(c);
                        break;
                    case ZgyBrickStatus.Compressed:
                        throw new NotSupportedException($"Brick ({bi},{bj},{bk}) LOD {lod} is ZFP-compressed (ZGY v4); compressed ZGY is not supported by OilGas.Net. Decompress with OpenZGY (zgycopy) or export to SEG-Y.");
                    default:
                        // Read only the inline rows [ia, ib) of the brick: they are contiguous on disk.
                        int li0 = ia - bi * b0, rows = ib - ia;
                        long rowBytes = (long)b1 * b2 * bps;
                        int len = (int)(rows * rowBytes);
                        buffer ??= ArrayPool<byte>.Shared.Rent((int)BytesPerBrick);
                        if (ReadAt(info.FileOffset + li0 * rowBytes, buffer.AsSpan(0, len)) < len)
                            throw new InvalidDataException("Unexpected end of ZGY file inside a brick.");
                        for (int i = ia; i < ib; i++)
                            for (int j = ja; j < jb; j++)
                            {
                                long src = (((long)(i - ia) * b1 + (j - bj * b1)) * b2 + (ka - bk * b2)) * bps;
                                var d = dest.Slice((int)(((long)(i - i0) * nj + (j - j0)) * nk + (ka - k0)), kb - ka);
                                Decode(buffer.AsSpan((int)src, (kb - ka) * bps), d);
                            }
                        break;
                }
            }
        }
        finally
        {
            if (buffer != null) ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Read a box as a new float array (layout [i][j][k]).</summary>
    public float[] ReadRegion(int i0, int j0, int k0, int ni, int nj, int nk, int lod = 0)
    {
        var r = new float[(long)ni * nj * nk];
        ReadRegion(i0, j0, k0, ni, nj, nk, r, lod);
        return r;
    }

    /// <summary>Trace at inline index i, crossline index j.</summary>
    public float[] ReadTrace(int i, int j, int lod = 0) => ReadRegion(i, j, 0, 1, 1, SizeAtLod(lod)[2], lod);
    /// <summary>Inline section [crossline][sample].</summary>
    public float[] ReadInline(int i, int lod = 0) { var s = SizeAtLod(lod); return ReadRegion(i, 0, 0, 1, s[1], s[2], lod); }
    /// <summary>Crossline section [inline][sample].</summary>
    public float[] ReadCrossline(int j, int lod = 0) { var s = SizeAtLod(lod); return ReadRegion(0, j, 0, s[0], 1, s[2], lod); }
    /// <summary>Time/depth slice [inline][crossline] at sample k.</summary>
    public float[] ReadTimeSlice(int k, int lod = 0) { var s = SizeAtLod(lod); return ReadRegion(0, 0, k, s[0], s[1], 1, lod); }

    /// <summary>
    /// Load a full level of detail into a <see cref="SeismicVolume"/> with inline/crossline numbers, start time,
    /// sample interval (file vertical units, assumed ms for time data) and survey geometry. Bricks are decoded in parallel
    /// when the file was opened by path.
    /// </summary>
    public SeismicVolume ReadVolume(int lod = 0)
    {
        var s = SizeAtLod(lod);
        var vol = new SeismicVolume(System.Math.Max(s[0], 1), System.Math.Max(s[1], 1), System.Math.Max(s[2], 1));
        if (s[0] == 0 || s[1] == 0 || s[2] == 0) return vol;
        int f = 1 << lod;
        int b0 = BrickSize[0];
        int nbi = (s[0] + b0 - 1) / b0;
        var data = vol.Data;
        void Slab(int bi)
        {
            int ia = bi * b0, n = System.Math.Min(b0, s[0] - ia);
            ReadRegion(ia, 0, 0, n, s[1], s[2], data.AsSpan((int)((long)ia * s[1] * s[2]), (int)((long)n * s[1] * s[2])), lod);
        }
        if (_handle != null) Parallel.For(0, nbi, Slab);
        else for (int bi = 0; bi < nbi; bi++) Slab(bi);
        for (int i = 0; i < vol.InlineCount; i++) vol.Inlines[i] = (int)System.Math.Round(InlineStart + i * f * InlineIncrement);
        for (int j = 0; j < vol.CrosslineCount; j++) vol.Crosslines[j] = (int)System.Math.Round(CrosslineStart + j * f * CrosslineIncrement);
        vol.StartTimeMs = ZStart;
        vol.SampleIntervalMs = ZIncrement * f;
        vol.Geometry = Geometry;
        return vol;
    }

    private void Decode(ReadOnlySpan<byte> src, Span<float> dst)
    {
        double ad = StorageSlope, bd = StorageIntercept;
        switch (Info.DataType)
        {
            case ZgyDataType.Float32:
                for (int k = 0; k < dst.Length; k++) dst[k] = BinaryPrimitives.ReadSingleLittleEndian(src[(4 * k)..]);
                break;
            case ZgyDataType.Int8:
                for (int k = 0; k < dst.Length; k++) dst[k] = (float)((sbyte)src[k] * ad + bd);
                break;
            case ZgyDataType.UInt8:
                for (int k = 0; k < dst.Length; k++) dst[k] = (float)(src[k] * ad + bd);
                break;
            case ZgyDataType.Int16:
                for (int k = 0; k < dst.Length; k++) dst[k] = (float)(BinaryPrimitives.ReadInt16LittleEndian(src[(2 * k)..]) * ad + bd);
                break;
            case ZgyDataType.UInt16:
                for (int k = 0; k < dst.Length; k++) dst[k] = (float)(BinaryPrimitives.ReadUInt16LittleEndian(src[(2 * k)..]) * ad + bd);
                break;
            case ZgyDataType.Int32:
                for (int k = 0; k < dst.Length; k++) dst[k] = (float)(BinaryPrimitives.ReadInt32LittleEndian(src[(4 * k)..]) * ad + bd);
                break;
            case ZgyDataType.UInt32:
                for (int k = 0; k < dst.Length; k++) dst[k] = (float)(BinaryPrimitives.ReadUInt32LittleEndian(src[(4 * k)..]) * ad + bd);
                break;
            default:
                throw new NotSupportedException($"ZGY sample type {Info.DataType} is not supported.");
        }
    }

    private int ReadAt(long offset, Span<byte> buffer)
    {
        if (_handle != null)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int n = RandomAccess.Read(_handle, buffer[total..], offset + total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }
        lock (_lock)
        {
            _stream!.Position = offset;
            int total = 0;
            while (total < buffer.Length)
            {
                int n = _stream.Read(buffer[total..]);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }
    }

    public void Dispose()
    {
        _handle?.Dispose();
        if (_stream != null && !_leaveOpen) _stream.Dispose();
    }
}
