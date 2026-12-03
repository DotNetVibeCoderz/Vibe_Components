using System.Text;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Offline;
using CivilEngineering.Agents.Tools;

namespace CivilEngineering.Cli;

/// <summary>Writes headers, tables and messages, with ANSI colours only when the terminal supports them.</summary>
internal sealed class Terminal(TextWriter output, TextWriter error, bool colour, bool errorColour)
{
    public TextWriter Out { get; } = output;
    public TextWriter Err { get; } = error;
    public bool Colour { get; } = colour;

    public string Bold(string s) => Paint(s, "1", Colour);
    public string Dim(string s) => Paint(s, "2", Colour);
    public string Accent(string s) => Paint(s, "36", Colour);
    public string Good(string s) => Paint(s, "32", Colour);
    public string Bad(string s) => Paint(s, "31", Colour);
    public string Warn(string s) => Paint(s, "33", Colour);

    public void Line(string text = "") => Out.WriteLine(text);

    public void Header(string text) => Out.WriteLine(Paint(text, "1;36", Colour));

    /// <summary>Progress or status on stderr.</summary>
    public void Note(string text) => Err.WriteLine(Paint(text, "2", errorColour));

    public void Error(string label, string text) => Err.WriteLine($"{Paint(label, "1;31", errorColour)} {text}");

    /// <summary>Aligned label/value lines.</summary>
    public void Values(IEnumerable<(string Label, string Value)> rows)
    {
        var list = rows.ToList();
        int width = list.Count == 0 ? 0 : Math.Min(44, list.Max(r => r.Label.Length));
        foreach (var (label, value) in list) Out.WriteLine($"  {Dim(label.PadRight(width))}  {value}");
    }

    /// <summary>Aligned table; columns whose cells are all numeric are right-aligned.</summary>
    public void Table(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (headers.Count == 0) return;
        var widths = new int[headers.Count];
        var right = new bool[headers.Count];
        for (int c = 0; c < headers.Count; c++)
        {
            int col = c;
            widths[c] = Math.Max(headers[c].Length, rows.Count == 0 ? 0 : rows.Max(r => r[col].Length));
            right[c] = rows.Count > 0 && rows.All(r => r[col] is "-" or "" || double.TryParse(r[col], System.Globalization.CultureInfo.InvariantCulture, out _)) && rows.Any(r => r[col] is not ("-" or ""));
        }
        string Cell(string s, int c) => right[c] ? s.PadLeft(widths[c]) : s.PadRight(widths[c]);
        Out.WriteLine(("  " + Bold(string.Join("  ", headers.Select(Cell)))).TrimEnd());
        Out.WriteLine("  " + Dim(string.Join("  ", widths.Select(w => new string(Colour ? '─' : '-', w)))));
        foreach (var row in rows) Out.WriteLine(("  " + string.Join("  ", row.Select((s, c) => Status(Cell(s, c), s)))).TrimEnd());
    }

    /// <summary>Prints a JSON document as is (indented).</summary>
    public void Json(JsonNode node) => Out.WriteLine(ToolJson.Write(node, indented: true));

    /// <summary>Prints a tool result: scalars as values, lists of objects as tables.</summary>
    public void Result(string title, JsonObject result, bool indonesian)
    {
        Header(title);
        Values(result.Where(p => !ToolResultFormatter.IsTable(p.Value)).Select(p =>
        {
            string v = ToolResultFormatter.Value(p.Value, indonesian);
            return (ToolResultFormatter.Label(p.Key), p.Key is "warning" or "note" ? Warn(v) : Status(v, v));
        }));
        foreach (var p in result.Where(p => ToolResultFormatter.IsTable(p.Value)))
        {
            var rows = p.Value!.AsArray();
            var columns = ToolResultFormatter.Columns(rows);
            Line();
            Line(Bold(ToolResultFormatter.Label(p.Key)));
            Table([.. columns.Select(ToolResultFormatter.Label)], [.. rows.OfType<JsonObject>().Select(r => (IReadOnlyList<string>)[.. columns.Select(c => ToolResultFormatter.Value(r[c], indonesian))])]);
        }
    }

    /// <summary>Prints Markdown: styled in a colour terminal, unchanged when redirected.</summary>
    public void Markdown(string markdown)
    {
        if (!Colour) { Out.WriteLine(markdown); return; }
        var table = new List<string[]>();
        void Flush()
        {
            if (table.Count == 0) return;
            Table(table[0], [.. table.Skip(1).Select(r => (IReadOnlyList<string>)[.. table[0].Select((_, i) => i < r.Length ? r[i] : "")])]);
            table.Clear();
        }
        foreach (string raw in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            if (raw.StartsWith("| ", StringComparison.Ordinal))
            {
                table.Add([.. raw.Trim().Trim('|').Replace("\\|", "\u0001", StringComparison.Ordinal).Split('|').Select(c => c.Trim().Replace('\u0001', '|').Replace("**", "", StringComparison.Ordinal))]);
                continue;
            }
            if (raw.StartsWith("|---", StringComparison.Ordinal) || raw.StartsWith("|:--", StringComparison.Ordinal)) continue;
            Flush();
            if (raw.StartsWith('#')) Header(raw.TrimStart('#').Trim());
            else Out.WriteLine(Emphasis(raw));
        }
        Flush();
    }

    private string Emphasis(string line)
    {
        var parts = line.Split("**");
        if (parts.Length < 3) return line;
        var sb = new StringBuilder();
        for (int i = 0; i < parts.Length; i++) sb.Append(i % 2 == 1 && i < parts.Length - 1 ? Bold(parts[i]) : parts[i]);
        return sb.ToString();
    }

    private string Status(string padded, string value) => value switch { "yes" or "ya" => Good(padded), "no" or "tidak" => Bad(padded), _ => padded };

    private static string Paint(string s, string code, bool on) => on ? $"\u001b[{code}m{s}\u001b[0m" : s;
}
