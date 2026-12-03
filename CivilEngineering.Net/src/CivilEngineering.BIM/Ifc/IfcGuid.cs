using System.Security.Cryptography;
using System.Text;

namespace CivilEngineering.BIM.Ifc;

/// <summary>
/// IfcGloballyUniqueId: a 128-bit GUID compressed to 22 characters of the IFC base-64 alphabet
/// <c>0-9A-Za-z_$</c> (IFC4 ADD2 TC1, IfcGloballyUniqueId; buildingSMART GUID compression).
/// The first character carries 2 bits, the remaining 21 carry 6 bits each.
/// </summary>
public static class IfcGuid
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";

    /// <summary>A new random compressed GUID.</summary>
    public static string NewId() => Compress(Guid.NewGuid());

    /// <summary>
    /// Deterministic compressed GUID derived from a name (RFC 4122 version-5 style, SHA-1). Lets
    /// generated models keep stable GlobalIds between runs.
    /// </summary>
    public static string FromName(string name)
    {
        Span<byte> hash = stackalloc byte[20];
        SHA1.HashData(Encoding.UTF8.GetBytes(name), hash);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return Compress(new Guid(hash[..16], bigEndian: true));
    }

    /// <summary>Compresses a GUID into 22 IFC base-64 characters.</summary>
    public static string Compress(Guid guid)
    {
        Span<byte> b = stackalloc byte[16];
        guid.TryWriteBytes(b, bigEndian: true, out _); // canonical textual byte order
        Span<char> r = stackalloc char[22];
        Encode(b[0], r[..2]);
        for (int g = 0; g < 5; g++)
        {
            int o = 1 + 3 * g;
            Encode((b[o] << 16) | (b[o + 1] << 8) | b[o + 2], r.Slice(2 + 4 * g, 4));
        }
        return new string(r);

        static void Encode(int value, Span<char> dst)
        {
            for (int i = dst.Length - 1; i >= 0; i--)
            {
                dst[i] = Alphabet[value & 63];
                value >>= 6;
            }
        }
    }

    /// <summary>Expands a 22-character IFC GlobalId to a GUID.</summary>
    /// <exception cref="FormatException">Wrong length, invalid character or first character above '3'.</exception>
    public static Guid Decompress(string id)
    {
        if (!TryDecompress(id, out var g)) throw new FormatException($"'{id}' is not a valid 22-character IFC GlobalId.");
        return g;
    }

    /// <summary>Validates and expands a compressed GlobalId.</summary>
    public static bool TryDecompress(string? id, out Guid guid)
    {
        guid = Guid.Empty;
        if (id is null || id.Length != 22) return false;
        Span<byte> b = stackalloc byte[16];
        if (!Decode(id.AsSpan(0, 2), out int first) || first > 255) return false;
        b[0] = (byte)first;
        for (int g = 0; g < 5; g++)
        {
            if (!Decode(id.AsSpan(2 + 4 * g, 4), out int v)) return false;
            int o = 1 + 3 * g;
            b[o] = (byte)(v >> 16);
            b[o + 1] = (byte)(v >> 8);
            b[o + 2] = (byte)v;
        }
        guid = new Guid(b, bigEndian: true);
        return true;

        static bool Decode(ReadOnlySpan<char> s, out int value)
        {
            value = 0;
            foreach (char c in s)
            {
                int k = Alphabet.IndexOf(c);
                if (k < 0) return false;
                value = (value << 6) | k;
            }
            return true;
        }
    }

    /// <summary>True when <paramref name="id"/> is a well-formed compressed GlobalId.</summary>
    public static bool IsValid(string? id) => TryDecompress(id, out _);
}
