using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace CivilEngineering.Gallery.Web.Services;

/// <summary>Renders the Markdown subset the samples use. All text is HTML-encoded first.</summary>
public static partial class Markdown
{
    [GeneratedRegex(@"`([^`]+)`")] private static partial Regex CodeSpan();
    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex Bold();
    [GeneratedRegex(@"(?<![\w*])[*_](?!\s)(.+?)(?<!\s)[*_](?![\w*])")] private static partial Regex Italic();
    [GeneratedRegex(@"^(\d+\.|[-*])\s+")] private static partial Regex Bullet();

    public static string ToHtml(string markdown)
    {
        var html = new StringBuilder();
        string[] lines = markdown.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) { i++; continue; }
            if (line.StartsWith('#'))
            {
                html.Append("<h3>").Append(Inline(line.TrimStart('#').Trim())).Append("</h3>");
                i++;
            }
            else if (Bullet().IsMatch(line))
            {
                string tag = char.IsDigit(line[0]) ? "ol" : "ul";
                html.Append('<').Append(tag).Append('>');
                for (; i < lines.Length && Bullet().IsMatch(lines[i].Trim()); i++)
                    html.Append("<li>").Append(Inline(Bullet().Replace(lines[i].Trim(), ""))).Append("</li>");
                html.Append("</").Append(tag).Append('>');
            }
            else if (line.StartsWith('>'))
            {
                html.Append("<blockquote>");
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('>'); i++) html.Append(Inline(lines[i].Trim().TrimStart('>').Trim())).Append(' ');
                html.Append("</blockquote>");
            }
            else
            {
                var paragraph = new List<string>();
                for (; i < lines.Length && lines[i].Trim() is { Length: > 0 } t && t[0] is not ('#' or '>') && !Bullet().IsMatch(t); i++) paragraph.Add(t);
                html.Append("<p>").Append(Inline(string.Join(' ', paragraph))).Append("</p>");
            }
        }
        return html.ToString();
    }

    private static string Inline(string text)
    {
        // Code spans are set aside so that their content is not formatted.
        var code = new List<string>();
        string s = CodeSpan().Replace(WebUtility.HtmlEncode(text), m => { code.Add(m.Groups[1].Value); return $"\u0001{code.Count - 1}\u0001"; });
        s = Italic().Replace(Bold().Replace(s, "<strong>$1</strong>"), "<em>$1</em>");
        for (int i = 0; i < code.Count; i++) s = s.Replace($"\u0001{i}\u0001", $"<code>{code[i]}</code>", StringComparison.Ordinal);
        return s;
    }
}
