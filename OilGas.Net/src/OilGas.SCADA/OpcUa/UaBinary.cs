using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OilGas.SCADA.OpcUa;

/// <summary>
/// OPC UA Binary encoder (IEC 62541-6 §5.2): little-endian primitives, length-prefixed strings/arrays,
/// compact NodeId forms, Variant/DataValue/ExtensionObject. Growable buffer; AOT-safe (no reflection).
/// </summary>
public sealed class UaBinaryWriter
{
    private static readonly long Epoch1601Ticks = new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
    private byte[] _buf;
    private int _pos;

    public UaBinaryWriter(int capacity = 256) => _buf = new byte[Math.Max(16, capacity)];

    /// <summary>Bytes written so far.</summary>
    public int Length => _pos;
    public ReadOnlySpan<byte> WrittenSpan => _buf.AsSpan(0, _pos);
    public ReadOnlyMemory<byte> WrittenMemory => _buf.AsMemory(0, _pos);
    public byte[] ToArray() => _buf.AsSpan(0, _pos).ToArray();
    public void Clear() => _pos = 0;

    private Span<byte> Grow(int n)
    {
        if (_pos + n > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _pos + n));
        var s = _buf.AsSpan(_pos, n);
        _pos += n;
        return s;
    }

    public void WriteBytes(ReadOnlySpan<byte> data) => data.CopyTo(Grow(data.Length));
    public void WriteBoolean(bool v) => Grow(1)[0] = v ? (byte)1 : (byte)0;
    public void WriteSByte(sbyte v) => Grow(1)[0] = (byte)v;
    public void WriteByte(byte v) => Grow(1)[0] = v;
    public void WriteInt16(short v) => BinaryPrimitives.WriteInt16LittleEndian(Grow(2), v);
    public void WriteUInt16(ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(Grow(2), v);
    public void WriteInt32(int v) => BinaryPrimitives.WriteInt32LittleEndian(Grow(4), v);
    public void WriteUInt32(uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Grow(4), v);
    public void WriteInt64(long v) => BinaryPrimitives.WriteInt64LittleEndian(Grow(8), v);
    public void WriteUInt64(ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(Grow(8), v);
    public void WriteFloat(float v) => BinaryPrimitives.WriteSingleLittleEndian(Grow(4), v);
    public void WriteDouble(double v) => BinaryPrimitives.WriteDoubleLittleEndian(Grow(8), v);
    public void WriteStatusCode(StatusCode v) => WriteUInt32(v.Code);

    /// <summary>Patch a UInt32 at an absolute offset (used for message sizes).</summary>
    public void PatchUInt32(int offset, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(_buf.AsSpan(offset, 4), v);

    public void WriteString(string? s)
    {
        if (s is null) { WriteInt32(-1); return; }
        int n = Encoding.UTF8.GetByteCount(s);
        WriteInt32(n);
        Encoding.UTF8.GetBytes(s, Grow(n));
    }

    public void WriteByteString(ReadOnlySpan<byte> data, bool isNull = false)
    {
        if (isNull) { WriteInt32(-1); return; }
        WriteInt32(data.Length);
        WriteBytes(data);
    }

    public void WriteByteString(byte[]? data)
    {
        if (data is null) WriteInt32(-1);
        else WriteByteString(data.AsSpan());
    }

    /// <summary>UA DateTime: 100-ns ticks since 1601-01-01 UTC; MinValue → 0, MaxValue → Int64.MaxValue.</summary>
    public void WriteDateTime(DateTime v)
    {
        if (v == DateTime.MinValue) { WriteInt64(0); return; }
        if (v == DateTime.MaxValue) { WriteInt64(long.MaxValue); return; }
        var utc = v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v;
        long t = utc.Ticks - Epoch1601Ticks;
        WriteInt64(t < 0 ? 0 : t);
    }

    public void WriteGuid(Guid g) => g.TryWriteBytes(Grow(16)); // Data1..3 little-endian + Data4 bytes == UA layout

    /// <summary>Encode a NodeId in the most compact form (two-byte, four-byte, numeric, string, guid, opaque).</summary>
    public void WriteNodeId(NodeId id) => WriteNodeIdCore(id, 0);

    private void WriteNodeIdCore(NodeId id, byte flags)
    {
        ushort ns = id.NamespaceIndex;
        switch (id.IdType)
        {
            case NodeIdType.Numeric:
                uint n = string.IsNullOrEmpty(id.Identifier) ? 0 : uint.Parse(id.Identifier, NumberStyles.None, CultureInfo.InvariantCulture);
                if (ns == 0 && n <= 0xFF) { WriteByte((byte)(0x00 | flags)); WriteByte((byte)n); }
                else if (ns <= 0xFF && n <= 0xFFFF) { WriteByte((byte)(0x01 | flags)); WriteByte((byte)ns); WriteUInt16((ushort)n); }
                else { WriteByte((byte)(0x02 | flags)); WriteUInt16(ns); WriteUInt32(n); }
                break;
            case NodeIdType.String:
                WriteByte((byte)(0x03 | flags)); WriteUInt16(ns); WriteString(id.Identifier);
                break;
            case NodeIdType.Guid:
                WriteByte((byte)(0x04 | flags)); WriteUInt16(ns); WriteGuid(Guid.Parse(id.Identifier));
                break;
            default:
                WriteByte((byte)(0x05 | flags)); WriteUInt16(ns); WriteByteString(Convert.FromBase64String(id.Identifier ?? ""));
                break;
        }
    }

    public void WriteExpandedNodeId(ExpandedNodeId id)
    {
        byte flags = 0;
        if (id.NamespaceUri is not null) flags |= 0x80;
        if (id.ServerIndex != 0) flags |= 0x40;
        WriteNodeIdCore(id.NodeId, flags);
        if (id.NamespaceUri is not null) WriteString(id.NamespaceUri);
        if (id.ServerIndex != 0) WriteUInt32(id.ServerIndex);
    }

    public void WriteQualifiedName(QualifiedName q) { WriteUInt16(q.NamespaceIndex); WriteString(q.Name); }

    public void WriteLocalizedText(LocalizedText t)
    {
        byte mask = 0;
        if (t.Locale is not null) mask |= 1;
        if (t.Text is not null) mask |= 2;
        WriteByte(mask);
        if (t.Locale is not null) WriteString(t.Locale);
        if (t.Text is not null) WriteString(t.Text);
    }

    public void WriteExtensionObject(ExtensionObject? e)
    {
        if (e is null || e.Encoding == ExtensionObjectEncoding.None)
        {
            WriteNodeId(e?.TypeId ?? NodeId.Null);
            WriteByte(0);
            return;
        }
        WriteNodeId(e.TypeId);
        WriteByte((byte)e.Encoding);
        WriteByteString(e.Body ?? []);
    }

    /// <summary>Write an ExtensionObject whose binary body is produced by <paramref name="body"/> (length patched afterwards).</summary>
    public void WriteExtensionObject(uint encodingId, Action<UaBinaryWriter> body)
    {
        WriteNodeId(NodeId.Numeric(0, encodingId));
        WriteByte(1);
        int lenPos = _pos;
        WriteInt32(0);
        body(this);
        PatchUInt32(lenPos, (uint)(_pos - lenPos - 4));
    }

    /// <summary>Empty DiagnosticInfo (mask 0).</summary>
    public void WriteDiagnosticInfoNull() => WriteByte(0);

    public void WriteDataValue(DataValue? dv)
    {
        if (dv is null) { WriteByte(0); return; }
        byte mask = 0;
        if (dv.Value is not null) mask |= 0x01;
        if (dv.Status.Code != 0) mask |= 0x02;
        if (dv.SourceTimestamp != default) mask |= 0x04;
        if (dv.ServerTimestamp != default) mask |= 0x08;
        WriteByte(mask);
        if ((mask & 0x01) != 0) WriteVariant(Variant.From(dv.Value));
        if ((mask & 0x02) != 0) WriteStatusCode(dv.Status);
        if ((mask & 0x04) != 0) WriteDateTime(dv.SourceTimestamp);
        if ((mask & 0x08) != 0) WriteDateTime(dv.ServerTimestamp);
    }

    /// <summary>Write a CLR value as a Variant (type inferred).</summary>
    public void WriteVariantValue(object? value) => WriteVariant(Variant.From(value));

    public void WriteVariant(Variant v)
    {
        if (v.IsNull || v.Value is null) { WriteByte(0); return; }
        byte mask = (byte)v.Type;
        if (!v.IsArray) { WriteByte(mask); WriteScalar(v.Type, v.Value); return; }
        var arr = (Array)v.Value;
        mask |= 0x80;
        if (v.ArrayDimensions is { Length: > 1 }) mask |= 0x40;
        WriteByte(mask);
        WriteInt32(arr.Length);
        for (int i = 0; i < arr.Length; i++) WriteArrayElement(v.Type, arr, i);
        if ((mask & 0x40) != 0)
        {
            WriteInt32(v.ArrayDimensions!.Length);
            foreach (var d in v.ArrayDimensions) WriteInt32(d);
        }
    }

    private void WriteArrayElement(UaBuiltInType type, Array arr, int i)
    {
        switch (arr)
        {
            case bool[] a: WriteBoolean(a[i]); return;
            case sbyte[] a: WriteSByte(a[i]); return;
            case byte[] a: WriteByte(a[i]); return;
            case short[] a: WriteInt16(a[i]); return;
            case ushort[] a: WriteUInt16(a[i]); return;
            case int[] a: WriteInt32(a[i]); return;
            case uint[] a: WriteUInt32(a[i]); return;
            case long[] a: WriteInt64(a[i]); return;
            case ulong[] a: WriteUInt64(a[i]); return;
            case float[] a: WriteFloat(a[i]); return;
            case double[] a: WriteDouble(a[i]); return;
            case DateTime[] a: WriteDateTime(a[i]); return;
            case Guid[] a: WriteGuid(a[i]); return;
            case NodeId[] a: WriteNodeId(a[i]); return;
            case ExpandedNodeId[] a: WriteExpandedNodeId(a[i]); return;
            case StatusCode[] a: WriteStatusCode(a[i]); return;
            case QualifiedName[] a: WriteQualifiedName(a[i]); return;
            case LocalizedText[] a: WriteLocalizedText(a[i]); return;
        }
        var o = arr.GetValue(i);
        if (type == UaBuiltInType.Variant) WriteVariant(Variant.From(o));
        else if (o is null) WriteNullScalar(type);
        else WriteScalar(type, o);
    }

    private void WriteNullScalar(UaBuiltInType type)
    {
        switch (type)
        {
            case UaBuiltInType.String: case UaBuiltInType.ByteString: case UaBuiltInType.XmlElement: WriteInt32(-1); break;
            case UaBuiltInType.ExtensionObject: WriteExtensionObject((ExtensionObject?)null); break;
            case UaBuiltInType.DataValue: WriteByte(0); break;
            default: throw new NotSupportedException($"Null element of type {type} cannot be encoded.");
        }
    }

    private void WriteScalar(UaBuiltInType type, object o)
    {
        switch (type)
        {
            case UaBuiltInType.Boolean: WriteBoolean((bool)o); break;
            case UaBuiltInType.SByte: WriteSByte((sbyte)o); break;
            case UaBuiltInType.Byte: WriteByte((byte)o); break;
            case UaBuiltInType.Int16: WriteInt16((short)o); break;
            case UaBuiltInType.UInt16: WriteUInt16((ushort)o); break;
            case UaBuiltInType.Int32: WriteInt32((int)o); break;
            case UaBuiltInType.UInt32: WriteUInt32((uint)o); break;
            case UaBuiltInType.Int64: WriteInt64((long)o); break;
            case UaBuiltInType.UInt64: WriteUInt64((ulong)o); break;
            case UaBuiltInType.Float: WriteFloat((float)o); break;
            case UaBuiltInType.Double: WriteDouble((double)o); break;
            case UaBuiltInType.String: case UaBuiltInType.XmlElement: WriteString((string)o); break;
            case UaBuiltInType.DateTime: WriteDateTime((DateTime)o); break;
            case UaBuiltInType.Guid: WriteGuid((Guid)o); break;
            case UaBuiltInType.ByteString: WriteByteString((byte[])o); break;
            case UaBuiltInType.NodeId: WriteNodeId((NodeId)o); break;
            case UaBuiltInType.ExpandedNodeId: WriteExpandedNodeId(o is NodeId n ? new ExpandedNodeId(n) : (ExpandedNodeId)o); break;
            case UaBuiltInType.StatusCode: WriteStatusCode((StatusCode)o); break;
            case UaBuiltInType.QualifiedName: WriteQualifiedName((QualifiedName)o); break;
            case UaBuiltInType.LocalizedText: WriteLocalizedText(o is string s ? new LocalizedText(s) : (LocalizedText)o); break;
            case UaBuiltInType.ExtensionObject: WriteExtensionObject((ExtensionObject)o); break;
            case UaBuiltInType.DataValue: WriteDataValue((DataValue)o); break;
            case UaBuiltInType.Variant: WriteVariant(Variant.From(o)); break;
            default: throw new NotSupportedException($"Built-in type {type} cannot be encoded as a Variant value.");
        }
    }

    // ---- arrays ----
    public void WriteArray<T>(IReadOnlyList<T>? items, Action<UaBinaryWriter, T> write)
    {
        if (items is null) { WriteInt32(-1); return; }
        WriteInt32(items.Count);
        for (int i = 0; i < items.Count; i++) write(this, items[i]);
    }

    public void WriteStringArray(IReadOnlyList<string?>? items) => WriteArray(items, static (w, s) => w.WriteString(s));
    public void WriteUInt32Array(IReadOnlyList<uint>? items) => WriteArray(items, static (w, v) => w.WriteUInt32(v));
    public void WriteStatusCodeArray(IReadOnlyList<StatusCode>? items) => WriteArray(items, static (w, v) => w.WriteStatusCode(v));
}

/// <summary>OPC UA Binary decoder over a byte array segment; bounds- and recursion-checked.</summary>
public sealed class UaBinaryReader
{
    private static readonly long Epoch1601Ticks = new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
    private const int MaxDepth = 64;
    private readonly byte[] _buf;
    private readonly int _end;
    private int _pos;
    private int _depth;

    public UaBinaryReader(byte[] buffer) : this(buffer, 0, buffer.Length) { }

    public UaBinaryReader(byte[] buffer, int offset, int count)
    {
        _buf = buffer;
        _pos = offset;
        _end = offset + count;
        if (offset < 0 || count < 0 || _end > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
    }

    public int Position => _pos;
    public int Remaining => _end - _pos;

    private ReadOnlySpan<byte> Take(int n)
    {
        if (n < 0 || _pos + n > _end) throw new OpcUaServiceException(StatusCode.BadDecodingError, "Unexpected end of OPC UA message");
        var s = _buf.AsSpan(_pos, n);
        _pos += n;
        return s;
    }

    public void Skip(int n) => Take(n);
    public byte[] ReadBytes(int n) => Take(n).ToArray();
    public bool ReadBoolean() => Take(1)[0] != 0;
    public sbyte ReadSByte() => (sbyte)Take(1)[0];
    public byte ReadByte() => Take(1)[0];
    public short ReadInt16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));
    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
    public float ReadFloat() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public double ReadDouble() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
    public StatusCode ReadStatusCode() => new(ReadUInt32());

    private int ReadLength(int minElementSize)
    {
        int n = ReadInt32();
        if (n < -1) throw new OpcUaServiceException(StatusCode.BadDecodingError, "Negative OPC UA length");
        if (n > 0 && (long)n * minElementSize > Remaining) throw new OpcUaServiceException(StatusCode.BadEncodingLimitsExceeded, "OPC UA length exceeds message");
        return n;
    }

    public string? ReadString()
    {
        int n = ReadLength(1);
        return n < 0 ? null : Encoding.UTF8.GetString(Take(n));
    }

    public byte[]? ReadByteString()
    {
        int n = ReadLength(1);
        return n < 0 ? null : Take(n).ToArray();
    }

    public DateTime ReadDateTime()
    {
        long t = ReadInt64();
        if (t <= 0) return DateTime.MinValue;
        if (t >= DateTime.MaxValue.Ticks - Epoch1601Ticks) return DateTime.MaxValue;
        return new DateTime(t + Epoch1601Ticks, DateTimeKind.Utc);
    }

    public Guid ReadGuid() => new(Take(16));

    public NodeId ReadNodeId() => ReadNodeIdCore(out _);

    private NodeId ReadNodeIdCore(out byte flags)
    {
        byte b = ReadByte();
        flags = (byte)(b & 0xC0);
        switch (b & 0x3F)
        {
            case 0x00: return NodeId.Numeric(0, ReadByte());
            case 0x01: { byte ns = ReadByte(); return NodeId.Numeric(ns, ReadUInt16()); }
            case 0x02: { ushort ns = ReadUInt16(); return NodeId.Numeric(ns, ReadUInt32()); }
            case 0x03: { ushort ns = ReadUInt16(); return new NodeId(ns, NodeIdType.String, ReadString() ?? ""); }
            case 0x04: { ushort ns = ReadUInt16(); return NodeId.FromGuid(ns, ReadGuid()); }
            case 0x05: { ushort ns = ReadUInt16(); return NodeId.FromOpaque(ns, ReadByteString() ?? []); }
            default: throw new OpcUaServiceException(StatusCode.BadDecodingError, $"Invalid NodeId encoding 0x{b:X2}");
        }
    }

    public ExpandedNodeId ReadExpandedNodeId()
    {
        var id = ReadNodeIdCore(out byte flags);
        string? uri = (flags & 0x80) != 0 ? ReadString() : null;
        uint server = (flags & 0x40) != 0 ? ReadUInt32() : 0;
        return new ExpandedNodeId(id, uri, server);
    }

    public QualifiedName ReadQualifiedName() { ushort ns = ReadUInt16(); return new QualifiedName(ns, ReadString()); }

    public LocalizedText ReadLocalizedText()
    {
        byte mask = ReadByte();
        string? locale = (mask & 1) != 0 ? ReadString() : null;
        string? text = (mask & 2) != 0 ? ReadString() : null;
        return new LocalizedText(locale, text);
    }

    public ExtensionObject ReadExtensionObject()
    {
        var type = ReadNodeId();
        byte enc = ReadByte();
        return enc switch
        {
            0 => new ExtensionObject(type, null, ExtensionObjectEncoding.None),
            1 => new ExtensionObject(type, ReadByteString(), ExtensionObjectEncoding.Binary),
            2 => new ExtensionObject(type, ReadByteString(), ExtensionObjectEncoding.Xml),
            _ => throw new OpcUaServiceException(StatusCode.BadDecodingError, $"Invalid ExtensionObject encoding {enc}"),
        };
    }

    /// <summary>Read and discard a DiagnosticInfo (all fields, including nested inner diagnostics).</summary>
    public void SkipDiagnosticInfo()
    {
        if (++_depth > MaxDepth) throw new OpcUaServiceException(StatusCode.BadEncodingLimitsExceeded, "DiagnosticInfo nesting too deep");
        try
        {
            byte mask = ReadByte();
            if ((mask & 0x01) != 0) ReadInt32();
            if ((mask & 0x02) != 0) ReadInt32();
            if ((mask & 0x08) != 0) ReadInt32();
            if ((mask & 0x04) != 0) ReadInt32();
            if ((mask & 0x10) != 0) ReadString();
            if ((mask & 0x20) != 0) ReadUInt32();
            if ((mask & 0x40) != 0) SkipDiagnosticInfo();
        }
        finally { _depth--; }
    }

    public void SkipDiagnosticInfoArray()
    {
        int n = ReadLength(1);
        for (int i = 0; i < n; i++) SkipDiagnosticInfo();
    }

    public DataValue ReadDataValue()
    {
        if (++_depth > MaxDepth) throw new OpcUaServiceException(StatusCode.BadEncodingLimitsExceeded, "DataValue nesting too deep");
        try
        {
            byte mask = ReadByte();
            object? value = (mask & 0x01) != 0 ? ReadVariant().Value : null;
            var status = (mask & 0x02) != 0 ? ReadStatusCode() : StatusCode.Good;
            var src = (mask & 0x04) != 0 ? ReadDateTime() : default;
            if ((mask & 0x10) != 0) ReadUInt16();
            var srv = (mask & 0x08) != 0 ? ReadDateTime() : default;
            if ((mask & 0x20) != 0) ReadUInt16();
            return new DataValue(value, status, src, srv);
        }
        finally { _depth--; }
    }

    public Variant ReadVariant()
    {
        if (++_depth > MaxDepth) throw new OpcUaServiceException(StatusCode.BadEncodingLimitsExceeded, "Variant nesting too deep");
        try
        {
            byte mask = ReadByte();
            var type = (UaBuiltInType)(mask & 0x3F);
            if (type > UaBuiltInType.DiagnosticInfo) throw new OpcUaServiceException(StatusCode.BadDecodingError, $"Invalid Variant type {(int)type}");
            if (type == UaBuiltInType.Null) return default;
            if ((mask & 0x80) == 0) return new Variant(type, ReadScalar(type));
            int n = ReadLength(1);
            var arr = ReadArrayOf(type, Math.Max(n, 0));
            int[]? dims = null;
            if ((mask & 0x40) != 0)
            {
                int dn = ReadLength(4);
                dims = new int[Math.Max(dn, 0)];
                for (int i = 0; i < dims.Length; i++) dims[i] = ReadInt32();
            }
            return new Variant(type, arr, true, dims);
        }
        finally { _depth--; }
    }

    private Array ReadArrayOf(UaBuiltInType type, int n)
    {
        switch (type)
        {
            case UaBuiltInType.Boolean: { var a = new bool[n]; for (int i = 0; i < n; i++) a[i] = ReadBoolean(); return a; }
            case UaBuiltInType.SByte: { var a = new sbyte[n]; for (int i = 0; i < n; i++) a[i] = ReadSByte(); return a; }
            case UaBuiltInType.Byte: return Take(n).ToArray();
            case UaBuiltInType.Int16: { var a = new short[n]; for (int i = 0; i < n; i++) a[i] = ReadInt16(); return a; }
            case UaBuiltInType.UInt16: { var a = new ushort[n]; for (int i = 0; i < n; i++) a[i] = ReadUInt16(); return a; }
            case UaBuiltInType.Int32: { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = ReadInt32(); return a; }
            case UaBuiltInType.UInt32: { var a = new uint[n]; for (int i = 0; i < n; i++) a[i] = ReadUInt32(); return a; }
            case UaBuiltInType.Int64: { var a = new long[n]; for (int i = 0; i < n; i++) a[i] = ReadInt64(); return a; }
            case UaBuiltInType.UInt64: { var a = new ulong[n]; for (int i = 0; i < n; i++) a[i] = ReadUInt64(); return a; }
            case UaBuiltInType.Float: { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = ReadFloat(); return a; }
            case UaBuiltInType.Double: { var a = new double[n]; for (int i = 0; i < n; i++) a[i] = ReadDouble(); return a; }
            case UaBuiltInType.String: case UaBuiltInType.XmlElement: { var a = new string?[n]; for (int i = 0; i < n; i++) a[i] = ReadString(); return a; }
            case UaBuiltInType.DateTime: { var a = new DateTime[n]; for (int i = 0; i < n; i++) a[i] = ReadDateTime(); return a; }
            case UaBuiltInType.Guid: { var a = new Guid[n]; for (int i = 0; i < n; i++) a[i] = ReadGuid(); return a; }
            case UaBuiltInType.ByteString: { var a = new byte[]?[n]; for (int i = 0; i < n; i++) a[i] = ReadByteString(); return a; }
            case UaBuiltInType.NodeId: { var a = new NodeId[n]; for (int i = 0; i < n; i++) a[i] = ReadNodeId(); return a; }
            case UaBuiltInType.ExpandedNodeId: { var a = new ExpandedNodeId[n]; for (int i = 0; i < n; i++) a[i] = ReadExpandedNodeId(); return a; }
            case UaBuiltInType.StatusCode: { var a = new StatusCode[n]; for (int i = 0; i < n; i++) a[i] = ReadStatusCode(); return a; }
            case UaBuiltInType.QualifiedName: { var a = new QualifiedName[n]; for (int i = 0; i < n; i++) a[i] = ReadQualifiedName(); return a; }
            case UaBuiltInType.LocalizedText: { var a = new LocalizedText[n]; for (int i = 0; i < n; i++) a[i] = ReadLocalizedText(); return a; }
            case UaBuiltInType.ExtensionObject: { var a = new ExtensionObject[n]; for (int i = 0; i < n; i++) a[i] = ReadExtensionObject(); return a; }
            case UaBuiltInType.DataValue: { var a = new DataValue[n]; for (int i = 0; i < n; i++) a[i] = ReadDataValue(); return a; }
            case UaBuiltInType.Variant: { var a = new object?[n]; for (int i = 0; i < n; i++) a[i] = ReadVariant().Value; return a; }
            case UaBuiltInType.DiagnosticInfo: { for (int i = 0; i < n; i++) SkipDiagnosticInfo(); return Array.Empty<object>(); }
            default: throw new OpcUaServiceException(StatusCode.BadDecodingError, $"Unsupported Variant array type {type}");
        }
    }

    private object? ReadScalar(UaBuiltInType type) => type switch
    {
        UaBuiltInType.Boolean => ReadBoolean(),
        UaBuiltInType.SByte => ReadSByte(),
        UaBuiltInType.Byte => ReadByte(),
        UaBuiltInType.Int16 => ReadInt16(),
        UaBuiltInType.UInt16 => ReadUInt16(),
        UaBuiltInType.Int32 => ReadInt32(),
        UaBuiltInType.UInt32 => ReadUInt32(),
        UaBuiltInType.Int64 => ReadInt64(),
        UaBuiltInType.UInt64 => ReadUInt64(),
        UaBuiltInType.Float => ReadFloat(),
        UaBuiltInType.Double => ReadDouble(),
        UaBuiltInType.String or UaBuiltInType.XmlElement => ReadString(),
        UaBuiltInType.DateTime => ReadDateTime(),
        UaBuiltInType.Guid => ReadGuid(),
        UaBuiltInType.ByteString => ReadByteString(),
        UaBuiltInType.NodeId => ReadNodeId(),
        UaBuiltInType.ExpandedNodeId => ReadExpandedNodeId(),
        UaBuiltInType.StatusCode => ReadStatusCode(),
        UaBuiltInType.QualifiedName => ReadQualifiedName(),
        UaBuiltInType.LocalizedText => ReadLocalizedText(),
        UaBuiltInType.ExtensionObject => ReadExtensionObject(),
        UaBuiltInType.DataValue => ReadDataValue(),
        UaBuiltInType.Variant => ReadVariant().Value,
        UaBuiltInType.DiagnosticInfo => SkipDiagnosticInfoReturnNull(),
        _ => throw new OpcUaServiceException(StatusCode.BadDecodingError, $"Unsupported Variant type {type}"),
    };

    private object? SkipDiagnosticInfoReturnNull() { SkipDiagnosticInfo(); return null; }

    // ---- arrays ----
    public T[]? ReadArray<T>(Func<UaBinaryReader, T> read, int minElementSize = 1)
    {
        int n = ReadLength(minElementSize);
        if (n < 0) return null;
        var a = new T[n];
        for (int i = 0; i < n; i++) a[i] = read(this);
        return a;
    }

    public string?[]? ReadStringArray() => ReadArray(static r => r.ReadString(), 4);
    public uint[]? ReadUInt32Array() => ReadArray(static r => r.ReadUInt32(), 4);
    public StatusCode[]? ReadStatusCodeArray() => ReadArray(static r => r.ReadStatusCode(), 4);
}
