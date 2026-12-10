using System.Buffers.Binary;
using System.Text;

namespace OilGas.Interop.Formats.Eclipse;

/// <summary>Identifies one summary vector: keyword (FOPR, WBHP, BPR, ...), well/group name and number (cell index, region, ...).</summary>
/// <param name="Keyword">Summary keyword.</param>
/// <param name="Name">Well or group name ("" when not applicable).</param>
/// <param name="Number">NUMS entry (cell / region number; 0 when not applicable).</param>
/// <param name="Unit">Unit string from the SMSPEC file.</param>
public readonly record struct SummaryVectorKey(string Keyword, string Name, int Number, string Unit);

/// <summary>
/// Reader for Eclipse / OPM Flow summary output: the specification file (<c>.SMSPEC</c>) and the unified summary file
/// (<c>.UNSMRY</c>), both binary Fortran-unformatted, big-endian. Each ministep's <c>PARAMS</c> record holds one value per vector.
/// Use it to compare OilGas.Net results with OPM Flow or ECLIPSE reference runs.
/// </summary>
public sealed class EclipseSummary
{
    private readonly List<float[]> _steps;

    private EclipseSummary(IReadOnlyList<SummaryVectorKey> keys, List<float[]> steps) { Keys = keys; _steps = steps; }

    /// <summary>Vectors in SMSPEC order.</summary>
    public IReadOnlyList<SummaryVectorKey> Keys { get; }

    /// <summary>Number of ministeps.</summary>
    public int StepCount => _steps.Count;

    /// <summary>Simulation time of each ministep, days (the TIME vector).</summary>
    public double[] TimeDays => Get("TIME");

    /// <summary>Load <c>CASE.SMSPEC</c> and the unified <c>CASE.UNSMRY</c> next to it (or the given path).</summary>
    public static EclipseSummary Load(string smspecPath, string? unsmryPath = null)
    {
        unsmryPath ??= Path.ChangeExtension(smspecPath, ".UNSMRY");
        if (!File.Exists(unsmryPath)) unsmryPath = Path.ChangeExtension(smspecPath, ".unsmry");
        using var spec = File.OpenRead(smspecPath);
        using var data = File.OpenRead(unsmryPath);
        return Load(spec, data);
    }

    /// <summary>Load from SMSPEC and UNSMRY streams.</summary>
    public static EclipseSummary Load(Stream smspec, Stream unsmry)
    {
        string[] keywords = [], names = [], units = [];
        int[] nums = [];
        foreach (var (kw, value) in ReadRecords(smspec))
            switch (kw)
            {
                case "KEYWORDS": keywords = (string[])value; break;
                case "WGNAMES": case "NAMES": names = (string[])value; break;
                case "UNITS": units = (string[])value; break;
                case "NUMS": nums = (int[])value; break;
            }
        if (keywords.Length == 0) throw new InvalidDataException("SMSPEC has no KEYWORDS record.");
        var keys = new SummaryVectorKey[keywords.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            string name = i < names.Length ? names[i] : "";
            if (name.StartsWith(":+:+", StringComparison.Ordinal)) name = "";
            keys[i] = new SummaryVectorKey(keywords[i], name, i < nums.Length ? nums[i] : 0, i < units.Length ? units[i] : "");
        }
        var steps = new List<float[]>();
        foreach (var (kw, value) in ReadRecords(unsmry))
            if (kw == "PARAMS") steps.Add((float[])value);
        return new EclipseSummary(keys, steps);
    }

    /// <summary>Index of a vector, or −1.</summary>
    public int IndexOf(string keyword, string? name = null, int? number = null)
    {
        for (int i = 0; i < Keys.Count; i++)
        {
            var k = Keys[i];
            if (!string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase)) continue;
            if (name is not null && !string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (number is not null && k.Number != number) continue;
            return i;
        }
        return -1;
    }

    /// <summary>Values of a vector over all ministeps.</summary>
    /// <exception cref="KeyNotFoundException">No such vector.</exception>
    public double[] Get(string keyword, string? name = null, int? number = null)
    {
        int i = IndexOf(keyword, name, number);
        if (i < 0) throw new KeyNotFoundException($"Summary vector {keyword} {name} {number} not found.");
        return _steps.Select(s => i < s.Length ? (double)s[i] : double.NaN).ToArray();
    }

    /// <summary>Value of a vector at <paramref name="timeDays"/>, linearly interpolated between ministeps.</summary>
    public double At(string keyword, double timeDays, string? name = null, int? number = null)
    {
        var t = TimeDays; var v = Get(keyword, name, number);
        if (t.Length == 0) return double.NaN;
        if (timeDays <= t[0]) return v[0];
        for (int k = 1; k < t.Length; k++)
            if (timeDays <= t[k]) return v[k - 1] + (v[k] - v[k - 1]) * (timeDays - t[k - 1]) / Math.Max(t[k] - t[k - 1], 1e-12);
        return v[^1];
    }

    // ---------------------------------------------------------------- binary records

    private static IEnumerable<(string Keyword, object Value)> ReadRecords(Stream s)
    {
        var header = new byte[16];
        while (true)
        {
            int len = ReadMarker(s, allowEof: true);
            if (len < 0) yield break;
            if (len != 16) throw new InvalidDataException($"Unexpected record header length {len}.");
            ReadExactly(s, header);
            ReadMarker(s);
            string kw = Encoding.ASCII.GetString(header, 0, 8).Trim();
            int count = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8));
            string type = Encoding.ASCII.GetString(header, 12, 4);
            yield return (kw, ReadData(s, type, count));
        }
    }

    private static object ReadData(Stream s, string type, int count)
    {
        int size = type switch
        {
            "INTE" or "REAL" or "LOGI" => 4,
            "DOUB" => 8,
            "CHAR" => 8,
            "MESS" => 0,
            _ when type.StartsWith('C') && int.TryParse(type.AsSpan(1), out int n) => n,
            _ => throw new InvalidDataException($"Unknown data type '{type}'."),
        };
        var raw = new byte[(long)count * size];
        int read = 0;
        while (read < raw.Length)
        {
            int len = ReadMarker(s);
            ReadExactly(s, raw.AsSpan(read, len));
            ReadMarker(s);
            read += len;
        }
        switch (type)
        {
            case "INTE": case "LOGI":
                { var a = new int[count]; for (int i = 0; i < count; i++) a[i] = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(4 * i)); return a; }
            case "REAL":
                { var a = new float[count]; for (int i = 0; i < count; i++) a[i] = BinaryPrimitives.ReadSingleBigEndian(raw.AsSpan(4 * i)); return a; }
            case "DOUB":
                { var a = new double[count]; for (int i = 0; i < count; i++) a[i] = BinaryPrimitives.ReadDoubleBigEndian(raw.AsSpan(8 * i)); return a; }
            case "MESS": return Array.Empty<int>();
            default:
                { var a = new string[count]; for (int i = 0; i < count; i++) a[i] = Encoding.ASCII.GetString(raw, i * size, size).Trim(); return a; }
        }
    }

    private static int ReadMarker(Stream s, bool allowEof = false)
    {
        Span<byte> b = stackalloc byte[4];
        int n = s.ReadAtLeast(b, 4, throwOnEndOfStream: false);
        if (n == 0 && allowEof) return -1;
        if (n < 4) throw new EndOfStreamException("Truncated Eclipse binary record.");
        return BinaryPrimitives.ReadInt32BigEndian(b);
    }

    private static void ReadExactly(Stream s, Span<byte> buffer) => s.ReadExactly(buffer);
}
