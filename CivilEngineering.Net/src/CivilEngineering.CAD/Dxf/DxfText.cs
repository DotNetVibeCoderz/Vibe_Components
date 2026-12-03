using System.Globalization;
using System.Text;

namespace CivilEngineering.CAD.Dxf;

/// <summary>Decoding and encoding of DXF text values: %% control codes, \U+XXXX escapes and MTEXT formatting.</summary>
public static class DxfText
{
    /// <summary>
    /// Decodes TEXT control codes: %%d (°), %%p (±), %%c (⌀), %%% (%), %%nnn (character code),
    /// removes %%u / %%o / %%k toggles, and decodes \U+XXXX escapes.
    /// </summary>
    public static string Decode(string value)
    {
        if (value.IndexOf('%') < 0 && value.IndexOf("\\U+", StringComparison.OrdinalIgnoreCase) < 0) return value;
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '%' && i + 2 < value.Length && value[i + 1] == '%')
            {
                char k = char.ToLowerInvariant(value[i + 2]);
                switch (k)
                {
                    case 'd': sb.Append('°'); i += 2; continue;
                    case 'p': sb.Append('±'); i += 2; continue;
                    case 'c': sb.Append('⌀'); i += 2; continue;
                    case '%': sb.Append('%'); i += 2; continue;
                    case 'u' or 'o' or 'k': i += 2; continue;
                }
                if (char.IsAsciiDigit(k))
                {
                    int j = i + 2, n = 0;
                    while (j < value.Length && j < i + 5 && char.IsAsciiDigit(value[j])) n = n * 10 + (value[j++] - '0');
                    sb.Append((char)n);
                    i = j - 1;
                    continue;
                }
            }
            if (c == '\\' && TryUnicode(value, i, out char u))
            {
                sb.Append(u);
                i += 6;
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Converts MTEXT content to plain text: \P → newline, \~ → space, \\ \{ \} → literal characters,
    /// stacked fractions \S a^b; → "a/b", and removes font/height/colour/width/tracking/alignment codes
    /// (\f…; \F…; \H…; \C…; \c…; \W…; \Q…; \T…; \A…; \p…;) and toggles (\L \l \O \o \K \k), plus grouping braces.
    /// </summary>
    public static string StripMText(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '{' || c == '}') continue;
            if (c != '\\' || i + 1 >= value.Length)
            {
                sb.Append(c);
                continue;
            }
            char k = value[i + 1];
            switch (k)
            {
                case 'P': case 'n': sb.Append('\n'); i++; break;
                case '~': sb.Append(' '); i++; break;
                case '\\': case '{': case '}': sb.Append(k); i++; break;
                case 'L': case 'l': case 'O': case 'o': case 'K': case 'k': i++; break;
                case 'S':
                {
                    int end = value.IndexOf(';', i + 2);
                    if (end < 0) end = value.Length;
                    string frac = value[(i + 2)..end];
                    sb.Append(frac.Replace('^', '/').Replace('#', '/').Trim());
                    i = end;
                    break;
                }
                case 'U' when TryUnicode(value, i, out char u): sb.Append(u); i += 6; break;
                case 'f': case 'F': case 'H': case 'h': case 'C': case 'c': case 'W': case 'w':
                case 'Q': case 'q': case 'T': case 't': case 'A': case 'a': case 'p':
                {
                    int end = value.IndexOf(';', i + 2);
                    i = end < 0 ? value.Length : end;
                    break;
                }
                default: sb.Append(k); i++; break;
            }
        }
        return Decode(sb.ToString());
    }

    /// <summary>
    /// Encodes text for an R12 DXF value: degree, plus-minus and diameter symbols become %% codes and
    /// other non-ASCII characters become \U+XXXX; line breaks are replaced by spaces.
    /// </summary>
    public static string Encode(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            switch (c)
            {
                case '°': sb.Append("%%d"); break;
                case '±': sb.Append("%%p"); break;
                case '⌀' or 'Ø': sb.Append("%%c"); break;
                case '\r': break;
                case '\n': case '\t': sb.Append(' '); break;
                default:
                    if (c > 126 || c < 32) sb.Append("\\U+").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    private static bool TryUnicode(string s, int i, out char c)
    {
        c = '\0';
        if (i + 7 > s.Length || (s[i + 1] != 'U' && s[i + 1] != 'u') || s[i + 2] != '+') return false;
        if (!int.TryParse(s.AsSpan(i + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code)) return false;
        c = (char)code;
        return true;
    }
}
