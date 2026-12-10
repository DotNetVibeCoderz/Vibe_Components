using System.Buffers;

namespace OilGas.Exploration;

/// <summary>Options for <see cref="SegyWriter"/>.</summary>
/// <param name="Format">Sample format (default IBM float, the most widely compatible).</param>
/// <param name="LittleEndian">Write little-endian (rev2 allows it; big-endian is the standard).</param>
/// <param name="EbcdicTextHeader">Encode the textual header as EBCDIC (standard) or ASCII.</param>
/// <param name="Revision">SEG-Y revision major number written to bytes 3501 (1 or 2).</param>
public sealed record SegyWriterOptions(SegySampleFormat Format = SegySampleFormat.IbmFloat32, bool LittleEndian = false, bool EbcdicTextHeader = true, byte Revision = 1);

/// <summary>Streaming SEG-Y writer (fixed-length traces). Writes the 3600-byte header on construction, then one trace per call.</summary>
public sealed class SegyWriter : IDisposable
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly SegyWriterOptions _opt;
    private readonly byte[] _block;
    private int _traces;

    public SegyWriter(string path, int samplesPerTrace, double sampleIntervalMs, string? textHeader = null, SegyWriterOptions? options = null, SegyBinaryHeader? binaryHeader = null)
        : this(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20), samplesPerTrace, sampleIntervalMs, textHeader, options, binaryHeader, false) { }

    public SegyWriter(Stream stream, int samplesPerTrace, double sampleIntervalMs, string? textHeader = null, SegyWriterOptions? options = null, SegyBinaryHeader? binaryHeader = null, bool leaveOpen = false)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _opt = options ?? new SegyWriterOptions();
        SamplesPerTrace = samplesPerTrace;
        SampleIntervalUs = (int)System.Math.Round(sampleIntervalMs * 1000);
        var bh = binaryHeader ?? new SegyBinaryHeader { TraceSorting = 1 };
        bh.SampleCount = samplesPerTrace;
        bh.SampleIntervalUs = SampleIntervalUs;
        bh.OriginalSampleIntervalUs = SampleIntervalUs;
        bh.Format = _opt.Format;
        bh.RevisionMajor = _opt.Revision;
        bh.RevisionMinor = 0;
        bh.FixedLengthTraceFlag = 1;
        bh.ExtendedTextHeaderCount = 0;
        BinaryHeader = bh;
        _stream.Write(SegyTextHeader.ToBytes(textHeader ?? SegyTextHeader.Create("Written by OilGas.Net (Gravicode Studios)"), _opt.EbcdicTextHeader));
        _stream.Write(bh.ToBytes(_opt.LittleEndian));
        _block = new byte[240 + samplesPerTrace * SegyFormat.BytesPerSample(_opt.Format)];
    }

    public int SamplesPerTrace { get; }
    public int SampleIntervalUs { get; }
    public SegyBinaryHeader BinaryHeader { get; }
    public int TracesWritten => _traces;

    /// <summary>Append a trace. Sample count/interval and sequence numbers in the header are filled in automatically.</summary>
    public void WriteTrace(SegyTraceHeader header, ReadOnlySpan<float> samples)
    {
        if (samples.Length != SamplesPerTrace) throw new ArgumentException($"Trace must have {SamplesPerTrace} samples.", nameof(samples));
        _traces++;
        if (header.TraceSequenceLine == 0) header.TraceSequenceLine = _traces;
        if (header.TraceSequenceFile == 0) header.TraceSequenceFile = _traces;
        header.SampleCount = SamplesPerTrace;
        header.SampleIntervalUs = SampleIntervalUs;
        header.WriteTo(_block, _opt.LittleEndian);
        SegyFormat.Encode(samples, _block.AsSpan(240), _opt.Format, _opt.LittleEndian);
        _stream.Write(_block);
    }

    /// <summary>Write a 3D volume (inline-major) with IL/XL and CDP X/Y (from the volume geometry when present).</summary>
    public static void WriteVolume(string path, SeismicVolume volume, SegyWriterOptions? options = null, string? textHeader = null, short coordinateScalar = -100)
    {
        using var w = new SegyWriter(path, volume.SampleCount, volume.SampleIntervalMs,
            textHeader ?? SegyTextHeader.Create("OilGas.Net 3D seismic volume",
                $"INLINES {volume.Inlines[0]}-{volume.Inlines[^1]}  CROSSLINES {volume.Crosslines[0]}-{volume.Crosslines[^1]}",
                $"SAMPLES {volume.SampleCount}  INTERVAL {volume.SampleIntervalMs} MS",
                "INLINE BYTE 189  CROSSLINE BYTE 193  CDP X 181  CDP Y 185"), options);
        int cdp = 0;
        for (int i = 0; i < volume.InlineCount; i++)
            for (int j = 0; j < volume.CrosslineCount; j++)
            {
                int il = volume.Inlines[i], xl = volume.Crosslines[j];
                var h = new SegyTraceHeader
                {
                    Inline = il, Crossline = xl, FieldRecord = il, Cdp = ++cdp, CdpTrace = 1, TraceNumber = xl,
                    CoordinateScalar = coordinateScalar, DelayRecordingTimeMs = (short)volume.StartTimeMs,
                };
                if (volume.Geometry is { } g)
                {
                    var (x, y) = g.ToWorld(il, xl);
                    h.CdpX = SegyTraceHeader.RemoveScalar(x, coordinateScalar);
                    h.CdpY = SegyTraceHeader.RemoveScalar(y, coordinateScalar);
                    h.SourceX = h.GroupX = h.CdpX;
                    h.SourceY = h.GroupY = h.CdpY;
                }
                w.WriteTrace(h, volume.Trace(i, j));
            }
    }

    /// <summary>Write a 2D section stored contiguously [trace][sample].</summary>
    public static void Write2D(string path, ReadOnlySpan<float> data, int traceCount, int samplesPerTrace, double sampleIntervalMs,
        SegyWriterOptions? options = null, Func<int, SegyTraceHeader>? headerFactory = null, string? textHeader = null)
    {
        using var w = new SegyWriter(path, samplesPerTrace, sampleIntervalMs, textHeader, options);
        for (int t = 0; t < traceCount; t++)
        {
            var h = headerFactory?.Invoke(t) ?? new SegyTraceHeader { Cdp = t + 1, TraceNumber = t + 1, Crossline = t + 1, Inline = 1, CdpTrace = 1 };
            w.WriteTrace(h, data.Slice(t * samplesPerTrace, samplesPerTrace));
        }
    }

    public void Dispose()
    {
        _stream.Flush();
        if (!_leaveOpen) _stream.Dispose();
    }
}
