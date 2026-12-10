namespace OilGas.SCADA.OpcUa;

/// <summary>Binary encoders/decoders for the service structures shared by <see cref="OpcUaTcpClient"/> and <see cref="OpcUaTcpServer"/>.</summary>
internal static class UaServiceCodec
{
    public readonly record struct RequestHeader(NodeId AuthenticationToken, DateTime Timestamp, uint RequestHandle, uint TimeoutHint);

    public static void WriteRequestHeader(UaBinaryWriter w, NodeId authToken, uint requestHandle, uint timeoutHintMs)
    {
        w.WriteNodeId(authToken);
        w.WriteDateTime(DateTime.UtcNow);
        w.WriteUInt32(requestHandle);
        w.WriteUInt32(0);              // returnDiagnostics
        w.WriteString(null);           // auditEntryId
        w.WriteUInt32(timeoutHintMs);
        w.WriteExtensionObject((ExtensionObject?)null); // additionalHeader
    }

    public static RequestHeader ReadRequestHeader(UaBinaryReader r)
    {
        var auth = r.ReadNodeId();
        var ts = r.ReadDateTime();
        uint handle = r.ReadUInt32();
        r.ReadUInt32();
        r.ReadString();
        uint hint = r.ReadUInt32();
        r.ReadExtensionObject();
        return new RequestHeader(auth, ts, handle, hint);
    }

    public static void WriteResponseHeader(UaBinaryWriter w, uint requestHandle, StatusCode result)
    {
        w.WriteDateTime(DateTime.UtcNow);
        w.WriteUInt32(requestHandle);
        w.WriteStatusCode(result);
        w.WriteDiagnosticInfoNull();
        w.WriteInt32(-1);              // stringTable
        w.WriteExtensionObject((ExtensionObject?)null);
    }

    public static (uint RequestHandle, StatusCode Result) ReadResponseHeader(UaBinaryReader r)
    {
        r.ReadDateTime();
        uint handle = r.ReadUInt32();
        var sc = r.ReadStatusCode();
        r.SkipDiagnosticInfo();
        r.ReadStringArray();
        r.ReadExtensionObject();
        return (handle, sc);
    }

    public static void WriteApplicationDescription(UaBinaryWriter w, ApplicationDescription a)
    {
        w.WriteString(a.ApplicationUri);
        w.WriteString(a.ProductUri);
        w.WriteLocalizedText(a.ApplicationName);
        w.WriteInt32(a.ApplicationType);
        w.WriteString(a.GatewayServerUri);
        w.WriteString(a.DiscoveryProfileUri);
        w.WriteStringArray(a.DiscoveryUrls);
    }

    public static ApplicationDescription ReadApplicationDescription(UaBinaryReader r) => new(
        r.ReadString() ?? "", r.ReadString(), r.ReadLocalizedText(), r.ReadInt32(), r.ReadString(), r.ReadString(),
        r.ReadStringArray() is { } urls ? Array.ConvertAll(urls, u => u ?? "") : null);

    public static void WriteUserTokenPolicy(UaBinaryWriter w, UserTokenPolicy p)
    {
        w.WriteString(p.PolicyId);
        w.WriteInt32((int)p.TokenType);
        w.WriteString(p.IssuedTokenType);
        w.WriteString(p.IssuerEndpointUrl);
        w.WriteString(p.SecurityPolicyUri);
    }

    public static UserTokenPolicy ReadUserTokenPolicy(UaBinaryReader r) =>
        new(r.ReadString() ?? "", (UaUserTokenType)r.ReadInt32(), r.ReadString(), r.ReadString(), r.ReadString());

    public static void WriteEndpoint(UaBinaryWriter w, EndpointDescription e)
    {
        w.WriteString(e.EndpointUrl);
        WriteApplicationDescription(w, e.Server);
        w.WriteByteString(e.ServerCertificate);
        w.WriteInt32((int)e.SecurityMode);
        w.WriteString(e.SecurityPolicyUri);
        w.WriteArray(e.UserIdentityTokens, WriteUserTokenPolicy);
        w.WriteString(e.TransportProfileUri);
        w.WriteByte(e.SecurityLevel);
    }

    public static EndpointDescription ReadEndpoint(UaBinaryReader r) => new(
        r.ReadString() ?? "", ReadApplicationDescription(r), r.ReadByteString(), (UaMessageSecurityMode)r.ReadInt32(), r.ReadString() ?? "",
        r.ReadArray(ReadUserTokenPolicy) ?? [], r.ReadString() ?? "", r.ReadByte());

    public static void WriteReadValueId(UaBinaryWriter w, ReadValueId v)
    {
        w.WriteNodeId(v.NodeId);
        w.WriteUInt32((uint)v.AttributeId);
        w.WriteString(v.IndexRange);
        w.WriteQualifiedName(default); // dataEncoding
    }

    public static ReadValueId ReadReadValueId(UaBinaryReader r)
    {
        var id = r.ReadNodeId();
        var attr = (UaAttributeId)r.ReadUInt32();
        var range = r.ReadString();
        r.ReadQualifiedName();
        return new ReadValueId(id, attr, range);
    }

    public static void WriteReference(UaBinaryWriter w, ReferenceDescription d)
    {
        w.WriteNodeId(d.ReferenceTypeId);
        w.WriteBoolean(d.IsForward);
        w.WriteExpandedNodeId(d.NodeId);
        w.WriteQualifiedName(d.BrowseName);
        w.WriteLocalizedText(d.DisplayName);
        w.WriteInt32((int)d.NodeClass);
        w.WriteExpandedNodeId(d.TypeDefinition);
    }

    public static ReferenceDescription ReadReference(UaBinaryReader r) => new(
        r.ReadNodeId(), r.ReadBoolean(), r.ReadExpandedNodeId(), r.ReadQualifiedName(), r.ReadLocalizedText(), (NodeClass)r.ReadInt32(), r.ReadExpandedNodeId());

    /// <summary>Write a service body preceded by its binary-encoding NodeId.</summary>
    public static UaBinaryWriter Begin(uint typeId, int capacity = 256)
    {
        var w = new UaBinaryWriter(capacity);
        w.WriteNodeId(NodeId.Numeric(0, typeId));
        return w;
    }
}
