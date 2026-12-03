using System.Globalization;

namespace CivilEngineering.Gallery.Shared;

/// <summary>Number formatting of results (invariant culture: 12,345.6).</summary>
public static class Format
{
    /// <summary>Fixed decimals with thousands separators.</summary>
    public static string Number(double value, int decimals = 2)
    {
        if (double.IsNaN(value)) return "–";
        if (double.IsInfinity(value)) return value > 0 ? "∞" : "−∞";
        string s = value.ToString("N" + decimals, CultureInfo.InvariantCulture);
        return s.StartsWith('-') ? (s.AsSpan(1).IndexOfAnyExcept("0.,".AsSpan()) < 0 ? s[1..] : "−" + s[1..]) : s;
    }

    /// <summary>Significant digits without trailing zeros.</summary>
    public static string Significant(double value, int digits = 4) =>
        value.ToString("G" + digits, CultureInfo.InvariantCulture).Replace('-', '−');

    /// <summary>True when the text is a number as written by this class, or a placeholder for one.</summary>
    public static bool IsNumeric(string text) =>
        text is "–" or "∞" or "" || double.TryParse(text.Replace('−', '-').TrimEnd('%'), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _);
}
