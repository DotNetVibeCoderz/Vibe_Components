using System.Text;

namespace OilGas.Interop.Formats.Eclipse;

/// <summary>
/// One keyword of an Eclipse deck with its data records. Each record is the list of items up to a '/' terminator,
/// with repeat counts already expanded (<c>3*0.25</c> becomes three items, <c>2*</c> becomes two <c>null</c> defaults).
/// </summary>
/// <param name="Name">Keyword name (upper case).</param>
/// <param name="Records">Terminated data records.</param>
/// <param name="RawLines">Raw (comment-stripped) data lines, used by free-text keywords such as TITLE.</param>
/// <param name="Source">File name the keyword came from (or "&lt;text&gt;").</param>
/// <param name="Line">1-based line number of the keyword.</param>
public sealed record EclipseKeyword(string Name, IReadOnlyList<IReadOnlyList<string?>> Records, IReadOnlyList<string> RawLines, string Source, int Line);

/// <summary>
/// Lexer for Eclipse/OPM Flow decks: <c>--</c> comments, keyword lines (an upper-case word of up to 8 characters alone on its
/// line), quoted strings, <c>n*value</c> / <c>n*</c> repeats, '/' record terminators (text after a
/// '/' is a comment) and recursive INCLUDE expansion relative to the including file.
/// </summary>
public static class EclipseTokenizer
{
    private const int MaxIncludeDepth = 16;

    /// <summary>Tokenize deck text into keywords.</summary>
    /// <param name="text">Deck text.</param>
    /// <param name="baseDirectory">Directory used to resolve INCLUDE paths (default: current directory).</param>
    /// <param name="sourceName">Name used in diagnostics.</param>
    public static List<EclipseKeyword> Tokenize(string text, string? baseDirectory = null, string sourceName = "<text>")
    {
        var output = new List<EclipseKeyword>();
        var state = new State();
        Process(text, baseDirectory ?? Directory.GetCurrentDirectory(), sourceName, output, state, 0);
        state.Flush(output);
        return output;
    }

    private sealed class State
    {
        public string? Name;
        public List<IReadOnlyList<string?>> Records = [];
        public List<string?> Current = [];
        public List<string> Raw = [];
        public string Source = "";
        public int Line;
        public bool Ended;

        public void Start(string name, string source, int line)
        {
            Name = name; Records = []; Current = []; Raw = []; Source = source; Line = line;
        }

        public void Flush(List<EclipseKeyword> output)
        {
            if (Name is null) return;
            output.Add(new EclipseKeyword(Name, Records, Raw, Source, Line));
            Name = null;
        }
    }

    private static void Process(string text, string dir, string source, List<EclipseKeyword> output, State st, int depth)
    {
        using var reader = new StringReader(text);
        string? line; int lineNo = 0;
        while (!st.Ended && (line = reader.ReadLine()) is not null)
        {
            lineNo++;
            string body = StripComment(line);
            if (body.Trim().Length == 0) continue;

            bool titleData = st.Name == "TITLE" && st.Raw.Count == 0;
            if (!titleData && IsKeywordLine(body, out var kw))
            {
                st.Flush(output);
                if (kw == "END") { st.Ended = true; return; }
                st.Start(kw, source, lineNo);
                continue;
            }
            if (st.Name is null) continue; // data before the first keyword: ignore
            st.Raw.Add(body.Trim());
            if (st.Name == "TITLE") continue;
            TokenizeData(body, st);

            if (st.Name == "INCLUDE" && st.Records.Count > 0)
            {
                var file = st.Records[0].Count > 0 ? st.Records[0][0] : null;
                st.Name = null;
                if (string.IsNullOrWhiteSpace(file)) continue;
                if (depth >= MaxIncludeDepth) throw new EclipseParseException($"INCLUDE nesting deeper than {MaxIncludeDepth} at {source}:{lineNo}.");
                string path = Path.IsPathRooted(file) ? file : Path.Combine(dir, file);
                if (!File.Exists(path)) throw new EclipseParseException($"INCLUDE file not found: '{file}' (resolved to '{path}') at {source}:{lineNo}.");
                Process(File.ReadAllText(path), Path.GetDirectoryName(Path.GetFullPath(path)) ?? dir, Path.GetFileName(path), output, st, depth + 1);
                st.Flush(output);
            }
        }
    }

    /// <summary>Remove a <c>--</c> comment (outside quotes).</summary>
    internal static string StripComment(string line)
    {
        bool q = false;
        for (int i = 0; i < line.Length - 1; i++)
        {
            char c = line[i];
            if (c == '\'' || c == '"') q = !q;
            else if (!q && c == '-' && line[i + 1] == '-') return line[..i];
        }
        return line;
    }

    private static bool IsKeywordLine(string body, out string keyword)
    {
        keyword = "";
        var t = body.Trim();
        if (t.Length == 0 || !char.IsAsciiLetterUpper(t[0])) return false;
        if (t.Length > 8) return false;
        foreach (char c in t)
            if (!(char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_' || c == '+' || c == '-')) return false;
        keyword = t;
        return true;
    }

    private static void TokenizeData(string body, State st)
    {
        int i = 0, n = body.Length;
        while (i < n)
        {
            char c = body[i];
            if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
            if (c == '/')
            {
                st.Records.Add(st.Current);
                st.Current = [];
                return; // rest of line is a comment
            }
            if (c == '\'' || c == '"')
            {
                int end = body.IndexOf(c, i + 1);
                if (end < 0) end = n;
                st.Current.Add(body[(i + 1)..end].Trim());
                i = end + 1;
                continue;
            }
            int s = i;
            while (i < n && !char.IsWhiteSpace(body[i]) && body[i] != '/' && body[i] != ',') i++;
            AddToken(body[s..i], st.Current);
        }
    }

    private static void AddToken(string tok, List<string?> record)
    {
        int star = tok.IndexOf('*');
        if (star > 0 && int.TryParse(tok.AsSpan(0, star), out int count) && count > 0)
        {
            string? value = star == tok.Length - 1 ? null : tok[(star + 1)..];
            if (value is { Length: > 1 } && (value[0] == '\'' || value[0] == '"')) value = value[1..^1];
            for (int r = 0; r < count; r++) record.Add(value);
            return;
        }
        if (tok == "*") { record.Add(null); return; }
        record.Add(tok);
    }

    /// <summary>Parse a deck number (accepts Fortran <c>D</c> exponents).</summary>
    internal static bool TryNumber(string? s, out double value)
    {
        value = double.NaN;
        if (s is null) return false;
        if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value)) return true;
        if (s.Contains('D') || s.Contains('d'))
            return double.TryParse(s.Replace('D', 'E').Replace('d', 'e'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        return false;
    }

    /// <summary>Join items for diagnostics.</summary>
    internal static string Describe(IReadOnlyList<string?> rec)
    {
        var sb = new StringBuilder();
        foreach (var t in rec) sb.Append(t ?? "1*").Append(' ');
        return sb.ToString().TrimEnd();
    }
}

/// <summary>Raised when a deck cannot be parsed.</summary>
public sealed class EclipseParseException(string message) : Exception(message);
