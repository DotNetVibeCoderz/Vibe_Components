using System.Globalization;

namespace CivilEngineering.CAD.Dxf;

/// <summary>Malformed DXF input. <see cref="LineNumber"/> is 1-based (0 when unknown).</summary>
public sealed class DxfException : FormatException
{
    public DxfException(string message, int lineNumber)
        : base(lineNumber > 0 ? $"DXF line {lineNumber}: {message}" : message) => LineNumber = lineNumber;

    /// <summary>1-based line number of the offending group code or value.</summary>
    public int LineNumber { get; }
}

/// <summary>
/// Group-code / value pairs of an ASCII DXF document (DXF Reference, "DXF Format"). Values are kept as
/// ranges into the source text and parsed on demand, so tokenizing allocates one array regardless of size.
/// </summary>
internal sealed class DxfTokens
{
    private readonly string _text;
    private Pair[] _pairs = new Pair[1024];

    private readonly record struct Pair(int Code, int Start, int Length, int Line);

    public int Count { get; private set; }

    public DxfTokens(string text)
    {
        _text = text;
        int pos = 0, line = 0;
        if (text.Length > 0 && text[0] == '﻿') pos = 1;
        while (pos < text.Length)
        {
            var (cs, cl) = NextLine(text, ref pos);
            line++;
            int codeLine = line;
            var codeSpan = text.AsSpan(cs, cl).Trim();
            if (codeSpan.IsEmpty)
            {
                if (pos >= text.Length || OnlyWhitespace(text.AsSpan(pos))) break; // trailing blank lines
                throw new DxfException("Expected a group code but found an empty line.", codeLine);
            }
            if (!int.TryParse(codeSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
                throw new DxfException($"Invalid group code '{Truncate(codeSpan)}'.", codeLine);
            if (pos >= text.Length)
                throw new DxfException($"Group code {code} has no value line.", codeLine);
            var (vs, vl) = NextLine(text, ref pos);
            line++;
            if (Count == _pairs.Length) Array.Resize(ref _pairs, _pairs.Length * 2);
            _pairs[Count++] = new Pair(code, vs, vl, codeLine);
        }
    }

    private static bool OnlyWhitespace(ReadOnlySpan<char> s)
    {
        foreach (char c in s) if (!char.IsWhiteSpace(c)) return false;
        return true;
    }

    private static (int Start, int Length) NextLine(string text, ref int pos)
    {
        int start = pos;
        int nl = text.IndexOf('\n', pos);
        int end;
        if (nl < 0) { end = text.Length; pos = text.Length; }
        else { end = nl; pos = nl + 1; }
        if (end > start && text[end - 1] == '\r') end--;
        return (start, end - start);
    }

    private static string Truncate(ReadOnlySpan<char> s) => s.Length > 40 ? s[..40].ToString() + "…" : s.ToString();

    public int Code(int i) => _pairs[i].Code;
    public int Line(int i) => _pairs[i].Line;

    /// <summary>Value with surrounding whitespace removed (for keywords and numbers).</summary>
    public ReadOnlySpan<char> Value(int i) => _text.AsSpan(_pairs[i].Start, _pairs[i].Length).Trim();

    /// <summary>Raw string value (only the line terminator removed) for text content.</summary>
    public string Text(int i) => _text.Substring(_pairs[i].Start, _pairs[i].Length);

    public string Str(int i) => Value(i).ToString();

    public bool Is(int i, int code, string value) =>
        _pairs[i].Code == code && Value(i).Equals(value, StringComparison.OrdinalIgnoreCase);

    public double Double(int i)
    {
        var v = Value(i);
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
        throw new DxfException($"Group code {Code(i)} expects a number but has '{Truncate(v)}'.", Line(i) + 1);
    }

    public int Int(int i)
    {
        var v = Value(i);
        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return n;
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d == Math.Floor(d) && Math.Abs(d) < int.MaxValue) return (int)d;
        throw new DxfException($"Group code {Code(i)} expects an integer but has '{Truncate(v)}'.", Line(i) + 1);
    }

    /// <summary>Index of the next pair with group code 0 after <paramref name="i"/> (or <see cref="Count"/>).</summary>
    public int NextEntity(int i)
    {
        int j = i + 1;
        while (j < Count && _pairs[j].Code != 0) j++;
        return j;
    }
}
