using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OilGas.SCADA.Mqtt;

/// <summary>Sparkplug B metric/property data types (Eclipse Tahu <c>sparkplug_b.proto</c> DataType enum).</summary>
public enum SparkplugDataType : uint
{
    Unknown = 0, Int8 = 1, Int16 = 2, Int32 = 3, Int64 = 4, UInt8 = 5, UInt16 = 6, UInt32 = 7, UInt64 = 8,
    Float = 9, Double = 10, Boolean = 11, String = 12, DateTime = 13, Text = 14, UUID = 15, DataSet = 16, Bytes = 17,
    File = 18, Template = 19, PropertySet = 20, PropertySetList = 21,
}

/// <summary>Sparkplug B MetaData (field numbers 1..8).</summary>
public sealed record SparkplugBMetaData
{
    public bool? IsMultiPart { get; init; }
    public string? ContentType { get; init; }
    public ulong? Size { get; init; }
    public ulong? Seq { get; init; }
    public string? FileName { get; init; }
    public string? FileType { get; init; }
    public string? Md5 { get; init; }
    public string? Description { get; init; }
}

/// <summary>A typed property value inside a <see cref="SparkplugBPropertySet"/>.</summary>
public sealed record SparkplugBPropertyValue(SparkplugDataType Type, object? Value)
{
    public bool IsNull => Value is null;
}

/// <summary>Ordered key/value property set (e.g. engineering units, ranges, quality).</summary>
public sealed class SparkplugBPropertySet
{
    public List<string> Keys { get; } = [];
    public List<SparkplugBPropertyValue> Values { get; } = [];

    public SparkplugBPropertySet Add(string key, SparkplugDataType type, object? value)
    {
        Keys.Add(key);
        Values.Add(new SparkplugBPropertyValue(type, value));
        return this;
    }

    public bool TryGet(string key, out SparkplugBPropertyValue value)
    {
        int i = Keys.IndexOf(key);
        value = i >= 0 && i < Values.Count ? Values[i] : null!;
        return i >= 0 && i < Values.Count;
    }
}

/// <summary>
/// A Sparkplug B metric. <see cref="Value"/> holds the CLR value for <see cref="DataType"/>: sbyte/short/int/long,
/// byte/ushort/uint/ulong, float, double, bool, string (String/Text/UUID), DateTime (UTC; epoch ms on the wire) or
/// byte[] (Bytes/File). DataSet/Template values are not decoded (kept as null with <see cref="IsNull"/> false).
/// </summary>
public sealed record SparkplugBMetric
{
    public string? Name { get; init; }
    public ulong? Alias { get; init; }
    public DateTime? Timestamp { get; init; }
    public SparkplugDataType DataType { get; init; }
    public bool IsHistorical { get; init; }
    public bool IsTransient { get; init; }
    public bool IsNull { get; init; }
    public SparkplugBMetaData? MetaData { get; init; }
    public SparkplugBPropertySet? Properties { get; init; }
    public object? Value { get; init; }

    public static SparkplugBMetric Create(string name, double value, DateTime? timestamp = null) =>
        new() { Name = name, DataType = SparkplugDataType.Double, Value = value, Timestamp = timestamp ?? DateTime.UtcNow };

    public static SparkplugBMetric Create(string name, SparkplugDataType type, object? value, DateTime? timestamp = null) =>
        new() { Name = name, DataType = type, Value = value, IsNull = value is null, Timestamp = timestamp ?? DateTime.UtcNow };

    /// <summary>Numeric view (bool → 0/1, DateTime → epoch ms, strings parsed invariantly, NaN otherwise).</summary>
    public double AsDouble() => IsNull ? double.NaN : Value switch
    {
        double d => d, float f => f, int i => i, uint u => u, long l => l, ulong ul => ul, short s => s, ushort us => us,
        sbyte sb => sb, byte b => b, bool bo => bo ? 1 : 0,
        DateTime dt => SparkplugPayload.ToEpochMs(dt),
        string str when double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) => p,
        _ => double.NaN,
    };
}

/// <summary>
/// Sparkplug B payload (Eclipse Tahu <c>sparkplug_b.proto</c>: timestamp=1, metrics=2, seq=3, uuid=4, body=5) with a
/// hand-written protobuf wire-format codec (varint, fixed32/64, length-delimited; unknown fields skipped). AOT-safe.
/// </summary>
public sealed class SparkplugBPayload
{
    public DateTime? Timestamp { get; set; }
    public List<SparkplugBMetric> Metrics { get; } = [];
    public ulong? Seq { get; set; }
    public string? Uuid { get; set; }
    public byte[]? Body { get; set; }

    public SparkplugBPayload() { }

    public SparkplugBPayload(DateTime? timestamp, ulong? seq, IEnumerable<SparkplugBMetric> metrics)
    {
        Timestamp = timestamp;
        Seq = seq;
        Metrics.AddRange(metrics);
    }

    // ------------------------------------------------------------------ encode

    public byte[] Encode()
    {
        var w = new ProtoWriter(64 + Metrics.Count * 32);
        if (Timestamp is { } ts) { w.Tag(1, 0); w.Varint((ulong)SparkplugPayload.ToEpochMs(ts)); }
        foreach (var m in Metrics) w.Message(2, m, EncodeMetric);
        if (Seq is { } seq) { w.Tag(3, 0); w.Varint(seq); }
        if (Uuid is not null) w.String(4, Uuid);
        if (Body is not null) w.Bytes(5, Body);
        return w.ToArray();
    }

    private static void EncodeMetric(ProtoWriter w, SparkplugBMetric m)
    {
        if (m.Name is not null) w.String(1, m.Name);
        if (m.Alias is { } a) { w.Tag(2, 0); w.Varint(a); }
        if (m.Timestamp is { } ts) { w.Tag(3, 0); w.Varint((ulong)SparkplugPayload.ToEpochMs(ts)); }
        if (m.DataType != SparkplugDataType.Unknown) { w.Tag(4, 0); w.Varint((uint)m.DataType); }
        if (m.IsHistorical) { w.Tag(5, 0); w.Varint(1); }
        if (m.IsTransient) { w.Tag(6, 0); w.Varint(1); }
        bool isNull = m.IsNull || m.Value is null;
        if (isNull) { w.Tag(7, 0); w.Varint(1); }
        if (m.MetaData is { } md) w.Message(8, md, EncodeMetaData);
        if (m.Properties is { } ps) w.Message(9, ps, EncodePropertySet);
        if (!isNull) EncodeValue(w, m.DataType, m.Value!, 10);
    }

    /// <summary>Encode a typed value at the oneof base field (10 for Metric, 3 for PropertyValue).</summary>
    private static void EncodeValue(ProtoWriter w, SparkplugDataType type, object value, int baseField)
    {
        int intF = baseField, longF = baseField + 1, floatF = baseField + 2, doubleF = baseField + 3, boolF = baseField + 4, strF = baseField + 5;
        switch (type)
        {
            case SparkplugDataType.Int8: case SparkplugDataType.Int16: case SparkplugDataType.Int32:
                w.Tag(intF, 0); w.Varint(unchecked((uint)Convert.ToInt32(value, CultureInfo.InvariantCulture))); break;
            case SparkplugDataType.UInt8: case SparkplugDataType.UInt16: case SparkplugDataType.UInt32:
                w.Tag(intF, 0); w.Varint(Convert.ToUInt32(value, CultureInfo.InvariantCulture)); break;
            case SparkplugDataType.Int64:
                w.Tag(longF, 0); w.Varint(unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture))); break;
            case SparkplugDataType.UInt64:
                w.Tag(longF, 0); w.Varint(Convert.ToUInt64(value, CultureInfo.InvariantCulture)); break;
            case SparkplugDataType.DateTime:
                w.Tag(longF, 0); w.Varint((ulong)(value is DateTime dt ? SparkplugPayload.ToEpochMs(dt) : Convert.ToInt64(value, CultureInfo.InvariantCulture))); break;
            case SparkplugDataType.Float:
                w.Tag(floatF, 5); w.Fixed32(BitConverter.SingleToUInt32Bits(Convert.ToSingle(value, CultureInfo.InvariantCulture))); break;
            case SparkplugDataType.Double:
                w.Tag(doubleF, 1); w.Fixed64(BitConverter.DoubleToUInt64Bits(Convert.ToDouble(value, CultureInfo.InvariantCulture))); break;
            case SparkplugDataType.Boolean:
                w.Tag(boolF, 0); w.Varint(Convert.ToBoolean(value, CultureInfo.InvariantCulture) ? 1u : 0u); break;
            case SparkplugDataType.String: case SparkplugDataType.Text: case SparkplugDataType.UUID:
                w.String(strF, value is Guid g ? g.ToString("D") : Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""); break;
            case SparkplugDataType.Bytes: case SparkplugDataType.File:
                if (baseField != 10) throw new NotSupportedException("Bytes are not valid property values.");
                w.Bytes(16, (byte[])value); break;
            case SparkplugDataType.PropertySet when baseField == 3:
                w.Message(9, (SparkplugBPropertySet)value, EncodePropertySet); break;
            default:
                throw new NotSupportedException($"Sparkplug data type {type} values are not supported by this codec.");
        }
    }

    private static void EncodeMetaData(ProtoWriter w, SparkplugBMetaData m)
    {
        if (m.IsMultiPart is { } mp) { w.Tag(1, 0); w.Varint(mp ? 1u : 0u); }
        if (m.ContentType is not null) w.String(2, m.ContentType);
        if (m.Size is { } s) { w.Tag(3, 0); w.Varint(s); }
        if (m.Seq is { } q) { w.Tag(4, 0); w.Varint(q); }
        if (m.FileName is not null) w.String(5, m.FileName);
        if (m.FileType is not null) w.String(6, m.FileType);
        if (m.Md5 is not null) w.String(7, m.Md5);
        if (m.Description is not null) w.String(8, m.Description);
    }

    private static void EncodePropertySet(ProtoWriter w, SparkplugBPropertySet ps)
    {
        foreach (var k in ps.Keys) w.String(1, k);
        foreach (var v in ps.Values)
            w.Message(2, v, static (pw, pv) =>
            {
                pw.Tag(1, 0); pw.Varint((uint)pv.Type);
                if (pv.Value is null) { pw.Tag(2, 0); pw.Varint(1); }
                else EncodeValue(pw, pv.Type, pv.Value, 3);
            });
    }

    // ------------------------------------------------------------------ decode

    public static SparkplugBPayload Decode(ReadOnlySpan<byte> data)
    {
        var p = new SparkplugBPayload();
        var r = new ProtoReader(data);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 0: p.Timestamp = SparkplugPayload.FromEpochMs((long)r.Varint()); break;
                case 2 when wire == 2: p.Metrics.Add(DecodeMetric(r.LengthDelimited())); break;
                case 3 when wire == 0: p.Seq = r.Varint(); break;
                case 4 when wire == 2: p.Uuid = Encoding.UTF8.GetString(r.LengthDelimited()); break;
                case 5 when wire == 2: p.Body = r.LengthDelimited().ToArray(); break;
                default: r.Skip(wire); break;
            }
        }
        return p;
    }

    private static SparkplugBMetric DecodeMetric(ReadOnlySpan<byte> data)
    {
        string? name = null; ulong? alias = null; DateTime? ts = null; var type = SparkplugDataType.Unknown;
        bool hist = false, trans = false, isNull = false; SparkplugBMetaData? md = null; SparkplugBPropertySet? props = null;
        ulong? intRaw = null, longRaw = null; uint? floatRaw = null; ulong? doubleRaw = null; bool? boolV = null; string? strV = null; byte[]? bytesV = null;
        var r = new ProtoReader(data);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 2: name = Encoding.UTF8.GetString(r.LengthDelimited()); break;
                case 2 when wire == 0: alias = r.Varint(); break;
                case 3 when wire == 0: ts = SparkplugPayload.FromEpochMs((long)r.Varint()); break;
                case 4 when wire == 0: type = (SparkplugDataType)(uint)r.Varint(); break;
                case 5 when wire == 0: hist = r.Varint() != 0; break;
                case 6 when wire == 0: trans = r.Varint() != 0; break;
                case 7 when wire == 0: isNull = r.Varint() != 0; break;
                case 8 when wire == 2: md = DecodeMetaData(r.LengthDelimited()); break;
                case 9 when wire == 2: props = DecodePropertySet(r.LengthDelimited()); break;
                case 10 when wire == 0: intRaw = r.Varint(); break;
                case 11 when wire == 0: longRaw = r.Varint(); break;
                case 12 when wire == 5: floatRaw = r.Fixed32(); break;
                case 13 when wire == 1: doubleRaw = r.Fixed64(); break;
                case 14 when wire == 0: boolV = r.Varint() != 0; break;
                case 15 when wire == 2: strV = Encoding.UTF8.GetString(r.LengthDelimited()); break;
                case 16 when wire == 2: bytesV = r.LengthDelimited().ToArray(); break;
                default: r.Skip(wire); break; // dataset/template/extension values and unknown fields
            }
        }
        object? value = isNull ? null : ToClr(type, intRaw, longRaw, floatRaw, doubleRaw, boolV, strV, bytesV);
        return new SparkplugBMetric
        {
            Name = name, Alias = alias, Timestamp = ts, DataType = type, IsHistorical = hist, IsTransient = trans, IsNull = isNull,
            MetaData = md, Properties = props, Value = value,
        };
    }

    private static object? ToClr(SparkplugDataType type, ulong? i, ulong? l, uint? f, ulong? d, bool? b, string? s, byte[]? bytes) => type switch
    {
        SparkplugDataType.Int8 => i is { } v1 ? (sbyte)(uint)v1 : null,
        SparkplugDataType.Int16 => i is { } v2 ? (short)(uint)v2 : null,
        SparkplugDataType.Int32 => i is { } v3 ? (int)(uint)v3 : null,
        SparkplugDataType.UInt8 => i is { } v4 ? (byte)v4 : null,
        SparkplugDataType.UInt16 => i is { } v5 ? (ushort)v5 : null,
        SparkplugDataType.UInt32 => i is { } v6 ? (uint)v6 : null,
        SparkplugDataType.Int64 => l is { } v7 ? (long)v7 : null,
        SparkplugDataType.UInt64 => l,
        SparkplugDataType.DateTime => l is { } v8 ? SparkplugPayload.FromEpochMs((long)v8) : null,
        SparkplugDataType.Float => f is { } v9 ? BitConverter.UInt32BitsToSingle(v9) : null,
        SparkplugDataType.Double => d is { } v10 ? BitConverter.UInt64BitsToDouble(v10) : null,
        SparkplugDataType.Boolean => b,
        SparkplugDataType.String or SparkplugDataType.Text or SparkplugDataType.UUID => s,
        SparkplugDataType.Bytes or SparkplugDataType.File => bytes,
        // unknown declared type: return whichever value field was present
        _ => AnyValue(i, l, f, d, b, s, bytes),
    };

    private static object? AnyValue(ulong? i, ulong? l, uint? f, ulong? d, bool? b, string? s, byte[]? bytes)
    {
        if (d is { } dv) return BitConverter.UInt64BitsToDouble(dv);
        if (f is { } fv) return BitConverter.UInt32BitsToSingle(fv);
        if (l is { } lv) return (long)lv;
        if (i is { } iv) return (int)(uint)iv;
        if (b is { } bv) return bv;
        return (object?)s ?? bytes;
    }

    private static SparkplugBMetaData DecodeMetaData(ReadOnlySpan<byte> data)
    {
        var m = new SparkplugBMetaData();
        var r = new ProtoReader(data);
        while (r.Next(out int field, out int wire))
        {
            m = (field, wire) switch
            {
                (1, 0) => m with { IsMultiPart = r.Varint() != 0 },
                (2, 2) => m with { ContentType = Encoding.UTF8.GetString(r.LengthDelimited()) },
                (3, 0) => m with { Size = r.Varint() },
                (4, 0) => m with { Seq = r.Varint() },
                (5, 2) => m with { FileName = Encoding.UTF8.GetString(r.LengthDelimited()) },
                (6, 2) => m with { FileType = Encoding.UTF8.GetString(r.LengthDelimited()) },
                (7, 2) => m with { Md5 = Encoding.UTF8.GetString(r.LengthDelimited()) },
                (8, 2) => m with { Description = Encoding.UTF8.GetString(r.LengthDelimited()) },
                _ => SkipAnd(ref r, wire, m),
            };
        }
        return m;
    }

    private static SparkplugBMetaData SkipAnd(ref ProtoReader r, int wire, SparkplugBMetaData m) { r.Skip(wire); return m; }

    private static SparkplugBPropertySet DecodePropertySet(ReadOnlySpan<byte> data)
    {
        var ps = new SparkplugBPropertySet();
        var r = new ProtoReader(data);
        while (r.Next(out int field, out int wire))
        {
            if (field == 1 && wire == 2) ps.Keys.Add(Encoding.UTF8.GetString(r.LengthDelimited()));
            else if (field == 2 && wire == 2) ps.Values.Add(DecodePropertyValue(r.LengthDelimited()));
            else r.Skip(wire);
        }
        return ps;
    }

    private static SparkplugBPropertyValue DecodePropertyValue(ReadOnlySpan<byte> data)
    {
        var type = SparkplugDataType.Unknown; bool isNull = false;
        ulong? i = null, l = null, d = null; uint? f = null; bool? b = null; string? s = null; SparkplugBPropertySet? nested = null;
        var r = new ProtoReader(data);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 0: type = (SparkplugDataType)(uint)r.Varint(); break;
                case 2 when wire == 0: isNull = r.Varint() != 0; break;
                case 3 when wire == 0: i = r.Varint(); break;
                case 4 when wire == 0: l = r.Varint(); break;
                case 5 when wire == 5: f = r.Fixed32(); break;
                case 6 when wire == 1: d = r.Fixed64(); break;
                case 7 when wire == 0: b = r.Varint() != 0; break;
                case 8 when wire == 2: s = Encoding.UTF8.GetString(r.LengthDelimited()); break;
                case 9 when wire == 2: nested = DecodePropertySet(r.LengthDelimited()); break;
                default: r.Skip(wire); break;
            }
        }
        object? v = isNull ? null : type == SparkplugDataType.PropertySet ? nested : ToClr(type, i, l, f, d, b, s, null);
        return new SparkplugBPropertyValue(type, v);
    }

    // ------------------------------------------------------------------ wire format

    private sealed class ProtoWriter(int capacity)
    {
        private byte[] _buf = new byte[Math.Max(16, capacity)];
        private int _pos;

        private void Ensure(int n) { if (_pos + n > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _pos + n)); }
        public byte[] ToArray() => _buf.AsSpan(0, _pos).ToArray();

        public void Tag(int field, int wire) => Varint((ulong)((field << 3) | wire));

        public void Varint(ulong v)
        {
            Ensure(10);
            while (v >= 0x80) { _buf[_pos++] = (byte)(v | 0x80); v >>= 7; }
            _buf[_pos++] = (byte)v;
        }

        public void Fixed32(uint v) { Ensure(4); BinaryPrimitives.WriteUInt32LittleEndian(_buf.AsSpan(_pos), v); _pos += 4; }
        public void Fixed64(ulong v) { Ensure(8); BinaryPrimitives.WriteUInt64LittleEndian(_buf.AsSpan(_pos), v); _pos += 8; }

        public void Bytes(int field, ReadOnlySpan<byte> data)
        {
            Tag(field, 2);
            Varint((ulong)data.Length);
            Ensure(data.Length);
            data.CopyTo(_buf.AsSpan(_pos));
            _pos += data.Length;
        }

        public void String(int field, string s)
        {
            Tag(field, 2);
            int n = Encoding.UTF8.GetByteCount(s);
            Varint((ulong)n);
            Ensure(n);
            _pos += Encoding.UTF8.GetBytes(s, _buf.AsSpan(_pos));
        }

        public void Message<T>(int field, T value, Action<ProtoWriter, T> encode)
        {
            var inner = new ProtoWriter(64);
            encode(inner, value);
            Bytes(field, inner._buf.AsSpan(0, inner._pos));
        }
    }

    private ref struct ProtoReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos;

        public bool Next(out int field, out int wire)
        {
            if (_pos >= _data.Length) { field = wire = 0; return false; }
            ulong key = Varint();
            field = (int)(key >> 3);
            wire = (int)(key & 7);
            if (field == 0) throw new FormatException("Invalid protobuf field number 0.");
            return true;
        }

        public ulong Varint()
        {
            ulong v = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                if (_pos >= _data.Length) throw new FormatException("Truncated protobuf varint.");
                byte b = _data[_pos++];
                v |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) return v;
            }
            throw new FormatException("Protobuf varint too long.");
        }

        public uint Fixed32()
        {
            if (_pos + 4 > _data.Length) throw new FormatException("Truncated protobuf fixed32.");
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(_data[_pos..]);
            _pos += 4;
            return v;
        }

        public ulong Fixed64()
        {
            if (_pos + 8 > _data.Length) throw new FormatException("Truncated protobuf fixed64.");
            ulong v = BinaryPrimitives.ReadUInt64LittleEndian(_data[_pos..]);
            _pos += 8;
            return v;
        }

        public ReadOnlySpan<byte> LengthDelimited()
        {
            ulong n = Varint();
            if (n > (ulong)(_data.Length - _pos)) throw new FormatException("Truncated protobuf length-delimited field.");
            var s = _data.Slice(_pos, (int)n);
            _pos += (int)n;
            return s;
        }

        public void Skip(int wire)
        {
            switch (wire)
            {
                case 0: Varint(); break;
                case 1: Fixed64(); break;
                case 2: LengthDelimited(); break;
                case 5: Fixed32(); break;
                default: throw new FormatException($"Unsupported protobuf wire type {wire}.");
            }
        }
    }
}
