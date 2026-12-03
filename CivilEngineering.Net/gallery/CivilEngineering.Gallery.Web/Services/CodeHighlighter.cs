using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace CivilEngineering.Gallery.Web.Services;

/// <summary>Small C# highlighter: comments, strings, numbers, keywords, types and method calls.</summary>
public static partial class CodeHighlighter
{
    private static readonly HashSet<string> Keywords =
    [
        "abstract", "and", "as", "await", "base", "bool", "break", "byte", "case", "catch", "char", "class", "const", "continue", "decimal", "default", "do", "double",
        "else", "enum", "false", "finally", "float", "for", "foreach", "from", "get", "if", "in", "init", "int", "interface", "internal", "is", "let", "long", "namespace", "new", "not",
        "null", "object", "or", "orderby", "out", "override", "params", "private", "protected", "public", "readonly", "record", "ref", "required", "return", "sealed", "select", "set",
        "short", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "using", "var", "virtual", "void", "when", "where", "while", "with", "yield",
    ];

    [GeneratedRegex("""
        (?<comment>//[^\n]*|/\*.*?\*/)
        |(?<string>""\"[\s\S]*?""\"|[$@]{0,2}"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)+')
        |(?<number>\b\d[\d_]*(?:\.\d+)?(?:[eE][+-]?\d+)?[fdmuUlL]*\b)
        |(?<word>@?[A-Za-z_]\w*)
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline)]
    private static partial Regex Token();

    /// <summary>The code as HTML, one &lt;span class="ln"&gt; per line.</summary>
    public static string ToHtml(string code)
    {
        code = code.ReplaceLineEndings("\n").TrimEnd('\n');
        var html = new StringBuilder(code.Length * 2);
        int at = 0;
        foreach (Match m in Token().Matches(code))
        {
            html.Append(WebUtility.HtmlEncode(code[at..m.Index]));
            at = m.Index + m.Length;
            string? css = Class(m, code);
            // A token that spans lines is closed and reopened, so that each line is valid HTML on its own.
            foreach (var (part, i) in m.Value.Split('\n').Select((p, i) => (p, i)))
            {
                if (i > 0) html.Append('\n');
                if (css is null) html.Append(WebUtility.HtmlEncode(part));
                else html.Append("<span class=\"").Append(css).Append("\">").Append(WebUtility.HtmlEncode(part)).Append("</span>");
            }
        }
        html.Append(WebUtility.HtmlEncode(code[at..]));
        return string.Concat(html.ToString().Split('\n').Select(l => $"<span class=\"ln\">{l}\n</span>"));
    }

    private static string? Class(Match m, string code)
    {
        if (m.Groups["comment"].Success) return "c";
        if (m.Groups["string"].Success) return "s";
        if (m.Groups["number"].Success) return "n";
        if (Keywords.Contains(m.Value)) return "k";
        int next = m.Index + m.Length;
        if (next < code.Length && code[next] == '(') return m.Index >= 4 && code.AsSpan(m.Index - 4, 4) is "new " ? "t" : "f";
        return char.IsUpper(m.Value[0]) && !(m.Index > 0 && code[m.Index - 1] == '.') ? "t" : null;
    }
}
