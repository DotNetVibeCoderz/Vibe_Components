using System.Collections;

namespace OilGas.SCADA.OpcUa;

/// <summary>OPC UA built-in data types (IEC 62541-6 §5.1.2); the numeric value is the Variant type id and the DataType NodeId.</summary>
public enum UaBuiltInType : byte
{
    Null = 0, Boolean = 1, SByte = 2, Byte = 3, Int16 = 4, UInt16 = 5, Int32 = 6, UInt32 = 7, Int64 = 8, UInt64 = 9,
    Float = 10, Double = 11, String = 12, DateTime = 13, Guid = 14, ByteString = 15, XmlElement = 16, NodeId = 17,
    ExpandedNodeId = 18, StatusCode = 19, QualifiedName = 20, LocalizedText = 21, ExtensionObject = 22, DataValue = 23,
    Variant = 24, DiagnosticInfo = 25,
}

/// <summary>Node attribute ids (IEC 62541-6 Annex A).</summary>
public enum UaAttributeId : uint
{
    NodeId = 1, NodeClass = 2, BrowseName = 3, DisplayName = 4, Description = 5, WriteMask = 6, UserWriteMask = 7,
    IsAbstract = 8, Symmetric = 9, InverseName = 10, ContainsNoLoops = 11, EventNotifier = 12, Value = 13, DataType = 14,
    ValueRank = 15, ArrayDimensions = 16, AccessLevel = 17, UserAccessLevel = 18, MinimumSamplingInterval = 19, Historizing = 20,
    Executable = 21, UserExecutable = 22,
}

/// <summary>Which timestamps a server returns with values.</summary>
public enum UaTimestampsToReturn { Source = 0, Server = 1, Both = 2, Neither = 3 }

/// <summary>Browse direction.</summary>
public enum UaBrowseDirection { Forward = 0, Inverse = 1, Both = 2 }

/// <summary>Message security mode of an endpoint.</summary>
public enum UaMessageSecurityMode { Invalid = 0, None = 1, Sign = 2, SignAndEncrypt = 3 }

/// <summary>User identity token kind.</summary>
public enum UaUserTokenType { Anonymous = 0, UserName = 1, Certificate = 2, IssuedToken = 3 }

/// <summary>A name qualified by a namespace index (BrowseName).</summary>
public readonly record struct QualifiedName(ushort NamespaceIndex, string? Name)
{
    public override string ToString() => NamespaceIndex == 0 ? Name ?? "" : $"{NamespaceIndex}:{Name}";
}

/// <summary>Human-readable text with an optional locale.</summary>
public readonly record struct LocalizedText(string? Locale, string? Text)
{
    public LocalizedText(string? text) : this(null, text) { }
    public override string ToString() => Text ?? "";
}

/// <summary>NodeId that may reference another server or a namespace by URI.</summary>
public readonly record struct ExpandedNodeId(NodeId NodeId, string? NamespaceUri = null, uint ServerIndex = 0)
{
    public static implicit operator ExpandedNodeId(NodeId id) => new(id);
    public override string ToString() => NamespaceUri is null && ServerIndex == 0 ? NodeId.ToString() : $"svr={ServerIndex};nsu={NamespaceUri};{NodeId}";
}

/// <summary>Body encoding of an <see cref="ExtensionObject"/>.</summary>
public enum ExtensionObjectEncoding : byte { None = 0, Binary = 1, Xml = 2 }

/// <summary>An encoded structure: type (binary encoding) id + opaque body.</summary>
public sealed record ExtensionObject(NodeId TypeId, byte[]? Body, ExtensionObjectEncoding Encoding = ExtensionObjectEncoding.Binary)
{
    public static ExtensionObject Null { get; } = new(NodeId.Null, null, ExtensionObjectEncoding.None);
}

/// <summary>
/// A typed OPC UA value. <see cref="Value"/> holds the CLR representation (bool, int, double, string, DateTime,
/// Guid, byte[] for ByteString, <see cref="NodeId"/>, <see cref="StatusCode"/>, ... or a typed array when
/// <see cref="IsArray"/>; arrays of Variant are <c>object?[]</c>). Multi-dimensional arrays are flattened and
/// carry <see cref="ArrayDimensions"/>.
/// </summary>
public readonly record struct Variant(UaBuiltInType Type, object? Value, bool IsArray = false, int[]? ArrayDimensions = null)
{
    public static Variant Null => default;
    public bool IsNull => Type == UaBuiltInType.Null;

    /// <summary>Infer the built-in type of a CLR value (throws <see cref="NotSupportedException"/> for unknown types).</summary>
    public static Variant From(object? value)
    {
        if (value is null) return default;
        if (value is Variant v) return v;
        var t = ScalarType(value);
        if (t != UaBuiltInType.Null) return new Variant(t, value);
        if (value is Array arr && arr.Rank == 1)
        {
            var et = ElementType(value);
            if (et != UaBuiltInType.Null) return new Variant(et, value, true);
        }
        throw new NotSupportedException($"Type {value.GetType().Name} cannot be encoded as an OPC UA Variant.");
    }

    /// <summary>Built-in type of a scalar CLR value, or Null when not a known scalar.</summary>
    public static UaBuiltInType ScalarType(object value) => value switch
    {
        bool => UaBuiltInType.Boolean,
        sbyte => UaBuiltInType.SByte,
        byte => UaBuiltInType.Byte,
        short => UaBuiltInType.Int16,
        ushort => UaBuiltInType.UInt16,
        int => UaBuiltInType.Int32,
        uint => UaBuiltInType.UInt32,
        long => UaBuiltInType.Int64,
        ulong => UaBuiltInType.UInt64,
        float => UaBuiltInType.Float,
        double => UaBuiltInType.Double,
        string => UaBuiltInType.String,
        DateTime => UaBuiltInType.DateTime,
        Guid => UaBuiltInType.Guid,
        byte[] => UaBuiltInType.ByteString,
        NodeId => UaBuiltInType.NodeId,
        ExpandedNodeId => UaBuiltInType.ExpandedNodeId,
        StatusCode => UaBuiltInType.StatusCode,
        QualifiedName => UaBuiltInType.QualifiedName,
        LocalizedText => UaBuiltInType.LocalizedText,
        ExtensionObject => UaBuiltInType.ExtensionObject,
        DataValue => UaBuiltInType.DataValue,
        _ => UaBuiltInType.Null,
    };

    private static UaBuiltInType ElementType(object array) => array switch
    {
        bool[] => UaBuiltInType.Boolean,
        sbyte[] => UaBuiltInType.SByte,
        short[] => UaBuiltInType.Int16,
        ushort[] => UaBuiltInType.UInt16,
        int[] => UaBuiltInType.Int32,
        uint[] => UaBuiltInType.UInt32,
        long[] => UaBuiltInType.Int64,
        ulong[] => UaBuiltInType.UInt64,
        float[] => UaBuiltInType.Float,
        double[] => UaBuiltInType.Double,
        string[] => UaBuiltInType.String,
        DateTime[] => UaBuiltInType.DateTime,
        Guid[] => UaBuiltInType.Guid,
        byte[][] => UaBuiltInType.ByteString,
        NodeId[] => UaBuiltInType.NodeId,
        ExpandedNodeId[] => UaBuiltInType.ExpandedNodeId,
        StatusCode[] => UaBuiltInType.StatusCode,
        QualifiedName[] => UaBuiltInType.QualifiedName,
        LocalizedText[] => UaBuiltInType.LocalizedText,
        ExtensionObject[] => UaBuiltInType.ExtensionObject,
        DataValue[] => UaBuiltInType.DataValue,
        object[] => UaBuiltInType.Variant,
        _ => UaBuiltInType.Null,
    };

    /// <summary>Structural equality of two CLR values (arrays compared element-wise).</summary>
    public static bool ValueEquals(object? a, object? b)
    {
        if (a is Array || b is Array) return StructuralComparisons.StructuralEqualityComparer.Equals(a, b);
        return Equals(a, b);
    }

    public override string ToString() => IsArray ? $"{Type}[{(Value as Array)?.Length}]" : $"{Type}:{Value}";
}

/// <summary>Node + attribute to read (ReadValueId).</summary>
public readonly record struct ReadValueId(NodeId NodeId, UaAttributeId AttributeId = UaAttributeId.Value, string? IndexRange = null);

/// <summary>Node + attribute + value to write (WriteValue).</summary>
public sealed record WriteValue(NodeId NodeId, DataValue Value, UaAttributeId AttributeId = UaAttributeId.Value, string? IndexRange = null);

/// <summary>A reference returned by Browse/BrowseNext.</summary>
public sealed record ReferenceDescription(NodeId ReferenceTypeId, bool IsForward, ExpandedNodeId NodeId, QualifiedName BrowseName,
    LocalizedText DisplayName, NodeClass NodeClass, ExpandedNodeId TypeDefinition);

/// <summary>Application description (server/client identity).</summary>
public sealed record ApplicationDescription(string ApplicationUri, string? ProductUri, LocalizedText ApplicationName, int ApplicationType = 0,
    string? GatewayServerUri = null, string? DiscoveryProfileUri = null, string[]? DiscoveryUrls = null);

/// <summary>User identity token policy offered by an endpoint.</summary>
public sealed record UserTokenPolicy(string PolicyId, UaUserTokenType TokenType, string? IssuedTokenType = null, string? IssuerEndpointUrl = null, string? SecurityPolicyUri = null);

/// <summary>Endpoint description returned by GetEndpoints/CreateSession.</summary>
public sealed record EndpointDescription(string EndpointUrl, ApplicationDescription Server, byte[]? ServerCertificate, UaMessageSecurityMode SecurityMode,
    string SecurityPolicyUri, IReadOnlyList<UserTokenPolicy> UserIdentityTokens, string TransportProfileUri, byte SecurityLevel);

/// <summary>Thrown when a server answers with a ServiceFault or a bad ServiceResult, or a transport ERR message.</summary>
public sealed class OpcUaServiceException(StatusCode status, string message) : Exception($"{message} ({status})")
{
    public StatusCode Status { get; } = status;
}

/// <summary>Well-known namespace-0 NodeIds and binary encoding ids used by the UA TCP stack.</summary>
public static class UaIds
{
    public const string SecurityPolicyNone = "http://opcfoundation.org/UA/SecurityPolicy#None";
    public const string TransportProfileUaTcp = "http://opcfoundation.org/UA-Profile/Transport/uatcp-uasc-uabinary";
    public const string UaNamespace = "http://opcfoundation.org/UA/";

    // Folders / objects
    public const uint RootFolder = 84, ObjectsFolder = 85, TypesFolder = 86, ViewsFolder = 87, Server = 2253;
    public const uint Server_NamespaceArray = 2255, Server_ServerArray = 2254, Server_ServerStatus = 2256,
        Server_ServerStatus_StartTime = 2257, Server_ServerStatus_CurrentTime = 2258, Server_ServerStatus_State = 2259;
    // Reference types
    public const uint References = 31, NonHierarchicalReferences = 32, HierarchicalReferences = 33, HasChild = 34, Organizes = 35,
        HasEventSource = 36, HasModellingRule = 37, HasEncoding = 38, HasDescription = 39, HasTypeDefinition = 40, Aggregates = 44,
        HasSubtype = 45, HasProperty = 46, HasComponent = 47;
    // Type definitions
    public const uint BaseObjectType = 58, FolderType = 61, BaseDataVariableType = 63, PropertyType = 68, ServerType = 2004, ServerStatusType = 2138;

    // Binary encoding ids of service messages
    public const uint ServiceFault = 397;
    public const uint GetEndpointsRequest = 428, GetEndpointsResponse = 431;
    public const uint OpenSecureChannelRequest = 446, OpenSecureChannelResponse = 449;
    public const uint CloseSecureChannelRequest = 452, CloseSecureChannelResponse = 455;
    public const uint CreateSessionRequest = 461, CreateSessionResponse = 464;
    public const uint ActivateSessionRequest = 467, ActivateSessionResponse = 470;
    public const uint CloseSessionRequest = 473, CloseSessionResponse = 476;
    public const uint BrowseRequest = 527, BrowseResponse = 530, BrowseNextRequest = 533, BrowseNextResponse = 536;
    public const uint ReadRequest = 631, ReadResponse = 634, WriteRequest = 673, WriteResponse = 676;
    public const uint CreateMonitoredItemsRequest = 751, CreateMonitoredItemsResponse = 754;
    public const uint DeleteMonitoredItemsRequest = 781, DeleteMonitoredItemsResponse = 784;
    public const uint CreateSubscriptionRequest = 787, CreateSubscriptionResponse = 790;
    public const uint PublishRequest = 826, PublishResponse = 829;
    public const uint DeleteSubscriptionsRequest = 847, DeleteSubscriptionsResponse = 850;
    public const uint AnonymousIdentityToken = 321, UserNameIdentityToken = 324, X509IdentityToken = 327, IssuedIdentityToken = 940;
    public const uint DataChangeNotification = 811, StatusChangeNotification = 820, EventNotificationList = 916;
}
