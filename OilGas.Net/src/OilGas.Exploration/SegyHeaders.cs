using System.Buffers.Binary;
using System.Text;

namespace OilGas.Exploration;

/// <summary>SEG-Y data sample format codes (binary header bytes 3225-3226).</summary>
public enum SegySampleFormat : short
{
    IbmFloat32 = 1, Int32 = 2, Int16 = 3, IeeeFloat32 = 5, IeeeFloat64 = 6, Int8 = 8, UInt32 = 10, UInt16 = 11, UInt8 = 16,
}

/// <summary>Sample-format helpers.</summary>
public static class SegyFormat
{
    public static int BytesPerSample(SegySampleFormat f) => f switch
    {
        SegySampleFormat.IbmFloat32 or SegySampleFormat.Int32 or SegySampleFormat.IeeeFloat32 or SegySampleFormat.UInt32 => 4,
        SegySampleFormat.Int16 or SegySampleFormat.UInt16 => 2,
        SegySampleFormat.IeeeFloat64 => 8,
        SegySampleFormat.Int8 or SegySampleFormat.UInt8 => 1,
        _ => throw new NotSupportedException($"SEG-Y sample format {(int)f} is not supported."),
    };

    public static bool IsSupported(int code) => code is 1 or 2 or 3 or 5 or 6 or 8 or 10 or 11 or 16;

    /// <summary>Decode raw trace bytes into floats.</summary>
    public static void Decode(ReadOnlySpan<byte> src, Span<float> dst, SegySampleFormat f, bool littleEndian)
    {
        int n = dst.Length;
        switch (f)
        {
            case SegySampleFormat.IbmFloat32: IbmFloat.ToIeee(src, dst, littleEndian); break;
            case SegySampleFormat.IeeeFloat32:
                if (littleEndian == BitConverter.IsLittleEndian) System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(src[..(n * 4)]).CopyTo(dst);
                else
                {
                    var u = System.Runtime.InteropServices.MemoryMarshal.Cast<float, uint>(dst);
                    System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(src[..(n * 4)]).CopyTo(u);
                    BinaryPrimitives.ReverseEndianness(u, u);
                }
                break;
            case SegySampleFormat.IeeeFloat64:
                for (int i = 0; i < n; i++) dst[i] = (float)(littleEndian ? BinaryPrimitives.ReadDoubleLittleEndian(src[(i * 8)..]) : BinaryPrimitives.ReadDoubleBigEndian(src[(i * 8)..]));
                break;
            case SegySampleFormat.Int32:
                for (int i = 0; i < n; i++) dst[i] = littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(src[(i * 4)..]) : BinaryPrimitives.ReadInt32BigEndian(src[(i * 4)..]);
                break;
            case SegySampleFormat.UInt32:
                for (int i = 0; i < n; i++) dst[i] = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(src[(i * 4)..]) : BinaryPrimitives.ReadUInt32BigEndian(src[(i * 4)..]);
                break;
            case SegySampleFormat.Int16:
                for (int i = 0; i < n; i++) dst[i] = littleEndian ? BinaryPrimitives.ReadInt16LittleEndian(src[(i * 2)..]) : BinaryPrimitives.ReadInt16BigEndian(src[(i * 2)..]);
                break;
            case SegySampleFormat.UInt16:
                for (int i = 0; i < n; i++) dst[i] = littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(src[(i * 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(src[(i * 2)..]);
                break;
            case SegySampleFormat.Int8: for (int i = 0; i < n; i++) dst[i] = (sbyte)src[i]; break;
            case SegySampleFormat.UInt8: for (int i = 0; i < n; i++) dst[i] = src[i]; break;
            default: throw new NotSupportedException($"SEG-Y sample format {(int)f} is not supported.");
        }
    }

    /// <summary>Encode floats into raw trace bytes (integers are rounded and saturated).</summary>
    public static void Encode(ReadOnlySpan<float> src, Span<byte> dst, SegySampleFormat f, bool littleEndian)
    {
        int n = src.Length;
        switch (f)
        {
            case SegySampleFormat.IbmFloat32: IbmFloat.FromIeee(src, dst, littleEndian); break;
            case SegySampleFormat.IeeeFloat32:
                for (int i = 0; i < n; i++) { if (littleEndian) BinaryPrimitives.WriteSingleLittleEndian(dst[(i * 4)..], src[i]); else BinaryPrimitives.WriteSingleBigEndian(dst[(i * 4)..], src[i]); }
                break;
            case SegySampleFormat.IeeeFloat64:
                for (int i = 0; i < n; i++) { if (littleEndian) BinaryPrimitives.WriteDoubleLittleEndian(dst[(i * 8)..], src[i]); else BinaryPrimitives.WriteDoubleBigEndian(dst[(i * 8)..], src[i]); }
                break;
            case SegySampleFormat.Int32:
                for (int i = 0; i < n; i++) { int v = (int)System.Math.Clamp(System.Math.Round((double)src[i]), int.MinValue, int.MaxValue); if (littleEndian) BinaryPrimitives.WriteInt32LittleEndian(dst[(i * 4)..], v); else BinaryPrimitives.WriteInt32BigEndian(dst[(i * 4)..], v); }
                break;
            case SegySampleFormat.UInt32:
                for (int i = 0; i < n; i++) { uint v = (uint)System.Math.Clamp(System.Math.Round((double)src[i]), 0, uint.MaxValue); if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(dst[(i * 4)..], v); else BinaryPrimitives.WriteUInt32BigEndian(dst[(i * 4)..], v); }
                break;
            case SegySampleFormat.Int16:
                for (int i = 0; i < n; i++) { short v = (short)System.Math.Clamp(System.Math.Round(src[i]), short.MinValue, short.MaxValue); if (littleEndian) BinaryPrimitives.WriteInt16LittleEndian(dst[(i * 2)..], v); else BinaryPrimitives.WriteInt16BigEndian(dst[(i * 2)..], v); }
                break;
            case SegySampleFormat.UInt16:
                for (int i = 0; i < n; i++) { ushort v = (ushort)System.Math.Clamp(System.Math.Round(src[i]), 0, ushort.MaxValue); if (littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(dst[(i * 2)..], v); else BinaryPrimitives.WriteUInt16BigEndian(dst[(i * 2)..], v); }
                break;
            case SegySampleFormat.Int8: for (int i = 0; i < n; i++) dst[i] = (byte)(sbyte)System.Math.Clamp(System.Math.Round(src[i]), -128, 127); break;
            case SegySampleFormat.UInt8: for (int i = 0; i < n; i++) dst[i] = (byte)System.Math.Clamp(System.Math.Round(src[i]), 0, 255); break;
            default: throw new NotSupportedException($"SEG-Y sample format {(int)f} is not supported.");
        }
    }
}

/// <summary>SEG-Y 3200-byte textual file header (40 card images of 80 characters).</summary>
public static class SegyTextHeader
{
    public const int Size = 3200;

    /// <summary>Build a 3200-character header: each line is prefixed "C nn " and padded to 80 characters.</summary>
    public static string Create(params string[] lines)
    {
        var sb = new StringBuilder(Size);
        for (int i = 0; i < 40; i++)
        {
            string body = i < lines.Length ? lines[i] : "";
            if (i == 38 && lines.Length <= 38) body = "SEG-Y REV1";
            if (i == 39 && lines.Length <= 39) body = "END TEXTUAL HEADER";
            string line = $"C{i + 1,2} {body}";
            sb.Append(line.Length > 80 ? line[..80] : line.PadRight(80));
        }
        return sb.ToString();
    }

    /// <summary>Split a 3200-char header into 40 lines of 80 characters.</summary>
    public static string[] Lines(string text)
    {
        var r = new string[(text.Length + 79) / 80];
        for (int i = 0; i < r.Length; i++) r[i] = text.Substring(i * 80, System.Math.Min(80, text.Length - i * 80)).TrimEnd();
        return r;
    }

    public static byte[] ToBytes(string text, bool ebcdic)
    {
        var padded = text.Length >= Size ? text[..Size] : text.PadRight(Size);
        var ascii = Encoding.ASCII.GetBytes(padded);
        if (!ebcdic) return ascii;
        var e = new byte[Size];
        Ebcdic.ToEbcdic(ascii, e);
        return e;
    }

    public static string FromBytes(ReadOnlySpan<byte> raw, out bool wasEbcdic)
    {
        wasEbcdic = Ebcdic.LooksLikeEbcdic(raw);
        return wasEbcdic ? Ebcdic.Decode(raw) : Encoding.ASCII.GetString(raw);
    }
}

/// <summary>SEG-Y 400-byte binary file header (rev1/rev2 fields). Unknown bytes are preserved in <see cref="Raw"/>.</summary>
public sealed class SegyBinaryHeader
{
    public const int Size = 400;

    public byte[] Raw { get; private set; } = new byte[Size];
    public int JobId { get; set; }
    public int LineNumber { get; set; }
    public int ReelNumber { get; set; }
    public short TracesPerEnsemble { get; set; }
    public short AuxTracesPerEnsemble { get; set; }
    public int SampleIntervalUs { get; set; }
    public int OriginalSampleIntervalUs { get; set; }
    /// <summary>Samples per trace (bytes 3221-3222; rev2 extended value at 3269-3272 is used when larger).</summary>
    public int SampleCount { get; set; }
    public SegySampleFormat Format { get; set; } = SegySampleFormat.IbmFloat32;
    public short EnsembleFold { get; set; }
    /// <summary>Trace sorting code (1 = as recorded, 2 = CDP ensemble, 4 = horizontally stacked…).</summary>
    public short TraceSorting { get; set; }
    /// <summary>1 = meters, 2 = feet.</summary>
    public short MeasurementSystem { get; set; } = 1;
    public byte RevisionMajor { get; set; } = 1;
    public byte RevisionMinor { get; set; }
    public short FixedLengthTraceFlag { get; set; } = 1;
    public short ExtendedTextHeaderCount { get; set; }
    /// <summary>Rev2 byte offset of the first trace (bytes 3521-3528); 0 when not set.</summary>
    public long FirstTraceOffset { get; set; }

    public double SampleIntervalMs => SampleIntervalUs / 1000.0;

    public static SegyBinaryHeader Parse(ReadOnlySpan<byte> b, bool littleEndian)
    {
        var h = new SegyBinaryHeader { Raw = b[..Size].ToArray() };
        h.JobId = I32(b, 0, littleEndian);
        h.LineNumber = I32(b, 4, littleEndian);
        h.ReelNumber = I32(b, 8, littleEndian);
        h.TracesPerEnsemble = I16(b, 12, littleEndian);
        h.AuxTracesPerEnsemble = I16(b, 14, littleEndian);
        h.SampleIntervalUs = U16(b, 16, littleEndian);
        h.OriginalSampleIntervalUs = U16(b, 18, littleEndian);
        h.SampleCount = U16(b, 20, littleEndian);
        h.Format = (SegySampleFormat)I16(b, 24, littleEndian);
        h.EnsembleFold = I16(b, 26, littleEndian);
        h.TraceSorting = I16(b, 28, littleEndian);
        h.MeasurementSystem = I16(b, 54, littleEndian);
        h.RevisionMajor = b[300];
        h.RevisionMinor = b[301];
        h.FixedLengthTraceFlag = I16(b, 302, littleEndian);
        h.ExtendedTextHeaderCount = I16(b, 304, littleEndian);
        if (h.RevisionMajor >= 2)
        {
            int ext = I32(b, 68, littleEndian); // rev2 extended samples per trace (3269-3272)
            if (ext > h.SampleCount) h.SampleCount = ext;
            long off = littleEndian ? BinaryPrimitives.ReadInt64LittleEndian(b[320..]) : BinaryPrimitives.ReadInt64BigEndian(b[320..]);
            if (off > 3600) h.FirstTraceOffset = off;
        }
        return h;
    }

    public byte[] ToBytes(bool littleEndian)
    {
        var b = (byte[])Raw.Clone();
        W32(b, 0, JobId, littleEndian); W32(b, 4, LineNumber, littleEndian); W32(b, 8, ReelNumber, littleEndian);
        W16(b, 12, TracesPerEnsemble, littleEndian); W16(b, 14, AuxTracesPerEnsemble, littleEndian);
        W16(b, 16, (short)(ushort)SampleIntervalUs, littleEndian); W16(b, 18, (short)(ushort)OriginalSampleIntervalUs, littleEndian);
        W16(b, 20, (short)(ushort)System.Math.Min(SampleCount, 65535), littleEndian); W16(b, 22, (short)(ushort)System.Math.Min(SampleCount, 65535), littleEndian);
        W16(b, 24, (short)Format, littleEndian); W16(b, 26, EnsembleFold, littleEndian); W16(b, 28, TraceSorting, littleEndian);
        W16(b, 54, MeasurementSystem, littleEndian);
        b[300] = RevisionMajor; b[301] = RevisionMinor;
        W16(b, 302, FixedLengthTraceFlag, littleEndian); W16(b, 304, ExtendedTextHeaderCount, littleEndian);
        if (RevisionMajor >= 2)
        {
            W32(b, 68, SampleCount, littleEndian);
            W32(b, 96, 0x01020304, littleEndian); // byte-order constant
        }
        return b;
    }

    internal static int I32(ReadOnlySpan<byte> b, int o, bool le) => le ? BinaryPrimitives.ReadInt32LittleEndian(b[o..]) : BinaryPrimitives.ReadInt32BigEndian(b[o..]);
    internal static short I16(ReadOnlySpan<byte> b, int o, bool le) => le ? BinaryPrimitives.ReadInt16LittleEndian(b[o..]) : BinaryPrimitives.ReadInt16BigEndian(b[o..]);
    internal static ushort U16(ReadOnlySpan<byte> b, int o, bool le) => le ? BinaryPrimitives.ReadUInt16LittleEndian(b[o..]) : BinaryPrimitives.ReadUInt16BigEndian(b[o..]);
    internal static void W32(Span<byte> b, int o, int v, bool le) { if (le) BinaryPrimitives.WriteInt32LittleEndian(b[o..], v); else BinaryPrimitives.WriteInt32BigEndian(b[o..], v); }
    internal static void W16(Span<byte> b, int o, short v, bool le) { if (le) BinaryPrimitives.WriteInt16LittleEndian(b[o..], v); else BinaryPrimitives.WriteInt16BigEndian(b[o..], v); }
}

/// <summary>
/// SEG-Y 240-byte trace header (rev1 standard byte locations). Unmodelled bytes are preserved in <see cref="Raw"/>.
/// Coordinates are stored raw; use the <c>Scaled</c> helpers to apply the coordinate scalar (bytes 71-72).
/// </summary>
public sealed class SegyTraceHeader
{
    public const int Size = 240;

    public byte[] Raw { get; private set; } = new byte[Size];
    public int TraceSequenceLine { get; set; }
    public int TraceSequenceFile { get; set; }
    public int FieldRecord { get; set; }
    public int TraceNumber { get; set; }
    public int EnergySourcePoint { get; set; }
    public int Cdp { get; set; }
    public int CdpTrace { get; set; }
    public short TraceIdCode { get; set; } = 1;
    public int Offset { get; set; }
    public int ReceiverElevation { get; set; }
    public int SourceSurfaceElevation { get; set; }
    public short ElevationScalar { get; set; } = 1;
    public short CoordinateScalar { get; set; } = 1;
    public int SourceX { get; set; }
    public int SourceY { get; set; }
    public int GroupX { get; set; }
    public int GroupY { get; set; }
    public short CoordinateUnits { get; set; } = 1;
    public short DelayRecordingTimeMs { get; set; }
    public int SampleCount { get; set; }
    public int SampleIntervalUs { get; set; }
    public int CdpX { get; set; }
    public int CdpY { get; set; }
    public int Inline { get; set; }
    public int Crossline { get; set; }
    public int ShotPoint { get; set; }
    public short ShotPointScalar { get; set; }

    /// <summary>Apply a SEG-Y scalar: positive multiplies, negative divides, zero means 1.</summary>
    public static double ApplyScalar(double raw, short scalar) => scalar > 0 ? raw * scalar : scalar < 0 ? raw / -scalar : raw;

    /// <summary>Inverse of <see cref="ApplyScalar"/> (rounded to int).</summary>
    public static int RemoveScalar(double value, short scalar) =>
        (int)System.Math.Round(scalar > 0 ? value / scalar : scalar < 0 ? value * -scalar : value);

    public double CdpXScaled => ApplyScalar(CdpX, CoordinateScalar);
    public double CdpYScaled => ApplyScalar(CdpY, CoordinateScalar);
    public double SourceXScaled => ApplyScalar(SourceX, CoordinateScalar);
    public double SourceYScaled => ApplyScalar(SourceY, CoordinateScalar);
    public double GroupXScaled => ApplyScalar(GroupX, CoordinateScalar);
    public double GroupYScaled => ApplyScalar(GroupY, CoordinateScalar);

    /// <summary>Read a 4-byte signed integer at a 1-based SEG-Y byte position (for non-standard header layouts).</summary>
    public int GetInt32(int bytePosition1Based, bool littleEndian = false) => SegyBinaryHeader.I32(Raw, bytePosition1Based - 1, littleEndian);
    public short GetInt16(int bytePosition1Based, bool littleEndian = false) => SegyBinaryHeader.I16(Raw, bytePosition1Based - 1, littleEndian);

    public static SegyTraceHeader Parse(ReadOnlySpan<byte> b, bool le)
    {
        var h = new SegyTraceHeader { Raw = b[..Size].ToArray() };
        h.TraceSequenceLine = SegyBinaryHeader.I32(b, 0, le);
        h.TraceSequenceFile = SegyBinaryHeader.I32(b, 4, le);
        h.FieldRecord = SegyBinaryHeader.I32(b, 8, le);
        h.TraceNumber = SegyBinaryHeader.I32(b, 12, le);
        h.EnergySourcePoint = SegyBinaryHeader.I32(b, 16, le);
        h.Cdp = SegyBinaryHeader.I32(b, 20, le);
        h.CdpTrace = SegyBinaryHeader.I32(b, 24, le);
        h.TraceIdCode = SegyBinaryHeader.I16(b, 28, le);
        h.Offset = SegyBinaryHeader.I32(b, 36, le);
        h.ReceiverElevation = SegyBinaryHeader.I32(b, 40, le);
        h.SourceSurfaceElevation = SegyBinaryHeader.I32(b, 44, le);
        h.ElevationScalar = SegyBinaryHeader.I16(b, 68, le);
        h.CoordinateScalar = SegyBinaryHeader.I16(b, 70, le);
        h.SourceX = SegyBinaryHeader.I32(b, 72, le);
        h.SourceY = SegyBinaryHeader.I32(b, 76, le);
        h.GroupX = SegyBinaryHeader.I32(b, 80, le);
        h.GroupY = SegyBinaryHeader.I32(b, 84, le);
        h.CoordinateUnits = SegyBinaryHeader.I16(b, 88, le);
        h.DelayRecordingTimeMs = SegyBinaryHeader.I16(b, 108, le);
        h.SampleCount = SegyBinaryHeader.U16(b, 114, le);
        h.SampleIntervalUs = SegyBinaryHeader.U16(b, 116, le);
        h.CdpX = SegyBinaryHeader.I32(b, 180, le);
        h.CdpY = SegyBinaryHeader.I32(b, 184, le);
        h.Inline = SegyBinaryHeader.I32(b, 188, le);
        h.Crossline = SegyBinaryHeader.I32(b, 192, le);
        h.ShotPoint = SegyBinaryHeader.I32(b, 196, le);
        h.ShotPointScalar = SegyBinaryHeader.I16(b, 200, le);
        return h;
    }

    public void WriteTo(Span<byte> b, bool le)
    {
        Raw.CopyTo(b);
        SegyBinaryHeader.W32(b, 0, TraceSequenceLine, le);
        SegyBinaryHeader.W32(b, 4, TraceSequenceFile, le);
        SegyBinaryHeader.W32(b, 8, FieldRecord, le);
        SegyBinaryHeader.W32(b, 12, TraceNumber, le);
        SegyBinaryHeader.W32(b, 16, EnergySourcePoint, le);
        SegyBinaryHeader.W32(b, 20, Cdp, le);
        SegyBinaryHeader.W32(b, 24, CdpTrace, le);
        SegyBinaryHeader.W16(b, 28, TraceIdCode, le);
        SegyBinaryHeader.W32(b, 36, Offset, le);
        SegyBinaryHeader.W32(b, 40, ReceiverElevation, le);
        SegyBinaryHeader.W32(b, 44, SourceSurfaceElevation, le);
        SegyBinaryHeader.W16(b, 68, ElevationScalar, le);
        SegyBinaryHeader.W16(b, 70, CoordinateScalar, le);
        SegyBinaryHeader.W32(b, 72, SourceX, le);
        SegyBinaryHeader.W32(b, 76, SourceY, le);
        SegyBinaryHeader.W32(b, 80, GroupX, le);
        SegyBinaryHeader.W32(b, 84, GroupY, le);
        SegyBinaryHeader.W16(b, 88, CoordinateUnits, le);
        SegyBinaryHeader.W16(b, 108, DelayRecordingTimeMs, le);
        SegyBinaryHeader.W16(b, 114, (short)(ushort)System.Math.Min(SampleCount, 65535), le);
        SegyBinaryHeader.W16(b, 116, (short)(ushort)SampleIntervalUs, le);
        SegyBinaryHeader.W32(b, 180, CdpX, le);
        SegyBinaryHeader.W32(b, 184, CdpY, le);
        SegyBinaryHeader.W32(b, 188, Inline, le);
        SegyBinaryHeader.W32(b, 192, Crossline, le);
        SegyBinaryHeader.W32(b, 196, ShotPoint, le);
        SegyBinaryHeader.W16(b, 200, ShotPointScalar, le);
    }

    public override string ToString() => $"Trace {TraceSequenceFile}: IL {Inline} XL {Crossline} CDP {Cdp} ({CdpXScaled:F1}, {CdpYScaled:F1}) offset {Offset}";
}

/// <summary>Byte positions (1-based) of the key header words, for files that do not follow rev1 locations.</summary>
/// <param name="InlineByte">Default 189 (rev1). Common alternatives: 9 (field record), 221.</param>
/// <param name="CrosslineByte">Default 193 (rev1). Common alternatives: 21 (CDP), 13, 225.</param>
/// <param name="CdpXByte">Default 181 (rev1). Alternatives: 73 (source X).</param>
/// <param name="CdpYByte">Default 185 (rev1). Alternatives: 77 (source Y).</param>
public sealed record SegyHeaderMapping(int InlineByte = 189, int CrosslineByte = 193, int CdpXByte = 181, int CdpYByte = 185)
{
    public static SegyHeaderMapping Standard { get; } = new();

    internal (int Il, int Xl, double X, double Y) Extract(SegyTraceHeader h, bool le)
    {
        int il = InlineByte == 189 ? h.Inline : h.GetInt32(InlineByte, le);
        int xl = CrosslineByte == 193 ? h.Crossline : h.GetInt32(CrosslineByte, le);
        double x = CdpXByte == 181 ? h.CdpX : h.GetInt32(CdpXByte, le);
        double y = CdpYByte == 185 ? h.CdpY : h.GetInt32(CdpYByte, le);
        return (il, xl, SegyTraceHeader.ApplyScalar(x, h.CoordinateScalar), SegyTraceHeader.ApplyScalar(y, h.CoordinateScalar));
    }
}

/// <summary>A trace (header + samples).</summary>
public sealed record SegyTrace(long Index, SegyTraceHeader Header, float[] Samples);
