using System.Globalization;
using System.Text;

namespace OilGas.WellLog;

/// <summary>
/// Reader for CWLS LAS 2.0 files (also tolerant of LAS 1.2 and the basic LAS 3.0 sections
/// <c>~Log_Definition</c>/<c>~Log_Data</c>/<c>~Log_Parameter</c> with SPACE/COMMA/TAB delimiters).
/// Handles wrapped and unwrapped data, NULL values (mapped to NaN) and comment lines (#).
/// The data section is parsed as a token stream, so memory use is proportional to the curve data only.
/// </summary>
public static class LasReader
{
    private enum Section { None, Version, Well, Curve, Parameter, Other, Data, Unknown }

    /// <summary>Read a LAS file from disk.</summary>
    public static WellLogData Read(string path)
    {
        using var reader = new StreamReader(path, Encoding.Latin1, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 16);
        return Read(reader);
    }

    /// <summary>Parse LAS content held in a string.</summary>
    public static WellLogData Parse(string content) => Read(new StringReader(content));

    /// <summary>Read LAS content from a text reader (streaming, line by line).</summary>
    public static WellLogData Read(TextReader reader)
    {
        var data = new WellLogData();
        var curveDefs = new List<HeaderItem>();
        var other = new StringBuilder();
        var section = Section.None;
        double nullValue = -999.25;
        bool hasNull = false;
        char delimiter = ' ';
        List<double>[]? columns = null;
        int col = 0;
        string? line;

        while ((line = reader.ReadLine()) != null)
        {
            var span = line.AsSpan().Trim();
            if (span.Length == 0) continue;
            if (span[0] == '#' && section != Section.Other) continue;

            if (span[0] == '~')
            {
                section = Classify(span);
                if (section == Section.Data)
                {
                    var n = data.GetWellValue("NULL");
                    if (n != null && double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var nv)) { nullValue = nv; hasNull = true; }
                    var dlm = data.Version.FirstOrDefault(h => h.Mnemonic.Equals("DLM", StringComparison.OrdinalIgnoreCase))?.Value.ToUpperInvariant();
                    delimiter = dlm switch { "COMMA" => ',', "TAB" => '\t', _ => ' ' };
                    columns = new List<double>[curveDefs.Count];
                    for (int i = 0; i < columns.Length; i++) columns[i] = new List<double>(4096);
                    col = 0;
                }
                continue;
            }

            switch (section)
            {
                case Section.Version: data.Version.Add(ParseHeaderLine(span)); break;
                case Section.Well: data.Well.Add(ParseHeaderLine(span)); break;
                case Section.Curve: curveDefs.Add(ParseHeaderLine(span)); break;
                case Section.Parameter: data.Parameters.Add(ParseHeaderLine(span)); break;
                case Section.Other: other.AppendLine(line); break;
                case Section.Data:
                    if (columns == null || columns.Length == 0) break;
                    {
                        int i = 0;
                        while (i < span.Length)
                        {
                            ReadOnlySpan<char> token;
                            if (delimiter == ' ')
                            {
                                while (i < span.Length && char.IsWhiteSpace(span[i])) i++;
                                int s = i;
                                while (i < span.Length && !char.IsWhiteSpace(span[i])) i++;
                                if (i == s) break;
                                token = span[s..i];
                            }
                            else
                            {
                                int s = i;
                                while (i < span.Length && span[i] != delimiter) i++;
                                token = span[s..i].Trim();
                                i++; // skip delimiter
                            }
                            double v = double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
                            if (hasNull && System.Math.Abs(v - nullValue) <= 1e-9 * System.Math.Max(1, System.Math.Abs(nullValue))) v = double.NaN;
                            columns[col].Add(v);
                            if (++col == columns.Length) col = 0;
                        }
                    }
                    break;
            }
        }

        data.Other = other.ToString().TrimEnd();
        if (hasNull) data.NullValue = nullValue;
        if (columns != null)
        {
            int n = columns.Length == 0 ? 0 : columns[0].Count;
            for (int i = 0; i < columns.Length; i++)
            {
                var arr = new double[n];
                var src = columns[i];
                for (int k = 0; k < n; k++) arr[k] = k < src.Count ? src[k] : double.NaN;
                var def = curveDefs[i];
                string mnem = def.Mnemonic;
                // de-duplicate mnemonics (e.g. two "GR" curves)
                if (data.Contains(mnem)) { int s = 1; while (data.Contains($"{mnem}:{s}")) s++; mnem = $"{mnem}:{s}"; }
                data.AddCurve(mnem, def.Unit, arr, def.Description);
            }
        }
        return data;
    }

    private static Section Classify(ReadOnlySpan<char> header)
    {
        if (header.Length < 2) return Section.Unknown;
        var name = header[1..].ToString().ToUpperInvariant();
        if (name.StartsWith("LOG_DEFINITION") || name.StartsWith("CURVE")) return Section.Curve;
        if (name.StartsWith("LOG_DATA") || name.StartsWith("ASCII")) return Section.Data;
        if (name.StartsWith("LOG_PARAMETER") || name.StartsWith("PARAMETER")) return Section.Parameter;
        return name[0] switch
        {
            'V' => Section.Version,
            'W' => Section.Well,
            'C' => Section.Curve,
            'P' => Section.Parameter,
            'O' => Section.Other,
            'A' => Section.Data,
            _ => Section.Unknown,
        };
    }

    /// <summary>
    /// Parse <c>MNEM.UNIT  VALUE : DESCRIPTION</c>. The mnemonic ends at the first period; the unit runs
    /// from the period to the first space; the description follows the LAST colon (so times like 12:30 survive
    /// in the value). LAS 3.0 <c>{format}</c> and <c>| association</c> suffixes are stripped.
    /// </summary>
    public static HeaderItem ParseHeaderLine(ReadOnlySpan<char> line)
    {
        int dot = line.IndexOf('.');
        int colon = line.LastIndexOf(':');
        if (dot < 0 || (colon >= 0 && colon < dot))
        {
            // malformed: "MNEM : desc" or no dot
            if (colon < 0) return new HeaderItem(line.Trim().ToString(), "", "", "");
            return new HeaderItem(line[..colon].Trim().ToString(), "", "", line[(colon + 1)..].Trim().ToString());
        }
        string mnem = line[..dot].Trim().ToString();
        var rest = line[(dot + 1)..];
        int colonInRest = colon >= 0 ? colon - dot - 1 : rest.Length;
        var unitAndValue = rest[..colonInRest];
        string unit = "";
        ReadOnlySpan<char> value;
        if (unitAndValue.Length > 0 && unitAndValue[0] != ' ' && unitAndValue[0] != '\t')
        {
            int sp = unitAndValue.IndexOfAny(' ', '\t');
            if (sp < 0) { unit = unitAndValue.ToString(); value = ReadOnlySpan<char>.Empty; }
            else { unit = unitAndValue[..sp].ToString(); value = unitAndValue[sp..]; }
        }
        else value = unitAndValue;
        string desc = colon >= 0 ? line[(colon + 1)..].Trim().ToString() : "";
        int brace = desc.IndexOf('{');
        if (brace >= 0) desc = desc[..brace].Trim();
        int bar = desc.IndexOf('|');
        if (bar >= 0) desc = desc[..bar].Trim();
        return new HeaderItem(mnem, unit, value.Trim().ToString(), desc);
    }
}

/// <summary>Writer for CWLS LAS 2.0 files (unwrapped, space delimited). NaN values are written as NULL.</summary>
public static class LasWriter
{
    /// <summary>Write a LAS 2.0 file to disk.</summary>
    public static void Write(string path, WellLogData data, string numberFormat = "F4")
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
        Write(w, data, numberFormat);
    }

    /// <summary>Serialize to a LAS 2.0 string.</summary>
    public static string WriteToString(WellLogData data, string numberFormat = "F4")
    {
        var sw = new StringWriter(CultureInfo.InvariantCulture);
        Write(sw, data, numberFormat);
        return sw.ToString();
    }

    /// <summary>Write LAS 2.0 content to a text writer.</summary>
    public static void Write(TextWriter w, WellLogData data, string numberFormat = "F4")
    {
        var inv = CultureInfo.InvariantCulture;
        w.WriteLine("~VERSION INFORMATION");
        w.WriteLine(Line("VERS", "", "2.0", "CWLS LOG ASCII STANDARD - VERSION 2.0"));
        w.WriteLine(Line("WRAP", "", "NO", "ONE LINE PER DEPTH STEP"));
        w.WriteLine("~WELL INFORMATION");
        var depth = data.CurveCount > 0 ? data.Depth : Array.Empty<double>();
        string du = data.DepthUnit;
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "STRT", "STOP", "STEP", "NULL" };
        if (depth.Length > 0)
        {
            double step = depth.Length > 1 ? depth[1] - depth[0] : 0;
            for (int i = 2; i < depth.Length && step != 0; i++)
                if (System.Math.Abs(depth[i] - depth[i - 1] - step) > 1e-6 * System.Math.Max(1, System.Math.Abs(step))) { step = 0; break; }
            w.WriteLine(Line("STRT", du, depth[0].ToString(numberFormat, inv), "START DEPTH"));
            w.WriteLine(Line("STOP", du, depth[^1].ToString(numberFormat, inv), "STOP DEPTH"));
            w.WriteLine(Line("STEP", du, step.ToString(numberFormat, inv), "STEP"));
        }
        w.WriteLine(Line("NULL", "", data.NullValue.ToString(inv), "NULL VALUE"));
        foreach (var h in data.Well) if (!reserved.Contains(h.Mnemonic)) w.WriteLine(Line(h));
        w.WriteLine("~CURVE INFORMATION");
        foreach (var c in data.Curves) w.WriteLine(Line(c.Mnemonic, c.Unit, "", c.Description));
        if (data.Parameters.Count > 0)
        {
            w.WriteLine("~PARAMETER INFORMATION");
            foreach (var h in data.Parameters) w.WriteLine(Line(h));
        }
        if (!string.IsNullOrWhiteSpace(data.Other))
        {
            w.WriteLine("~OTHER INFORMATION");
            w.WriteLine(data.Other);
        }
        var sb = new StringBuilder("~A");
        foreach (var c in data.Curves) sb.Append(' ').Append(c.Mnemonic);
        w.WriteLine(sb.ToString());
        string nullStr = data.NullValue.ToString(numberFormat, inv);
        Span<char> buf = stackalloc char[64];
        int n = data.SampleCount;
        for (int i = 0; i < n; i++)
        {
            sb.Clear();
            for (int c = 0; c < data.CurveCount; c++)
            {
                double v = data.Curves[c].Values[i];
                string s;
                if (double.IsNaN(v)) s = nullStr;
                else if (v.TryFormat(buf, out int written, numberFormat, inv)) s = new string(buf[..written]);
                else s = v.ToString(inv);
                sb.Append(s.PadLeft(c == 0 ? 10 : 12));
            }
            w.WriteLine(sb.ToString());
        }
    }

    private static string Line(HeaderItem h) => Line(h.Mnemonic, h.Unit, h.Value, h.Description);

    private static string Line(string mnem, string unit, string value, string desc) =>
        $" {(mnem + "." + unit).PadRight(16)} {value.PadRight(24)} : {desc}";
}
