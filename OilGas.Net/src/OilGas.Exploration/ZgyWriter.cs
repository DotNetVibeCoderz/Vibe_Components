using System.Buffers.Binary;

namespace OilGas.Exploration;

/// <summary>Options for <see cref="ZgyWriter"/>. Unset values are derived from the <see cref="SeismicVolume"/>.</summary>
public sealed class ZgyWriterOptions
{
    /// <summary>Storage type: <see cref="ZgyDataType.Int8"/>, <see cref="ZgyDataType.Int16"/> or <see cref="ZgyDataType.Float32"/> (as OpenZGY).</summary>
    public ZgyDataType DataType { get; init; } = ZgyDataType.Float32;
    /// <summary>Integer types: float values of the lowest/highest storage value. Default: the data min/max.</summary>
    public (float Min, float Max)? CodingRange { get; init; }
    /// <summary>First inline annotation (default <c>volume.Inlines[0]</c>).</summary>
    public double? InlineStart { get; init; }
    /// <summary>Inline annotation increment (default from <c>volume.Inlines</c>, else 1).</summary>
    public double? InlineIncrement { get; init; }
    public double? CrosslineStart { get; init; }
    public double? CrosslineIncrement { get; init; }
    /// <summary>First time/depth (default <c>volume.StartTimeMs</c>).</summary>
    public double? ZStart { get; init; }
    /// <summary>Vertical increment (default <c>volume.SampleIntervalMs</c>).</summary>
    public double? ZIncrement { get; init; }
    /// <summary>World (X, Y) of the corners (first,first), (last,first), (first,last), (last,last). Default from <c>volume.Geometry</c>, else zeros.</summary>
    public (double X, double Y)[]? WorldCorners { get; init; }
    public ZgyHorizontalDimension HorizontalDimension { get; init; } = ZgyHorizontalDimension.Length;
    public string HorizontalUnitName { get; init; } = "m";
    /// <summary>Factor converting horizontal file units to SI (metres).</summary>
    public double HorizontalUnitFactor { get; init; } = 1;
    public ZgyVerticalDimension VerticalDimension { get; init; } = ZgyVerticalDimension.SeismicTwt;
    public string VerticalUnitName { get; init; } = "ms";
    /// <summary>Factor converting vertical file units to SI (0.001 for ms → s).</summary>
    public double VerticalUnitFactor { get; init; } = 0.001;
    public string SourceName { get; init; } = "";
    public string SourceDescription { get; init; } = "";
    public string ProjectionSystem { get; init; } = "";
    /// <summary>Generate the low-resolution levels (2×2×2 average decimation). When false the LOD &gt; 0 entries stay "missing".</summary>
    public bool WriteLods { get; init; } = true;
    /// <summary>Store bricks whose used samples are all equal as constant-value lookup entries (no file space).</summary>
    public bool UseConstantBricks { get; init; } = true;
    /// <summary>Brick edge length (OpenZGY only supports 64 in practice).</summary>
    public int BrickSize { get; init; } = 64;
}

/// <summary>
/// Writes <b>uncompressed ZGY v3</b> files following the OpenZGY on-disk layout (<c>ZgyInternalMeta::initFromScratch</c>
/// and <c>flushMeta</c>): FileHeader "VBS\0"/3, 1-byte OffsetHeader, 337-byte InfoHeader (FourPoint grid, curorig 0,
/// cursize = size, srvorig = orig, srvsize = size·inc), StringList, HistHeader, all-missing AlphaLUP, BrickLUP, zero
/// padding to a multiple of the brick byte size, then 64³ bricks ([inline][crossline][sample], sample fastest, little
/// endian). Edge-brick padding holds the default (≈0) storage value.
/// <para>Differences from files written by OpenZGY that do not affect readability: LODs use a plain 2×2×2 average
/// (OpenZGY defaults to a low-pass/weighted-average pair), the histogram is computed over the coding range
/// (integer) or data range (float) with 256 bins, and no alpha tiles are written.</para>
/// </summary>
public static class ZgyWriter
{
    /// <summary>Write a volume to a new ZGY file.</summary>
    public static void Write(string path, SeismicVolume volume, ZgyWriterOptions? options = null)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Write(fs, volume, options);
    }

    /// <summary>Write a volume to a seekable stream (positioned at the start of the ZGY data).</summary>
    public static void Write(Stream stream, SeismicVolume volume, ZgyWriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(volume);
        if (!stream.CanSeek || !stream.CanWrite) throw new ArgumentException("A writable, seekable stream is required.", nameof(stream));
        var o = options ?? new ZgyWriterOptions();
        if (o.DataType is not (ZgyDataType.Int8 or ZgyDataType.Int16 or ZgyDataType.Float32))
            throw new NotSupportedException("ZGY writing supports Int8, Int16 and Float32 storage.");
        if (o.BrickSize < 4 || o.BrickSize > 1024) throw new ArgumentOutOfRangeException(nameof(options), "Brick size must be 4..1024.");

        int n0 = volume.InlineCount, n1 = volume.CrosslineCount, n2 = volume.SampleCount;
        int bs = o.BrickSize;
        var dt = o.DataType;
        int bps = ZgyLayout.BytesPerSample(dt);
        long bytesPerBrick = (long)bs * bs * bs * bps;

        // --- data range, coding range and storage transform
        float dmin = float.PositiveInfinity, dmax = float.NegativeInfinity;
        foreach (var v in volume.Data) if (float.IsFinite(v)) { if (v < dmin) dmin = v; if (v > dmax) dmax = v; }
        if (!float.IsFinite(dmin)) { dmin = 0; dmax = 0; }
        float lo, hi;
        if (dt == ZgyDataType.Float32) (lo, hi) = (dmin, dmax);
        else
        {
            (lo, hi) = o.CodingRange ?? (dmin, dmax);
            if (!(hi > lo)) { lo -= 1; hi += 1; }
        }
        var (slope, intercept) = ZgyLayout.StorageToFloat(dt, lo, hi);
        var (lowest, highest, isInt) = ZgyLayout.Range(dt);
        double defStorage = ZgyLayout.DefaultStorage(dt, slope, intercept);

        // --- InfoHeader
        double ilStart = o.InlineStart ?? volume.Inlines[0];
        double ilInc = o.InlineIncrement ?? (n0 > 1 ? volume.Inlines[1] - volume.Inlines[0] : 1);
        double xlStart = o.CrosslineStart ?? volume.Crosslines[0];
        double xlInc = o.CrosslineIncrement ?? (n1 > 1 ? volume.Crosslines[1] - volume.Crosslines[0] : 1);
        if (ilInc == 0) ilInc = 1;
        if (xlInc == 0) xlInc = 1;
        var h = new ZgyInfoHeader
        {
            BrickSize = [bs, bs, bs],
            DataType = dt,
            SourceType = dt,
            CodingRange = [lo, hi],
            DataId = Guid.NewGuid().ToByteArray(),
            VersionId = Guid.NewGuid().ToByteArray(),
            PreviousId = new byte[16],
            Origin = [(float)ilStart, (float)xlStart, (float)(o.ZStart ?? volume.StartTimeMs)],
            Increment = [(float)ilInc, (float)xlInc, (float)(o.ZIncrement ?? volume.SampleIntervalMs)],
            SurveySize = [n0, n1, n2],
            CurOrigin = [0, 0, 0],
            CurSize = [n0, n1, n2],
            GridDefinition = 3, // FourPoint
            HorizontalDimension = o.HorizontalDimension,
            HorizontalUnitFactor = o.HorizontalUnitFactor,
            VerticalDimension = o.VerticalDimension,
            VerticalUnitFactor = o.VerticalUnitFactor,
            SourceName = o.SourceName,
            SourceDescription = o.SourceDescription,
            ProjectionSystem = o.ProjectionSystem,
            HorizontalUnitName = o.HorizontalUnitName,
            VerticalUnitName = o.VerticalUnitName,
        };
        h.SrvOrigin = (float[])h.Origin.Clone();
        h.SrvSize = [n0 * h.Increment[0], n1 * h.Increment[1], n2 * h.Increment[2]];
        // Annotation corners (stored in float, as OpenZGY does) and world corners.
        float[] beg = [h.Origin[0], h.Origin[1]];
        float[] end = [h.Origin[0] + h.Increment[0] * (n0 - 1), h.Origin[1] + h.Increment[1] * (n1 - 1)];
        h.ControlInline = [beg[0], end[0], beg[0], end[0]];
        h.ControlCrossline = [beg[1], beg[1], end[1], end[1]];
        var corners = o.WorldCorners
            ?? (volume.Geometry is { } g
                ? Enumerable.Range(0, 4).Select(c => g.ToWorld(h.ControlInline[c], h.ControlCrossline[c])).ToArray()
                : new (double, double)[4]);
        if (corners.Length != 4) throw new ArgumentException("WorldCorners needs exactly 4 points.", nameof(options));
        h.ControlX = corners.Select(c => c.X).ToArray();
        h.ControlY = corners.Select(c => c.Y).ToArray();

        // --- statistics & histogram over LOD 0 (values as they will read back)
        float Quant(float v) => isInt ? (float)(Encode(v) * slope + intercept) : v;
        double Encode(float v)
        {
            if (!float.IsFinite(v)) return defStorage;
            double s = System.Math.Round((v - intercept) / slope);
            return s < lowest ? lowest : s > highest ? highest : s;
        }
        var hist = new ZgyHistogram();
        float hmin = isInt ? lo : dmin, hmax = isInt ? hi : dmax;
        hist.Min = hmin; hist.Max = hmax;
        long cnt = 0; double sum = 0, ssq = 0; float smin = float.PositiveInfinity, smax = float.NegativeInfinity;
        foreach (var raw in volume.Data)
        {
            if (!float.IsFinite(raw)) continue;
            float v = Quant(raw);
            cnt++; sum += v; ssq += (double)v * v;
            if (v < smin) smin = v;
            if (v > smax) smax = v;
            int bin = hmax > hmin ? (int)System.Math.Round((v - hmin) / ((double)hmax - hmin) * 255) : 0;
            hist.Bins[System.Math.Clamp(bin, 0, 255)]++;
        }
        hist.SampleCount = cnt;
        h.StatCount = cnt; h.StatSum = sum; h.StatSumSquares = ssq;
        h.StatMin = cnt > 0 ? smin : 0; h.StatMax = cnt > 0 ? smax : 0;

        // --- layout
        var lods = ZgyLayout.LodBrickCounts(h.SurveySize, h.BrickSize);
        var alphaOffsets = ZgyLayout.LutOffsets(lods, alpha: true);
        var brickOffsets = ZgyLayout.LutOffsets(lods, alpha: false);
        var lut = new ulong[brickOffsets[^1]];
        var sl = h.BuildStringList();
        long headerSize = ZgyLayout.FileHeaderSize + ZgyLayout.OffsetHeaderSize + ZgyInfoHeader.Size + sl.Length
                          + ZgyHistogram.Size + alphaOffsets[^1] * 8 + brickOffsets[^1] * 8;
        long padded = (headerSize + bytesPerBrick - 1) / bytesPerBrick * bytesPerBrick;
        long start = stream.Position;
        stream.SetLength(start + padded);
        long next = padded;

        // --- bricks, LOD by LOD
        var brick = new byte[bytesPerBrick];
        float[] level = volume.Data;
        int[] size = [n0, n1, n2];
        int lodCount = o.WriteLods ? lods.Count : 1;
        for (int lod = 0; lod < lodCount; lod++)
        {
            if (lod > 0) (level, size) = Decimate(level, size);
            if (size[0] == 0 || n0 == 0) break;
            var bc = lods[lod];
            for (int bk = 0; bk < bc[2]; bk++)
            for (int bj = 0; bj < bc[1]; bj++)
            for (int bi = 0; bi < bc[0]; bi++)
            {
                bool constant = true, hasFirst = false; double first = 0;
                for (int li = 0; li < bs; li++)
                for (int lj = 0; lj < bs; lj++)
                {
                    int i = bi * bs + li, j = bj * bs + lj;
                    long rowStart = ((long)li * bs + lj) * bs;
                    for (int lk = 0; lk < bs; lk++)
                    {
                        int k = bk * bs + lk;
                        bool inside = i < size[0] && j < size[1] && k < size[2];
                        double s = inside ? (isInt ? Encode(level[((long)i * size[1] + j) * size[2] + k]) : level[((long)i * size[1] + j) * size[2] + k]) : defStorage;
                        if (inside)
                        {
                            if (!hasFirst) { first = s; hasFirst = true; }
                            else if (constant && BitConverter.DoubleToInt64Bits(s) != BitConverter.DoubleToInt64Bits(first)) constant = false;
                        }
                        Put(brick, (rowStart + lk) * bps, s, dt);
                    }
                }
                long ix = ZgyLayout.LookupIndex(bi, bj, bk, lod, lods, brickOffsets);
                if (constant && o.UseConstantBricks && hasFirst)
                    lut[ix] = ZgyLayout.EncodeConstant(first, dt);
                else
                {
                    stream.Position = start + next;
                    stream.Write(brick);
                    lut[ix] = (ulong)next;
                    next += bytesPerBrick;
                }
            }
        }

        // --- headers
        var header = new byte[padded];
        var span = header.AsSpan();
        ZgyLayout.Magic.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 3);
        int p = ZgyLayout.FileHeaderSize + ZgyLayout.OffsetHeaderSize; // OffsetHeader: one zero byte
        h.WriteTo(span[p..]); p += ZgyInfoHeader.Size;
        sl.CopyTo(span[p..]); p += sl.Length;
        hist.WriteTo(span[p..]); p += ZgyHistogram.Size;
        p += (int)(alphaOffsets[^1] * 8); // alpha tiles: all missing (0)
        foreach (var e in lut) { BinaryPrimitives.WriteUInt64LittleEndian(span[p..], e); p += 8; }
        stream.Position = start;
        stream.Write(header);
        stream.SetLength(start + next);
        stream.Position = start + next;
        stream.Flush();
    }

    private static void Put(byte[] b, long offset, double s, ZgyDataType dt)
    {
        var span = b.AsSpan((int)offset);
        switch (dt)
        {
            case ZgyDataType.Int8: span[0] = (byte)(sbyte)s; break;
            case ZgyDataType.Int16: BinaryPrimitives.WriteInt16LittleEndian(span, (short)s); break;
            default: BinaryPrimitives.WriteSingleLittleEndian(span, (float)s); break;
        }
    }

    /// <summary>2×2×2 average decimation (partial cells at odd edges average the available samples; NaNs ignored).</summary>
    internal static (float[] Data, int[] Size) Decimate(float[] src, int[] s)
    {
        int[] d = [(s[0] + 1) / 2, (s[1] + 1) / 2, (s[2] + 1) / 2];
        var r = new float[(long)d[0] * d[1] * d[2]];
        Parallel.For(0, d[0], i =>
        {
            for (int j = 0; j < d[1]; j++)
            for (int k = 0; k < d[2]; k++)
            {
                double acc = 0; int n = 0;
                for (int a = 2 * i; a < System.Math.Min(2 * i + 2, s[0]); a++)
                for (int b = 2 * j; b < System.Math.Min(2 * j + 2, s[1]); b++)
                for (int c = 2 * k; c < System.Math.Min(2 * k + 2, s[2]); c++)
                {
                    float v = src[((long)a * s[1] + b) * s[2] + c];
                    if (float.IsFinite(v)) { acc += v; n++; }
                }
                r[((long)i * d[1] + j) * d[2] + k] = n > 0 ? (float)(acc / n) : 0f;
            }
        });
        return (r, d);
    }
}
