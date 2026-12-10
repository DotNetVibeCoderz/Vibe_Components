using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace OilGas.Exploration;

/// <summary>
/// High-performance SEG-Y rev0/rev1/rev2 reader. Detects byte order (big/little endian) from the format code and the rev2
/// byte-order constant, EBCDIC/ASCII textual headers and extended textual headers. Supports random trace access by
/// index (positional reads — thread-safe when opened from a path), streaming enumeration and 3D geometry scanning into a
/// contiguous <see cref="SeismicVolume"/>.
/// <para>Limitation: traces are assumed fixed-length (binary-header sample count, falling back to the first trace header).</para>
/// </summary>
public sealed class SegyReader : IDisposable
{
    private readonly SafeFileHandle? _handle;
    private readonly Stream? _stream;
    private readonly bool _leaveOpen;
    private readonly object _lock = new();

    /// <summary>Open a SEG-Y file for random access (positional reads, safe for parallel use).</summary>
    public SegyReader(string path)
    {
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        FileLength = RandomAccess.GetLength(_handle);
        Init();
    }

    /// <summary>Read from a seekable stream.</summary>
    public SegyReader(Stream stream, bool leaveOpen = false)
    {
        if (!stream.CanSeek) throw new ArgumentException("A seekable stream is required.", nameof(stream));
        _stream = stream;
        _leaveOpen = leaveOpen;
        FileLength = stream.Length;
        Init();
    }

    public long FileLength { get; }
    public string TextHeader { get; private set; } = "";
    public bool TextHeaderIsEbcdic { get; private set; }
    public IReadOnlyList<string> ExtendedTextHeaders { get; private set; } = Array.Empty<string>();
    public SegyBinaryHeader BinaryHeader { get; private set; } = null!;
    public bool IsLittleEndian { get; private set; }
    public SegySampleFormat SampleFormat { get; private set; }
    public int SamplesPerTrace { get; private set; }
    public double SampleIntervalMs { get; private set; }
    public long FirstTraceOffset { get; private set; }
    public int TraceBlockSize { get; private set; }
    public long TraceCount { get; private set; }
    public int BytesPerSample { get; private set; }

    private void Init()
    {
        var head = new byte[3600];
        if (ReadAt(0, head) < 3600) throw new InvalidDataException("File too short to be SEG-Y (needs 3600-byte header).");
        TextHeader = SegyTextHeader.FromBytes(head.AsSpan(0, 3200), out var ebc);
        TextHeaderIsEbcdic = ebc;
        var bin = head.AsSpan(3200, 400);
        short fmtBe = BinaryPrimitives.ReadInt16BigEndian(bin[24..]);
        short fmtLe = BinaryPrimitives.ReadInt16LittleEndian(bin[24..]);
        int constant = BinaryPrimitives.ReadInt32BigEndian(bin[96..]);
        bool le;
        if (constant == 0x04030201) le = true;
        else if (constant == 0x01020304) le = false;
        else if (SegyFormat.IsSupported(fmtBe)) le = false;
        else if (SegyFormat.IsSupported(fmtLe)) le = true;
        else throw new NotSupportedException($"Unsupported or unrecognized SEG-Y sample format code (BE {fmtBe}, LE {fmtLe}).");
        IsLittleEndian = le;
        BinaryHeader = SegyBinaryHeader.Parse(bin, le);
        SampleFormat = BinaryHeader.Format;
        BytesPerSample = SegyFormat.BytesPerSample(SampleFormat);

        long offset = 3600;
        var ext = new List<string>();
        int extCount = BinaryHeader.ExtendedTextHeaderCount;
        if (extCount != 0)
        {
            var block = new byte[3200];
            for (int i = 0; extCount < 0 || i < extCount; i++)
            {
                if (ReadAt(offset, block) < 3200) break;
                var t = SegyTextHeader.FromBytes(block, out _);
                ext.Add(t);
                offset += 3200;
                if (extCount < 0 && t.Contains("((SEG: EndText))", StringComparison.OrdinalIgnoreCase)) break;
                if (i > 10000) break;
            }
        }
        ExtendedTextHeaders = ext;
        if (BinaryHeader.FirstTraceOffset > 0) offset = BinaryHeader.FirstTraceOffset;
        FirstTraceOffset = offset;

        int ns = BinaryHeader.SampleCount;
        int dtUs = BinaryHeader.SampleIntervalUs;
        if ((ns <= 0 || dtUs <= 0) && FileLength >= offset + 240)
        {
            var th = new byte[240];
            ReadAt(offset, th);
            var h = SegyTraceHeader.Parse(th, le);
            if (ns <= 0) ns = h.SampleCount;
            if (dtUs <= 0) dtUs = h.SampleIntervalUs;
        }
        SamplesPerTrace = ns;
        SampleIntervalMs = dtUs / 1000.0;
        TraceBlockSize = 240 + ns * BytesPerSample;
        TraceCount = TraceBlockSize > 0 ? (FileLength - offset) / TraceBlockSize : 0;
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

    private long TraceOffset(long index)
    {
        if ((ulong)index >= (ulong)TraceCount) throw new ArgumentOutOfRangeException(nameof(index), index, $"Trace index must be in [0, {TraceCount}).");
        return FirstTraceOffset + index * TraceBlockSize;
    }

    /// <summary>Read the 240-byte header of trace <paramref name="index"/> (0-based).</summary>
    public SegyTraceHeader ReadTraceHeader(long index)
    {
        Span<byte> b = stackalloc byte[240];
        ReadAt(TraceOffset(index), b);
        return SegyTraceHeader.Parse(b, IsLittleEndian);
    }

    /// <summary>Read the samples of trace <paramref name="index"/> into <paramref name="destination"/> (length ≥ SamplesPerTrace).</summary>
    public void ReadTrace(long index, Span<float> destination)
    {
        int nbytes = SamplesPerTrace * BytesPerSample;
        var buf = ArrayPool<byte>.Shared.Rent(nbytes);
        try
        {
            ReadAt(TraceOffset(index) + 240, buf.AsSpan(0, nbytes));
            SegyFormat.Decode(buf.AsSpan(0, nbytes), destination[..SamplesPerTrace], SampleFormat, IsLittleEndian);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    public float[] ReadTrace(long index)
    {
        var r = new float[SamplesPerTrace];
        ReadTrace(index, r);
        return r;
    }

    /// <summary>Read header and samples of one trace.</summary>
    public SegyTrace ReadTraceWithHeader(long index)
    {
        var buf = ArrayPool<byte>.Shared.Rent(TraceBlockSize);
        try
        {
            ReadAt(TraceOffset(index), buf.AsSpan(0, TraceBlockSize));
            var h = SegyTraceHeader.Parse(buf, IsLittleEndian);
            var s = new float[SamplesPerTrace];
            SegyFormat.Decode(buf.AsSpan(240, TraceBlockSize - 240), s, SampleFormat, IsLittleEndian);
            return new SegyTrace(index, h, s);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    /// <summary>Read <paramref name="count"/> consecutive traces into one contiguous array [trace][sample].</summary>
    public float[] ReadTraces(long first, int count)
    {
        var r = new float[(long)count * SamplesPerTrace];
        if (_handle != null && count > 64)
            Parallel.For(0, count, i => ReadTrace(first + i, r.AsSpan(i * SamplesPerTrace, SamplesPerTrace)));
        else
            for (int i = 0; i < count; i++) ReadTrace(first + i, r.AsSpan(i * SamplesPerTrace, SamplesPerTrace));
        return r;
    }

    /// <summary>Stream all traces sequentially (one buffered read per trace; constant memory).</summary>
    public IEnumerable<SegyTrace> EnumerateTraces(long start = 0, long count = long.MaxValue)
    {
        long end = System.Math.Min(TraceCount, start + System.Math.Min(count, TraceCount));
        for (long i = start; i < end; i++) yield return ReadTraceWithHeader(i);
    }

    /// <summary>Stream trace headers only (does not decode samples).</summary>
    public IEnumerable<SegyTraceHeader> EnumerateHeaders()
    {
        for (long i = 0; i < TraceCount; i++) yield return ReadTraceHeader(i);
    }

    /// <summary>Compute statistics over all trace headers.</summary>
    public TraceHeaderStatistics ScanHeaders(SegyHeaderMapping? mapping = null) =>
        TraceHeaderStatistics.Compute(EnumerateHeaders(), mapping ?? SegyHeaderMapping.Standard, IsLittleEndian);

    /// <summary>
    /// Scan inline/crossline numbers from all trace headers and assemble a regular 3D cube [il, xl, t].
    /// Missing bins are zero. Inline/crossline increments are inferred (GCD of observed steps).
    /// The survey geometry (IL/XL → XY) is fitted by least squares from CDP coordinates when available.
    /// </summary>
    public SeismicVolume ReadVolume(SegyHeaderMapping? mapping = null)
    {
        var map = mapping ?? SegyHeaderMapping.Standard;
        long n = TraceCount;
        var ils = new int[n]; var xls = new int[n];
        var xs = new double[n]; var ys = new double[n];
        var hdr = new byte[240];
        for (long i = 0; i < n; i++)
        {
            ReadAt(FirstTraceOffset + i * TraceBlockSize, hdr);
            var (il, xl, x, y) = map.Extract(SegyTraceHeader.Parse(hdr, IsLittleEndian), IsLittleEndian);
            ils[i] = il; xls[i] = xl; xs[i] = x; ys[i] = y;
        }
        var (ilMin, ilStep, nIl) = Axis(ils);
        var (xlMin, xlStep, nXl) = Axis(xls);
        var vol = new SeismicVolume(nIl, nXl, SamplesPerTrace)
        {
            SampleIntervalMs = SampleIntervalMs,
            StartTimeMs = n > 0 ? ReadTraceHeader(0).DelayRecordingTimeMs : 0,
        };
        for (int i = 0; i < nIl; i++) vol.Inlines[i] = ilMin + i * ilStep;
        for (int j = 0; j < nXl; j++) vol.Crosslines[j] = xlMin + j * xlStep;
        var data = vol.Data;
        int ns = SamplesPerTrace;
        void Load(long t)
        {
            int i = (ils[t] - ilMin) / ilStep, j = (xls[t] - xlMin) / xlStep;
            ReadTrace(t, data.AsSpan((int)(((long)i * nXl + j) * ns), ns));
        }
        if (_handle != null) Parallel.For(0L, n, Load);
        else for (long t = 0; t < n; t++) Load(t);

        // geometry from headers (needs non-collinear coordinates)
        if (nIl > 1 && nXl > 1 && xs.Any(v => v != 0))
        {
            try
            {
                var pts = new List<(double, double, double, double)>();
                long stride = System.Math.Max(1, n / 2000);
                for (long t = 0; t < n; t += stride) pts.Add((ils[t], xls[t], xs[t], ys[t]));
                vol.Geometry = SurveyGeometry.Fit(pts);
            }
            catch (Exception) { vol.Geometry = null; }
        }
        return vol;
    }

    private static (int Min, int Step, int Count) Axis(int[] values)
    {
        if (values.Length == 0) return (0, 1, 0);
        var u = values.Distinct().OrderBy(v => v).ToArray();
        int step = 0;
        for (int i = 1; i < u.Length; i++) step = Gcd(step, u[i] - u[i - 1]);
        if (step <= 0) step = 1;
        return (u[0], step, (u[^1] - u[0]) / step + 1);
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return System.Math.Abs(a); }

    public void Dispose()
    {
        _handle?.Dispose();
        if (_stream != null && !_leaveOpen) _stream.Dispose();
    }
}

/// <summary>Min/max/unique statistics of the key trace-header words.</summary>
public sealed record TraceHeaderStatistics(
    long TraceCount, int InlineMin, int InlineMax, int CrosslineMin, int CrosslineMax, int UniqueInlines, int UniqueCrosslines,
    double CdpXMin, double CdpXMax, double CdpYMin, double CdpYMax, int OffsetMin, int OffsetMax,
    int SampleCountMin, int SampleCountMax, int CdpMin, int CdpMax)
{
    /// <summary>True when every (IL, XL) bin of the bounding rectangle is populated exactly once.</summary>
    public bool IsRegular3D => UniqueInlines > 1 && UniqueCrosslines > 1 && (long)UniqueInlines * UniqueCrosslines == TraceCount;

    public static TraceHeaderStatistics Compute(IEnumerable<SegyTraceHeader> headers, SegyHeaderMapping mapping, bool littleEndian)
    {
        long n = 0;
        int ilMin = int.MaxValue, ilMax = int.MinValue, xlMin = int.MaxValue, xlMax = int.MinValue, offMin = int.MaxValue, offMax = int.MinValue;
        int nsMin = int.MaxValue, nsMax = int.MinValue, cdpMin = int.MaxValue, cdpMax = int.MinValue;
        double xMin = double.MaxValue, xMax = double.MinValue, yMin = double.MaxValue, yMax = double.MinValue;
        var uIl = new HashSet<int>(); var uXl = new HashSet<int>();
        foreach (var h in headers)
        {
            n++;
            var (il, xl, x, y) = mapping.Extract(h, littleEndian);
            ilMin = System.Math.Min(ilMin, il); ilMax = System.Math.Max(ilMax, il);
            xlMin = System.Math.Min(xlMin, xl); xlMax = System.Math.Max(xlMax, xl);
            xMin = System.Math.Min(xMin, x); xMax = System.Math.Max(xMax, x);
            yMin = System.Math.Min(yMin, y); yMax = System.Math.Max(yMax, y);
            offMin = System.Math.Min(offMin, h.Offset); offMax = System.Math.Max(offMax, h.Offset);
            nsMin = System.Math.Min(nsMin, h.SampleCount); nsMax = System.Math.Max(nsMax, h.SampleCount);
            cdpMin = System.Math.Min(cdpMin, h.Cdp); cdpMax = System.Math.Max(cdpMax, h.Cdp);
            uIl.Add(il); uXl.Add(xl);
        }
        if (n == 0) return new TraceHeaderStatistics(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        return new TraceHeaderStatistics(n, ilMin, ilMax, xlMin, xlMax, uIl.Count, uXl.Count, xMin, xMax, yMin, yMax, offMin, offMax, nsMin, nsMax, cdpMin, cdpMax);
    }
}
