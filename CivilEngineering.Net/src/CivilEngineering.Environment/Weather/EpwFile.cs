using System.Globalization;
using System.Text;

namespace CivilEngineering.Environment.Weather;

/// <summary>
/// Reader and writer for EnergyPlus Weather (EPW) files ("Auxiliary Programs" manual,
/// "EnergyPlus Weather File (EPW) Data Dictionary"). The LOCATION header supplies the site; the
/// remaining seven header lines are skipped on read and written with neutral content.
/// Missing-value sentinels (e.g. 9999 radiation, 99.9 temperature) are replaced with NaN.
/// </summary>
public static class EpwFile
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Reads an EPW file from disk.</summary>
    public static WeatherData Read(string path)
    {
        using var reader = new StreamReader(path);
        return Read(reader, Path.GetFileName(path));
    }

    /// <summary>Reads EPW content from a text reader.</summary>
    /// <exception cref="FormatException">The header or a data line is malformed.</exception>
    public static WeatherData Read(TextReader reader, string source = "EPW")
    {
        ArgumentNullException.ThrowIfNull(reader);
        string header = reader.ReadLine() ?? throw new FormatException("Empty EPW file.");
        var loc = ParseLocation(header);
        for (int i = 0; i < 7; i++)
            if (reader.ReadLine() is null) throw new FormatException("EPW header is truncated (expected 8 header lines).");

        var records = new List<WeatherRecord>(8784);
        string? line;
        int lineNo = 8;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = line.Split(',');
            if (f.Length < 22) throw new FormatException($"EPW line {lineNo}: expected at least 22 fields, found {f.Length}.");
            int year = ParseInt(f[0], lineNo), month = ParseInt(f[1], lineNo), day = ParseInt(f[2], lineNo), hour = ParseInt(f[3], lineNo);
            if (month is < 1 or > 12 || day is < 1 or > 31 || hour is < 1 or > 24)
                throw new FormatException($"EPW line {lineNo}: invalid date/hour {month}/{day} hour {hour}.");
            if (year < 1) year = 2001;
            if (month == 2 && day == 29 && !DateTime.IsLeapYear(year)) year = 2000; // TMY files mix years
            var time = new DateTime(year, month, day).AddHours(hour);
            records.Add(new WeatherRecord(
                time,
                Value(f[6], 99.9, lineNo),
                Value(f[7], 99.9, lineNo),
                Value(f[8], 999, lineNo),
                Value(f[9], 999999, lineNo),
                Value(f[13], 9999, lineNo),
                Value(f[14], 9999, lineNo),
                Value(f[15], 9999, lineNo),
                Value(f[20], 999, lineNo),
                Value(f[21], 999, lineNo),
                f.Length > 22 ? Value(f[22], 99, lineNo) : double.NaN));
        }
        if (records.Count == 0) throw new FormatException("EPW file contains no data records.");
        return new WeatherData(loc, records, source);
    }

    /// <summary>Writes weather data as an EPW file to disk.</summary>
    public static void Write(WeatherData data, string path)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false));
        Write(data, w);
    }

    /// <summary>Writes weather data in EPW format. Fields not held by <see cref="WeatherRecord"/> are written as EPW missing values.</summary>
    public static void Write(WeatherData data, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(writer);
        var l = data.Location;
        string name = string.IsNullOrWhiteSpace(l.Name) ? "Site" : l.Name.Replace(',', ' ');
        writer.WriteLine(string.Create(Inv, $"LOCATION,{name},-,-,{(string.IsNullOrEmpty(data.Source) ? "CivilEngineering.Net" : data.Source.Replace(',', ' '))},000000,{l.Latitude:F4},{l.Longitude:F4},{l.UtcOffsetHours:F1},{l.Elevation:F1}"));
        writer.WriteLine("DESIGN CONDITIONS,0");
        writer.WriteLine("TYPICAL/EXTREME PERIODS,0");
        writer.WriteLine("GROUND TEMPERATURES,0");
        writer.WriteLine("HOLIDAYS/DAYLIGHT SAVINGS,No,0,0,0");
        writer.WriteLine("COMMENTS 1,Written by CivilEngineering.Net");
        writer.WriteLine("COMMENTS 2,");
        writer.WriteLine("DATA PERIODS,1,1,Data,Sunday, 1/ 1,12/31");
        foreach (var r in data.Records)
        {
            var start = r.Time.AddHours(-1);
            int hour = r.Time.Hour == 0 ? 24 : r.Time.Hour;
            var d = r.Time.Hour == 0 ? start.Date : r.Time.Date;
            writer.WriteLine(string.Create(Inv,
                $"{d.Year},{d.Month},{d.Day},{hour},60,A7A7A7A7*0?9?9?9?9?9?9?9A7A7A7A7A7A7*0E8*0*0,{Out(r.DryBulb, 99.9):F1},{Out(r.DewPoint, 99.9):F1},{Out(r.RelativeHumidity, 999):F0},{Out(r.Pressure, 999999):F0},9999,9999,9999,{Out(r.GlobalHorizontal, 9999):F0},{Out(r.DirectNormal, 9999):F0},{Out(r.DiffuseHorizontal, 9999):F0},999999,999999,999999,9999,{Out(r.WindDirection, 999):F0},{Out(r.WindSpeed, 999):F1},{Out(r.TotalSkyCover, 99):F0},{Out(r.TotalSkyCover, 99):F0},9999,77777,9,999999999,999,0.999,999,99,999,0,99"));
        }
    }

    private static GeoLocation ParseLocation(string header)
    {
        var f = header.Split(',');
        if (f.Length < 10 || !f[0].Trim().Equals("LOCATION", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("EPW first line must be a LOCATION record with 10 fields.");
        double lat = ParseDouble(f[6], 1), lon = ParseDouble(f[7], 1), tz = ParseDouble(f[8], 1), elev = ParseDouble(f[9], 1);
        return new GeoLocation(lat, lon, tz, elev, f[1].Trim());
    }

    private static double Out(double v, double missing) => double.IsNaN(v) ? missing : v;

    private static int ParseInt(string s, int line) =>
        int.TryParse(s.Trim(), NumberStyles.Integer, Inv, out int v) ? v : throw new FormatException($"EPW line {line}: '{s}' is not an integer.");

    private static double ParseDouble(string s, int line) =>
        double.TryParse(s.Trim(), NumberStyles.Float, Inv, out double v) ? v : throw new FormatException($"EPW line {line}: '{s}' is not a number.");

    private static double Value(string s, double missing, int line)
    {
        double v = ParseDouble(s, line);
        return v >= missing ? double.NaN : v;
    }
}
