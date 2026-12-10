using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace OilGas.Exploration;

/// <summary>EBCDIC (code page 037) ↔ ASCII conversion used by SEG-Y textual headers.</summary>
public static class Ebcdic
{
    private static readonly byte[] ToAsciiTable = new byte[256];
    private static readonly byte[] ToEbcdicTable = new byte[256];

    static Ebcdic()
    {
        Array.Fill(ToAsciiTable, (byte)' ');
        Array.Fill(ToEbcdicTable, (byte)0x40);
        void Map(int e, char a) { ToAsciiTable[e] = (byte)a; ToEbcdicTable[a] = (byte)e; }
        Map(0x00, '\0'); Map(0x05, '\t'); Map(0x0D, '\r'); Map(0x25, '\n'); Map(0x40, ' ');
        Map(0x4B, '.'); Map(0x4C, '<'); Map(0x4D, '('); Map(0x4E, '+'); Map(0x4F, '|');
        Map(0x50, '&'); Map(0x5A, '!'); Map(0x5B, '$'); Map(0x5C, '*'); Map(0x5D, ')'); Map(0x5E, ';');
        Map(0x60, '-'); Map(0x61, '/'); Map(0x6B, ','); Map(0x6C, '%'); Map(0x6D, '_'); Map(0x6E, '>'); Map(0x6F, '?');
        Map(0x79, '`'); Map(0x7A, ':'); Map(0x7B, '#'); Map(0x7C, '@'); Map(0x7D, '\''); Map(0x7E, '='); Map(0x7F, '"');
        Map(0xA1, '~'); Map(0xB0, '^'); Map(0xBA, '['); Map(0xBB, ']'); Map(0xC0, '{'); Map(0xD0, '}'); Map(0xE0, '\\');
        for (int i = 0; i < 9; i++)
        {
            Map(0x81 + i, (char)('a' + i)); Map(0x91 + i, (char)('j' + i));
            Map(0xC1 + i, (char)('A' + i)); Map(0xD1 + i, (char)('J' + i));
        }
        for (int i = 0; i < 8; i++) { Map(0xA2 + i, (char)('s' + i)); Map(0xE2 + i, (char)('S' + i)); }
        for (int i = 0; i < 10; i++) Map(0xF0 + i, (char)('0' + i));
        ToAsciiTable[0x4A] = (byte)'['; ToAsciiTable[0x5F] = (byte)'^'; ToAsciiTable[0x6A] = (byte)'|'; // ¢ ¬ ¦ fallbacks
    }

    public static void ToAscii(ReadOnlySpan<byte> ebcdic, Span<byte> ascii)
    {
        for (int i = 0; i < ebcdic.Length; i++) ascii[i] = ToAsciiTable[ebcdic[i]];
    }

    public static void ToEbcdic(ReadOnlySpan<byte> ascii, Span<byte> ebcdic)
    {
        for (int i = 0; i < ascii.Length; i++) ebcdic[i] = ToEbcdicTable[ascii[i]];
    }

    public static string Decode(ReadOnlySpan<byte> ebcdic)
    {
        var buf = new byte[ebcdic.Length];
        ToAscii(ebcdic, buf);
        return System.Text.Encoding.ASCII.GetString(buf);
    }

    public static byte[] Encode(string text)
    {
        var ascii = System.Text.Encoding.ASCII.GetBytes(text);
        var r = new byte[ascii.Length];
        ToEbcdic(ascii, r);
        return r;
    }

    /// <summary>Heuristic: true when the block looks EBCDIC encoded (leading 'C' = 0xC3 or more 0x40 than 0x20 bytes).</summary>
    public static bool LooksLikeEbcdic(ReadOnlySpan<byte> block)
    {
        if (block.Length == 0) return false;
        if (block[0] == 0xC3) return true;
        if (block[0] == (byte)'C') return false;
        int e = 0, a = 0;
        foreach (var b in block) { if (b == 0x40) e++; else if (b == 0x20) a++; }
        return e > a;
    }
}

/// <summary>
/// Fast IBM System/360 hexadecimal floating point ↔ IEEE 754 single conversion (SEG-Y format code 1).
/// IBM: sign(1) | exponent base-16 excess-64 (7) | fraction (24). Conversion is exact for IBM→IEEE within the
/// IEEE normal range (24-bit fractions fit the 24-bit IEEE significand) and truncating for IEEE→IBM.
/// </summary>
public static class IbmFloat
{
    /// <summary>Convert one IBM float (as native uint bits, already byte-swapped from big-endian) to IEEE.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToIeee(uint ibm)
    {
        uint frac = ibm & 0x00FFFFFF;
        if (frac == 0) return (ibm & 0x80000000) != 0 ? -0f : 0f;
        uint sign = ibm & 0x80000000;
        int exp = (int)((ibm >> 24) & 0x7F);
        int shift = BitOperations.LeadingZeroCount(frac) - 8; // normalize so bit 23 is set
        frac <<= shift;
        int e = 4 * exp - 130 - shift; // IEEE biased exponent
        if (e >= 255) return sign != 0 ? float.NegativeInfinity : float.PositiveInfinity;
        if (e <= 0)
        {
            // subnormal/underflow: fall back to exact double arithmetic
            double v = frac * System.Math.Pow(2, 4 * exp - 256 - 24 - shift);
            return (float)(sign != 0 ? -v : v);
        }
        return BitConverter.UInt32BitsToSingle(sign | ((uint)e << 23) | (frac & 0x007FFFFF));
    }

    /// <summary>Convert an IEEE single to IBM float bits (truncating the 0-3 low bits lost to hexadecimal normalization).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint FromIeee(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        uint sign = bits & 0x80000000;
        int e = (int)((bits >> 23) & 0xFF);
        uint m = bits & 0x007FFFFF;
        if (e == 0 && m == 0) return sign;
        if (e == 255) return sign | 0x7FFFFFFF; // inf/NaN → max magnitude
        if (e == 0) e = 1; else m |= 0x00800000; // subnormal
        // value = m * 2^(e-150) = frac * 16^(E-64) * 2^-24  →  4E = e + 130 + k
        int k = (4 - ((e + 130) & 3)) & 3;
        int E = (e + 130 + k) >> 2;
        m >>= k;
        while (m != 0 && (m & 0x00F00000) == 0 && E > 0) { m <<= 4; E--; }
        if (E > 127) return sign | 0x7FFFFFFF;
        if (E <= 0) return sign;
        return sign | ((uint)E << 24) | m;
    }

    /// <summary>Decode a big- or little-endian IBM float buffer into IEEE floats.</summary>
    public static void ToIeee(ReadOnlySpan<byte> src, Span<float> dst, bool littleEndian = false)
    {
        for (int i = 0; i < dst.Length; i++)
        {
            uint u = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(i * 4, 4)) : BinaryPrimitives.ReadUInt32BigEndian(src.Slice(i * 4, 4));
            dst[i] = ToIeee(u);
        }
    }

    /// <summary>Encode IEEE floats as IBM floats.</summary>
    public static void FromIeee(ReadOnlySpan<float> src, Span<byte> dst, bool littleEndian = false)
    {
        for (int i = 0; i < src.Length; i++)
        {
            uint u = FromIeee(src[i]);
            if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(i * 4, 4), u);
            else BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(i * 4, 4), u);
        }
    }
}
