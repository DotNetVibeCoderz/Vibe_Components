using System.Collections.Concurrent;
using System.Globalization;

namespace OilGas.SCADA.OpcUa;

/// <summary>A reference from one node to another.</summary>
public readonly record struct UaReference(NodeId ReferenceTypeId, bool IsForward, NodeId TargetId);

/// <summary>A node of an <see cref="OpcUaAddressSpace"/> (objects, folders and the base for variables).</summary>
public class UaNode
{
    internal readonly List<UaReference> RefList = [];

    internal UaNode(NodeId id, NodeClass nodeClass, QualifiedName browseName, LocalizedText displayName, NodeId typeDefinition)
    {
        NodeId = id;
        NodeClass = nodeClass;
        BrowseName = browseName;
        DisplayName = displayName;
        TypeDefinition = typeDefinition;
    }

    public NodeId NodeId { get; }
    public NodeClass NodeClass { get; }
    public QualifiedName BrowseName { get; }
    public LocalizedText DisplayName { get; set; }
    public LocalizedText Description { get; set; }
    public NodeId TypeDefinition { get; }
    public byte EventNotifier { get; set; }

    /// <summary>Snapshot of the node's references.</summary>
    public IReadOnlyList<UaReference> References { get { lock (RefList) return [.. RefList]; } }

    public override string ToString() => $"{NodeClass} {NodeId} '{BrowseName.Name}'";
}

/// <summary>A variable node: value + status + timestamps, data type, access level and optional write hook.</summary>
public sealed class UaVariableNode : UaNode
{
    private readonly object _gate = new();
    private DataValue _value;

    internal UaVariableNode(NodeId id, QualifiedName browseName, LocalizedText displayName, NodeId typeDefinition, object? value)
        : base(id, NodeClass.Variable, browseName, displayName, typeDefinition)
    {
        var now = DateTime.UtcNow;
        _value = new DataValue(value, value is null ? StatusCode.BadNotConnected : StatusCode.Good, now, now);
        DataType = DataTypeOf(value);
    }

    /// <summary>Current value (with <see cref="ValueFactory"/> applied for dynamic variables).</summary>
    public DataValue Value
    {
        get
        {
            if (ValueFactory is { } f) { var now = DateTime.UtcNow; return new DataValue(f(), StatusCode.Good, now, now); }
            lock (_gate) return _value;
        }
    }

    /// <summary>DataType NodeId (built-in types use ns=0;i=&lt;type id&gt;; BaseDataType i=24 when unknown).</summary>
    public NodeId DataType { get; set; }
    /// <summary>-1 scalar, 1 one-dimensional array.</summary>
    public int ValueRank { get; set; } = -1;
    public bool Writable { get; set; }
    public string? EngineeringUnit { get; set; }
    public double MinimumSamplingInterval { get; set; }
    /// <summary>Optional dynamic value source (e.g. Server.ServerStatus.CurrentTime).</summary>
    public Func<object?>? ValueFactory { get; set; }
    /// <summary>Optional hook run on client writes (after type coercion); return a Bad code to reject.</summary>
    public Func<UaVariableNode, object?, StatusCode>? WriteHandler { get; set; }

    /// <summary>Set the value server-side.</summary>
    public void SetValue(object? value, StatusCode? status = null, DateTime? sourceTimestamp = null)
    {
        var now = DateTime.UtcNow;
        lock (_gate) _value = new DataValue(value, status ?? StatusCode.Good, sourceTimestamp ?? now, now);
        if (value is not null && DataType == NodeId.Numeric(0, 24)) DataType = DataTypeOf(value);
    }

    internal static NodeId DataTypeOf(object? value)
    {
        if (value is null) return NodeId.Numeric(0, 24);
        try
        {
            var v = Variant.From(value);
            return NodeId.Numeric(0, v.Type == UaBuiltInType.Variant ? 24u : (uint)v.Type);
        }
        catch (NotSupportedException) { return NodeId.Numeric(0, 24); }
    }

    internal UaBuiltInType BuiltInType =>
        DataType.NamespaceIndex == 0 && DataType.IdType == NodeIdType.Numeric && DataType.NumericId is >= 1 and <= 25 ? (UaBuiltInType)DataType.NumericId : UaBuiltInType.Null;
}

/// <summary>
/// In-memory OPC UA address space served by <see cref="OpcUaTcpServer"/>: the standard Root/Objects/Types/Views
/// folders, a minimal Server object (NamespaceArray, ServerStatus.StartTime/CurrentTime/State), plus application
/// folders, objects and variables with hierarchical references. Thread-safe.
/// </summary>
public sealed class OpcUaAddressSpace
{
    private static readonly Dictionary<uint, uint> RefTypeParent = new()
    {
        [UaIds.HasChild] = UaIds.HierarchicalReferences, [UaIds.Organizes] = UaIds.HierarchicalReferences,
        [UaIds.HasEventSource] = UaIds.HierarchicalReferences, [UaIds.Aggregates] = UaIds.HasChild, [UaIds.HasSubtype] = UaIds.HasChild,
        [UaIds.HasProperty] = UaIds.Aggregates, [UaIds.HasComponent] = UaIds.Aggregates,
        [UaIds.HierarchicalReferences] = UaIds.References, [UaIds.NonHierarchicalReferences] = UaIds.References,
        [UaIds.HasTypeDefinition] = UaIds.NonHierarchicalReferences, [UaIds.HasModellingRule] = UaIds.NonHierarchicalReferences,
        [UaIds.HasEncoding] = UaIds.NonHierarchicalReferences, [UaIds.HasDescription] = UaIds.NonHierarchicalReferences,
    };

    private readonly ConcurrentDictionary<NodeId, UaNode> _nodes = new();
    private readonly List<string> _namespaces = [];
    private readonly UaVariableNode _namespaceArray;

    public OpcUaAddressSpace(string applicationUri = "urn:OilGas.Net:OpcUaServer")
    {
        _namespaces.Add(UaIds.UaNamespace);
        _namespaces.Add(applicationUri);
        StartTime = DateTime.UtcNow;
        Add(new UaNode(Ns0(UaIds.RootFolder), NodeClass.Object, new QualifiedName(0, "Root"), new LocalizedText("Root"), Ns0(UaIds.FolderType)), null, 0);
        AddFolder(Ns0(UaIds.ObjectsFolder), "Objects", Ns0(UaIds.RootFolder), 0);
        AddFolder(Ns0(UaIds.TypesFolder), "Types", Ns0(UaIds.RootFolder), 0);
        AddFolder(Ns0(UaIds.ViewsFolder), "Views", Ns0(UaIds.RootFolder), 0);
        var server = Add(new UaNode(Ns0(UaIds.Server), NodeClass.Object, new QualifiedName(0, "Server"), new LocalizedText("Server"), Ns0(UaIds.ServerType)),
            Ns0(UaIds.ObjectsFolder), UaIds.Organizes);
        _namespaceArray = AddVariableCore(Ns0(UaIds.Server_NamespaceArray), new QualifiedName(0, "NamespaceArray"), _namespaces.ToArray(), server.NodeId, UaIds.HasProperty, UaIds.PropertyType);
        _namespaceArray.ValueRank = 1;
        AddVariableCore(Ns0(UaIds.Server_ServerArray), new QualifiedName(0, "ServerArray"), new[] { applicationUri }, server.NodeId, UaIds.HasProperty, UaIds.PropertyType).ValueRank = 1;
        var status = Add(new UaNode(Ns0(UaIds.Server_ServerStatus), NodeClass.Object, new QualifiedName(0, "ServerStatus"), new LocalizedText("ServerStatus"), Ns0(UaIds.BaseObjectType)),
            server.NodeId, UaIds.HasComponent);
        AddVariableCore(Ns0(UaIds.Server_ServerStatus_StartTime), new QualifiedName(0, "StartTime"), StartTime, status.NodeId, UaIds.HasComponent, UaIds.BaseDataVariableType);
        AddVariableCore(Ns0(UaIds.Server_ServerStatus_CurrentTime), new QualifiedName(0, "CurrentTime"), DateTime.UtcNow, status.NodeId, UaIds.HasComponent, UaIds.BaseDataVariableType)
            .ValueFactory = static () => DateTime.UtcNow;
        AddVariableCore(Ns0(UaIds.Server_ServerStatus_State), new QualifiedName(0, "State"), 0, status.NodeId, UaIds.HasComponent, UaIds.BaseDataVariableType);
    }

    private static NodeId Ns0(uint id) => NodeId.Numeric(0, id);

    public DateTime StartTime { get; }
    public int Count => _nodes.Count;
    /// <summary>Namespace table (0 = OPC UA, 1 = server application URI, then registered namespaces).</summary>
    public IReadOnlyList<string> NamespaceUris { get { lock (_namespaces) return [.. _namespaces]; } }
    /// <summary>Raised after a client wrote a variable value.</summary>
    public event Action<UaVariableNode, DataValue>? VariableWritten;

    /// <summary>Register (or find) a namespace URI and return its index.</summary>
    public ushort RegisterNamespace(string uri)
    {
        lock (_namespaces)
        {
            int i = _namespaces.IndexOf(uri);
            if (i >= 0) return (ushort)i;
            _namespaces.Add(uri);
            _namespaceArray.SetValue(_namespaces.ToArray());
            return (ushort)(_namespaces.Count - 1);
        }
    }

    public bool TryGetNode(NodeId id, out UaNode node) => _nodes.TryGetValue(id, out node!);
    public UaNode GetNode(NodeId id) => _nodes.TryGetValue(id, out var n) ? n : throw new KeyNotFoundException($"Node {id} not found.");
    public bool Contains(NodeId id) => _nodes.ContainsKey(id);

    private T Add<T>(T node, NodeId? parent, uint referenceType) where T : UaNode
    {
        if (!_nodes.TryAdd(node.NodeId, node)) throw new ArgumentException($"Node {node.NodeId} already exists.", nameof(node));
        lock (node.RefList) node.RefList.Add(new UaReference(Ns0(UaIds.HasTypeDefinition), true, node.TypeDefinition));
        if (parent is { } p) AddReference(p, Ns0(referenceType), node.NodeId);
        return node;
    }

    /// <summary>Add a reference (forward on source, inverse on target).</summary>
    public void AddReference(NodeId source, NodeId referenceType, NodeId target)
    {
        var s = GetNode(source);
        lock (s.RefList) s.RefList.Add(new UaReference(referenceType, true, target));
        if (_nodes.TryGetValue(target, out var t)) lock (t.RefList) t.RefList.Add(new UaReference(referenceType, false, source));
    }

    /// <summary>Add a FolderType object (organised under <paramref name="parent"/>, default Objects).</summary>
    public UaNode AddFolder(NodeId id, string name, NodeId? parent = null, ushort browseNamespace = 1) =>
        Add(new UaNode(id, NodeClass.Object, new QualifiedName(browseNamespace, name), new LocalizedText(name), Ns0(UaIds.FolderType)),
            parent ?? Ns0(UaIds.ObjectsFolder), UaIds.Organizes);

    /// <summary>Add a BaseObjectType object (component of <paramref name="parent"/>, organised when the parent is a folder).</summary>
    public UaNode AddObject(NodeId id, string name, NodeId? parent = null)
    {
        var p = parent ?? Ns0(UaIds.ObjectsFolder);
        return Add(new UaNode(id, NodeClass.Object, new QualifiedName(id.NamespaceIndex, name), new LocalizedText(name), Ns0(UaIds.BaseObjectType)), p, RefFor(p));
    }

    /// <summary>Add a BaseDataVariableType variable.</summary>
    public UaVariableNode AddVariable(NodeId id, string name, object? value, NodeId? parent = null, bool writable = false, string? unit = null)
    {
        var p = parent ?? Ns0(UaIds.ObjectsFolder);
        var v = AddVariableCore(id, new QualifiedName(id.NamespaceIndex, name), value, p, RefFor(p), UaIds.BaseDataVariableType);
        v.Writable = writable;
        v.EngineeringUnit = unit;
        if (value is Array and not byte[]) v.ValueRank = 1;
        if (unit is not null) v.Description = new LocalizedText(unit);
        return v;
    }

    private uint RefFor(NodeId parent) =>
        _nodes.TryGetValue(parent, out var pn) && pn.TypeDefinition == Ns0(UaIds.FolderType) ? UaIds.Organizes : UaIds.HasComponent;

    private UaVariableNode AddVariableCore(NodeId id, QualifiedName name, object? value, NodeId parent, uint refType, uint typeDef) =>
        Add(new UaVariableNode(id, name, new LocalizedText(name.Name), Ns0(typeDef), value), parent, refType);

    /// <summary>Set a variable value server-side (throws if the node is not a variable).</summary>
    public void SetValue(NodeId id, object? value, StatusCode? status = null, DateTime? sourceTimestamp = null)
    {
        if (GetNode(id) is not UaVariableNode v) throw new ArgumentException($"Node {id} is not a variable.", nameof(id));
        v.SetValue(value, status, sourceTimestamp);
    }

    // ===================== service-level operations =====================

    /// <summary>Read one attribute.</summary>
    public DataValue Read(NodeId id, UaAttributeId attribute)
    {
        var now = DateTime.UtcNow;
        if (!_nodes.TryGetValue(id, out var n)) return new DataValue(null, StatusCode.BadNodeIdUnknown, default, now);
        object? v;
        switch (attribute)
        {
            case UaAttributeId.NodeId: v = n.NodeId; break;
            case UaAttributeId.NodeClass: v = (int)n.NodeClass; break;
            case UaAttributeId.BrowseName: v = n.BrowseName; break;
            case UaAttributeId.DisplayName: v = n.DisplayName; break;
            case UaAttributeId.Description: v = n.Description; break;
            case UaAttributeId.WriteMask: case UaAttributeId.UserWriteMask: v = 0u; break;
            case UaAttributeId.EventNotifier when n.NodeClass == NodeClass.Object: v = n.EventNotifier; break;
            default:
                if (n is not UaVariableNode var) return new DataValue(null, StatusCode.BadAttributeIdInvalid, default, now);
                switch (attribute)
                {
                    case UaAttributeId.Value: return var.Value;
                    case UaAttributeId.DataType: v = var.DataType; break;
                    case UaAttributeId.ValueRank: v = var.ValueRank; break;
                    case UaAttributeId.ArrayDimensions: v = var.ValueRank == 1 ? new uint[] { 0 } : null; break;
                    case UaAttributeId.AccessLevel: case UaAttributeId.UserAccessLevel: v = var.Writable ? (byte)3 : (byte)1; break;
                    case UaAttributeId.MinimumSamplingInterval: v = var.MinimumSamplingInterval; break;
                    case UaAttributeId.Historizing: v = false; break;
                    default: return new DataValue(null, StatusCode.BadAttributeIdInvalid, default, now);
                }
                break;
        }
        return new DataValue(v, StatusCode.Good, default, now);
    }

    /// <summary>Write one attribute (only Value of writable variables); values are coerced to the variable's data type.</summary>
    public StatusCode Write(NodeId id, UaAttributeId attribute, DataValue value)
    {
        if (!_nodes.TryGetValue(id, out var n)) return StatusCode.BadNodeIdUnknown;
        if (attribute != UaAttributeId.Value) return n is UaVariableNode || attribute <= UaAttributeId.UserWriteMask ? StatusCode.BadNotWritable : StatusCode.BadAttributeIdInvalid;
        if (n is not UaVariableNode v) return StatusCode.BadAttributeIdInvalid;
        if (!v.Writable || v.ValueFactory is not null) return StatusCode.BadNotWritable;
        if (!TryCoerce(value.Value, v.BuiltInType, out var coerced)) return StatusCode.BadTypeMismatch;
        if (v.WriteHandler is { } h)
        {
            var sc = h(v, coerced);
            if (sc.IsBad) return sc;
        }
        v.SetValue(coerced, value.Status.Code == 0 ? null : value.Status, value.SourceTimestamp == default ? null : value.SourceTimestamp);
        VariableWritten?.Invoke(v, v.Value);
        return StatusCode.Good;
    }

    /// <summary>Convert a written value to the variable's built-in type (numeric widening/narrowing, bool, string).</summary>
    public static bool TryCoerce(object? value, UaBuiltInType target, out object? result)
    {
        result = value;
        if (value is null || target is UaBuiltInType.Null or UaBuiltInType.Variant) return true;
        if (Variant.ScalarType(value) == target) return true;
        if (value is Array) return false;
        bool numeric = value is bool or sbyte or byte or short or ushort or int or uint or long or ulong or float or double;
        try
        {
            var ci = CultureInfo.InvariantCulture;
            if (target == UaBuiltInType.String) { result = Convert.ToString(value, ci); return true; }
            if (!numeric && value is not string) return false;
            result = target switch
            {
                UaBuiltInType.Boolean => Convert.ToBoolean(value is string s && double.TryParse(s, NumberStyles.Float, ci, out var d) ? d : value, ci),
                UaBuiltInType.SByte => Convert.ToSByte(value, ci),
                UaBuiltInType.Byte => Convert.ToByte(value, ci),
                UaBuiltInType.Int16 => Convert.ToInt16(value, ci),
                UaBuiltInType.UInt16 => Convert.ToUInt16(value, ci),
                UaBuiltInType.Int32 => Convert.ToInt32(value, ci),
                UaBuiltInType.UInt32 => Convert.ToUInt32(value, ci),
                UaBuiltInType.Int64 => Convert.ToInt64(value, ci),
                UaBuiltInType.UInt64 => Convert.ToUInt64(value, ci),
                UaBuiltInType.Float => Convert.ToSingle(value, ci),
                UaBuiltInType.Double => Convert.ToDouble(value, ci),
                _ => null,
            };
            return result is not null;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException) { result = null; return false; }
    }

    /// <summary>True when <paramref name="type"/> equals <paramref name="filter"/> or (with subtypes) derives from it.</summary>
    public static bool IsReferenceType(NodeId type, NodeId filter, bool includeSubtypes)
    {
        if (filter.IsNull || type == filter) return true;
        if (!includeSubtypes || type.NamespaceIndex != 0 || type.IdType != NodeIdType.Numeric || filter.NamespaceIndex != 0 || filter.IdType != NodeIdType.Numeric) return false;
        uint t = type.NumericId, f = filter.NumericId;
        if (f == UaIds.References) return true;
        while (RefTypeParent.TryGetValue(t, out var parent)) { if (parent == f) return true; t = parent; }
        return false;
    }

    /// <summary>Browse a node's references. Returns null when the node is unknown.</summary>
    public List<ReferenceDescription>? Browse(NodeId id, UaBrowseDirection direction = UaBrowseDirection.Forward, NodeId? referenceTypeId = null,
        bool includeSubtypes = true, uint nodeClassMask = 0)
    {
        if (!_nodes.TryGetValue(id, out var n)) return null;
        var filter = referenceTypeId ?? NodeId.Null;
        var list = new List<ReferenceDescription>();
        foreach (var r in n.References)
        {
            if (direction == UaBrowseDirection.Forward && !r.IsForward) continue;
            if (direction == UaBrowseDirection.Inverse && r.IsForward) continue;
            if (!IsReferenceType(r.ReferenceTypeId, filter, includeSubtypes)) continue;
            if (_nodes.TryGetValue(r.TargetId, out var t))
            {
                if (nodeClassMask != 0 && (nodeClassMask & (uint)t.NodeClass) == 0) continue;
                list.Add(new ReferenceDescription(r.ReferenceTypeId, r.IsForward, t.NodeId, t.BrowseName, t.DisplayName, t.NodeClass, t.TypeDefinition));
            }
            else if (nodeClassMask == 0 || (nodeClassMask & (uint)NodeClass.ObjectType) != 0)
            {
                // target outside this address space (e.g. a type definition we do not model)
                list.Add(new ReferenceDescription(r.ReferenceTypeId, r.IsForward, r.TargetId, default, default, r.ReferenceTypeId == Ns0(UaIds.HasTypeDefinition) ? NodeClass.ObjectType : 0, NodeId.Null));
            }
        }
        return list;
    }
}
