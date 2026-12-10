using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using static OilGas.SCADA.OpcUa.UaServiceCodec;

namespace OilGas.SCADA.OpcUa;

/// <summary>
/// Minimal native OPC UA server over UA TCP binary (SecurityPolicy None, anonymous): Hello/Acknowledge,
/// OpenSecureChannel (issue/renew), GetEndpoints, CreateSession/ActivateSession/CloseSession, Read, Write,
/// Browse/BrowseNext (continuation points), CreateSubscription/DeleteSubscriptions, CreateMonitoredItems/
/// DeleteMonitoredItems and Publish (data-change notifications + keep-alives), CloseSecureChannel. Values are served
/// from an <see cref="OpcUaAddressSpace"/>. Intended for demos, tests, edge gateways and simulators on trusted networks.
/// </summary>
public sealed class OpcUaTcpServer : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Connection, byte> _connections = new();
    private readonly ConcurrentDictionary<NodeId, Session> _sessions = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop, _housekeeping;
    private int _channelId, _sessionCounter, _subscriptionId, _monitoredItemId;

    public OpcUaTcpServer(OpcUaAddressSpace? addressSpace = null) => AddressSpace = addressSpace ?? new OpcUaAddressSpace();

    public OpcUaAddressSpace AddressSpace { get; }
    public string ApplicationUri => AddressSpace.NamespaceUris[1];
    public string ApplicationName { get; init; } = "OilGas.Net OPC UA Server";
    public string ProductUri { get; init; } = "urn:OilGas.Net";
    /// <summary>Path part of the endpoint URL.</summary>
    public string EndpointPath { get; init; } = "/OilGas";
    /// <summary>Host name advertised in the endpoint URL (default: the bound address).</summary>
    public string? HostName { get; init; }
    public int ReceiveBufferSize { get; init; } = 65535;
    public int SendBufferSize { get; init; } = 65535;
    public uint MaxMessageSize { get; init; } = 64 * 1024 * 1024;
    public uint MaxChunkCount { get; init; } = 0;
    /// <summary>Server-side cap on references per Browse result (the rest is returned via continuation points).</summary>
    public uint MaxReferencesPerNode { get; init; } = 1000;
    public TimeSpan MinPublishingInterval { get; init; } = TimeSpan.FromMilliseconds(10);
    public TimeSpan MaxSessionTimeout { get; init; } = TimeSpan.FromHours(1);
    public int MaxNotificationsPerPublish { get; init; } = 1000;

    public int Port { get; private set; }
    public string EndpointUrl { get; private set; } = "";
    public int ConnectionCount => _connections.Count;
    public int SessionCount => _sessions.Count;

    /// <summary>Start listening; returns the bound port (pass 0 for an ephemeral port).</summary>
    public int Start(IPAddress? address = null, int port = 4840)
    {
        if (_listener is not null) throw new InvalidOperationException("Server already started.");
        var ip = address ?? IPAddress.Loopback;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(ip, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        string host = HostName ?? (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ? Dns.GetHostName() : ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString());
        EndpointUrl = $"opc.tcp://{host}:{Port}{EndpointPath}";
        _acceptLoop = AcceptLoopAsync(_cts.Token);
        _housekeeping = HousekeepingAsync(_cts.Token);
        return Port;
    }

    public async ValueTask StopAsync()
    {
        if (_cts is null) return;
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        foreach (var s in _sessions.Values) CloseSession(s);
        foreach (var c in _connections.Keys) await c.Conn.DisposeAsync().ConfigureAwait(false);
        if (_acceptLoop is not null) { try { await _acceptLoop.ConfigureAwait(false); } catch { } }
        if (_housekeeping is not null) { try { await _housekeeping.ConfigureAwait(false); } catch { } }
        _cts.Dispose();
        _cts = null;
        _listener = null;
    }

    public ValueTask DisposeAsync() => StopAsync();

    private EndpointDescription Endpoint() => new(EndpointUrl,
        new ApplicationDescription(ApplicationUri, ProductUri, new LocalizedText(ApplicationName), 0, null, null, [EndpointUrl]),
        null, UaMessageSecurityMode.None, UaIds.SecurityPolicyNone,
        [new UserTokenPolicy("anonymous", UaUserTokenType.Anonymous)], UaIds.TransportProfileUaTcp, 0);

    // ============================== transport ==============================

    private sealed class Connection(UaTcpConnection conn)
    {
        public UaTcpConnection Conn { get; } = conn;
        public bool Helloed;
        public bool ChannelOpen;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception) { break; }
            tcp.NoDelay = true;
            var c = new Connection(new UaTcpConnection(tcp) { ReceiveBufferSize = Math.Max(UaMsg.MinBufferSize, ReceiveBufferSize), MaxReceiveMessageSize = MaxMessageSize, MaxReceiveChunkCount = MaxChunkCount });
            _connections[c] = 0;
            _ = RunConnectionAsync(c, ct);
        }
    }

    private async Task RunConnectionAsync(Connection c, CancellationToken ct)
    {
        var conn = c.Conn;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                UaIncoming msg;
                try
                {
                    var receive = conn.ReceiveAsync(ct).AsTask();
                    msg = c.Helloed ? await receive.ConfigureAwait(false) : await receive.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                }
                catch (OpcUaServiceException ex)
                {
                    try { await conn.WriteRawAsync(UaTcpConnection.EncodeError(ex.Status, ex.Message), ct).ConfigureAwait(false); } catch { }
                    return;
                }
                switch (msg.MessageType)
                {
                    case UaMsg.Hel:
                        if (c.Helloed) return;
                        await HandleHelloAsync(c, msg, ct).ConfigureAwait(false);
                        break;
                    case UaMsg.Opn:
                        if (!c.Helloed) return;
                        if (!await HandleOpenAsync(c, msg, ct).ConfigureAwait(false)) return;
                        break;
                    case UaMsg.Clo:
                        return;
                    case UaMsg.Msg:
                        if (!c.ChannelOpen || msg.ChannelId != conn.ChannelId)
                        {
                            await conn.WriteRawAsync(UaTcpConnection.EncodeError(StatusCode.BadSecureChannelIdInvalid, "Unknown secure channel"), ct).ConfigureAwait(false);
                            return;
                        }
                        if (msg.Aborted) break;
                        await HandleMessageAsync(c, msg, ct).ConfigureAwait(false);
                        break;
                    default:
                        await conn.WriteRawAsync(UaTcpConnection.EncodeError(StatusCode.BadTcpMessageTypeInvalid, "Unexpected message"), ct).ConfigureAwait(false);
                        return;
                }
            }
        }
        catch (Exception) { /* connection dropped */ }
        finally
        {
            _connections.TryRemove(c, out _);
            foreach (var s in _sessions.Values) s.DropPublishRequests(c);
            await conn.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleHelloAsync(Connection c, UaIncoming msg, CancellationToken ct)
    {
        var r = new UaBinaryReader(msg.Body);
        r.ReadUInt32();
        uint cliRecv = r.ReadUInt32(), cliSend = r.ReadUInt32(), cliMaxMsg = r.ReadUInt32(), cliMaxChunks = r.ReadUInt32();
        r.ReadString();
        if (cliRecv < UaMsg.MinBufferSize || cliSend < UaMsg.MinBufferSize)
        {
            await c.Conn.WriteRawAsync(UaTcpConnection.EncodeError(StatusCode.BadCommunicationError, "Buffer sizes below 8192"), ct).ConfigureAwait(false);
            throw new IOException("Invalid Hello");
        }
        c.Conn.SendBufferSize = (int)Math.Min(cliRecv, (uint)Math.Max(UaMsg.MinBufferSize, SendBufferSize));
        c.Conn.ReceiveBufferSize = (int)Math.Min(cliSend, (uint)c.Conn.ReceiveBufferSize);
        c.Conn.MaxSendMessageSize = cliMaxMsg;
        c.Conn.MaxSendChunkCount = cliMaxChunks;
        c.Helloed = true;
        await c.Conn.WriteRawAsync(UaTcpConnection.EncodeAck((uint)c.Conn.ReceiveBufferSize, (uint)c.Conn.SendBufferSize, MaxMessageSize, MaxChunkCount), ct).ConfigureAwait(false);
    }

    private async Task<bool> HandleOpenAsync(Connection c, UaIncoming msg, CancellationToken ct)
    {
        var conn = c.Conn;
        if (msg.SecurityPolicyUri != UaIds.SecurityPolicyNone)
        {
            await conn.WriteRawAsync(UaTcpConnection.EncodeError(StatusCode.BadSecurityPolicyRejected, "Only SecurityPolicy None is supported"), ct).ConfigureAwait(false);
            return false;
        }
        var r = new UaBinaryReader(msg.Body);
        var type = r.ReadNodeId();
        if (type != NodeId.Numeric(0, UaIds.OpenSecureChannelRequest)) return false;
        var hdr = ReadRequestHeader(r);
        r.ReadUInt32();
        int requestType = r.ReadInt32();
        var mode = (UaMessageSecurityMode)r.ReadInt32();
        r.ReadByteString();
        uint lifetime = r.ReadUInt32();
        lifetime = Math.Clamp(lifetime, 10_000u, 3_600_000u);

        var w = new UaBinaryWriter(128);
        if (mode != UaMessageSecurityMode.None || (requestType == 1 && (!c.ChannelOpen || msg.ChannelId != conn.ChannelId)))
        {
            w.WriteNodeId(NodeId.Numeric(0, UaIds.ServiceFault));
            WriteResponseHeader(w, hdr.RequestHandle, mode != UaMessageSecurityMode.None ? StatusCode.BadSecurityModeRejected : StatusCode.BadSecureChannelIdInvalid);
            await conn.SendOpenAsync(msg.RequestId, w.WrittenMemory, ct).ConfigureAwait(false);
            return false;
        }
        if (requestType == 0)
        {
            if (c.ChannelOpen) return false;
            conn.ChannelId = (uint)Interlocked.Increment(ref _channelId);
            conn.TokenId = 1;
            c.ChannelOpen = true;
        }
        else conn.TokenId++;
        w.WriteNodeId(NodeId.Numeric(0, UaIds.OpenSecureChannelResponse));
        WriteResponseHeader(w, hdr.RequestHandle, StatusCode.Good);
        w.WriteUInt32(UaMsg.ProtocolVersion);
        w.WriteUInt32(conn.ChannelId);
        w.WriteUInt32(conn.TokenId);
        w.WriteDateTime(DateTime.UtcNow);
        w.WriteUInt32(lifetime);
        w.WriteByteString((byte[]?)null);
        await conn.SendOpenAsync(msg.RequestId, w.WrittenMemory, ct).ConfigureAwait(false);
        return true;
    }

    private static async Task SendFaultAsync(Connection c, uint requestId, uint handle, StatusCode code, CancellationToken ct)
    {
        var w = Begin(UaIds.ServiceFault, 64);
        WriteResponseHeader(w, handle, code);
        await c.Conn.SendSymmetricAsync(UaMsg.Msg, requestId, w.WrittenMemory, ct, isResponse: true).ConfigureAwait(false);
    }

    private static async Task SendResponseAsync(Connection c, uint requestId, uint handle, uint responseType, Action<UaBinaryWriter> body, CancellationToken ct, int capacity = 256)
    {
        var w = Begin(responseType, capacity);
        WriteResponseHeader(w, handle, StatusCode.Good);
        body(w);
        try
        {
            await c.Conn.SendSymmetricAsync(UaMsg.Msg, requestId, w.WrittenMemory, ct, isResponse: true).ConfigureAwait(false);
        }
        catch (OpcUaServiceException ex) when (ex.Status.Code == StatusCode.BadResponseTooLarge.Code)
        {
            await SendFaultAsync(c, requestId, handle, ex.Status, ct).ConfigureAwait(false);
        }
    }

    // ============================== services ==============================

    private async Task HandleMessageAsync(Connection c, UaIncoming msg, CancellationToken ct)
    {
        uint handle = 0;
        try
        {
            var r = new UaBinaryReader(msg.Body);
            var typeNode = r.ReadNodeId();
            uint type = typeNode.IdType == NodeIdType.Numeric && typeNode.NamespaceIndex == 0 ? typeNode.NumericId : 0;
            var hdr = ReadRequestHeader(r);
            handle = hdr.RequestHandle;
            switch (type)
            {
                case UaIds.GetEndpointsRequest:
                    await SendResponseAsync(c, msg.RequestId, handle, UaIds.GetEndpointsResponse, w => w.WriteArray([Endpoint()], WriteEndpoint), ct).ConfigureAwait(false);
                    return;
                case UaIds.CreateSessionRequest:
                    await CreateSessionAsync(c, msg.RequestId, handle, r, ct).ConfigureAwait(false);
                    return;
                case UaIds.ActivateSessionRequest:
                    await ActivateSessionAsync(c, msg.RequestId, hdr, r, ct).ConfigureAwait(false);
                    return;
                case UaIds.CloseSecureChannelRequest:
                    return;
            }
            if (!_sessions.TryGetValue(hdr.AuthenticationToken, out var session))
            {
                await SendFaultAsync(c, msg.RequestId, handle, StatusCode.BadSessionIdInvalid, ct).ConfigureAwait(false);
                return;
            }
            if (!session.Activated || session.Connection != c)
            {
                await SendFaultAsync(c, msg.RequestId, handle, StatusCode.BadSessionNotActivated, ct).ConfigureAwait(false);
                return;
            }
            session.Touch();
            switch (type)
            {
                case UaIds.CloseSessionRequest:
                    r.ReadBoolean();
                    CloseSession(session);
                    await SendResponseAsync(c, msg.RequestId, handle, UaIds.CloseSessionResponse, static _ => { }, ct).ConfigureAwait(false);
                    break;
                case UaIds.ReadRequest: await ReadAsync(c, msg.RequestId, handle, r, ct).ConfigureAwait(false); break;
                case UaIds.WriteRequest: await WriteAsync(c, msg.RequestId, handle, r, ct).ConfigureAwait(false); break;
                case UaIds.BrowseRequest: await BrowseAsync(c, session, msg.RequestId, handle, r, ct).ConfigureAwait(false); break;
                case UaIds.BrowseNextRequest: await BrowseNextAsync(c, session, msg.RequestId, handle, r, ct).ConfigureAwait(false); break;
                case UaIds.CreateSubscriptionRequest: await CreateSubscriptionAsync(c, session, msg.RequestId, handle, r, ct).ConfigureAwait(false); break;
                case UaIds.DeleteSubscriptionsRequest: await DeleteSubscriptionsAsync(c, session, msg.RequestId, handle, r, ct).ConfigureAwait(false); break;
                case UaIds.CreateMonitoredItemsRequest: await CreateMonitoredItemsAsync(c, session, msg.RequestId, handle, r, ct).ConfigureAwait(false); break;
                case UaIds.DeleteMonitoredItemsRequest: await DeleteMonitoredItemsAsync(c, session, msg.RequestId, handle, r, ct).ConfigureAwait(false); break;
                case UaIds.PublishRequest: await PublishAsync(c, session, msg.RequestId, hdr, r, ct).ConfigureAwait(false); break;
                default: await SendFaultAsync(c, msg.RequestId, handle, StatusCode.BadServiceUnsupported, ct).ConfigureAwait(false); break;
            }
        }
        catch (OpcUaServiceException ex) when (ex.Status.Code is 0x80070000 or 0x80080000)
        {
            await SendFaultAsync(c, msg.RequestId, handle, ex.Status, ct).ConfigureAwait(false);
        }
    }

    private async Task CreateSessionAsync(Connection c, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        ReadApplicationDescription(r);
        r.ReadString(); r.ReadString();
        string? name = r.ReadString();
        r.ReadByteString(); r.ReadByteString();
        double timeout = Math.Clamp(r.ReadDouble(), 1000, MaxSessionTimeout.TotalMilliseconds);
        r.ReadUInt32();
        int n = Interlocked.Increment(ref _sessionCounter);
        var session = new Session(this, NodeId.Numeric(1, (uint)n), NodeId.FromOpaque(1, RandomNumberGenerator.GetBytes(32)), name ?? $"Session{n}", TimeSpan.FromMilliseconds(timeout)) { Connection = c };
        _sessions[session.AuthenticationToken] = session;
        await SendResponseAsync(c, requestId, handle, UaIds.CreateSessionResponse, w =>
        {
            w.WriteNodeId(session.SessionId);
            w.WriteNodeId(session.AuthenticationToken);
            w.WriteDouble(timeout);
            w.WriteByteString(RandomNumberGenerator.GetBytes(32));
            w.WriteByteString((byte[]?)null);
            w.WriteArray([Endpoint()], WriteEndpoint);
            w.WriteInt32(-1);                        // serverSoftwareCertificates
            w.WriteString(null); w.WriteByteString((byte[]?)null); // serverSignature
            w.WriteUInt32(MaxMessageSize);
        }, ct).ConfigureAwait(false);
    }

    private async Task ActivateSessionAsync(Connection c, uint requestId, RequestHeader hdr, UaBinaryReader r, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(hdr.AuthenticationToken, out var session))
        {
            await SendFaultAsync(c, requestId, hdr.RequestHandle, StatusCode.BadSessionIdInvalid, ct).ConfigureAwait(false);
            return;
        }
        r.ReadString(); r.ReadByteString();
        r.ReadArray(static x => { x.ReadByteString(); x.ReadByteString(); return 0; });
        r.ReadStringArray();
        var token = r.ReadExtensionObject();
        bool anonymous = token.Encoding == ExtensionObjectEncoding.None
            || (token.TypeId.IdType == NodeIdType.Numeric && token.TypeId.NamespaceIndex == 0 && token.TypeId.NumericId == UaIds.AnonymousIdentityToken);
        if (!anonymous)
        {
            await SendFaultAsync(c, requestId, hdr.RequestHandle, StatusCode.BadIdentityTokenInvalid, ct).ConfigureAwait(false);
            return;
        }
        session.Activated = true;
        session.Connection = c;
        session.Touch();
        await SendResponseAsync(c, requestId, hdr.RequestHandle, UaIds.ActivateSessionResponse, w =>
        {
            w.WriteByteString(RandomNumberGenerator.GetBytes(32));
            w.WriteInt32(0);
            w.WriteInt32(-1);
        }, ct).ConfigureAwait(false);
    }

    private void CloseSession(Session s)
    {
        _sessions.TryRemove(s.AuthenticationToken, out _);
        s.Close();
    }

    private async Task ReadAsync(Connection c, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        r.ReadDouble();
        var ts = (UaTimestampsToReturn)r.ReadInt32();
        var nodes = r.ReadArray(ReadReadValueId, 8);
        if (nodes is null || nodes.Length == 0) { await SendFaultAsync(c, requestId, handle, StatusCode.BadNothingToDo, ct).ConfigureAwait(false); return; }
        var results = new DataValue[nodes.Length];
        for (int i = 0; i < nodes.Length; i++) results[i] = FilterTimestamps(AddressSpace.Read(nodes[i].NodeId, nodes[i].AttributeId), ts);
        await SendResponseAsync(c, requestId, handle, UaIds.ReadResponse, w =>
        {
            w.WriteArray(results, static (x, v) => x.WriteDataValue(v));
            w.WriteInt32(-1);
        }, ct, 64 + 24 * results.Length).ConfigureAwait(false);
    }

    private static DataValue FilterTimestamps(DataValue dv, UaTimestampsToReturn ts) => ts switch
    {
        UaTimestampsToReturn.Source => dv with { ServerTimestamp = default },
        UaTimestampsToReturn.Server => dv with { SourceTimestamp = default },
        UaTimestampsToReturn.Neither => dv with { SourceTimestamp = default, ServerTimestamp = default },
        _ => dv,
    };

    private async Task WriteAsync(Connection c, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        var values = r.ReadArray(static x => new WriteValue(x.ReadNodeId(), null!, (UaAttributeId)x.ReadUInt32(), x.ReadString()) with { Value = x.ReadDataValue() }, 8);
        if (values is null || values.Length == 0) { await SendFaultAsync(c, requestId, handle, StatusCode.BadNothingToDo, ct).ConfigureAwait(false); return; }
        var results = new StatusCode[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            try
            {
                results[i] = values[i].IndexRange is { Length: > 0 } ? StatusCode.BadIndexRangeInvalid : AddressSpace.Write(values[i].NodeId, values[i].AttributeId, values[i].Value);
            }
            catch (Exception) { results[i] = StatusCode.BadInternalError; }
        }
        await SendResponseAsync(c, requestId, handle, UaIds.WriteResponse, w =>
        {
            w.WriteStatusCodeArray(results);
            w.WriteInt32(-1);
        }, ct).ConfigureAwait(false);
    }

    private async Task BrowseAsync(Connection c, Session session, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        r.ReadNodeId(); r.ReadDateTime(); r.ReadUInt32();         // view
        uint requested = r.ReadUInt32();
        var descs = r.ReadArray(static x => (Node: x.ReadNodeId(), Dir: (UaBrowseDirection)x.ReadInt32(), Ref: x.ReadNodeId(), Sub: x.ReadBoolean(), Mask: x.ReadUInt32(), Result: x.ReadUInt32()), 8);
        if (descs is null || descs.Length == 0) { await SendFaultAsync(c, requestId, handle, StatusCode.BadNothingToDo, ct).ConfigureAwait(false); return; }
        uint max = requested == 0 ? MaxReferencesPerNode : Math.Min(requested, MaxReferencesPerNode == 0 ? uint.MaxValue : MaxReferencesPerNode);
        var results = new (StatusCode Status, byte[]? Cp, List<ReferenceDescription> Refs)[descs.Length];
        for (int i = 0; i < descs.Length; i++)
        {
            var d = descs[i];
            var refs = AddressSpace.Browse(d.Node, d.Dir, d.Ref, d.Sub, d.Mask);
            results[i] = refs is null ? (StatusCode.BadNodeIdUnknown, null, []) : session.Page(refs, max);
        }
        await SendBrowseResultsAsync(c, requestId, handle, UaIds.BrowseResponse, results, ct).ConfigureAwait(false);
    }

    private async Task BrowseNextAsync(Connection c, Session session, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        bool release = r.ReadBoolean();
        var cps = r.ReadArray(static x => x.ReadByteString(), 4);
        if (cps is null || cps.Length == 0) { await SendFaultAsync(c, requestId, handle, StatusCode.BadNothingToDo, ct).ConfigureAwait(false); return; }
        var results = new (StatusCode Status, byte[]? Cp, List<ReferenceDescription> Refs)[cps.Length];
        for (int i = 0; i < cps.Length; i++) results[i] = session.Continue(cps[i], release);
        await SendBrowseResultsAsync(c, requestId, handle, UaIds.BrowseNextResponse, results, ct).ConfigureAwait(false);
    }

    private static Task SendBrowseResultsAsync(Connection c, uint requestId, uint handle, uint type,
        (StatusCode Status, byte[]? Cp, List<ReferenceDescription> Refs)[] results, CancellationToken ct) =>
        SendResponseAsync(c, requestId, handle, type, w =>
        {
            w.WriteArray(results, static (x, res) =>
            {
                x.WriteStatusCode(res.Status);
                x.WriteByteString(res.Cp);
                x.WriteArray(res.Refs, WriteReference);
            });
            w.WriteInt32(-1);
        }, ct);

    // ============================== subscriptions ==============================

    private async Task CreateSubscriptionAsync(Connection c, Session session, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        double interval = Math.Max(r.ReadDouble(), MinPublishingInterval.TotalMilliseconds);
        uint lifetime = r.ReadUInt32();
        uint keepAlive = Math.Max(1, r.ReadUInt32());
        lifetime = Math.Max(lifetime, keepAlive * 3);
        r.ReadUInt32();
        bool enabled = r.ReadBoolean();
        r.ReadByte();
        var sub = new Subscription(session, (uint)Interlocked.Increment(ref _subscriptionId), interval, keepAlive, lifetime) { PublishingEnabled = enabled };
        session.AddSubscription(sub);
        sub.Start();
        await SendResponseAsync(c, requestId, handle, UaIds.CreateSubscriptionResponse, w =>
        {
            w.WriteUInt32(sub.Id);
            w.WriteDouble(interval);
            w.WriteUInt32(lifetime);
            w.WriteUInt32(keepAlive);
        }, ct).ConfigureAwait(false);
    }

    private async Task DeleteSubscriptionsAsync(Connection c, Session session, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        var ids = r.ReadUInt32Array() ?? [];
        var results = new StatusCode[ids.Length];
        for (int i = 0; i < ids.Length; i++) results[i] = session.RemoveSubscription(ids[i]) ? StatusCode.Good : StatusCode.BadSubscriptionIdInvalid;
        await SendResponseAsync(c, requestId, handle, UaIds.DeleteSubscriptionsResponse, w => { w.WriteStatusCodeArray(results); w.WriteInt32(-1); }, ct).ConfigureAwait(false);
    }

    private async Task CreateMonitoredItemsAsync(Connection c, Session session, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        uint subId = r.ReadUInt32();
        r.ReadInt32();
        var items = r.ReadArray(static x =>
        {
            var rv = ReadReadValueId(x);
            x.ReadInt32();                       // monitoring mode
            uint clientHandle = x.ReadUInt32();
            double sampling = x.ReadDouble();
            x.ReadExtensionObject();             // filter (ignored: any change is reported)
            x.ReadUInt32(); x.ReadBoolean();
            return (rv, clientHandle, sampling);
        }, 16);
        var sub = session.GetSubscription(subId);
        if (sub is null) { await SendFaultAsync(c, requestId, handle, StatusCode.BadSubscriptionIdInvalid, ct).ConfigureAwait(false); return; }
        if (items is null || items.Length == 0) { await SendFaultAsync(c, requestId, handle, StatusCode.BadNothingToDo, ct).ConfigureAwait(false); return; }
        var results = new (StatusCode Status, uint Id)[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            var (rv, ch, _) = items[i];
            var probe = AddressSpace.Read(rv.NodeId, rv.AttributeId);
            if (probe.Status.Code is 0x80340000 or 0x80350000) { results[i] = (probe.Status, 0); continue; }
            uint id = (uint)Interlocked.Increment(ref _monitoredItemId);
            sub.AddItem(new MonitoredItem(id, ch, rv));
            results[i] = (StatusCode.Good, id);
        }
        await SendResponseAsync(c, requestId, handle, UaIds.CreateMonitoredItemsResponse, w =>
        {
            w.WriteArray(results, (x, res) =>
            {
                x.WriteStatusCode(res.Status);
                x.WriteUInt32(res.Id);
                x.WriteDouble(sub.IntervalMs);
                x.WriteUInt32(1);
                x.WriteExtensionObject((ExtensionObject?)null);
            });
            w.WriteInt32(-1);
        }, ct).ConfigureAwait(false);
    }

    private async Task DeleteMonitoredItemsAsync(Connection c, Session session, uint requestId, uint handle, UaBinaryReader r, CancellationToken ct)
    {
        uint subId = r.ReadUInt32();
        var ids = r.ReadUInt32Array() ?? [];
        var sub = session.GetSubscription(subId);
        if (sub is null) { await SendFaultAsync(c, requestId, handle, StatusCode.BadSubscriptionIdInvalid, ct).ConfigureAwait(false); return; }
        var results = new StatusCode[ids.Length];
        for (int i = 0; i < ids.Length; i++) results[i] = sub.RemoveItem(ids[i]) ? StatusCode.Good : StatusCode.BadMonitoredItemIdInvalid;
        await SendResponseAsync(c, requestId, handle, UaIds.DeleteMonitoredItemsResponse, w => { w.WriteStatusCodeArray(results); w.WriteInt32(-1); }, ct).ConfigureAwait(false);
    }

    private async Task PublishAsync(Connection c, Session session, uint requestId, RequestHeader hdr, UaBinaryReader r, CancellationToken ct)
    {
        var acks = r.ReadArray(static x => (Sub: x.ReadUInt32(), Seq: x.ReadUInt32()), 8) ?? [];
        var ackResults = new StatusCode[acks.Length];
        for (int i = 0; i < acks.Length; i++) ackResults[i] = session.GetSubscription(acks[i].Sub) is null ? StatusCode.BadSubscriptionIdInvalid : StatusCode.Good;
        if (!session.HasSubscriptions) { await SendFaultAsync(c, requestId, hdr.RequestHandle, StatusCode.BadNoSubscription, ct).ConfigureAwait(false); return; }
        if (!session.EnqueuePublish(new PendingPublish(c, requestId, hdr.RequestHandle, ackResults)))
        {
            await SendFaultAsync(c, requestId, hdr.RequestHandle, StatusCode.BadTooManyPublishRequests, ct).ConfigureAwait(false);
            return;
        }
        await session.ServeReadySubscriptionsAsync().ConfigureAwait(false);
    }

    private async Task HousekeepingAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                foreach (var s in _sessions.Values)
                    if (s.IsExpired) CloseSession(s);
        }
        catch (OperationCanceledException) { }
    }

    // ============================== session state ==============================

    private sealed record PendingPublish(Connection Connection, uint RequestId, uint RequestHandle, StatusCode[] AckResults);

    private sealed class MonitoredItem(uint id, uint clientHandle, ReadValueId item)
    {
        public uint Id { get; } = id;
        public uint ClientHandle { get; } = clientHandle;
        public ReadValueId Item { get; } = item;
        public DataValue? Last;
    }

    private sealed class Session(OpcUaTcpServer server, NodeId sessionId, NodeId authToken, string name, TimeSpan timeout)
    {
        private readonly Dictionary<uint, Subscription> _subs = [];
        private readonly Queue<PendingPublish> _publish = new();
        private readonly Dictionary<string, List<ReferenceDescription>> _continuations = new(StringComparer.Ordinal);
        private long _lastActivity = Environment.TickCount64;

        public OpcUaTcpServer Server { get; } = server;
        public NodeId SessionId { get; } = sessionId;
        public NodeId AuthenticationToken { get; } = authToken;
        public string Name { get; } = name;
        public bool Activated;
        public bool Closed;
        public Connection? Connection;
        public object Gate => _subs;

        public void Touch() => Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
        public bool IsExpired => Environment.TickCount64 - Interlocked.Read(ref _lastActivity) > timeout.TotalMilliseconds;
        public bool HasSubscriptions { get { lock (Gate) return _subs.Count > 0; } }

        public void AddSubscription(Subscription s) { lock (Gate) _subs[s.Id] = s; }
        public Subscription? GetSubscription(uint id) { lock (Gate) return _subs.GetValueOrDefault(id); }

        public bool RemoveSubscription(uint id)
        {
            Subscription? s;
            lock (Gate) { if (!_subs.Remove(id, out s)) return false; }
            s.Stop();
            return true;
        }

        public bool EnqueuePublish(PendingPublish p)
        {
            lock (Gate)
            {
                if (_publish.Count >= 16) return false;
                _publish.Enqueue(p);
                return true;
            }
        }

        public bool TryDequeuePublish(out PendingPublish p)
        {
            lock (Gate)
            {
                while (_publish.TryDequeue(out p!))
                    if (p.Connection.Conn.Tcp.Connected) return true;
                return false;
            }
        }

        public void DropPublishRequests(Connection c)
        {
            lock (Gate)
            {
                var keep = _publish.Where(p => p.Connection != c).ToList();
                _publish.Clear();
                foreach (var p in keep) _publish.Enqueue(p);
            }
        }

        public async Task ServeReadySubscriptionsAsync()
        {
            Subscription[] subs;
            lock (Gate) subs = [.. _subs.Values];
            foreach (var s in subs) await s.TryPublishQueuedAsync().ConfigureAwait(false);
        }

        public (StatusCode, byte[]?, List<ReferenceDescription>) Page(List<ReferenceDescription> refs, uint max)
        {
            if (max == 0 || refs.Count <= max) return (StatusCode.Good, null, refs);
            var cp = RandomNumberGenerator.GetBytes(16);
            lock (_continuations)
            {
                if (_continuations.Count > 64) _continuations.Clear();
                _continuations[Convert.ToHexString(cp)] = refs.GetRange((int)max, refs.Count - (int)max);
            }
            _pageSize = max;
            return (StatusCode.Good, cp, refs.GetRange(0, (int)max));
        }

        private uint _pageSize;

        public (StatusCode, byte[]?, List<ReferenceDescription>) Continue(byte[]? cp, bool release)
        {
            List<ReferenceDescription>? rest;
            lock (_continuations)
            {
                if (cp is null || !_continuations.Remove(Convert.ToHexString(cp), out rest)) return (StatusCode.BadContinuationPointInvalid, null, []);
            }
            if (release) return (StatusCode.Good, null, []);
            return Page(rest, _pageSize);
        }

        public void Close()
        {
            Closed = true;
            Subscription[] subs;
            lock (Gate) { subs = [.. _subs.Values]; _subs.Clear(); _publish.Clear(); }
            foreach (var s in subs) s.Stop();
        }
    }

    private sealed class Subscription(Session session, uint id, double intervalMs, uint maxKeepAlive, uint lifetime)
    {
        private readonly Dictionary<uint, MonitoredItem> _items = [];
        private readonly List<(uint Handle, DataValue Value)> _queue = [];
        private readonly CancellationTokenSource _cts = new();
        private readonly SemaphoreSlim _publishLock = new(1, 1);
        private uint _nextSeq = 1;
        private uint _keepAliveCounter, _lifetimeCounter;
        private bool _keepAliveDue = true;

        public uint Id { get; } = id;
        public double IntervalMs { get; } = intervalMs;
        public bool PublishingEnabled { get; init; } = true;

        public void AddItem(MonitoredItem m) { lock (_items) _items[m.Id] = m; }
        public bool RemoveItem(uint id) { lock (_items) return _items.Remove(id); }

        public void Start() => _ = RunAsync(_cts.Token);
        public void Stop() { try { _cts.Cancel(); } catch (ObjectDisposedException) { } }

        private async Task RunAsync(CancellationToken ct)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(IntervalMs));
            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    Sample();
                    bool hasData;
                    lock (_queue) hasData = _queue.Count > 0 && PublishingEnabled;
                    if (!hasData && ++_keepAliveCounter < maxKeepAlive) continue;
                    if (!hasData) _keepAliveDue = true;
                    if (!await TryPublishQueuedAsync().ConfigureAwait(false))
                    {
                        if (++_lifetimeCounter > lifetime) { session.RemoveSubscription(Id); break; }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* connection failure while publishing: the session/housekeeping cleans up */ }
        }

        private void Sample()
        {
            MonitoredItem[] items;
            lock (_items) items = [.. _items.Values];
            foreach (var m in items)
            {
                var dv = session.Server.AddressSpace.Read(m.Item.NodeId, m.Item.AttributeId);
                if (m.Last is { } last && last.Status == dv.Status && Variant.ValueEquals(last.Value, dv.Value)) continue;
                m.Last = dv;
                lock (_queue) _queue.Add((m.ClientHandle, dv));
            }
        }

        /// <summary>Send queued notifications (or a due keep-alive) if a Publish request is available.</summary>
        public async Task<bool> TryPublishQueuedAsync()
        {
            await _publishLock.WaitAsync().ConfigureAwait(false);
            try
            {
                List<(uint Handle, DataValue Value)> batch;
                bool more;
                lock (_queue)
                {
                    if (_queue.Count == 0 && !_keepAliveDue) return true;
                    if (!session.TryDequeuePublish(out var pending)) return false;
                    int take = Math.Min(_queue.Count, Math.Max(1, session.Server.MaxNotificationsPerPublish));
                    batch = _queue.GetRange(0, take);
                    _queue.RemoveRange(0, take);
                    more = _queue.Count > 0;
                    _keepAliveDue = false;
                    _keepAliveCounter = 0;
                    _lifetimeCounter = 0;
                    _pendingToSend = pending;
                }
                var p = _pendingToSend!;
                uint seq = batch.Count > 0 ? _nextSeq++ : _nextSeq;
                await SendResponseAsync(p.Connection, p.RequestId, p.RequestHandle, UaIds.PublishResponse, w =>
                {
                    w.WriteUInt32(Id);
                    w.WriteInt32(0);                     // availableSequenceNumbers (no retransmission queue)
                    w.WriteBoolean(more);
                    w.WriteUInt32(seq);
                    w.WriteDateTime(DateTime.UtcNow);
                    if (batch.Count == 0) w.WriteInt32(0);
                    else
                    {
                        w.WriteInt32(1);
                        w.WriteExtensionObject(UaIds.DataChangeNotification, b =>
                        {
                            b.WriteArray(batch, static (x, n) => { x.WriteUInt32(n.Handle); x.WriteDataValue(n.Value); });
                            b.WriteInt32(-1);
                        });
                    }
                    w.WriteStatusCodeArray(p.AckResults);
                    w.WriteInt32(-1);
                }, CancellationToken.None, 128 + 32 * batch.Count).ConfigureAwait(false);
                if (more) _keepAliveDue = false;
                return true;
            }
            finally { _publishLock.Release(); }
        }

        private PendingPublish? _pendingToSend;
    }
}
