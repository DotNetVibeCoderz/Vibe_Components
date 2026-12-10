using System.Text;
using OilGas.Core;

namespace OilGas.Visualization;

/// <summary>Builds a single-file HTML engineering report (charts + tables) with OilGas.Net branding.</summary>
public sealed class HtmlReport(string title)
{
    private readonly StringBuilder _body = new();
    private readonly SvgRenderer _svg = new(ChartTheme.Report);

    public string Title { get; } = title;

    public HtmlReport Heading(string text) { _body.Append($"<h2>{E(text)}</h2>"); return this; }
    public HtmlReport Paragraph(string text) { _body.Append($"<p>{E(text)}</p>"); return this; }
    public HtmlReport Chart(Chart chart) { _body.Append("<figure>").Append(_svg.Render(chart)).Append("</figure>"); return this; }
    public HtmlReport Heatmap(Heatmap hm) { _body.Append("<figure>").Append(_svg.Render(hm)).Append("</figure>"); return this; }
    public HtmlReport Log(LogLayout log) { _body.Append("<figure>").Append(_svg.Render(log)).Append("</figure>"); return this; }

    public HtmlReport Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        _body.Append("<table><thead><tr>");
        foreach (var h in headers) _body.Append($"<th>{E(h)}</th>");
        _body.Append("</tr></thead><tbody>");
        foreach (var r in rows)
        {
            _body.Append("<tr>");
            foreach (var c in r) _body.Append($"<td>{E(c)}</td>");
            _body.Append("</tr>");
        }
        _body.Append("</tbody></table>");
        return this;
    }

    public HtmlReport KeyValues(IEnumerable<(string Key, string Value)> items)
    {
        _body.Append("<dl>");
        foreach (var (k, v) in items) _body.Append($"<dt>{E(k)}</dt><dd>{E(v)}</dd>");
        _body.Append("</dl>");
        return this;
    }

    public string Build() => $$"""
        <!DOCTYPE html>
        <html lang="en"><head><meta charset="utf-8"><title>{{E(Title)}}</title>
        <style>
        body{font-family:'IBM Plex Sans','Segoe UI',sans-serif;max-width:980px;margin:40px auto;color:#1A2326;padding:0 24px}
        header{border-bottom:3px solid #C26A00;margin-bottom:24px}h1{margin:0 0 6px}h2{margin-top:32px;color:#0F4C5C}
        table{border-collapse:collapse;width:100%;font-size:14px}th,td{border-bottom:1px solid #E3E9EB;padding:6px 8px;text-align:right}
        th:first-child,td:first-child{text-align:left}figure{margin:16px 0}dl{display:grid;grid-template-columns:max-content 1fr;gap:4px 16px}
        dt{color:#5F7177}footer{margin-top:48px;font-size:12px;color:#5F7177;border-top:1px solid #E3E9EB;padding-top:12px}
        </style></head><body>
        <header><h1>{{E(Title)}}</h1><div>{{OilGasInfo.Name}} · {{DateTime.UtcNow:yyyy-MM-dd HH:mm}} UTC</div></header>
        {{_body}}
        <footer>{{OilGasInfo.Name}} v{{OilGasInfo.Version}} — {{OilGasInfo.CreditEn}} · {{OilGasInfo.CreditId}}</footer>
        </body></html>
        """;

    private static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
}
