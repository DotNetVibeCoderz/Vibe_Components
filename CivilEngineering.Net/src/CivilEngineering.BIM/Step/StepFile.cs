using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace CivilEngineering.BIM.Step;

/// <summary>Exception for malformed ISO 10303-21 input, carrying the line number where parsing failed.</summary>
public sealed class StepFormatException(string message, int line) : FormatException($"{message} (line {line})")
{
    /// <summary>1-based line number in the source.</summary>
    public int Line { get; } = line;
}

/// <summary>HEADER section of an exchange structure (ISO 10303-21:2016 §8).</summary>
/// <param name="Description">FILE_DESCRIPTION.description (e.g. "ViewDefinition [CoordinationView]").</param>
/// <param name="ImplementationLevel">FILE_DESCRIPTION.implementation_level (e.g. "2;1").</param>
/// <param name="Name">FILE_NAME.name.</param>
/// <param name="TimeStamp">FILE_NAME.time_stamp (ISO 8601).</param>
/// <param name="Author">FILE_NAME.author.</param>
/// <param name="Organization">FILE_NAME.organization.</param>
/// <param name="PreprocessorVersion">FILE_NAME.preprocessor_version.</param>
/// <param name="OriginatingSystem">FILE_NAME.originating_system.</param>
/// <param name="Authorization">FILE_NAME.authorization.</param>
/// <param name="Schemas">FILE_SCHEMA.schema_identifiers (e.g. "IFC4").</param>
public sealed record StepHeader(
    IReadOnlyList<string> Description,
    string ImplementationLevel,
    string Name,
    string TimeStamp,
    IReadOnlyList<string> Author,
    IReadOnlyList<string> Organization,
    string PreprocessorVersion,
    string OriginatingSystem,
    string Authorization,
    IReadOnlyList<string> Schemas)
{
    public static StepHeader Empty { get; } = new([], "2;1", "", "", [], [], "", "", "", []);
}

/// <summary>
/// An entity instance <c>#id=TYPE(args);</c>. Arguments are parsed lazily on first access and cached,
/// so loading a large file only indexes instance boundaries.
/// </summary>
public sealed class StepEntity
{
    private readonly StepFile _file;
    private readonly int _index;
    private StepValue[]? _args;

    internal StepEntity(StepFile file, int index, int id, string type)
    {
        _file = file;
        _index = index;
        Id = id;
        Type = type;
    }

    /// <summary>Instance id (the number after <c>#</c>).</summary>
    public int Id { get; }

    /// <summary>Upper-case entity type name, e.g. "IFCWALL". For complex instances, the first partial type.</summary>
    public string Type { get; }

    /// <summary>Owning file.</summary>
    public StepFile File => _file;

    /// <summary>Attribute values in schema order.</summary>
    public IReadOnlyList<StepValue> Arguments => _args ??= _file.ParseArguments(_index);

    /// <summary>Attribute at <paramref name="index"/>, or <see cref="StepValue.Null"/> when out of range.</summary>
    public StepValue this[int index]
    {
        get
        {
            var a = Arguments;
            return (uint)index < (uint)a.Count ? a[index] : StepValue.Null;
        }
    }

    /// <summary>Follows a reference attribute; null when unset or dangling.</summary>
    public StepEntity? Ref(int index) => this[index].TryGetRef(out int id) ? _file.Get(id) : null;

    /// <summary>Follows every reference in a list attribute (dangling references are skipped).</summary>
    public IEnumerable<StepEntity> Refs(int index)
    {
        foreach (var v in this[index].AsList())
            if (v.TryGetRef(out int id) && _file.Get(id) is { } e) yield return e;
    }

    /// <summary>True when the type matches case-insensitively (e.g. "IfcWall").</summary>
    public bool Is(string type) => string.Equals(Type, type, StringComparison.OrdinalIgnoreCase);

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append('#').Append(Id).Append('=').Append(Type).Append('(');
        var a = Arguments;
        for (int i = 0; i < a.Count; i++)
        {
            if (i > 0) sb.Append(',');
            a[i].WriteTo(sb);
        }
        return sb.Append(");").ToString();
    }
}

/// <summary>
/// ISO 10303-21 (STEP Part 21, "SPF") exchange structure reader. Loading performs one fast pass over
/// the bytes that indexes every entity instance (id, interned type name, argument byte range);
/// argument values are parsed on demand. Handles comments, multiple DATA sections, complex
/// (multi-type) instances, strings with <c>''</c>, <c>\\</c>, <c>\S\</c>, <c>\X\hh</c>, <c>\X2\…\X0\</c>
/// and <c>\X4\…\X0\</c> escapes, enumerations, references, typed values and nested lists.
/// </summary>
public sealed class StepFile
{
    private readonly byte[] _data;
    private readonly int[] _ids;
    private readonly string[] _types;
    private readonly int[] _argStart;
    private readonly int[] _argEnd;
    private readonly StepEntity?[] _entities;
    private readonly int[]? _denseIndex;
    private readonly Dictionary<int, int>? _sparseIndex;
    private readonly Dictionary<string, List<int>> _byType;

    /// <summary>Parsed HEADER section.</summary>
    public StepHeader Header { get; }

    /// <summary>Number of entity instances.</summary>
    public int Count => _ids.Length;

    /// <summary>Largest instance id.</summary>
    public int MaxId { get; }

    private StepFile(byte[] data, StepHeader header, List<int> ids, List<string> types, List<int> starts, List<int> ends)
    {
        _data = data;
        Header = header;
        _ids = [.. ids];
        _types = [.. types];
        _argStart = [.. starts];
        _argEnd = [.. ends];
        _entities = new StepEntity?[_ids.Length];
        int max = 0;
        foreach (int id in _ids) max = Math.Max(max, id);
        MaxId = max;
        if (max <= Math.Max(1024, _ids.Length * 4L))
        {
            _denseIndex = new int[max + 1];
            Array.Fill(_denseIndex, -1);
            for (int i = 0; i < _ids.Length; i++) _denseIndex[_ids[i]] = i;
        }
        else
        {
            _sparseIndex = new Dictionary<int, int>(_ids.Length);
            for (int i = 0; i < _ids.Length; i++) _sparseIndex[_ids[i]] = i;
        }
        _byType = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < _types.Length; i++)
        {
            if (!_byType.TryGetValue(_types[i], out var list)) _byType[_types[i]] = list = [];
            list.Add(i);
        }
    }

    /// <summary>Reads a file from disk.</summary>
    public static StepFile Load(string path) => Parse(System.IO.File.ReadAllBytes(path));

    /// <summary>Reads from a stream (read to the end).</summary>
    public static StepFile Load(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Parse(ms.ToArray());
    }

    /// <summary>Parses SPF text.</summary>
    public static StepFile Parse(string text) => Parse(Encoding.UTF8.GetBytes(text));

    /// <summary>Parses SPF bytes (ISO 8859-1 or UTF-8; non-ASCII outside strings is rejected).</summary>
    /// <exception cref="StepFormatException">The structure is malformed.</exception>
    public static StepFile Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        int pos = 0;
        SkipWs(data, ref pos);
        if (!Match(data, pos, "ISO-10303-21"u8)) throw Error(data, pos, "Missing 'ISO-10303-21;' signature");
        pos += 12;
        Expect(data, ref pos, (byte)';');

        var header = StepHeader.Empty;
        var ids = new List<int>(Math.Max(16, data.Length / 80));
        var types = new List<string>(ids.Capacity);
        var starts = new List<int>(ids.Capacity);
        var ends = new List<int>(ids.Capacity);
        var typeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var lookup = typeNames.GetAlternateLookup<ReadOnlySpan<char>>();
        var nameBuf = new char[128];

        while (true)
        {
            SkipWs(data, ref pos);
            if (pos >= data.Length) throw Error(data, pos, "Unexpected end of file (missing 'END-ISO-10303-21;')");
            if (Match(data, pos, "END-ISO-10303-21"u8)) break;
            string keyword = ReadKeyword(data, ref pos);
            Expect(data, ref pos, (byte)';');
            switch (keyword)
            {
                case "HEADER":
                    header = ParseHeader(data, ref pos);
                    break;
                case "DATA":
                    ParseData();
                    break;
                case "ANCHOR":
                case "REFERENCE":
                case "SIGNATURE":
                    SkipSection(data, ref pos);
                    break;
                default:
                    throw Error(data, pos, $"Unknown section '{keyword}'");
            }
        }
        return new StepFile(data, header, ids, types, starts, ends);

        void ParseData()
        {
            while (true)
            {
                SkipWs(data, ref pos);
                if (pos >= data.Length) throw Error(data, pos, "Unexpected end of file in DATA section");
                if (data[pos] != (byte)'#')
                {
                    if (Match(data, pos, "ENDSEC"u8))
                    {
                        pos += 6;
                        Expect(data, ref pos, (byte)';');
                        return;
                    }
                    throw Error(data, pos, "Expected '#' or 'ENDSEC'");
                }
                pos++;
                int id = 0, digits = 0;
                while (pos < data.Length && (uint)(data[pos] - '0') <= 9)
                {
                    id = checked(id * 10 + (data[pos] - '0'));
                    pos++;
                    digits++;
                }
                if (digits == 0 || id <= 0) throw Error(data, pos, "Invalid entity instance id");
                SkipWs(data, ref pos);
                Expect(data, ref pos, (byte)'=');
                SkipWs(data, ref pos);
                string type;
                int argStart;
                if (pos < data.Length && data[pos] == (byte)'(')
                {
                    // Complex instance: (A(...) B(...)); keep the whole aggregate as arguments.
                    int p = pos + 1;
                    SkipWs(data, ref p);
                    int ns = p;
                    while (p < data.Length && IsNameChar(data[p])) p++;
                    type = Intern(ns, p);
                    argStart = -(pos + 1); // negative marks a complex instance
                }
                else
                {
                    int ns = pos;
                    while (pos < data.Length && IsNameChar(data[pos])) pos++;
                    if (pos == ns) throw Error(data, pos, $"Missing entity type for #{id}");
                    type = Intern(ns, pos);
                    SkipWs(data, ref pos);
                    if (pos >= data.Length || data[pos] != (byte)'(') throw Error(data, pos, $"Expected '(' after {type} in #{id}");
                    argStart = pos;
                }
                int end = FindTerminator(data, pos);
                if (end < 0) throw Error(data, pos, $"Unterminated entity #{id}");
                ids.Add(id);
                types.Add(type);
                starts.Add(argStart);
                ends.Add(end);
                pos = end + 1;
            }
        }

        string Intern(int start, int end)
        {
            int len = end - start;
            Span<char> chars = len <= nameBuf.Length ? nameBuf.AsSpan(0, len) : new char[len];
            for (int i = 0; i < len; i++) chars[i] = (char)ToUpper(data[start + i]);
            if (lookup.TryGetValue(chars, out var s)) return s;
            s = new string(chars);
            typeNames[s] = s;
            return s;
        }
    }

    /// <summary>Entity by id, or null.</summary>
    public StepEntity? Get(int id)
    {
        int idx = IndexOf(id);
        return idx < 0 ? null : EntityAt(idx);
    }

    /// <summary>Entity by id.</summary>
    /// <exception cref="KeyNotFoundException">No entity with that id.</exception>
    public StepEntity this[int id] => Get(id) ?? throw new KeyNotFoundException($"No entity #{id}.");

    /// <summary>True when an entity with this id exists.</summary>
    public bool Contains(int id) => IndexOf(id) >= 0;

    /// <summary>All entities in file order.</summary>
    public IEnumerable<StepEntity> Entities
    {
        get
        {
            for (int i = 0; i < _ids.Length; i++) yield return EntityAt(i);
        }
    }

    /// <summary>Entities of exactly this type (case-insensitive, no subtypes), in file order.</summary>
    public IEnumerable<StepEntity> OfExactType(string type)
    {
        if (!_byType.TryGetValue(type.ToUpperInvariant(), out var list)) yield break;
        foreach (int i in list) yield return EntityAt(i);
    }

    /// <summary>Number of entities of exactly this type.</summary>
    public int CountOf(string type) => _byType.TryGetValue(type.ToUpperInvariant(), out var l) ? l.Count : 0;

    /// <summary>Distinct entity type names present, with counts.</summary>
    public IReadOnlyDictionary<string, int> TypeCounts => _byType.ToDictionary(kv => kv.Key, kv => kv.Value.Count, StringComparer.Ordinal);

    private int IndexOf(int id)
    {
        if (_denseIndex is not null) return (uint)id < (uint)_denseIndex.Length ? _denseIndex[id] : -1;
        return _sparseIndex!.TryGetValue(id, out int i) ? i : -1;
    }

    private StepEntity EntityAt(int index)
    {
        var e = _entities[index];
        if (e is not null) return e;
        e = new StepEntity(this, index, _ids[index], _types[index]);
        return Interlocked.CompareExchange(ref _entities[index], e, null) ?? e;
    }

    internal StepValue[] ParseArguments(int index)
    {
        int start = _argStart[index];
        bool complex = start < 0;
        int pos = complex ? -start - 1 : start;
        int end = _argEnd[index];
        var span = _data.AsSpan(0, end);
        try
        {
            if (complex)
            {
                // Complex instance (ISO 10303-21 §12.2.5.2): flatten partial-entity arguments in order.
                var all = new List<StepValue>();
                pos++;
                while (true)
                {
                    SkipWs(span, ref pos);
                    if (pos >= end || span[pos] == (byte)')') break;
                    while (pos < end && IsNameChar(span[pos])) pos++;
                    var part = ParseValue(span, ref pos);
                    all.AddRange(part.AsList());
                }
                return [.. all];
            }
            var v = ParseValue(span, ref pos);
            if (v.Kind != StepValueKind.List) throw new StepFormatException($"Entity #{_ids[index]} arguments are not a parameter list", 0);
            return (StepValue[])v.AsList();
        }
        catch (StepFormatException ex) when (ex.Line == 0)
        {
            throw new StepFormatException($"{ex.Message.Split(" (line")[0]} in #{_ids[index]}", LineOf(_data, pos));
        }
    }

    /// <summary>Recursive-descent value parser over UTF-8/Latin-1 bytes (ISO 10303-21 §12.2).</summary>
    internal static StepValue ParseValue(ReadOnlySpan<byte> s, ref int pos)
    {
        SkipWs(s, ref pos);
        if (pos >= s.Length) throw new StepFormatException("Unexpected end of value", 0);
        byte c = s[pos];
        switch (c)
        {
            case (byte)'$': pos++; return StepValue.Null;
            case (byte)'*': pos++; return StepValue.Derived;
            case (byte)'#':
            {
                pos++;
                int id = 0, start = pos;
                while (pos < s.Length && (uint)(s[pos] - '0') <= 9) id = id * 10 + (s[pos++] - '0');
                if (pos == start) throw new StepFormatException("Invalid reference", 0);
                return StepValue.Ref(id);
            }
            case (byte)'\'': return StepValue.String(ReadString(s, ref pos));
            case (byte)'"':
            {
                int start = ++pos;
                while (pos < s.Length && s[pos] != (byte)'"') pos++;
                string hex = Encoding.ASCII.GetString(s[start..pos]);
                pos++;
                return StepValue.Binary(hex);
            }
            case (byte)'.':
            {
                int start = ++pos;
                while (pos < s.Length && s[pos] != (byte)'.') pos++;
                if (pos >= s.Length) throw new StepFormatException("Unterminated enumeration", 0);
                string lit = EnumLiteral(s[start..pos]);
                pos++;
                return StepValue.Enum(lit);
            }
            case (byte)'(':
            {
                pos++;
                SkipWs(s, ref pos);
                if (pos < s.Length && s[pos] == (byte)')')
                {
                    pos++;
                    return StepValue.List([]);
                }
                var items = new List<StepValue>(4);
                while (true)
                {
                    items.Add(ParseValue(s, ref pos));
                    SkipWs(s, ref pos);
                    if (pos >= s.Length) throw new StepFormatException("Unterminated list", 0);
                    if (s[pos] == (byte)',') { pos++; continue; }
                    if (s[pos] == (byte)')') { pos++; break; }
                    throw new StepFormatException($"Expected ',' or ')' but found '{(char)s[pos]}'", 0);
                }
                return StepValue.List([.. items]);
            }
            default:
                if (c == (byte)'-' || c == (byte)'+' || (uint)(c - '0') <= 9) return ParseNumber(s, ref pos);
                if (IsNameStart(c))
                {
                    int start = pos;
                    while (pos < s.Length && IsNameChar(s[pos])) pos++;
                    string type = Encoding.ASCII.GetString(s[start..pos]).ToUpperInvariant();
                    SkipWs(s, ref pos);
                    if (pos >= s.Length || s[pos] != (byte)'(') throw new StepFormatException($"Expected '(' after typed parameter {type}", 0);
                    var inner = ParseValue(s, ref pos); // the parameter list
                    var list = inner.AsList();
                    return StepValue.Typed(type, list.Count == 1 ? list[0] : inner);
                }
                throw new StepFormatException($"Unexpected character '{(char)c}'", 0);
        }
    }

    private static string EnumLiteral(ReadOnlySpan<byte> s)
    {
        // Common literals are cached to avoid allocations.
        if (s.Length == 1)
            switch (s[0])
            {
                case (byte)'T': return "T";
                case (byte)'F': return "F";
                case (byte)'U': return "U";
            }
        return Encoding.ASCII.GetString(s).ToUpperInvariant();
    }

    private static StepValue ParseNumber(ReadOnlySpan<byte> s, ref int pos)
    {
        int start = pos;
        bool real = false;
        if (s[pos] is (byte)'-' or (byte)'+') pos++;
        while (pos < s.Length)
        {
            byte b = s[pos];
            if ((uint)(b - '0') <= 9) pos++;
            else if (b is (byte)'.' or (byte)'E' or (byte)'e') { real = true; pos++; }
            else if ((b is (byte)'-' or (byte)'+') && (s[pos - 1] is (byte)'E' or (byte)'e')) pos++;
            else break;
        }
        var num = s[start..pos];
        if (!real && long.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l)) return StepValue.Integer(l);
        // "1." and "1.E-5" are valid STEP reals; .NET accepts both forms.
        if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return StepValue.Real(d);
        throw new StepFormatException($"Invalid number '{Encoding.ASCII.GetString(num)}'", 0);
    }

    /// <summary>Reads and decodes a quoted string starting at the opening apostrophe (ISO 10303-21 §6.4.3).</summary>
    internal static string ReadString(ReadOnlySpan<byte> s, ref int pos)
    {
        pos++; // opening quote
        int start = pos;
        bool plain = true;
        while (true)
        {
            if (pos >= s.Length) throw new StepFormatException("Unterminated string", 0);
            byte b = s[pos];
            if (b == (byte)'\'')
            {
                if (pos + 1 < s.Length && s[pos + 1] == (byte)'\'') { plain = false; pos += 2; continue; }
                break;
            }
            if (b == (byte)'\\' || b >= 0x80) plain = false;
            pos++;
        }
        var raw = s[start..pos];
        pos++; // closing quote
        if (plain) return Encoding.ASCII.GetString(raw);
        return Decode(raw);
    }

    private static string Decode(ReadOnlySpan<byte> raw)
    {
        var sb = new StringBuilder(raw.Length);
        bool utf8 = System.Text.Unicode.Utf8.IsValid(raw);
        int i = 0;
        while (i < raw.Length)
        {
            byte b = raw[i];
            if (b == (byte)'\'' && i + 1 < raw.Length && raw[i + 1] == (byte)'\'')
            {
                sb.Append('\'');
                i += 2;
            }
            else if (b == (byte)'\\' && i + 1 < raw.Length)
            {
                byte n = raw[i + 1];
                if (n == (byte)'\\') { sb.Append('\\'); i += 2; }
                else if (n == (byte)'S' && i + 3 < raw.Length && raw[i + 2] == (byte)'\\')
                {
                    sb.Append((char)(raw[i + 3] + 128)); // ISO 8859-1 upper half
                    i += 4;
                }
                else if (n == (byte)'P' && i + 3 < raw.Length && raw[i + 3] == (byte)'\\')
                {
                    i += 4; // code-page switch: \S\ is decoded as ISO 8859-1 regardless
                }
                else if (n == (byte)'X' && i + 2 < raw.Length && raw[i + 2] == (byte)'\\')
                {
                    if (i + 4 < raw.Length && IsHex(raw[i + 3]) && IsHex(raw[i + 4]))
                    {
                        sb.Append((char)(Hex(raw[i + 3]) * 16 + Hex(raw[i + 4])));
                        i += 5;
                    }
                    else { sb.Append('\\'); i++; }
                }
                else if (n == (byte)'X' && i + 3 < raw.Length && (raw[i + 2] == (byte)'2' || raw[i + 2] == (byte)'4') && raw[i + 3] == (byte)'\\')
                {
                    int width = raw[i + 2] == (byte)'2' ? 4 : 8;
                    i += 4;
                    while (i < raw.Length && raw[i] != (byte)'\\')
                    {
                        if (i + width > raw.Length) throw new StepFormatException("Truncated \\X2\\/\\X4\\ escape", 0);
                        int cp = 0;
                        for (int k = 0; k < width; k++)
                        {
                            if (!IsHex(raw[i + k])) throw new StepFormatException("Invalid hex digit in \\X2\\/\\X4\\ escape", 0);
                            cp = cp * 16 + Hex(raw[i + k]);
                        }
                        if (width == 4) sb.Append((char)cp);
                        else sb.Append(char.ConvertFromUtf32(cp));
                        i += width;
                    }
                    // Expect \X0\ terminator.
                    if (i + 3 < raw.Length && raw[i + 1] == (byte)'X' && raw[i + 2] == (byte)'0' && raw[i + 3] == (byte)'\\') i += 4;
                    else throw new StepFormatException("Missing \\X0\\ terminator", 0);
                }
                else { sb.Append('\\'); i++; }
            }
            else if (b >= 0x80)
            {
                if (utf8)
                {
                    int len = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : 2;
                    len = Math.Min(len, raw.Length - i);
                    sb.Append(Encoding.UTF8.GetString(raw.Slice(i, len)));
                    i += len;
                }
                else
                {
                    sb.Append((char)b); // ISO 8859-1
                    i++;
                }
            }
            else
            {
                sb.Append((char)b);
                i++;
            }
        }
        return sb.ToString();
    }

    private static StepHeader ParseHeader(byte[] data, ref int pos)
    {
        var desc = new List<string>();
        string level = "", name = "", time = "", pre = "", orig = "", auth = "";
        var author = new List<string>();
        var org = new List<string>();
        var schemas = new List<string>();
        while (true)
        {
            SkipWs(data, ref pos);
            if (Match(data, pos, "ENDSEC"u8))
            {
                pos += 6;
                Expect(data, ref pos, (byte)';');
                break;
            }
            string kw = ReadKeyword(data, ref pos);
            int line = LineOf(data, pos);
            StepValue args;
            try { args = ParseValue(data, ref pos); }
            catch (StepFormatException ex) { throw new StepFormatException(ex.Message.Split(" (line")[0], line); }
            Expect(data, ref pos, (byte)';');
            var a = args.AsList();
            string Str(int i) => i < a.Count && a[i].Kind == StepValueKind.String ? a[i].AsString()! : "";
            List<string> Strs(int i) => i < a.Count ? a[i].AsList().Where(v => v.Kind == StepValueKind.String).Select(v => v.AsString()!).ToList() : [];
            switch (kw)
            {
                case "FILE_DESCRIPTION": desc = Strs(0); level = Str(1); break;
                case "FILE_NAME":
                    name = Str(0); time = Str(1); author = Strs(2); org = Strs(3); pre = Str(4); orig = Str(5); auth = Str(6);
                    break;
                case "FILE_SCHEMA": schemas = Strs(0); break;
            }
        }
        return new StepHeader(desc, level, name, time, author, org, pre, orig, auth, schemas);
    }

    private static void SkipSection(byte[] data, ref int pos)
    {
        while (pos < data.Length)
        {
            SkipWs(data, ref pos);
            if (Match(data, pos, "ENDSEC"u8))
            {
                pos += 6;
                Expect(data, ref pos, (byte)';');
                return;
            }
            int end = FindTerminator(data, pos);
            if (end < 0) throw Error(data, pos, "Unterminated section");
            pos = end + 1;
        }
    }

    /// <summary>Position of the next ';' outside strings and comments, or −1.</summary>
    private static int FindTerminator(byte[] data, int pos)
    {
        var searchValues = Terminators;
        while (pos < data.Length)
        {
            int k = data.AsSpan(pos).IndexOfAny(searchValues);
            if (k < 0) return -1;
            pos += k;
            byte b = data[pos];
            if (b == (byte)';') return pos;
            if (b == (byte)'\'')
            {
                pos++;
                while (true)
                {
                    int q = data.AsSpan(pos).IndexOf((byte)'\'');
                    if (q < 0) return -1;
                    pos += q + 1;
                    if (pos < data.Length && data[pos] == (byte)'\'') { pos++; continue; }
                    break;
                }
            }
            else if (b == (byte)'/' && pos + 1 < data.Length && data[pos + 1] == (byte)'*')
            {
                int q = data.AsSpan(pos + 2).IndexOf("*/"u8);
                if (q < 0) return -1;
                pos += q + 4;
            }
            else pos++;
        }
        return -1;
    }

    private static readonly SearchValues<byte> Terminators = SearchValues.Create(";'/"u8);

    private static string ReadKeyword(byte[] data, ref int pos)
    {
        int start = pos;
        while (pos < data.Length && (IsNameChar(data[pos]) || data[pos] == (byte)'-')) pos++;
        if (pos == start) throw Error(data, pos, "Expected a keyword");
        return Encoding.ASCII.GetString(data, start, pos - start).ToUpperInvariant();
    }

    private static void Expect(byte[] data, ref int pos, byte c)
    {
        SkipWs(data, ref pos);
        if (pos >= data.Length || data[pos] != c) throw Error(data, pos, $"Expected '{(char)c}'");
        pos++;
    }

    private static bool Match(byte[] data, int pos, ReadOnlySpan<byte> token) =>
        pos + token.Length <= data.Length && data.AsSpan(pos, token.Length).SequenceEqual(token);

    private static void SkipWs(byte[] data, ref int pos) => SkipWs((ReadOnlySpan<byte>)data, ref pos);

    private static void SkipWs(ReadOnlySpan<byte> s, ref int pos)
    {
        while (pos < s.Length)
        {
            byte b = s[pos];
            if (IsWs(b)) pos++;
            else if (b == (byte)'/' && pos + 1 < s.Length && s[pos + 1] == (byte)'*')
            {
                int q = s[(pos + 2)..].IndexOf("*/"u8);
                pos = q < 0 ? s.Length : pos + q + 4;
            }
            else break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWs(byte b) => b is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNameStart(byte b) => (uint)((b | 0x20) - 'a') <= 'z' - 'a' || b == (byte)'_' || b == (byte)'!';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNameChar(byte b) => IsNameStart(b) || (uint)(b - '0') <= 9;

    private static int ToUpper(byte b) => (uint)(b - 'a') <= 'z' - 'a' ? b - 32 : b;
    private static bool IsHex(byte b) => (uint)(b - '0') <= 9 || (uint)((b | 0x20) - 'a') <= 5;
    private static int Hex(byte b) => (uint)(b - '0') <= 9 ? b - '0' : (b | 0x20) - 'a' + 10;

    private static int LineOf(byte[] data, int pos)
    {
        int line = 1;
        int end = Math.Min(pos, data.Length);
        line += data.AsSpan(0, end).Count((byte)'\n');
        return line;
    }

    private static StepFormatException Error(byte[] data, int pos, string message) => new(message, LineOf(data, pos));

    /// <summary>Line number of an entity's definition (for diagnostics).</summary>
    public int LineOfEntity(int id)
    {
        int idx = IndexOf(id);
        return idx < 0 ? 0 : LineOf(_data, Math.Abs(_argStart[idx]));
    }
}
