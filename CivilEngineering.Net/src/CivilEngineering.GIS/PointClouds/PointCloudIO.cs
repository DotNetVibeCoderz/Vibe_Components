using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.GIS.PointClouds;

/// <summary>Public header fields of a LAS file.</summary>
/// <param name="VersionMajor">LAS major version.</param>
/// <param name="VersionMinor">LAS minor version.</param>
/// <param name="PointFormat">Point data record format (0–3 supported).</param>
/// <param name="PointRecordLength">Bytes per point record.</param>
/// <param name="PointCount">Number of point records.</param>
/// <param name="Scale">X/Y/Z scale factors.</param>
/// <param name="Offset">X/Y/Z offsets.</param>
/// <param name="Min">Header minimum.</param>
/// <param name="Max">Header maximum.</param>
/// <param name="SystemIdentifier">System identifier string.</param>
/// <param name="GeneratingSoftware">Generating software string.</param>
public sealed record LasHeader(byte VersionMajor, byte VersionMinor, byte PointFormat, ushort PointRecordLength, long PointCount,
    Vec3 Scale, Vec3 Offset, Vec3 Min, Vec3 Max, string SystemIdentifier, string GeneratingSoftware);

/// <summary>
/// ASPRS LAS binary reader/writer (LAS Specification 1.2, 2008; point data record formats 0–3).
/// Readers accept LAS 1.0–1.4 files that use formats 0–3. Variable length records are skipped on read and
/// not written. No LAZ compression.
/// </summary>
public static class LasFile
{
    private const int HeaderSize12 = 227;

    /// <summary>Reads a LAS file.</summary>
    public static PointCloud Read(string path) => Read(path, out _);

    /// <summary>Reads a LAS file and returns its header.</summary>
    public static PointCloud Read(string path, out LasHeader header)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Read(fs, out header);
    }

    /// <summary>Reads LAS data from a stream.</summary>
    /// <exception cref="FormatException">Not a LAS file or unsupported point format.</exception>
    public static PointCloud Read(Stream stream, out LasHeader header)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var h = new byte[HeaderSize12];
        ReadExactly(stream, h, h.Length);
        if (h[0] != 'L' || h[1] != 'A' || h[2] != 'S' || h[3] != 'F') throw new FormatException("Not a LAS file (missing LASF signature).");
        byte vMaj = h[24], vMin = h[25];
        string sysId = Encoding.ASCII.GetString(h, 26, 32).TrimEnd('\0', ' ');
        string soft = Encoding.ASCII.GetString(h, 58, 32).TrimEnd('\0', ' ');
        ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(94));
        uint offsetToPoints = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(96));
        byte format = (byte)(h[104] & 0x3F); // bits 6-7 flag LAZ compression in some writers
        ushort recLen = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(105));
        long count = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(107));
        var scale = new Vec3(RD(h, 131), RD(h, 139), RD(h, 147));
        var offset = new Vec3(RD(h, 155), RD(h, 163), RD(h, 171));
        var max = new Vec3(RD(h, 179), RD(h, 195), RD(h, 211));
        var min = new Vec3(RD(h, 187), RD(h, 203), RD(h, 219));
        if ((h[104] & 0xC0) != 0) throw new FormatException("Compressed LAZ data is not supported.");
        if (format > 3) throw new FormatException($"LAS point data format {format} is not supported (0–3 only).");
        int minLen = format switch { 0 => 20, 1 => 28, 2 => 26, _ => 34 };
        if (recLen < minLen) throw new FormatException($"Point record length {recLen} is too short for format {format}.");
        if (count == 0 && vMaj == 1 && vMin >= 4 && headerSize >= 375)
        {
            // LAS 1.4: 64-bit point count at offset 247.
            var ext = new byte[375 - HeaderSize12];
            ReadExactly(stream, ext, ext.Length);
            count = (long)BinaryPrimitives.ReadUInt64LittleEndian(ext.AsSpan(247 - HeaderSize12));
            Skip(stream, offsetToPoints - 375);
        }
        else Skip(stream, offsetToPoints - HeaderSize12);
        if (count > int.MaxValue) throw new FormatException("Point count exceeds the in-memory limit.");
        header = new LasHeader(vMaj, vMin, format, recLen, count, scale, offset, min, max, sysId, soft);

        int n = (int)count;
        var pos = new Vec3[n];
        var inten = new ushort[n];
        var cls = new byte[n];
        var rn = new byte[n];
        var nr = new byte[n];
        double[]? gps = format is 1 or 3 ? new double[n] : null;
        (ushort[] Red, ushort[] Green, ushort[] Blue)? col = format is 2 or 3 ? (new ushort[n], new ushort[n], new ushort[n]) : null;
        int rgbOff = format == 2 ? 20 : 28;
        const int chunk = 8192;
        var buf = new byte[recLen * chunk];
        for (int start = 0; start < n; start += chunk)
        {
            int m = Math.Min(chunk, n - start);
            ReadExactly(stream, buf, m * recLen);
            for (int k = 0; k < m; k++)
            {
                var r = buf.AsSpan(k * recLen, recLen);
                int i = start + k;
                pos[i] = new Vec3(
                    BinaryPrimitives.ReadInt32LittleEndian(r) * scale.X + offset.X,
                    BinaryPrimitives.ReadInt32LittleEndian(r[4..]) * scale.Y + offset.Y,
                    BinaryPrimitives.ReadInt32LittleEndian(r[8..]) * scale.Z + offset.Z);
                inten[i] = BinaryPrimitives.ReadUInt16LittleEndian(r[12..]);
                rn[i] = (byte)(r[14] & 0x07);
                nr[i] = (byte)((r[14] >> 3) & 0x07);
                cls[i] = (byte)(r[15] & 0x1F);
                if (gps is not null) gps[i] = BinaryPrimitives.ReadDoubleLittleEndian(r[20..]);
                if (col is { } c)
                {
                    c.Red[i] = BinaryPrimitives.ReadUInt16LittleEndian(r[rgbOff..]);
                    c.Green[i] = BinaryPrimitives.ReadUInt16LittleEndian(r[(rgbOff + 2)..]);
                    c.Blue[i] = BinaryPrimitives.ReadUInt16LittleEndian(r[(rgbOff + 4)..]);
                }
            }
        }
        return new PointCloud(pos, inten, cls, rn, nr, gps, col);
    }

    /// <summary>Writes a LAS 1.2 file.</summary>
    /// <param name="path">Output path.</param>
    /// <param name="cloud">Points to write.</param>
    /// <param name="pointFormat">0–3. Formats 1/3 need GPS time (zeros written if absent), 2/3 need colours (zeros if absent). Null picks the richest format the cloud supports.</param>
    /// <param name="scale">Coordinate resolution, CRS units (default 1 mm).</param>
    public static void Write(string path, PointCloud cloud, byte? pointFormat = null, double scale = 0.001)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        Write(fs, cloud, pointFormat, scale);
    }

    /// <summary>Writes LAS 1.2 data to a stream.</summary>
    /// <exception cref="ArgumentException">Unsupported format, bad scale, or coordinates that overflow the 32-bit integer range at the chosen scale.</exception>
    public static void Write(Stream stream, PointCloud cloud, byte? pointFormat = null, double scale = 0.001)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(cloud);
        byte format = pointFormat ?? (byte)((cloud.GpsTime is not null ? 1 : 0) + (cloud.Colors is not null ? 2 : 0));
        if (format > 3) throw new ArgumentException("Only LAS point formats 0–3 are supported.", nameof(pointFormat));
        if (!(scale > 0)) throw new ArgumentException("Scale must be positive.", nameof(scale));
        ushort recLen = format switch { 0 => 20, 1 => 28, 2 => 26, _ => 34 };
        var bounds = cloud.Count > 0 ? cloud.Bounds : new CivilEngineering.Geometry.Primitives.BoundingBox3(Vec3.Zero, Vec3.Zero);
        // Offsets rounded to whole scale units near the minimum keep integers small.
        var off = new Vec3(Math.Floor(bounds.Min.X), Math.Floor(bounds.Min.Y), Math.Floor(bounds.Min.Z));
        double range = Math.Max(bounds.Max.X - off.X, Math.Max(bounds.Max.Y - off.Y, bounds.Max.Z - off.Z));
        if (range / scale > int.MaxValue) throw new ArgumentException("Coordinate range too large for the chosen scale; use a coarser scale.", nameof(scale));

        var h = new byte[HeaderSize12];
        h[0] = (byte)'L'; h[1] = (byte)'A'; h[2] = (byte)'S'; h[3] = (byte)'F';
        h[24] = 1; h[25] = 2;
        Encoding.ASCII.GetBytes("CivilEngineering.Net").CopyTo(h, 26);
        Encoding.ASCII.GetBytes("CivilEngineering.GIS LasFile").CopyTo(h, 58);
        var now = DateTime.UtcNow;
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(90), (ushort)now.DayOfYear);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(92), (ushort)now.Year);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(94), HeaderSize12);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(96), HeaderSize12);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(100), 0);
        h[104] = format;
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(105), recLen);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(107), (uint)cloud.Count);
        var byReturn = new uint[5];
        foreach (byte r in cloud.ReturnNumber) if (r is >= 1 and <= 5) byReturn[r - 1]++;
        for (int i = 0; i < 5; i++) BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(111 + 4 * i), byReturn[i]);
        WD(h, 131, scale); WD(h, 139, scale); WD(h, 147, scale);
        WD(h, 155, off.X); WD(h, 163, off.Y); WD(h, 171, off.Z);
        WD(h, 179, bounds.Max.X); WD(h, 187, bounds.Min.X);
        WD(h, 195, bounds.Max.Y); WD(h, 203, bounds.Min.Y);
        WD(h, 211, bounds.Max.Z); WD(h, 219, bounds.Min.Z);
        stream.Write(h);

        const int chunk = 8192;
        var buf = new byte[recLen * chunk];
        int rgbOff = format == 2 ? 20 : 28;
        for (int start = 0; start < cloud.Count; start += chunk)
        {
            int m = Math.Min(chunk, cloud.Count - start);
            Array.Clear(buf);
            for (int k = 0; k < m; k++)
            {
                int i = start + k;
                var r = buf.AsSpan(k * recLen, recLen);
                var p = cloud.Positions[i];
                BinaryPrimitives.WriteInt32LittleEndian(r, checked((int)Math.Round((p.X - off.X) / scale)));
                BinaryPrimitives.WriteInt32LittleEndian(r[4..], checked((int)Math.Round((p.Y - off.Y) / scale)));
                BinaryPrimitives.WriteInt32LittleEndian(r[8..], checked((int)Math.Round((p.Z - off.Z) / scale)));
                BinaryPrimitives.WriteUInt16LittleEndian(r[12..], cloud.Intensity[i]);
                r[14] = (byte)((cloud.ReturnNumber[i] & 0x07) | ((cloud.NumberOfReturns[i] & 0x07) << 3));
                r[15] = (byte)(cloud.Classification[i] & 0x1F);
                if (format is 1 or 3) BinaryPrimitives.WriteDoubleLittleEndian(r[20..], cloud.GpsTime?[i] ?? 0);
                if (format is 2 or 3 && cloud.Colors is { } c)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(r[rgbOff..], c.Red[i]);
                    BinaryPrimitives.WriteUInt16LittleEndian(r[(rgbOff + 2)..], c.Green[i]);
                    BinaryPrimitives.WriteUInt16LittleEndian(r[(rgbOff + 4)..], c.Blue[i]);
                }
            }
            stream.Write(buf, 0, m * recLen);
        }
    }

    private static double RD(byte[] b, int o) => BinaryPrimitives.ReadDoubleLittleEndian(b.AsSpan(o));
    private static void WD(byte[] b, int o, double v) => BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(o), v);

    private static void ReadExactly(Stream s, byte[] buf, int count)
    {
        try { s.ReadExactly(buf, 0, count); }
        catch (EndOfStreamException ex) { throw new FormatException("Unexpected end of LAS data.", ex); }
    }

    private static void Skip(Stream s, long bytes)
    {
        if (bytes < 0) throw new FormatException("Invalid offset to point data.");
        if (bytes == 0) return;
        if (s.CanSeek) { s.Seek(bytes, SeekOrigin.Current); return; }
        var tmp = new byte[Math.Min(bytes, 65536)];
        while (bytes > 0)
        {
            int k = (int)Math.Min(bytes, tmp.Length);
            ReadExactly(s, tmp, k);
            bytes -= k;
        }
    }
}

/// <summary>
/// Plain-text XYZ point files: one point per line, "x y z [intensity [classification]]", separated by spaces,
/// tabs, commas or semicolons. Lines starting with '#' or '//' and non-numeric header lines are skipped.
/// </summary>
public static class XyzFile
{
    /// <summary>Reads an XYZ file.</summary>
    public static PointCloud Read(string path)
    {
        using var r = new StreamReader(path);
        return Read(r);
    }

    /// <summary>Parses XYZ text.</summary>
    public static PointCloud Parse(string text) => Read(new StringReader(text));

    /// <summary>Reads XYZ data from a text reader.</summary>
    /// <exception cref="FormatException">A data line has fewer than three numbers.</exception>
    public static PointCloud Read(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var pos = new List<Vec3>();
        var inten = new List<ushort>();
        var cls = new List<byte>();
        bool hasInt = false, hasCls = false;
        string? line;
        int lineNo = 0;
        Span<double> vals = stackalloc double[5];
        while ((line = reader.ReadLine()) is not null)
        {
            lineNo++;
            var s = line.AsSpan().Trim();
            if (s.IsEmpty || s[0] == '#' || s.StartsWith("//")) continue;
            int count = 0, p = 0;
            bool numeric = true;
            while (count < 5)
            {
                while (p < s.Length && IsSep(s[p])) p++;
                if (p >= s.Length) break;
                int st = p;
                while (p < s.Length && !IsSep(s[p])) p++;
                if (!double.TryParse(s[st..p], NumberStyles.Float, CultureInfo.InvariantCulture, out vals[count])) { numeric = false; break; }
                count++;
            }
            if (!numeric && pos.Count == 0) continue; // header line
            if (!numeric || count < 3) throw new FormatException($"Line {lineNo}: expected at least three numbers (x y z).");
            pos.Add(new Vec3(vals[0], vals[1], vals[2]));
            if (count >= 4) hasInt = true;
            if (count >= 5) hasCls = true;
            inten.Add(count >= 4 ? (ushort)Math.Clamp(vals[3], 0, ushort.MaxValue) : (ushort)0);
            cls.Add(count >= 5 ? (byte)Math.Clamp(vals[4], 0, 255) : LasClass.Unclassified);
        }
        return new PointCloud([.. pos], hasInt ? [.. inten] : null, hasCls ? [.. cls] : null);

        static bool IsSep(char c) => c is ' ' or '\t' or ',' or ';';
    }

    /// <summary>Writes "x y z intensity classification" lines (invariant culture).</summary>
    public static void Write(TextWriter writer, PointCloud cloud, string coordinateFormat = "0.###")
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(cloud);
        var ci = CultureInfo.InvariantCulture;
        for (int i = 0; i < cloud.Count; i++)
        {
            var p = cloud.Positions[i];
            writer.Write(p.X.ToString(coordinateFormat, ci)); writer.Write(' ');
            writer.Write(p.Y.ToString(coordinateFormat, ci)); writer.Write(' ');
            writer.Write(p.Z.ToString(coordinateFormat, ci)); writer.Write(' ');
            writer.Write(cloud.Intensity[i].ToString(ci)); writer.Write(' ');
            writer.WriteLine(cloud.Classification[i].ToString(ci));
        }
    }

    /// <summary>Writes an XYZ file.</summary>
    public static void Write(string path, PointCloud cloud, string coordinateFormat = "0.###")
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false));
        Write(w, cloud, coordinateFormat);
    }

    /// <summary>Formats a cloud as XYZ text.</summary>
    public static string Format(PointCloud cloud, string coordinateFormat = "0.###")
    {
        var sw = new StringWriter(CultureInfo.InvariantCulture);
        Write(sw, cloud, coordinateFormat);
        return sw.ToString();
    }
}
