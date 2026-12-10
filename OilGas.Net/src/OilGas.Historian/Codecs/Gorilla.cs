using System.Numerics;
using OilGas.Core.Data;

namespace OilGas.Historian.Codecs;

/// <summary>Append-only MSB-first bit writer over a growable byte buffer.</summary>
public sealed class BitWriter
{
    private byte[] _buf;
    private long _bitPos;

    public BitWriter(int initialBytes = 256) => _buf = new byte[Math.Max(8, initialBytes)];

    public long BitLength => _bitPos;
    public int ByteLength => (int)((_bitPos + 7) >> 3);
    public ReadOnlySpan<byte> WrittenSpan => _buf.AsSpan(0, ByteLength);

    public void WriteBit(bool bit)
    {
        Ensure(1);
        if (bit) _buf[_bitPos >> 3] |= (byte)(0x80 >> (int)(_bitPos & 7));
        _bitPos++;
    }

    /// <summary>Write the low <paramref name="count"/> bits of <paramref name="value"/> (most significant first).</summary>
    public void WriteBits(ulong value, int count)
    {
        if ((uint)count > 64) throw new ArgumentOutOfRangeException(nameof(count));
        Ensure(count);
        while (count > 0)
        {
            int byteIdx = (int)(_bitPos >> 3);
            int bitOff = (int)(_bitPos & 7);
            int free = 8 - bitOff;
            int n = Math.Min(free, count);
            ulong bits = (value >> (count - n)) & ((1UL << n) - 1);
            _buf[byteIdx] |= (byte)(bits << (free - n));
            count -= n;
            _bitPos += n;
        }
    }

    private void Ensure(int bits)
    {
        long needed = (_bitPos + bits + 7) >> 3;
        if (needed > _buf.Length) Array.Resize(ref _buf, (int)Math.Max(needed, _buf.Length * 2L));
    }

    public byte[] ToArray() => WrittenSpan.ToArray();
}

/// <summary>MSB-first bit reader over a span.</summary>
public ref struct BitReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private long _bitPos;

    public readonly long BitPosition => _bitPos;

    public bool ReadBit()
    {
        if ((_bitPos >> 3) >= _data.Length) throw new EndOfStreamException("Bit stream exhausted.");
        bool b = (_data[(int)(_bitPos >> 3)] & (0x80 >> (int)(_bitPos & 7))) != 0;
        _bitPos++;
        return b;
    }

    public ulong ReadBits(int count)
    {
        ulong v = 0;
        while (count > 0)
        {
            int byteIdx = (int)(_bitPos >> 3);
            if (byteIdx >= _data.Length) throw new EndOfStreamException("Bit stream exhausted.");
            int bitOff = (int)(_bitPos & 7);
            int avail = 8 - bitOff;
            int n = Math.Min(avail, count);
            ulong bits = (ulong)((_data[byteIdx] >> (avail - n)) & ((1 << n) - 1));
            v = (v << n) | bits;
            count -= n;
            _bitPos += n;
        }
        return v;
    }
}

/// <summary>
/// Gorilla-style block codec (Facebook, VLDB 2015) adapted to .NET ticks: delta-of-delta timestamps with
/// variable-width buckets and XOR-encoded IEEE-754 values with leading/trailing zero windows, plus a 1–3 bit
/// quality stream. Regular-interval data typically compresses to ~1–2 bytes/sample.
/// </summary>
public static class GorillaCodec
{
    /// <summary>Encode parallel arrays into a compact bit stream.</summary>
    public static byte[] Encode(ReadOnlySpan<long> ticks, ReadOnlySpan<double> values, ReadOnlySpan<byte> qualities)
    {
        int n = ticks.Length;
        if (values.Length != n || qualities.Length != n) throw new ArgumentException("Array lengths differ.");
        var w = new BitWriter(Math.Max(16, n * 2));
        if (n == 0) return [];
        w.WriteBits((ulong)ticks[0], 64);
        ulong prevBits = BitConverter.DoubleToUInt64Bits(values[0]);
        w.WriteBits(prevBits, 64);
        w.WriteBits(qualities[0], 2);
        long prevTicks = ticks[0], prevDelta = 0;
        int prevLead = -1, prevTrail = 0;
        byte prevQ = qualities[0];
        for (int i = 1; i < n; i++)
        {
            long delta = ticks[i] - prevTicks;
            long dod = delta - prevDelta;
            if (dod == 0) w.WriteBit(false);
            else if (dod >= -64 && dod <= 63) { w.WriteBits(0b10, 2); w.WriteBits((ulong)dod & 0x7F, 7); }
            else if (dod >= -8192 && dod <= 8191) { w.WriteBits(0b110, 3); w.WriteBits((ulong)dod & 0x3FFF, 14); }
            else if (dod >= -8388608 && dod <= 8388607) { w.WriteBits(0b1110, 4); w.WriteBits((ulong)dod & 0xFFFFFF, 24); }
            else { w.WriteBits(0b1111, 4); w.WriteBits((ulong)dod, 64); }
            prevDelta = delta;
            prevTicks = ticks[i];

            ulong bits = BitConverter.DoubleToUInt64Bits(values[i]);
            ulong xor = bits ^ prevBits;
            if (xor == 0) w.WriteBit(false);
            else
            {
                w.WriteBit(true);
                int lead = Math.Min(31, BitOperations.LeadingZeroCount(xor));
                int trail = BitOperations.TrailingZeroCount(xor);
                if (prevLead >= 0 && lead >= prevLead && trail >= prevTrail)
                {
                    w.WriteBit(false);
                    w.WriteBits(xor >> prevTrail, 64 - prevLead - prevTrail);
                }
                else
                {
                    w.WriteBit(true);
                    int meaningful = 64 - lead - trail;
                    w.WriteBits((ulong)lead, 5);
                    w.WriteBits((ulong)(meaningful - 1), 6);
                    w.WriteBits(xor >> trail, meaningful);
                    prevLead = lead; prevTrail = trail;
                }
            }
            prevBits = bits;

            if (qualities[i] == prevQ) w.WriteBit(false);
            else { w.WriteBit(true); w.WriteBits(qualities[i], 2); prevQ = qualities[i]; }
        }
        return w.ToArray();
    }

    /// <summary>Decode <paramref name="count"/> samples.</summary>
    public static void Decode(ReadOnlySpan<byte> data, int count, Span<long> ticks, Span<double> values, Span<byte> qualities)
    {
        if (count == 0) return;
        var r = new BitReader(data);
        long t = (long)r.ReadBits(64);
        ulong bits = r.ReadBits(64);
        byte q = (byte)r.ReadBits(2);
        ticks[0] = t; values[0] = BitConverter.UInt64BitsToDouble(bits); qualities[0] = q;
        long delta = 0;
        int lead = 0, trail = 0;
        for (int i = 1; i < count; i++)
        {
            long dod;
            if (!r.ReadBit()) dod = 0;
            else if (!r.ReadBit()) dod = SignExtend(r.ReadBits(7), 7);
            else if (!r.ReadBit()) dod = SignExtend(r.ReadBits(14), 14);
            else if (!r.ReadBit()) dod = SignExtend(r.ReadBits(24), 24);
            else dod = (long)r.ReadBits(64);
            delta += dod;
            t += delta;
            ticks[i] = t;

            if (r.ReadBit())
            {
                if (r.ReadBit())
                {
                    lead = (int)r.ReadBits(5);
                    int meaningful = (int)r.ReadBits(6) + 1;
                    trail = 64 - lead - meaningful;
                }
                ulong xor = r.ReadBits(64 - lead - trail) << trail;
                bits ^= xor;
            }
            values[i] = BitConverter.UInt64BitsToDouble(bits);
            if (r.ReadBit()) q = (byte)r.ReadBits(2);
            qualities[i] = q;
        }
    }

    private static long SignExtend(ulong v, int bits) => (long)(v << (64 - bits)) >> (64 - bits);

    /// <summary>Convenience: encode samples.</summary>
    public static byte[] Encode(ReadOnlySpan<Sample> samples)
    {
        var t = new long[samples.Length]; var v = new double[samples.Length]; var q = new byte[samples.Length];
        for (int i = 0; i < samples.Length; i++) { t[i] = samples[i].Time.Ticks; v[i] = samples[i].Value; q[i] = (byte)samples[i].Quality; }
        return Encode(t, v, q);
    }

    /// <summary>Convenience: decode samples.</summary>
    public static Sample[] Decode(ReadOnlySpan<byte> data, int count)
    {
        var t = new long[count]; var v = new double[count]; var q = new byte[count];
        Decode(data, count, t, v, q);
        var r = new Sample[count];
        for (int i = 0; i < count; i++) r[i] = new Sample(new DateTime(t[i], DateTimeKind.Utc), v[i], (Quality)q[i]);
        return r;
    }
}
