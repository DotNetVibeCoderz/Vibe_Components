using System.Buffers.Binary;
using System.Text;

namespace OilGas.WellLog;

/// <summary>DLIS (API RP66 v1) representation codes.</summary>
public enum DlisRepCode : byte
{
    FSHORT = 1, FSINGL = 2, FSING1 = 3, FSING2 = 4, ISINGL = 5, VSINGL = 6, FDOUBL = 7, FDOUB1 = 8, FDOUB2 = 9,
    CSINGL = 10, CDOUBL = 11, SSHORT = 12, SNORM = 13, SLONG = 14, USHORT = 15, UNORM = 16, ULONG = 17,
    UVARI = 18, IDENT = 19, ASCII = 20, DTIME = 21, ORIGIN = 22, OBNAME = 23, OBJREF = 24, ATTREF = 25,
    STATUS = 26, UNITS = 27,
}

/// <summary>DLIS object name (OBNAME): origin, copy number and identifier.</summary>
public readonly record struct DlisObName(long Origin, int Copy, string Id)
{
    public override string ToString() => $"{Origin}-{Copy}-{Id}";
}

/// <summary>A decoded DLIS attribute (label, units, representation code and values).</summary>
public sealed record DlisAttribute(string Label, string Units, DlisRepCode RepCode, object[] Values)
{
    public object? First => Values.Length > 0 ? Values[0] : null;
    public double FirstAsDouble => First is double d ? d : First is long l ? l : double.NaN;
    public string FirstAsString => First?.ToString() ?? "";
}

/// <summary>A DLIS object (row of a set) with its attributes keyed by label.</summary>
public sealed class DlisObject
{
    public DlisObject(DlisObName name) => Name = name;
    public DlisObName Name { get; }
    public Dictionary<string, DlisAttribute> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public DlisAttribute? this[string label] => Attributes.TryGetValue(label, out var a) ? a : null;
    public string GetString(string label) => this[label]?.FirstAsString ?? "";
    public override string ToString() => Name.ToString();
}

/// <summary>A DLIS explicitly formatted set (e.g. CHANNEL, FRAME, ORIGIN) with its objects.</summary>
public sealed record DlisSet(string Type, string Name, IReadOnlyList<DlisObject> Objects);

/// <summary>Channel definition decoded from a CHANNEL set.</summary>
public sealed record DlisChannel(DlisObName Name, string LongName, string Units, DlisRepCode RepCode, int[] Dimension)
{
    public int ElementCount => Dimension.Length == 0 ? 1 : Dimension.Aggregate(1, (a, b) => a * System.Math.Max(1, b));
}

/// <summary>Frame definition decoded from a FRAME set.</summary>
public sealed record DlisFrame(DlisObName Name, IReadOnlyList<DlisChannel> Channels, string IndexType, string Direction, double Spacing);

/// <summary>Frame data (IFLR FDATA) collected for a frame: per-channel flattened samples.</summary>
public sealed class DlisFrameData
{
    internal DlisFrameData(DlisFrame frame, long[] frameNumbers, Dictionary<string, double[]> channels)
    {
        Frame = frame; FrameNumbers = frameNumbers; ChannelValues = channels;
    }
    public DlisFrame Frame { get; }
    public long[] FrameNumbers { get; }
    public int FrameCount => FrameNumbers.Length;
    /// <summary>Flattened values by channel id; length = FrameCount × channel element count.</summary>
    public IReadOnlyDictionary<string, double[]> ChannelValues { get; }
    /// <summary>The index channel (first channel of the frame).</summary>
    public double[] Index => Frame.Channels.Count > 0 ? ChannelValues[Frame.Channels[0].Name.Id] : Array.Empty<double>();
}

/// <summary>A DLIS logical file (starts with a FILE-HEADER logical record).</summary>
public sealed class DlisLogicalFile
{
    public List<DlisSet> Sets { get; } = new();
    public List<DlisChannel> Channels { get; } = new();
    public List<DlisFrame> Frames { get; } = new();
    public List<DlisFrameData> FrameData { get; } = new();
    public DlisObject? FileHeader => Sets.FirstOrDefault(s => s.Type == "FILE-HEADER")?.Objects.FirstOrDefault();
    public DlisObject? Origin => Sets.FirstOrDefault(s => s.Type == "ORIGIN")?.Objects.FirstOrDefault();
    public IEnumerable<DlisSet> SetsOfType(string type) => Sets.Where(s => s.Type.Equals(type, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Convert a frame to <see cref="WellLogData"/>: index channel first, then scalar channels.
    /// Multi-dimensional (array/image) channels are skipped. Well header taken from ORIGIN.
    /// </summary>
    public WellLogData ToWellLogData(int frameIndex = 0)
    {
        var fd = FrameData[frameIndex];
        var w = new WellLogData();
        if (Origin is { } o)
        {
            w.SetWellValue("WELL", o.GetString("WELL-NAME"), "", "WELL");
            w.SetWellValue("FLD", o.GetString("FIELD-NAME"), "", "FIELD");
            w.SetWellValue("COMP", o.GetString("COMPANY"), "", "COMPANY");
        }
        foreach (var ch in fd.Frame.Channels)
        {
            if (ch.ElementCount != 1) continue;
            w.AddCurve(ch.Name.Id, ch.Units, fd.ChannelValues[ch.Name.Id], ch.LongName);
        }
        return w;
    }
}

/// <summary>A parsed DLIS storage unit.</summary>
public sealed class DlisFile
{
    public string StorageUnitLabel { get; internal set; } = "";
    public List<DlisLogicalFile> LogicalFiles { get; } = new();
    /// <summary>Count of logical records skipped (encrypted or unparseable).</summary>
    public int SkippedRecords { get; internal set; }
}

/// <summary>
/// DLIS (API RP66 v1) reader. Implements the Storage Unit Label, Visible Record and Logical Record Segment
/// layers (predecessor/successor assembly, padding, checksum and trailing-length trailers), EFLR set/template/object
/// parsing for all sets (FILE-HEADER, ORIGIN, CHANNEL, FRAME, PARAMETER, TOOL…) and IFLR FDATA frame decoding.
/// <para>Limitations (best effort): encrypted records are skipped; NOFORM IFLRs and EOD are ignored; string-valued
/// channels in frames decode as NaN; complex codes (CSINGL/CDOUBL) return the real part; FSING1/FSING2/FDOUB1/FDOUB2
/// return the value without bounds; RP66 v2 is not supported.</para>
/// </summary>
public static class DlisReader
{
    public static DlisFile Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Read(fs);
    }

    public static DlisFile Read(Stream stream)
    {
        var file = new DlisFile();
        var head = new byte[80];
        int got = ReadFull(stream, head, 0, 4);
        if (got < 4) throw new InvalidDataException("Stream too short for DLIS.");
        byte[]? pending = null;
        if (!(head[2] == 0xFF && head[3] == 1))
        {
            if (ReadFull(stream, head, 4, 76) < 76) throw new InvalidDataException("Truncated storage unit label.");
            file.StorageUnitLabel = Encoding.ASCII.GetString(head).Trim();
            if (Encoding.ASCII.GetString(head, 4, 5) != "V1.00")
                throw new InvalidDataException("Not a DLIS v1 file (storage unit label missing 'V1.00').");
        }
        else pending = head[..4];

        var ctx = new ParseContext(file);
        var lr = new MemoryStream();
        bool lrEflr = false, lrEncrypted = false; int lrType = 0;
        var vrHeader = new byte[4];
        var segHeader = new byte[4];
        var segBuf = new byte[65536];

        while (true)
        {
            if (pending != null) { pending.CopyTo(vrHeader, 0); pending = null; }
            else if (ReadFull(stream, vrHeader, 0, 4) < 4) break;
            int vrLen = BinaryPrimitives.ReadUInt16BigEndian(vrHeader);
            if (vrHeader[2] != 0xFF) throw new InvalidDataException($"Bad visible record header at offset {stream.Position - 4}.");
            int remaining = vrLen - 4;
            while (remaining >= 4)
            {
                if (ReadFull(stream, segHeader, 0, 4) < 4) { remaining = 0; break; }
                int segLen = BinaryPrimitives.ReadUInt16BigEndian(segHeader);
                byte attr = segHeader[2], type = segHeader[3];
                int bodyLen = segLen - 4;
                if (bodyLen < 0 || bodyLen > remaining - 4) throw new InvalidDataException("Corrupt logical record segment length.");
                if (segBuf.Length < bodyLen) segBuf = new byte[bodyLen];
                if (ReadFull(stream, segBuf, 0, bodyLen) < bodyLen) throw new InvalidDataException("Truncated segment.");
                remaining -= segLen;

                bool hasPred = (attr & 0x40) != 0, hasSucc = (attr & 0x20) != 0, encrypted = (attr & 0x10) != 0;
                int trailer = 0;
                if ((attr & 0x02) != 0) trailer += 2; // trailing length
                if ((attr & 0x04) != 0) trailer += 2; // checksum
                if ((attr & 0x01) != 0 && !encrypted && bodyLen - trailer - 1 >= 0) trailer += segBuf[bodyLen - trailer - 1];
                int dataLen = System.Math.Max(0, bodyLen - trailer);
                if (!hasPred)
                {
                    lr.SetLength(0);
                    lrEflr = (attr & 0x80) != 0; lrEncrypted = encrypted; lrType = type;
                }
                lr.Write(segBuf, 0, dataLen);
                if (!hasSucc)
                {
                    if (lrEncrypted) file.SkippedRecords++;
                    else
                    {
                        try { ctx.Process(lrEflr, lrType, lr.GetBuffer().AsSpan(0, (int)lr.Length)); }
                        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException) { file.SkippedRecords++; }
                    }
                }
            }
            if (remaining > 0) stream.Seek(remaining, SeekOrigin.Current);
        }
        ctx.Finish();
        return file;
    }

    private static int ReadFull(Stream s, byte[] buf, int off, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buf, off + total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private sealed class FrameAccumulator
    {
        public required DlisFrame Frame;
        public readonly List<long> Numbers = new();
        public required List<double>[] Values;
    }

    private sealed class ParseContext(DlisFile file)
    {
        private DlisLogicalFile? _current;
        private readonly Dictionary<string, FrameAccumulator> _frames = new();

        private DlisLogicalFile Current => _current ??= NewFile();

        private DlisLogicalFile NewFile()
        {
            FlushFrames();
            var lf = new DlisLogicalFile();
            file.LogicalFiles.Add(lf);
            return lf;
        }

        public void Process(bool eflr, int type, ReadOnlySpan<byte> body)
        {
            if (eflr)
            {
                if (type == 0) _current = NewFile();
                var set = ParseEflr(body);
                Current.Sets.Add(set);
                if (set.Type == "CHANNEL")
                    foreach (var o in set.Objects) Current.Channels.Add(ToChannel(o));
                else if (set.Type == "FRAME")
                    foreach (var o in set.Objects)
                    {
                        var fr = ToFrame(o, Current.Channels);
                        Current.Frames.Add(fr);
                        _frames[fr.Name.ToString()] = new FrameAccumulator
                        {
                            Frame = fr,
                            Values = fr.Channels.Select(_ => new List<double>(1024)).ToArray(),
                        };
                    }
            }
            else if (type == 0) // FDATA
            {
                int p = 0;
                var name = Codec.ReadObName(body, ref p);
                if (!_frames.TryGetValue(name.ToString(), out var acc)) { file.SkippedRecords++; return; }
                long number = Codec.ReadUvari(body, ref p);
                acc.Numbers.Add(number);
                var chans = acc.Frame.Channels;
                for (int c = 0; c < chans.Count; c++)
                {
                    int n = chans[c].ElementCount;
                    for (int e = 0; e < n; e++) acc.Values[c].Add(Codec.ReadNumeric(body, ref p, chans[c].RepCode));
                }
            }
        }

        public void Finish() => FlushFrames();

        private void FlushFrames()
        {
            if (_current == null) { _frames.Clear(); return; }
            foreach (var acc in _frames.Values)
            {
                var dict = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < acc.Frame.Channels.Count; c++) dict[acc.Frame.Channels[c].Name.Id] = acc.Values[c].ToArray();
                _current.FrameData.Add(new DlisFrameData(acc.Frame, acc.Numbers.ToArray(), dict));
            }
            _frames.Clear();
        }
    }

    private static DlisChannel ToChannel(DlisObject o)
    {
        var rc = o["REPRESENTATION-CODE"]?.FirstAsDouble ?? double.NaN;
        var dim = o["DIMENSION"]?.Values.Select(v => Convert.ToInt32(v is double d ? d : v is long l ? l : 1)).ToArray() ?? new[] { 1 };
        return new DlisChannel(o.Name, o.GetString("LONG-NAME"), o.GetString("UNITS"),
            double.IsNaN(rc) ? DlisRepCode.FDOUBL : (DlisRepCode)(byte)rc, dim);
    }

    private static DlisFrame ToFrame(DlisObject o, List<DlisChannel> channels)
    {
        var list = new List<DlisChannel>();
        if (o["CHANNELS"] is { } ca)
            foreach (var v in ca.Values)
                if (v is DlisObName on)
                    list.Add(channels.LastOrDefault(c => c.Name == on) ?? channels.LastOrDefault(c => c.Name.Id == on.Id)
                        ?? new DlisChannel(on, "", "", DlisRepCode.FDOUBL, new[] { 1 }));
        double spacing = o["SPACING"]?.FirstAsDouble ?? double.NaN;
        return new DlisFrame(o.Name, list, o.GetString("INDEX-TYPE"), o.GetString("DIRECTION"), spacing);
    }

    private sealed class TemplateAttr
    {
        public string Label = "";
        public long Count = 1;
        public DlisRepCode RepCode = DlisRepCode.IDENT;
        public string Units = "";
        public object[] Value = Array.Empty<object>();
    }

    /// <summary>Parse an explicitly formatted logical record body into a set.</summary>
    internal static DlisSet ParseEflr(ReadOnlySpan<byte> b)
    {
        int p = 0;
        byte d = b[p++];
        int role = d >> 5;
        if (role is not (5 or 6 or 7)) throw new InvalidDataException("EFLR does not start with a SET component.");
        string type = (d & 0x10) != 0 ? Codec.ReadIdent(b, ref p) : "";
        string name = (d & 0x08) != 0 ? Codec.ReadIdent(b, ref p) : "";
        var template = new List<TemplateAttr>();
        while (p < b.Length)
        {
            d = b[p];
            role = d >> 5;
            if (role == 3) break;
            p++;
            var t = new TemplateAttr();
            if ((d & 0x10) != 0) t.Label = Codec.ReadIdent(b, ref p);
            if ((d & 0x08) != 0) t.Count = Codec.ReadUvari(b, ref p);
            if ((d & 0x04) != 0) t.RepCode = (DlisRepCode)b[p++];
            if ((d & 0x02) != 0) t.Units = Codec.ReadIdent(b, ref p);
            if ((d & 0x01) != 0) t.Value = ReadValues(b, ref p, t.Count, t.RepCode);
            template.Add(t);
        }
        var objects = new List<DlisObject>();
        while (p < b.Length)
        {
            d = b[p++];
            if (d >> 5 != 3) throw new InvalidDataException("Expected OBJECT component.");
            var obj = new DlisObject((d & 0x10) != 0 ? Codec.ReadObName(b, ref p) : default);
            int ai = 0;
            while (p < b.Length && b[p] >> 5 != 3 && ai < template.Count)
            {
                d = b[p++];
                role = d >> 5;
                var t = template[ai++];
                if (role == 0) continue; // ABSATR
                string label = t.Label; long count = t.Count; var rc = t.RepCode; string units = t.Units;
                object[] value = t.Value;
                if ((d & 0x10) != 0) label = Codec.ReadIdent(b, ref p);
                if ((d & 0x08) != 0) count = Codec.ReadUvari(b, ref p);
                if ((d & 0x04) != 0) rc = (DlisRepCode)b[p++];
                if ((d & 0x02) != 0) units = Codec.ReadIdent(b, ref p);
                if ((d & 0x01) != 0) value = ReadValues(b, ref p, count, rc);
                obj.Attributes[label] = new DlisAttribute(label, units, rc, value);
            }
            // attributes not given explicitly inherit template defaults
            for (; ai < template.Count; ai++)
            {
                var t = template[ai];
                if (t.Value.Length > 0) obj.Attributes[t.Label] = new DlisAttribute(t.Label, t.Units, t.RepCode, t.Value);
            }
            objects.Add(obj);
        }
        return new DlisSet(type, name, objects);
    }

    private static object[] ReadValues(ReadOnlySpan<byte> b, ref int p, long count, DlisRepCode rc)
    {
        if (count < 0 || count > 1_000_000) throw new InvalidDataException("Unreasonable attribute count.");
        var r = new object[count];
        for (int i = 0; i < count; i++) r[i] = Codec.ReadValue(b, ref p, rc);
        return r;
    }

    /// <summary>Low-level RP66 v1 representation-code codec (big-endian).</summary>
    internal static class Codec
    {
        public static long ReadUvari(ReadOnlySpan<byte> b, ref int p)
        {
            byte b0 = b[p];
            if ((b0 & 0x80) == 0) { p++; return b0; }
            if ((b0 & 0x40) == 0) { long v = BinaryPrimitives.ReadUInt16BigEndian(b[p..]) & 0x3FFF; p += 2; return v; }
            long w = BinaryPrimitives.ReadUInt32BigEndian(b[p..]) & 0x3FFFFFFF; p += 4; return w;
        }

        public static string ReadIdent(ReadOnlySpan<byte> b, ref int p)
        {
            int n = b[p++];
            var s = Encoding.ASCII.GetString(b.Slice(p, n));
            p += n;
            return s;
        }

        public static string ReadAscii(ReadOnlySpan<byte> b, ref int p)
        {
            int n = (int)ReadUvari(b, ref p);
            var s = Encoding.UTF8.GetString(b.Slice(p, n));
            p += n;
            return s;
        }

        public static DlisObName ReadObName(ReadOnlySpan<byte> b, ref int p)
        {
            long origin = ReadUvari(b, ref p);
            int copy = b[p++];
            return new DlisObName(origin, copy, ReadIdent(b, ref p));
        }

        public static float Ibm(uint u)
        {
            if ((u & 0x7FFFFFFF) == 0) return 0f;
            double frac = (u & 0x00FFFFFF) / 16777216.0;
            int exp = (int)((u >> 24) & 0x7F) - 64;
            double v = frac * System.Math.Pow(16, exp);
            return (float)((u & 0x80000000) != 0 ? -v : v);
        }

        public static float Vax(ReadOnlySpan<byte> s)
        {
            uint u = (uint)(s[1] << 24 | s[0] << 16 | s[3] << 8 | s[2]);
            int e = (int)((u >> 23) & 0xFF);
            if (e == 0) return 0f;
            double m = 0.5 + (u & 0x7FFFFF) / (double)(1 << 24);
            double v = m * System.Math.Pow(2, e - 128);
            return (float)((u & 0x80000000) != 0 ? -v : v);
        }

        public static double ReadNumeric(ReadOnlySpan<byte> b, ref int p, DlisRepCode rc)
        {
            var v = ReadValue(b, ref p, rc);
            return v switch { double d => d, long l => l, _ => double.NaN };
        }

        public static object ReadValue(ReadOnlySpan<byte> b, ref int p, DlisRepCode rc)
        {
            switch (rc)
            {
                case DlisRepCode.FSHORT:
                    {
                        ushort raw = BinaryPrimitives.ReadUInt16BigEndian(b[p..]); p += 2;
                        double m = (short)(raw & 0xFFF0) / 32768.0;
                        return m * System.Math.Pow(2, raw & 0xF);
                    }
                case DlisRepCode.FSINGL: { var v = BinaryPrimitives.ReadSingleBigEndian(b[p..]); p += 4; return (double)v; }
                case DlisRepCode.FSING1: { var v = BinaryPrimitives.ReadSingleBigEndian(b[p..]); p += 8; return (double)v; }
                case DlisRepCode.FSING2: { var v = BinaryPrimitives.ReadSingleBigEndian(b[p..]); p += 12; return (double)v; }
                case DlisRepCode.ISINGL: { var v = Ibm(BinaryPrimitives.ReadUInt32BigEndian(b[p..])); p += 4; return (double)v; }
                case DlisRepCode.VSINGL: { var v = Vax(b.Slice(p, 4)); p += 4; return (double)v; }
                case DlisRepCode.FDOUBL: { var v = BinaryPrimitives.ReadDoubleBigEndian(b[p..]); p += 8; return v; }
                case DlisRepCode.FDOUB1: { var v = BinaryPrimitives.ReadDoubleBigEndian(b[p..]); p += 16; return v; }
                case DlisRepCode.FDOUB2: { var v = BinaryPrimitives.ReadDoubleBigEndian(b[p..]); p += 24; return v; }
                case DlisRepCode.CSINGL: { var v = BinaryPrimitives.ReadSingleBigEndian(b[p..]); p += 8; return (double)v; }
                case DlisRepCode.CDOUBL: { var v = BinaryPrimitives.ReadDoubleBigEndian(b[p..]); p += 16; return v; }
                case DlisRepCode.SSHORT: return (long)(sbyte)b[p++];
                case DlisRepCode.SNORM: { long v = BinaryPrimitives.ReadInt16BigEndian(b[p..]); p += 2; return v; }
                case DlisRepCode.SLONG: { long v = BinaryPrimitives.ReadInt32BigEndian(b[p..]); p += 4; return v; }
                case DlisRepCode.USHORT: return (long)b[p++];
                case DlisRepCode.UNORM: { long v = BinaryPrimitives.ReadUInt16BigEndian(b[p..]); p += 2; return v; }
                case DlisRepCode.ULONG: { long v = BinaryPrimitives.ReadUInt32BigEndian(b[p..]); p += 4; return v; }
                case DlisRepCode.UVARI: return ReadUvari(b, ref p);
                case DlisRepCode.ORIGIN: return ReadUvari(b, ref p);
                case DlisRepCode.IDENT: return ReadIdent(b, ref p);
                case DlisRepCode.UNITS: return ReadIdent(b, ref p);
                case DlisRepCode.ASCII: return ReadAscii(b, ref p);
                case DlisRepCode.STATUS: return (long)b[p++];
                case DlisRepCode.OBNAME: return ReadObName(b, ref p);
                case DlisRepCode.OBJREF: { var t = ReadIdent(b, ref p); var on = ReadObName(b, ref p); return $"{t}:{on}"; }
                case DlisRepCode.ATTREF: { var t = ReadIdent(b, ref p); var on = ReadObName(b, ref p); var l = ReadIdent(b, ref p); return $"{t}:{on}:{l}"; }
                case DlisRepCode.DTIME:
                    {
                        int y = 1900 + b[p], tzm = b[p + 1], day = b[p + 2], h = b[p + 3], mi = b[p + 4], s = b[p + 5];
                        int ms = BinaryPrimitives.ReadUInt16BigEndian(b[(p + 6)..]);
                        p += 8;
                        int month = System.Math.Clamp(tzm & 0x0F, 1, 12);
                        try { return new DateTime(y, month, System.Math.Clamp(day, 1, 31), h % 24, mi % 60, s % 60, ms % 1000); }
                        catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
                    }
                default: throw new InvalidDataException($"Unsupported representation code {(int)rc}.");
            }
        }
    }
}

/// <summary>
/// Minimal DLIS (RP66 v1) writer: one logical file with FILE-HEADER, ORIGIN, CHANNEL and FRAME sets and FDATA frames
/// (all channels FDOUBL). Useful for interoperability tests and exporting computed curves.
/// </summary>
public static class DlisWriter
{
    private const int MaxSegmentBody = 8000;

    public static void Write(string path, WellLogData data, string frameName = "MAIN")
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        Write(fs, data, frameName);
    }

    public static void Write(Stream s, WellLogData data, string frameName = "MAIN")
    {
        string sul = "   1V1.00RECORD 8192" + "OilGas.Net DLIS".PadRight(60);
        s.Write(Encoding.ASCII.GetBytes(sul));

        // FILE-HEADER
        var e = new EflrBuilder("FILE-HEADER", "0");
        e.Template("SEQUENCE-NUMBER", "ID");
        e.Object(new DlisObName(1, 0, "0"));
        e.AttrAscii("1"); e.AttrAscii(data.WellName.Length > 0 ? data.WellName : "OILGAS.NET");
        WriteLogicalRecord(s, e.ToArray(), true, 0);

        // ORIGIN
        e = new EflrBuilder("ORIGIN", "");
        e.Template("FILE-ID", "WELL-NAME", "FIELD-NAME", "COMPANY", "PRODUCER-NAME");
        e.Object(new DlisObName(1, 0, "DEFINING_ORIGIN"));
        e.AttrAscii(data.WellName); e.AttrAscii(data.WellName); e.AttrAscii(data.GetWellValue("FLD") ?? "");
        e.AttrAscii(data.GetWellValue("COMP") ?? ""); e.AttrAscii("OilGas.Net");
        WriteLogicalRecord(s, e.ToArray(), true, 1);

        // CHANNEL
        e = new EflrBuilder("CHANNEL", "");
        e.Template("LONG-NAME", "REPRESENTATION-CODE", "UNITS", "DIMENSION");
        foreach (var c in data.Curves)
        {
            e.Object(new DlisObName(1, 0, c.Mnemonic));
            e.AttrAscii(c.Description.Length > 0 ? c.Description : c.Mnemonic);
            e.AttrUshort((byte)DlisRepCode.FDOUBL);
            e.AttrUnits(c.Unit);
            e.AttrUvari(1);
        }
        WriteLogicalRecord(s, e.ToArray(), true, 3);

        // FRAME
        e = new EflrBuilder("FRAME", "");
        e.Template("CHANNELS", "INDEX-TYPE");
        e.Object(new DlisObName(1, 0, frameName));
        e.AttrObNames(data.Curves.Select(c => new DlisObName(1, 0, c.Mnemonic)).ToArray());
        e.AttrIdent(data.DepthUnit.Length > 0 && !data.DepthUnit.StartsWith("s", StringComparison.OrdinalIgnoreCase) ? "BOREHOLE-DEPTH" : "NON-STANDARD");
        WriteLogicalRecord(s, e.ToArray(), true, 4);

        // FDATA
        var buf = new List<byte>(64 + data.CurveCount * 8);
        Span<byte> d8 = stackalloc byte[8];
        for (int i = 0; i < data.SampleCount; i++)
        {
            buf.Clear();
            EflrBuilder.PutObName(buf, new DlisObName(1, 0, frameName));
            EflrBuilder.PutUvari(buf, i + 1);
            foreach (var c in data.Curves)
            {
                BinaryPrimitives.WriteDoubleBigEndian(d8, c.Values[i]);
                foreach (var x in d8) buf.Add(x);
            }
            WriteLogicalRecord(s, buf.ToArray(), false, 0);
        }
    }

    private static void WriteLogicalRecord(Stream s, byte[] body, bool eflr, byte type)
    {
        int off = 0;
        bool first = true;
        Span<byte> h = stackalloc byte[8];
        do
        {
            int n = System.Math.Min(MaxSegmentBody, body.Length - off);
            bool last = off + n >= body.Length;
            int segLen = 4 + n;
            int pad = 0;
            if (segLen < 16) pad = 16 - segLen;
            if ((segLen + pad) % 2 != 0) pad++;
            byte attr = (byte)((eflr ? 0x80 : 0) | (first ? 0 : 0x40) | (last ? 0 : 0x20) | (pad > 0 ? 0x01 : 0));
            int total = segLen + pad;
            BinaryPrimitives.WriteUInt16BigEndian(h, (ushort)(total + 4));
            h[2] = 0xFF; h[3] = 1;
            BinaryPrimitives.WriteUInt16BigEndian(h[4..], (ushort)total);
            h[6] = attr; h[7] = type;
            s.Write(h);
            s.Write(body, off, n);
            for (int i = 0; i < pad; i++) s.WriteByte((byte)pad);
            off += n;
            first = false;
        } while (off < body.Length);
    }

    private sealed class EflrBuilder
    {
        private readonly List<byte> _b = new();
        public EflrBuilder(string type, string name)
        {
            _b.Add(0xF8);
            PutIdent(_b, type);
            PutIdent(_b, name);
        }
        public void Template(params string[] labels) { foreach (var l in labels) { _b.Add(0x30); PutIdent(_b, l); } }
        public void Object(DlisObName n) { _b.Add(0x70); PutObName(_b, n); }
        public void AttrAscii(string v) { _b.Add(0x2D); PutUvari(_b, 1); _b.Add((byte)DlisRepCode.ASCII); var bytes = Encoding.UTF8.GetBytes(v); PutUvari(_b, bytes.Length); _b.AddRange(bytes); }
        public void AttrIdent(string v) { _b.Add(0x2D); PutUvari(_b, 1); _b.Add((byte)DlisRepCode.IDENT); PutIdent(_b, v); }
        public void AttrUnits(string v) { _b.Add(0x2D); PutUvari(_b, 1); _b.Add((byte)DlisRepCode.UNITS); PutIdent(_b, v); }
        public void AttrUshort(byte v) { _b.Add(0x2D); PutUvari(_b, 1); _b.Add((byte)DlisRepCode.USHORT); _b.Add(v); }
        public void AttrUvari(long v) { _b.Add(0x2D); PutUvari(_b, 1); _b.Add((byte)DlisRepCode.UVARI); PutUvari(_b, v); }
        public void AttrObNames(DlisObName[] names) { _b.Add(0x2D); PutUvari(_b, names.Length); _b.Add((byte)DlisRepCode.OBNAME); foreach (var n in names) PutObName(_b, n); }
        public byte[] ToArray() => _b.ToArray();

        public static void PutIdent(List<byte> b, string s) { var bytes = Encoding.ASCII.GetBytes(s); b.Add((byte)System.Math.Min(255, bytes.Length)); b.AddRange(bytes.Take(255)); }
        public static void PutObName(List<byte> b, DlisObName n) { PutUvari(b, n.Origin); b.Add((byte)n.Copy); PutIdent(b, n.Id); }
        public static void PutUvari(List<byte> b, long v)
        {
            if (v < 0x80) b.Add((byte)v);
            else if (v < 0x4000) { b.Add((byte)(0x80 | (v >> 8))); b.Add((byte)v); }
            else { b.Add((byte)(0xC0 | (v >> 24))); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); }
        }
    }
}
