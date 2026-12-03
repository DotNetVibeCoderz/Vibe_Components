using System.Globalization;
using System.Text;

namespace CivilEngineering.GIS.Raster;

/// <summary>
/// ESRI ASCII Grid (.asc / "Arc/Info ASCII Grid", GDAL driver AAIGrid) reader and writer.
/// Header keys: ncols, nrows, xllcorner|xllcenter, yllcorner|yllcenter, cellsize, NODATA_value (optional).
/// Values follow in rows from north to south. Numbers use the invariant culture.
/// </summary>
public static class AsciiGrid
{
    /// <summary>Reads a .asc file.</summary>
    public static RasterGrid ReadFile(string path, int? epsg = null)
    {
        using var reader = new StreamReader(path);
        return Read(reader, epsg);
    }

    /// <summary>Parses ESRI ASCII Grid text.</summary>
    public static RasterGrid Parse(string text, int? epsg = null) => Read(new StringReader(text), epsg);

    /// <summary>Reads an ESRI ASCII Grid from a text reader.</summary>
    /// <exception cref="FormatException">Missing header keys, bad numbers or too few values.</exception>
    public static RasterGrid Read(TextReader reader, int? epsg = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        string text = reader.ReadToEnd();
        var span = text.AsSpan();
        int pos = 0;
        int? ncols = null, nrows = null;
        double? xll = null, yll = null, cell = null;
        bool xCenter = false, yCenter = false;
        float noData = -9999f;

        // Header: key/value token pairs until the first token that starts with a digit or sign.
        while (true)
        {
            int save = pos;
            var key = NextToken(span, ref pos);
            if (key.IsEmpty) throw new FormatException("Unexpected end of file in ASCII grid header.");
            char c0 = key[0];
            if (char.IsDigit(c0) || c0 == '-' || c0 == '+' || c0 == '.') { pos = save; break; }
            var val = NextToken(span, ref pos);
            if (val.IsEmpty) throw new FormatException($"Missing value for header key '{key.ToString()}'.");
            string k = key.ToString().ToLowerInvariant();
            switch (k)
            {
                case "ncols": ncols = ParseInt(val, k); break;
                case "nrows": nrows = ParseInt(val, k); break;
                case "xllcorner": xll = ParseDouble(val, k); break;
                case "yllcorner": yll = ParseDouble(val, k); break;
                case "xllcenter": xll = ParseDouble(val, k); xCenter = true; break;
                case "yllcenter": yll = ParseDouble(val, k); yCenter = true; break;
                case "cellsize": cell = ParseDouble(val, k); break;
                case "nodata_value": noData = (float)ParseDouble(val, k); break;
                case "dx": cell ??= ParseDouble(val, k); break;
                case "dy": break;
                default: throw new FormatException($"Unknown ASCII grid header key '{key.ToString()}'.");
            }
        }
        if (ncols is null || nrows is null || xll is null || yll is null || cell is null)
            throw new FormatException("ASCII grid header must define ncols, nrows, xll*, yll* and cellsize.");
        double cs = cell.Value;
        double ox = xCenter ? xll.Value - cs / 2 : xll.Value;
        double oy = yCenter ? yll.Value - cs / 2 : yll.Value;
        int n = checked(ncols.Value * nrows.Value);
        var data = new float[n];
        for (int i = 0; i < n; i++)
        {
            var tok = NextToken(span, ref pos);
            if (tok.IsEmpty) throw new FormatException($"ASCII grid ended after {i} of {n} values.");
            if (!float.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                throw new FormatException($"Invalid cell value '{tok.ToString()}' at index {i}.");
            data[i] = v;
        }
        return new RasterGrid(ncols.Value, nrows.Value, ox, oy, cs, noData, data, epsg);
    }

    private static ReadOnlySpan<char> NextToken(ReadOnlySpan<char> s, ref int pos)
    {
        while (pos < s.Length && (char.IsWhiteSpace(s[pos]) || s[pos] == ',')) pos++;
        int start = pos;
        while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] != ',') pos++;
        return s[start..pos];
    }

    private static int ParseInt(ReadOnlySpan<char> v, string key) =>
        int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) && r > 0 ? r : throw new FormatException($"Invalid {key}: '{v.ToString()}'.");

    private static double ParseDouble(ReadOnlySpan<char> v, string key) =>
        double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? r : throw new FormatException($"Invalid {key}: '{v.ToString()}'.");

    /// <summary>Formats a raster as ESRI ASCII Grid text (xllcorner/yllcorner form).</summary>
    /// <param name="grid">Raster to write.</param>
    /// <param name="format">.NET numeric format for cell values (default "G7", round-trips most floats used in DEMs).</param>
    public static string Write(RasterGrid grid, string format = "G7")
    {
        var sw = new StringWriter(CultureInfo.InvariantCulture);
        Write(grid, sw, format);
        return sw.ToString();
    }

    /// <summary>Writes a raster to a text writer.</summary>
    public static void Write(RasterGrid grid, TextWriter writer, string format = "G7")
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(writer);
        var ci = CultureInfo.InvariantCulture;
        writer.Write("ncols "); writer.WriteLine(grid.Columns.ToString(ci));
        writer.Write("nrows "); writer.WriteLine(grid.Rows.ToString(ci));
        writer.Write("xllcorner "); writer.WriteLine(grid.OriginX.ToString("R", ci));
        writer.Write("yllcorner "); writer.WriteLine(grid.OriginY.ToString("R", ci));
        writer.Write("cellsize "); writer.WriteLine(grid.CellSize.ToString("R", ci));
        writer.Write("NODATA_value "); writer.WriteLine(grid.NoData.ToString("R", ci));
        var sb = new StringBuilder(grid.Columns * 10);
        Span<char> buf = stackalloc char[32];
        for (int r = 0; r < grid.Rows; r++)
        {
            sb.Clear();
            int o = r * grid.Columns;
            for (int c = 0; c < grid.Columns; c++)
            {
                if (c > 0) sb.Append(' ');
                float v = grid.Data[o + c];
                if (grid.IsNoData(v)) v = grid.NoData;
                if (v.TryFormat(buf, out int written, format, ci)) sb.Append(buf[..written]);
                else sb.Append(v.ToString(format, ci));
            }
            writer.WriteLine(sb);
        }
    }

    /// <summary>Writes a raster to a .asc file.</summary>
    public static void WriteFile(string path, RasterGrid grid, string format = "G7")
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false));
        Write(grid, w, format);
    }
}
