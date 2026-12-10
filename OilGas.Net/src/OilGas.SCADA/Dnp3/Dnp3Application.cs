using System.Buffers.Binary;

namespace OilGas.SCADA.Dnp3;

/// <summary>Application-layer function codes (subset).</summary>
public enum Dnp3FunctionCode : byte
{
    Confirm = 0x00, Read = 0x01, Write = 0x02, Select = 0x03, Operate = 0x04, DirectOperate = 0x05,
    EnableUnsolicited = 0x14, DisableUnsolicited = 0x15,
    Response = 0x81, UnsolicitedResponse = 0x82,
}

/// <summary>Kind of point decoded from an object.</summary>
public enum Dnp3PointType : byte { BinaryInput, BinaryInputEvent, AnalogInput, AnalogInputEvent, Counter }

/// <summary>A decoded measurement.</summary>
/// <param name="Flags">DNP3 quality flags (bit0 = ONLINE; for binaries bit7 = state).</param>
public readonly record struct Dnp3Point(Dnp3PointType Type, byte Group, byte Variation, uint Index, double Value, byte Flags, DateTime? Timestamp = null)
{
    public bool IsOnline => (Flags & 0x01) != 0;
}

/// <summary>Application control octet.</summary>
public readonly record struct Dnp3ApplicationControl(bool Fir, bool Fin, bool Con, bool Uns, byte Sequence)
{
    public byte ToByte() => (byte)((Fir ? 0x80 : 0) | (Fin ? 0x40 : 0) | (Con ? 0x20 : 0) | (Uns ? 0x10 : 0) | (Sequence & 0x0F));
    public static Dnp3ApplicationControl FromByte(byte b) => new((b & 0x80) != 0, (b & 0x40) != 0, (b & 0x20) != 0, (b & 0x10) != 0, (byte)(b & 0x0F));
    public static Dnp3ApplicationControl Single(byte seq, bool con = false, bool uns = false) => new(true, true, con, uns, seq);
}

/// <summary>Object header: group, variation, qualifier and range.</summary>
public readonly record struct Dnp3ObjectHeader(byte Group, byte Variation, byte Qualifier, uint Start, uint Stop, uint Count)
{
    public int PrefixCode => (Qualifier >> 4) & 0x07;
    public int RangeCode => Qualifier & 0x0F;
}

/// <summary>Parsed application fragment.</summary>
public sealed record Dnp3Fragment(
    Dnp3ApplicationControl Control,
    Dnp3FunctionCode Function,
    ushort Iin,
    IReadOnlyList<Dnp3ObjectHeader> Headers,
    IReadOnlyList<Dnp3Point> Points,
    bool Complete,
    string? Error)
{
    /// <summary>IIN1.7 device restart.</summary>
    public bool DeviceRestart => (Iin & 0x0080) != 0;
    public bool Class1Events => (Iin & 0x0002) != 0;
    public bool Class2Events => (Iin & 0x0004) != 0;
    public bool Class3Events => (Iin & 0x0008) != 0;
    public bool NeedTime => (Iin & 0x0010) != 0;
}

/// <summary>
/// DNP3 application-layer parser (codec scope): decodes request/response headers and object headers with
/// qualifiers 0x00/0x01 (start-stop), 0x06 (all), 0x07/0x08 (count), 0x17/0x28 (count with index prefix), and
/// the point objects g1v1, g1v2, g2v1, g2v2, g30v1–v6, g32v1–v7, g20v1/v2/v5/v6 (counters). Unknown objects
/// stop parsing with <see cref="Dnp3Fragment.Complete"/> = false.
/// </summary>
public static class Dnp3Parser
{
    public static Dnp3Fragment Parse(ReadOnlySpan<byte> apdu)
    {
        if (apdu.Length < 2) throw new FormatException("APDU too short.");
        var ac = Dnp3ApplicationControl.FromByte(apdu[0]);
        var fc = (Dnp3FunctionCode)apdu[1];
        int p = 2;
        ushort iin = 0;
        if (fc is Dnp3FunctionCode.Response or Dnp3FunctionCode.UnsolicitedResponse)
        {
            if (apdu.Length < 4) throw new FormatException("Response APDU missing IIN.");
            iin = (ushort)(apdu[2] | apdu[3] << 8);
            p = 4;
        }
        var headers = new List<Dnp3ObjectHeader>();
        var points = new List<Dnp3Point>();
        bool isRequest = fc is not (Dnp3FunctionCode.Response or Dnp3FunctionCode.UnsolicitedResponse);
        try
        {
            while (p < apdu.Length)
            {
                if (apdu.Length - p < 3) return new(ac, fc, iin, headers, points, false, "Truncated object header.");
                byte g = apdu[p], v = apdu[p + 1], q = apdu[p + 2];
                p += 3;
                int range = q & 0x0F, prefix = (q >> 4) & 0x07;
                uint start = 0, stop = 0, count = 0;
                switch (range)
                {
                    case 0: start = apdu[p]; stop = apdu[p + 1]; p += 2; count = stop - start + 1; break;
                    case 1: start = BinaryPrimitives.ReadUInt16LittleEndian(apdu[p..]); stop = BinaryPrimitives.ReadUInt16LittleEndian(apdu[(p + 2)..]); p += 4; count = stop - start + 1; break;
                    case 2: start = BinaryPrimitives.ReadUInt32LittleEndian(apdu[p..]); stop = BinaryPrimitives.ReadUInt32LittleEndian(apdu[(p + 4)..]); p += 8; count = stop - start + 1; break;
                    case 6: break;
                    case 7: count = apdu[p]; p += 1; break;
                    case 8: count = BinaryPrimitives.ReadUInt16LittleEndian(apdu[p..]); p += 2; break;
                    case 9: count = BinaryPrimitives.ReadUInt32LittleEndian(apdu[p..]); p += 4; break;
                    default: return new(ac, fc, iin, headers, points, false, $"Unsupported range code {range}.");
                }
                var hdr = new Dnp3ObjectHeader(g, v, q, start, stop, count);
                headers.Add(hdr);
                if (isRequest || range == 6) continue; // requests carry no object data for READ

                int prefixSize = prefix switch { 0 => 0, 1 => 1, 2 => 2, 3 => 4, _ => -1 };
                if (prefixSize < 0) return new(ac, fc, iin, headers, points, false, $"Unsupported prefix code {prefix}.");

                if (g == 1 && v == 1)
                {
                    int bytes = (int)((count + 7) / 8);
                    for (uint i = 0; i < count; i++)
                    {
                        bool bit = (apdu[p + (int)(i >> 3)] & (1 << (int)(i & 7))) != 0;
                        points.Add(new Dnp3Point(Dnp3PointType.BinaryInput, 1, 1, start + i, bit ? 1 : 0, 0x01));
                    }
                    p += bytes;
                    continue;
                }

                int size = ObjectSize(g, v);
                if (size < 0) return new(ac, fc, iin, headers, points, false, $"Unsupported object g{g}v{v}.");
                for (uint i = 0; i < count; i++)
                {
                    uint index = start + i;
                    if (prefixSize == 1) index = apdu[p];
                    else if (prefixSize == 2) index = BinaryPrimitives.ReadUInt16LittleEndian(apdu[p..]);
                    else if (prefixSize == 4) index = BinaryPrimitives.ReadUInt32LittleEndian(apdu[p..]);
                    p += prefixSize;
                    points.Add(DecodeObject(g, v, index, apdu.Slice(p, size)));
                    p += size;
                }
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return new(ac, fc, iin, headers, points, false, "Truncated object data.");
        }
        catch (IndexOutOfRangeException)
        {
            return new(ac, fc, iin, headers, points, false, "Truncated object data.");
        }
        return new(ac, fc, iin, headers, points, true, null);
    }

    /// <summary>Encoded size in bytes of one object instance, or -1 if unsupported.</summary>
    public static int ObjectSize(byte g, byte v) => (g, v) switch
    {
        (1, 2) => 1,
        (2, 1) => 1,
        (2, 2) => 7,
        (20, 1) => 5, (20, 2) => 3, (20, 5) => 4, (20, 6) => 2,
        (30, 1) => 5, (30, 2) => 3, (30, 3) => 4, (30, 4) => 2, (30, 5) => 5, (30, 6) => 9,
        (32, 1) => 5, (32, 2) => 3, (32, 3) => 11, (32, 4) => 9, (32, 5) => 5, (32, 6) => 9, (32, 7) => 11,
        _ => -1,
    };

    private static DateTime ReadTime48(ReadOnlySpan<byte> s)
    {
        long ms = (long)s[0] | (long)s[1] << 8 | (long)s[2] << 16 | (long)s[3] << 24 | (long)s[4] << 32 | (long)s[5] << 40;
        return DateTime.UnixEpoch.AddMilliseconds(ms);
    }

    private static Dnp3Point DecodeObject(byte g, byte v, uint index, ReadOnlySpan<byte> d)
    {
        switch (g)
        {
            case 1: return new(Dnp3PointType.BinaryInput, g, v, index, (d[0] & 0x80) != 0 ? 1 : 0, d[0]);
            case 2: return new(Dnp3PointType.BinaryInputEvent, g, v, index, (d[0] & 0x80) != 0 ? 1 : 0, d[0], v == 2 ? ReadTime48(d[1..]) : null);
            case 20:
                return v switch
                {
                    1 => new(Dnp3PointType.Counter, g, v, index, BinaryPrimitives.ReadUInt32LittleEndian(d[1..]), d[0]),
                    2 => new(Dnp3PointType.Counter, g, v, index, BinaryPrimitives.ReadUInt16LittleEndian(d[1..]), d[0]),
                    5 => new(Dnp3PointType.Counter, g, v, index, BinaryPrimitives.ReadUInt32LittleEndian(d), 0x01),
                    _ => new(Dnp3PointType.Counter, g, v, index, BinaryPrimitives.ReadUInt16LittleEndian(d), 0x01),
                };
            case 30:
                return v switch
                {
                    1 => new(Dnp3PointType.AnalogInput, g, v, index, BinaryPrimitives.ReadInt32LittleEndian(d[1..]), d[0]),
                    2 => new(Dnp3PointType.AnalogInput, g, v, index, BinaryPrimitives.ReadInt16LittleEndian(d[1..]), d[0]),
                    3 => new(Dnp3PointType.AnalogInput, g, v, index, BinaryPrimitives.ReadInt32LittleEndian(d), 0x01),
                    4 => new(Dnp3PointType.AnalogInput, g, v, index, BinaryPrimitives.ReadInt16LittleEndian(d), 0x01),
                    5 => new(Dnp3PointType.AnalogInput, g, v, index, BinaryPrimitives.ReadSingleLittleEndian(d[1..]), d[0]),
                    _ => new(Dnp3PointType.AnalogInput, g, v, index, BinaryPrimitives.ReadDoubleLittleEndian(d[1..]), d[0]),
                };
            default: // 32
                return v switch
                {
                    1 => new(Dnp3PointType.AnalogInputEvent, g, v, index, BinaryPrimitives.ReadInt32LittleEndian(d[1..]), d[0]),
                    2 => new(Dnp3PointType.AnalogInputEvent, g, v, index, BinaryPrimitives.ReadInt16LittleEndian(d[1..]), d[0]),
                    3 => new(Dnp3PointType.AnalogInputEvent, g, v, index, BinaryPrimitives.ReadInt32LittleEndian(d[1..]), d[0], ReadTime48(d[5..])),
                    4 => new(Dnp3PointType.AnalogInputEvent, g, v, index, BinaryPrimitives.ReadInt16LittleEndian(d[1..]), d[0], ReadTime48(d[3..])),
                    5 => new(Dnp3PointType.AnalogInputEvent, g, v, index, BinaryPrimitives.ReadSingleLittleEndian(d[1..]), d[0]),
                    6 => new(Dnp3PointType.AnalogInputEvent, g, v, index, BinaryPrimitives.ReadDoubleLittleEndian(d[1..]), d[0]),
                    _ => new(Dnp3PointType.AnalogInputEvent, g, v, index, BinaryPrimitives.ReadSingleLittleEndian(d[1..]), d[0], ReadTime48(d[5..])),
                };
        }
    }
}

/// <summary>Builder for DNP3 application fragments (master requests and outstation responses).</summary>
public sealed class Dnp3ApduBuilder
{
    private readonly List<byte> _buf = new(64);

    private Dnp3ApduBuilder() { }

    /// <summary>Start a request (READ, CONFIRM, ...).</summary>
    public static Dnp3ApduBuilder Request(Dnp3FunctionCode function, byte sequence)
    {
        var b = new Dnp3ApduBuilder();
        b._buf.Add(Dnp3ApplicationControl.Single(sequence).ToByte());
        b._buf.Add((byte)function);
        return b;
    }

    /// <summary>Start a solicited (or unsolicited) response with internal indications.</summary>
    public static Dnp3ApduBuilder Response(byte sequence, ushort iin = 0, bool unsolicited = false, bool confirm = false)
    {
        var b = new Dnp3ApduBuilder();
        b._buf.Add(Dnp3ApplicationControl.Single(sequence, confirm || unsolicited, unsolicited).ToByte());
        b._buf.Add((byte)(unsolicited ? Dnp3FunctionCode.UnsolicitedResponse : Dnp3FunctionCode.Response));
        b._buf.Add((byte)iin);
        b._buf.Add((byte)(iin >> 8));
        return b;
    }

    /// <summary>Header with qualifier 0x06 (all objects), e.g. g60v1 class 0 in an integrity poll.</summary>
    public Dnp3ApduBuilder AllObjects(byte group, byte variation)
    {
        _buf.Add(group); _buf.Add(variation); _buf.Add(0x06);
        return this;
    }

    /// <summary>Header with 16-bit start/stop range (qualifier 0x01) and no object data (read request).</summary>
    public Dnp3ApduBuilder Range(byte group, byte variation, ushort start, ushort stop)
    {
        _buf.Add(group); _buf.Add(variation); _buf.Add(0x01);
        AddU16(start); AddU16(stop);
        return this;
    }

    private void AddU16(ushort v) { _buf.Add((byte)v); _buf.Add((byte)(v >> 8)); }
    private void AddBytes(ReadOnlySpan<byte> s) { foreach (var b in s) _buf.Add(b); }

    private void RangeHeader(byte g, byte v, ushort start, int count)
    {
        _buf.Add(g); _buf.Add(v); _buf.Add(0x01);
        AddU16(start); AddU16((ushort)(start + count - 1));
    }

    /// <summary>g1v2 binary inputs with flags (ONLINE set).</summary>
    public Dnp3ApduBuilder BinaryInputs(ushort start, ReadOnlySpan<bool> values)
    {
        RangeHeader(1, 2, start, values.Length);
        foreach (var v in values) _buf.Add((byte)(0x01 | (v ? 0x80 : 0)));
        return this;
    }

    /// <summary>g1v1 packed binary inputs.</summary>
    public Dnp3ApduBuilder PackedBinaryInputs(ushort start, ReadOnlySpan<bool> values)
    {
        RangeHeader(1, 1, start, values.Length);
        Span<byte> packed = stackalloc byte[(values.Length + 7) / 8];
        packed.Clear();
        for (int i = 0; i < values.Length; i++) if (values[i]) packed[i >> 3] |= (byte)(1 << (i & 7));
        AddBytes(packed);
        return this;
    }

    /// <summary>g30v1 32-bit analog inputs with flags.</summary>
    public Dnp3ApduBuilder AnalogInputs32(ushort start, ReadOnlySpan<int> values, byte flags = 0x01)
    {
        RangeHeader(30, 1, start, values.Length);
        Span<byte> tmp = stackalloc byte[4];
        foreach (var v in values) { _buf.Add(flags); BinaryPrimitives.WriteInt32LittleEndian(tmp, v); AddBytes(tmp); }
        return this;
    }

    /// <summary>g30v5 single-precision analog inputs with flags.</summary>
    public Dnp3ApduBuilder AnalogInputsFloat(ushort start, ReadOnlySpan<float> values, byte flags = 0x01)
    {
        RangeHeader(30, 5, start, values.Length);
        Span<byte> tmp = stackalloc byte[4];
        foreach (var v in values) { _buf.Add(flags); BinaryPrimitives.WriteSingleLittleEndian(tmp, v); AddBytes(tmp); }
        return this;
    }

    /// <summary>g32v5 float analog events with 16-bit index prefix (qualifier 0x28).</summary>
    public Dnp3ApduBuilder AnalogEventsFloat(ReadOnlySpan<(ushort Index, float Value)> events, byte flags = 0x01)
    {
        _buf.Add(32); _buf.Add(5); _buf.Add(0x28);
        AddU16((ushort)events.Length);
        Span<byte> tmp = stackalloc byte[4];
        foreach (var (i, v) in events) { AddU16(i); _buf.Add(flags); BinaryPrimitives.WriteSingleLittleEndian(tmp, v); AddBytes(tmp); }
        return this;
    }

    /// <summary>g2v1 binary events with 16-bit index prefix (qualifier 0x28).</summary>
    public Dnp3ApduBuilder BinaryEvents(ReadOnlySpan<(ushort Index, bool Value)> events)
    {
        _buf.Add(2); _buf.Add(1); _buf.Add(0x28);
        AddU16((ushort)events.Length);
        foreach (var (i, v) in events) { AddU16(i); _buf.Add((byte)(0x01 | (v ? 0x80 : 0))); }
        return this;
    }

    public byte[] ToArray() => [.. _buf];

    /// <summary>Integrity poll: READ class 1,2,3 events then class 0 static data.</summary>
    public static byte[] IntegrityPoll(byte sequence) =>
        Request(Dnp3FunctionCode.Read, sequence).AllObjects(60, 2).AllObjects(60, 3).AllObjects(60, 4).AllObjects(60, 1).ToArray();

    /// <summary>READ of class 1/2/3 event data.</summary>
    public static byte[] EventPoll(byte sequence) =>
        Request(Dnp3FunctionCode.Read, sequence).AllObjects(60, 2).AllObjects(60, 3).AllObjects(60, 4).ToArray();

    /// <summary>Application confirm for a response with CON set.</summary>
    public static byte[] Confirm(byte sequence, bool unsolicited = false) =>
        [new Dnp3ApplicationControl(true, true, false, unsolicited, sequence).ToByte(), (byte)Dnp3FunctionCode.Confirm];
}

/// <summary>
/// Codec-level DNP3 master helper: builds request frames and decodes incoming frame bytes into fragments
/// (stream framing, CRC check, transport reassembly). Pair with any byte transport (TCP 20000, serial).
/// </summary>
public sealed class Dnp3MasterCodec(ushort masterAddress, ushort outstationAddress)
{
    private readonly Dnp3Reassembler _reassembler = new();
    private readonly List<byte> _rx = [];
    private int _transportSeq;
    private byte _appSeq;

    public ushort MasterAddress { get; } = masterAddress;
    public ushort OutstationAddress { get; } = outstationAddress;

    /// <summary>Build link frames for an APDU sent to the outstation.</summary>
    public List<byte[]> EncodeRequest(ReadOnlySpan<byte> apdu) =>
        Dnp3Transport.EncodeFrames(apdu, true, OutstationAddress, MasterAddress, ref _transportSeq);

    public List<byte[]> BuildIntegrityPoll() => EncodeRequest(Dnp3ApduBuilder.IntegrityPoll(NextAppSeq()));
    public List<byte[]> BuildEventPoll() => EncodeRequest(Dnp3ApduBuilder.EventPoll(NextAppSeq()));

    private byte NextAppSeq() { byte s = _appSeq; _appSeq = (byte)((_appSeq + 1) & 0x0F); return s; }

    /// <summary>Feed received bytes; returns any complete application fragments decoded.</summary>
    public List<Dnp3Fragment> Receive(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes) _rx.Add(b);
        var result = new List<Dnp3Fragment>();
        while (true)
        {
            // resync to start bytes
            int start = -1;
            for (int i = 0; i + 1 < _rx.Count; i++) if (_rx[i] == 0x05 && _rx[i + 1] == 0x64) { start = i; break; }
            if (start < 0) { if (_rx.Count > 1) _rx.RemoveRange(0, _rx.Count - 1); break; }
            if (start > 0) _rx.RemoveRange(0, start);
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_rx);
            Dnp3LinkFrame? frame; int consumed;
            try
            {
                if (!Dnp3LinkFrame.TryDecode(span, out frame, out consumed)) break;
            }
            catch (FormatException)
            {
                _rx.RemoveRange(0, 2); // drop bad start and resync
                continue;
            }
            _rx.RemoveRange(0, consumed);
            if (frame!.UserData.Length == 0) continue;
            var apdu = _reassembler.Add(frame.UserData);
            if (apdu is not null) result.Add(Dnp3Parser.Parse(apdu));
        }
        return result;
    }
}
