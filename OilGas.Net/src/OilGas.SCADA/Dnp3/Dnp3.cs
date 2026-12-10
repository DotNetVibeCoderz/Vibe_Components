using System.Buffers.Binary;

namespace OilGas.SCADA.Dnp3;

/// <summary>DNP3 CRC-16 (polynomial 0x3D65, reflected, init 0, final complement; transmitted LSB first).</summary>
public static class Dnp3Crc
{
    private static readonly ushort[] Table = Build();

    private static ushort[] Build()
    {
        var t = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            ushort c = (ushort)i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (ushort)((c >> 1) ^ 0xA6BC) : (ushort)(c >> 1);
            t[i] = c;
        }
        return t;
    }

    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var b in data) crc = (ushort)((crc >> 8) ^ Table[(crc ^ b) & 0xFF]);
        return (ushort)~crc;
    }

    public static void Write(ReadOnlySpan<byte> data, Span<byte> dest) => BinaryPrimitives.WriteUInt16LittleEndian(dest, Compute(data));

    public static bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> crc) => BinaryPrimitives.ReadUInt16LittleEndian(crc) == Compute(data);
}

/// <summary>Link-layer function codes (primary and secondary share numeric space; see <see cref="Dnp3LinkFrame.IsPrimary"/>).</summary>
public enum Dnp3LinkFunction : byte
{
    ResetLinkStates = 0, TestLinkStates = 2, ConfirmedUserData = 3, UnconfirmedUserData = 4, RequestLinkStatus = 9,
    Ack = 0, Nack = 1, LinkStatus = 11, NotSupported = 15,
}

/// <summary>
/// DNP3 data link frame (IEEE 1815 FT3): 0x05 0x64, LEN, CTRL, DEST, SRC, header CRC, then user data in
/// 16-byte blocks each followed by a CRC.
/// </summary>
public sealed record Dnp3LinkFrame(byte Control, ushort Destination, ushort Source, byte[] UserData)
{
    public const int MaxUserData = 250;

    public bool Direction => (Control & 0x80) != 0;
    public bool IsPrimary => (Control & 0x40) != 0;
    public bool Fcb => (Control & 0x20) != 0;
    public bool Fcv => (Control & 0x10) != 0;
    public byte Function => (byte)(Control & 0x0F);

    /// <summary>Build a control byte.</summary>
    public static byte MakeControl(bool fromMaster, bool primary, byte function, bool fcb = false, bool fcv = false) =>
        (byte)((fromMaster ? 0x80 : 0) | (primary ? 0x40 : 0) | (fcb ? 0x20 : 0) | (fcv ? 0x10 : 0) | (function & 0x0F));

    /// <summary>Unconfirmed user data frame carrying a transport segment.</summary>
    public static Dnp3LinkFrame UnconfirmedData(bool fromMaster, ushort destination, ushort source, byte[] tpdu) =>
        new(MakeControl(fromMaster, true, (byte)Dnp3LinkFunction.UnconfirmedUserData), destination, source, tpdu);

    public static int EncodedLength(int userDataLength) => 10 + userDataLength + 2 * ((userDataLength + 15) / 16);

    public byte[] Encode()
    {
        if (UserData.Length > MaxUserData) throw new ArgumentException("DNP3 link user data exceeds 250 bytes.");
        var buf = new byte[EncodedLength(UserData.Length)];
        buf[0] = 0x05; buf[1] = 0x64;
        buf[2] = (byte)(5 + UserData.Length);
        buf[3] = Control;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), Destination);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6), Source);
        Dnp3Crc.Write(buf.AsSpan(0, 8), buf.AsSpan(8));
        int p = 10;
        for (int off = 0; off < UserData.Length; off += 16)
        {
            int n = Math.Min(16, UserData.Length - off);
            UserData.AsSpan(off, n).CopyTo(buf.AsSpan(p));
            Dnp3Crc.Write(buf.AsSpan(p, n), buf.AsSpan(p + n));
            p += n + 2;
        }
        return buf;
    }

    /// <summary>
    /// Try to decode one frame from the start of <paramref name="data"/>. Returns false if more bytes are needed;
    /// throws <see cref="FormatException"/> on start/CRC errors.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out Dnp3LinkFrame? frame, out int consumed)
    {
        frame = null; consumed = 0;
        if (data.Length < 10) return false;
        if (data[0] != 0x05 || data[1] != 0x64) throw new FormatException("Missing DNP3 start bytes 0x05 0x64.");
        int len = data[2];
        if (len < 5) throw new FormatException("Invalid DNP3 length.");
        if (!Dnp3Crc.Verify(data[..8], data.Slice(8, 2))) throw new FormatException("DNP3 header CRC error.");
        int userLen = len - 5;
        int total = EncodedLength(userLen);
        if (data.Length < total) return false;
        var user = new byte[userLen];
        int p = 10;
        for (int off = 0; off < userLen; off += 16)
        {
            int n = Math.Min(16, userLen - off);
            if (!Dnp3Crc.Verify(data.Slice(p, n), data.Slice(p + n, 2))) throw new FormatException($"DNP3 data block CRC error at offset {off}.");
            data.Slice(p, n).CopyTo(user.AsSpan(off));
            p += n + 2;
        }
        frame = new Dnp3LinkFrame(data[3], BinaryPrimitives.ReadUInt16LittleEndian(data[4..]), BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), user);
        consumed = total;
        return true;
    }
}

/// <summary>Transport function: 1-byte header (FIN, FIR, 6-bit sequence) segmenting APDUs into link frames.</summary>
public static class Dnp3Transport
{
    public const int MaxSegmentData = 249;

    public static byte Header(bool fin, bool fir, int seq) => (byte)((fin ? 0x80 : 0) | (fir ? 0x40 : 0) | (seq & 0x3F));

    /// <summary>Split an APDU into transport segments (TPDUs); <paramref name="sequence"/> is advanced per segment.</summary>
    public static List<byte[]> Segment(ReadOnlySpan<byte> apdu, ref int sequence)
    {
        var list = new List<byte[]>();
        int off = 0;
        do
        {
            int n = Math.Min(MaxSegmentData, apdu.Length - off);
            var seg = new byte[n + 1];
            seg[0] = Header(off + n >= apdu.Length, off == 0, sequence);
            sequence = (sequence + 1) & 0x3F;
            apdu.Slice(off, n).CopyTo(seg.AsSpan(1));
            list.Add(seg);
            off += n;
        } while (off < apdu.Length);
        return list;
    }

    /// <summary>Encode an APDU into complete link frames (unconfirmed user data).</summary>
    public static List<byte[]> EncodeFrames(ReadOnlySpan<byte> apdu, bool fromMaster, ushort destination, ushort source, ref int sequence)
    {
        var frames = new List<byte[]>();
        foreach (var seg in Segment(apdu, ref sequence))
            frames.Add(Dnp3LinkFrame.UnconfirmedData(fromMaster, destination, source, seg).Encode());
        return frames;
    }
}

/// <summary>Reassembles transport segments into APDUs.</summary>
public sealed class Dnp3Reassembler
{
    private readonly List<byte> _buffer = [];
    private int _expectedSeq = -1;

    /// <summary>Add a TPDU; returns the complete APDU when the FIN segment arrives, otherwise null.</summary>
    public byte[]? Add(ReadOnlySpan<byte> tpdu)
    {
        if (tpdu.Length < 1) return null;
        byte h = tpdu[0];
        bool fir = (h & 0x40) != 0, fin = (h & 0x80) != 0;
        int seq = h & 0x3F;
        if (fir) { _buffer.Clear(); _expectedSeq = seq; }
        else if (_expectedSeq < 0 || seq != _expectedSeq) { _buffer.Clear(); _expectedSeq = -1; return null; }
        _buffer.AddRange(tpdu[1..]);
        _expectedSeq = (seq + 1) & 0x3F;
        if (!fin) return null;
        var apdu = _buffer.ToArray();
        _buffer.Clear();
        _expectedSeq = -1;
        return apdu;
    }
}
