using System.Globalization;

namespace CivilEngineering.Transport;

/// <summary>Chainage (station) formatting helpers.</summary>
public static class Station
{
    /// <summary>
    /// Formats a chainage in metres as "km+mmm.mmm" (e.g. 1234.5 → "1+234.500"), the notation used
    /// on Bina Marga and AASHTO plan/profile sheets.
    /// </summary>
    public static string Format(double metres, int decimals = 3)
    {
        if (double.IsNaN(metres) || double.IsInfinity(metres)) throw new ArgumentOutOfRangeException(nameof(metres));
        if (decimals is < 0 or > 6) throw new ArgumentOutOfRangeException(nameof(decimals));
        string sign = metres < 0 ? "-" : "";
        double a = Math.Round(Math.Abs(metres), decimals);
        long km = (long)Math.Floor(a / 1000.0);
        double rest = a - km * 1000.0;
        string fmt = decimals == 0 ? "000" : "000." + new string('0', decimals);
        return sign + km.ToString(CultureInfo.InvariantCulture) + "+" + rest.ToString(fmt, CultureInfo.InvariantCulture);
    }

    /// <summary>Parses "km+mmm.mmm" (or a plain number) into metres.</summary>
    /// <exception cref="FormatException">Malformed text.</exception>
    public static double Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var t = text.Trim();
        bool neg = t.StartsWith('-');
        if (neg) t = t[1..];
        int plus = t.IndexOf('+');
        double v;
        if (plus < 0)
        {
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) throw new FormatException($"'{text}' is not a station.");
        }
        else
        {
            if (!long.TryParse(t[..plus], NumberStyles.Integer, CultureInfo.InvariantCulture, out long km) ||
                !double.TryParse(t[(plus + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double m))
                throw new FormatException($"'{text}' is not a station.");
            v = km * 1000.0 + m;
        }
        return neg ? -v : v;
    }
}

/// <summary>SplitMix64 generator with a specified, platform-independent sequence.</summary>
internal sealed class DeterministicRandom(ulong seed)
{
    private ulong _state = seed;

    public ulong NextUInt64()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    /// <summary>Exponential deviate with the given rate (1/mean).</summary>
    public double NextExponential(double rate) => -Math.Log(1.0 - NextDouble()) / rate;
}
