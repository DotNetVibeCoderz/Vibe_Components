using System.Collections.Concurrent;
using System.Net.Sockets;
using static OilGas.SCADA.OpcUa.UaServiceCodec;

namespace OilGas.SCADA.OpcUa;

/// <summary>A monitored item created through <see cref="OpcUaTcpClient"/>; dispose to delete it on the server.</summary>
public sealed class OpcUaMonitoredItem : IDisposable, IAsyncDisposable
{
    private readonly OpcUaTcpClient _client;
    internal TaskCompletionSource Created = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal OpcUaMonitoredItem(OpcUaTcpClient client, NodeId node, TimeSpan samplingInterval, uint clientHandle, Action<NodeId, DataValue> callback)
    {
        _client = client;
        NodeId = node;
        SamplingInterval = samplingInterval;
        ClientHandle = clientHandle;
        Callback = callback;
    }

    public NodeId NodeId { get; }
    public TimeSpan SamplingInterval { get; }
    public uint ClientHandle { get; }
    /// <summary>Server-assigned id (0 until created).</summary>
    public uint MonitoredItemId { get; internal set; }
    public uint SubscriptionId { get; internal set; }
    /// <summary>Result of CreateMonitoredItems (Bad when the node is unknown).</summary>
    public StatusCode Status { get; internal set; } = StatusCode.BadNotConnected;
    /// <summary>Completes once the item exists on the server (immediately re-armed on reconnect).</summary>
    public Task Ready => Created.Task;
    internal Action<NodeId, DataValue> Callback { get; }
    internal bool Disposed;

    public void Dispose() => _ = DisposeAsync().AsTask().ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    public ValueTask DisposeAsync()
    {
        if (Disposed) return ValueTask.CompletedTask;
        Disposed = true;
        return _client.RemoveItemAsync(this);
    }
}

/// <summary>
/// Native OPC UA client over UA TCP binary (IEC 62541-6): Hello/Acknowledge, OpenSecureChannel (SecurityPolicy None,
/// MessageSecurityMode None, with token renewal), CreateSession/ActivateSession (anonymous), Read, Write,
/// Browse/BrowseNext, GetEndpoints, CreateSubscription/CreateMonitoredItems/DeleteMonitoredItems with a Publish loop,
/// CloseSession and CloseSecureChannel. Large requests/responses are chunked and re-assembled; ServiceFaults raise
/// <see cref="OpcUaServiceException"/>. No signing/encryption or user/certificate identity yet.
/// </summary>
public sealed class OpcUaTcpClient : IOpcUaClient
{
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<UaIncoming>> _pending = new();
    private readonly ConcurrentDictionary<uint, OpcUaMonitoredItem> _items = new();
    private readonly ConcurrentQueue<(uint Sub, uint Seq)> _acks = new();
    private readonly Dictionary<long, (uint Id, double RevisedMs)> _subscriptions = [];
    private readonly SemaphoreSlim _subLock = new(1, 1);
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private UaTcpConnection? _conn;
    private CancellationTokenSource? _cts;
    private Task? _receiveLoop, _keepAliveLoop;
    private readonly List<Task> _publishLoops = [];
    private NodeId _authToken = NodeId.Null;
    private int _requestId, _requestHandle, _clientHandle;
    private long _lastActivity;
    private DateTime _tokenExpiry;
    private uint _tokenLifetimeMs;

    public OpcUaTcpClient(string endpointUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointUrl);
        if (!endpointUrl.StartsWith("opc.tcp://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Endpoint URL must start with opc.tcp://", nameof(endpointUrl));
        EndpointUrl = endpointUrl;
    }

    public string EndpointUrl { get; }
    public bool IsConnected { get; private set; }
    public string SessionName { get; init; } = "OilGas.Net session";
    public string ApplicationUri { get; init; } = "urn:OilGas.Net:OpcUaTcpClient";
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan RequestedSessionTimeout { get; init; } = TimeSpan.FromMinutes(1);
    /// <summary>Requested secure-channel token lifetime (renewed at 75 %).</summary>
    public TimeSpan RequestedChannelLifetime { get; init; } = TimeSpan.FromHours(1);
    /// <summary>Our receive buffer (max chunk we accept; ≥ 8192).</summary>
    public int ReceiveBufferSize { get; init; } = 65535;
    /// <summary>Requested send buffer (max chunk we send; revised by the server).</summary>
    public int SendBufferSize { get; init; } = 65535;
    public uint MaxMessageSize { get; init; } = 64 * 1024 * 1024;
    public uint MaxChunkCount { get; init; } = 0;
    /// <summary>Max references per node per Browse call (0 = server decides); continuation points are followed automatically.</summary>
    public uint MaxReferencesPerNode { get; init; }
    /// <summary>Outstanding Publish requests kept at the server while subscriptions exist.</summary>
    public int PublishRequestCount { get; init; } = 2;

    public NodeId SessionId { get; private set; } = NodeId.Null;
    public TimeSpan RevisedSessionTimeout { get; private set; }
    public uint SecureChannelId => _conn?.ChannelId ?? 0;
    /// <summary>Negotiated max chunk size in each direction.</summary>
    public (int Send, int Receive) NegotiatedBufferSizes => _conn is null ? default : (_conn.SendBufferSize, _conn.ReceiveBufferSize);
    /// <summary>Endpoints returned by CreateSession.</summary>
    public IReadOnlyList<EndpointDescription> ServerEndpoints { get; private set; } = [];

    /// <summary>Raised when the connection drops unexpectedly.</summary>
    public event Action<Exception?>? ConnectionLost;

    private uint NextRequestId() { while (true) { uint id = (uint)Interlocked.Increment(ref _requestId); if (id != 0) return id; } }
    private uint NextHandle() => (uint)Interlocked.Increment(ref _requestHandle);

    // ======================= connection =======================

    public async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsConnected) return;
            await OpenChannelAsync(ct).ConfigureAwait(false);
            try
            {
                await CreateAndActivateSessionAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await CloseTransportAsync().ConfigureAwait(false);
                throw;
            }
            IsConnected = true;
            var token = _cts!.Token;
            _keepAliveLoop = KeepAliveLoopAsync(token);
            foreach (var item in _items.Values)
                if (!item.Disposed) _ = CreateItemSafeAsync(item);
        }
        finally { _connectLock.Release(); }
    }

    /// <summary>Open the TCP connection + secure channel only (enough for <see cref="GetEndpointsAsync"/>).</summary>
    private async Task OpenChannelAsync(CancellationToken ct)
    {
        var uri = new Uri(EndpointUrl);
        int port = uri.Port > 0 ? uri.Port : 4840;
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(uri.Host, port, ct).ConfigureAwait(false);
        }
        catch { tcp.Dispose(); throw; }
        var conn = new UaTcpConnection(tcp) { ReceiveBufferSize = Math.Max(UaMsg.MinBufferSize, ReceiveBufferSize), MaxReceiveMessageSize = MaxMessageSize, MaxReceiveChunkCount = MaxChunkCount };
        _conn = conn;
        _cts = new CancellationTokenSource();
        try
        {
            await conn.WriteRawAsync(UaTcpConnection.EncodeHello((uint)conn.ReceiveBufferSize, (uint)Math.Max(UaMsg.MinBufferSize, SendBufferSize), MaxMessageSize, MaxChunkCount, EndpointUrl), ct).ConfigureAwait(false);
            var ack = await conn.ReceiveAsync(ct).AsTask().WaitAsync(RequestTimeout, ct).ConfigureAwait(false);
            var r = new UaBinaryReader(ack.Body);
            if (ack.MessageType == UaMsg.Err) throw new OpcUaServiceException(r.ReadStatusCode(), "Server rejected Hello: " + r.ReadString());
            if (ack.MessageType != UaMsg.Ack) throw new OpcUaServiceException(StatusCode.BadTcpMessageTypeInvalid, "Expected Acknowledge");
            r.ReadUInt32();                                   // protocol version
            uint srvRecv = r.ReadUInt32(), srvSend = r.ReadUInt32(), srvMaxMsg = r.ReadUInt32(), srvMaxChunks = r.ReadUInt32();
            conn.SendBufferSize = (int)Math.Min(srvRecv, (uint)Math.Max(UaMsg.MinBufferSize, SendBufferSize));
            conn.ReceiveBufferSize = (int)Math.Min(srvSend, (uint)conn.ReceiveBufferSize);
            conn.MaxSendMessageSize = srvMaxMsg;
            conn.MaxSendChunkCount = srvMaxChunks;
            _receiveLoop = ReceiveLoopAsync(conn, _cts.Token);
            await OpenSecureChannelAsync(renew: false, ct).ConfigureAwait(false);
        }
        catch
        {
            await CloseTransportAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task OpenSecureChannelAsync(bool renew, CancellationToken ct)
    {
        var conn = _conn ?? throw new InvalidOperationException("Not connected.");
        var w = Begin(UaIds.OpenSecureChannelRequest);
        WriteRequestHeader(w, NodeId.Null, NextHandle(), (uint)RequestTimeout.TotalMilliseconds);
        w.WriteUInt32(UaMsg.ProtocolVersion);
        w.WriteInt32(renew ? 1 : 0);                 // RequestType Issue/Renew
        w.WriteInt32((int)UaMessageSecurityMode.None);
        w.WriteByteString((byte[]?)null);            // clientNonce
        w.WriteUInt32((uint)Math.Clamp(RequestedChannelLifetime.TotalMilliseconds, 10_000, uint.MaxValue));
        uint reqId = NextRequestId();
        var tcs = new TaskCompletionSource<UaIncoming>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[reqId] = tcs;
        try
        {
            await conn.SendOpenAsync(reqId, w.WrittenMemory, ct).ConfigureAwait(false);
            var msg = await tcs.Task.WaitAsync(RequestTimeout, ct).ConfigureAwait(false);
            var r = ParseResponse(msg, UaIds.OpenSecureChannelResponse);
            r.ReadUInt32();                          // server protocol version
            uint channelId = r.ReadUInt32(), tokenId = r.ReadUInt32();
            r.ReadDateTime();
            _tokenLifetimeMs = r.ReadUInt32();
            r.ReadByteString();
            conn.ChannelId = channelId;
            conn.TokenId = tokenId;
            _tokenExpiry = DateTime.UtcNow.AddMilliseconds(_tokenLifetimeMs);
        }
        catch (TimeoutException) { throw new OpcUaServiceException(StatusCode.BadTimeout, "OpenSecureChannel timed out"); }
        finally { _pending.TryRemove(reqId, out _); }
    }

    private async Task CreateAndActivateSessionAsync(CancellationToken ct)
    {
        var r = await SendRequestAsync(UaIds.CreateSessionRequest, w =>
        {
            WriteApplicationDescription(w, new ApplicationDescription(ApplicationUri, "urn:OilGas.Net", new LocalizedText("OilGas.Net OPC UA client"), 1));
            w.WriteString(null);                     // serverUri
            w.WriteString(EndpointUrl);
            w.WriteString(SessionName);
            w.WriteByteString(new byte[32]);         // clientNonce (unused with policy None)
            w.WriteByteString((byte[]?)null);        // clientCertificate
            w.WriteDouble(RequestedSessionTimeout.TotalMilliseconds);
            w.WriteUInt32(MaxMessageSize);
        }, ct).ConfigureAwait(false);
        SessionId = r.ReadNodeId();
        _authToken = r.ReadNodeId();
        RevisedSessionTimeout = TimeSpan.FromMilliseconds(r.ReadDouble());
        r.ReadByteString();                          // serverNonce
        r.ReadByteString();                          // serverCertificate
        ServerEndpoints = r.ReadArray(ReadEndpoint) ?? [];
        // serverSoftwareCertificates, serverSignature, maxRequestMessageSize ignored

        string policyId = "anonymous";
        foreach (var ep in ServerEndpoints)
            if (ep.SecurityMode == UaMessageSecurityMode.None)
                foreach (var p in ep.UserIdentityTokens)
                    if (p.TokenType == UaUserTokenType.Anonymous) { policyId = p.PolicyId; goto found; }
        found:
        await SendRequestAsync(UaIds.ActivateSessionRequest, w =>
        {
            w.WriteString(null); w.WriteByteString((byte[]?)null);   // clientSignature
            w.WriteInt32(-1);                                       // clientSoftwareCertificates
            w.WriteStringArray(["en"]);                             // localeIds
            w.WriteExtensionObject(UaIds.AnonymousIdentityToken, b => b.WriteString(policyId));
            w.WriteString(null); w.WriteByteString((byte[]?)null);   // userTokenSignature
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Retrieve the server endpoints (works before or after <see cref="ConnectAsync"/>).</summary>
    public async ValueTask<IReadOnlyList<EndpointDescription>> GetEndpointsAsync(CancellationToken ct = default)
    {
        bool temporary = _conn is null;
        if (temporary) await OpenChannelAsync(ct).ConfigureAwait(false);
        try
        {
            var r = await SendRequestAsync(UaIds.GetEndpointsRequest, w =>
            {
                w.WriteString(EndpointUrl);
                w.WriteInt32(-1);
                w.WriteInt32(-1);
            }, ct).ConfigureAwait(false);
            return r.ReadArray(ReadEndpoint) ?? [];
        }
        finally
        {
            if (temporary) await CloseChannelAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisconnectAsync(CancellationToken ct = default)
    {
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsConnected)
            {
                try
                {
                    await SendRequestAsync(UaIds.CloseSessionRequest, w => w.WriteBoolean(true), ct, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch (Exception) { /* best effort */ }
            }
            IsConnected = false;
            await CloseChannelAsync().ConfigureAwait(false);
        }
        finally { _connectLock.Release(); }
    }

    private async Task CloseChannelAsync()
    {
        var conn = _conn;
        if (conn is not null)
        {
            try
            {
                var w = Begin(UaIds.CloseSecureChannelRequest);
                WriteRequestHeader(w, _authToken, NextHandle(), 0);
                await conn.SendSymmetricAsync(UaMsg.Clo, NextRequestId(), w.WrittenMemory, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception) { /* channel may already be gone */ }
        }
        await CloseTransportAsync().ConfigureAwait(false);
    }

    private async Task CloseTransportAsync()
    {
        IsConnected = false;
        _cts?.Cancel();
        var conn = _conn;
        _conn = null;
        if (conn is not null) await conn.DisposeAsync().ConfigureAwait(false);
        foreach (var p in _pending.Values) p.TrySetException(new OpcUaServiceException(StatusCode.BadNotConnected, "Connection closed"));
        var tasks = new List<Task>(_publishLoops);
        if (_receiveLoop is not null) tasks.Add(_receiveLoop);
        if (_keepAliveLoop is not null) tasks.Add(_keepAliveLoop);
        foreach (var t in tasks) { try { await t.ConfigureAwait(false); } catch { } }
        _publishLoops.Clear();
        _receiveLoop = _keepAliveLoop = null;
        _cts?.Dispose();
        _cts = null;
        _authToken = NodeId.Null;
        lock (_subscriptions) _subscriptions.Clear();
        while (_acks.TryDequeue(out _)) { }
        foreach (var item in _items.Values)
        {
            item.MonitoredItemId = 0;
            item.SubscriptionId = 0;
            item.Status = StatusCode.BadNotConnected;
            if (item.Created.Task.IsCompleted) item.Created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private async Task ReceiveLoopAsync(UaTcpConnection conn, CancellationToken ct)
    {
        Exception? error = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var msg = await conn.ReceiveAsync(ct).ConfigureAwait(false);
                if (msg.MessageType == UaMsg.Err)
                {
                    var r = new UaBinaryReader(msg.Body);
                    error = new OpcUaServiceException(r.ReadStatusCode(), "Server closed the channel: " + r.ReadString());
                    break;
                }
                if (msg.MessageType is UaMsg.Msg or UaMsg.Opn && _pending.TryGetValue(msg.RequestId, out var tcs))
                    tcs.TrySetResult(msg);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex; }
        if (ct.IsCancellationRequested) return;
        bool was = IsConnected;
        IsConnected = false;
        var fault = error ?? new IOException("Connection closed by server.");
        foreach (var p in _pending.Values) p.TrySetException(fault);
        if (was) { try { ConnectionLost?.Invoke(error); } catch { } }
    }

    private async Task KeepAliveLoopAsync(CancellationToken ct)
    {
        var period = TimeSpan.FromMilliseconds(Math.Clamp(RevisedSessionTimeout.TotalMilliseconds / 3, 200, 60_000));
        using var timer = new PeriodicTimer(period);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!IsConnected) continue;
                if (_tokenLifetimeMs > 0 && DateTime.UtcNow > _tokenExpiry.AddMilliseconds(-_tokenLifetimeMs * 0.25))
                    await OpenSecureChannelAsync(renew: true, ct).ConfigureAwait(false);
                if (Environment.TickCount64 - Interlocked.Read(ref _lastActivity) >= period.TotalMilliseconds)
                    await ReadAsync(NodeId.Numeric(0, UaIds.Server_ServerStatus_CurrentTime), ct).ConfigureAwait(false);
            }
        }
        catch (Exception) { /* ends on disconnect */ }
    }

    // ======================= request plumbing =======================

    private async Task<UaBinaryReader> SendRequestAsync(uint requestType, Action<UaBinaryWriter> body, CancellationToken ct, TimeSpan? timeout = null)
    {
        var conn = _conn ?? throw new OpcUaServiceException(StatusCode.BadNotConnected, "OPC UA client is not connected");
        var to = timeout ?? RequestTimeout;
        var w = Begin(requestType);
        WriteRequestHeader(w, _authToken, NextHandle(), to == Timeout.InfiniteTimeSpan ? 0 : (uint)to.TotalMilliseconds);
        body(w);
        uint reqId = NextRequestId();
        var tcs = new TaskCompletionSource<UaIncoming>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[reqId] = tcs;
        try
        {
            await conn.SendSymmetricAsync(UaMsg.Msg, reqId, w.WrittenMemory, ct).ConfigureAwait(false);
            var msg = to == Timeout.InfiniteTimeSpan
                ? await tcs.Task.WaitAsync(ct).ConfigureAwait(false)
                : await tcs.Task.WaitAsync(to, ct).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
            return ParseResponse(msg, requestType + 3);
        }
        catch (TimeoutException) { throw new OpcUaServiceException(StatusCode.BadTimeout, $"Request {requestType} timed out"); }
        finally { _pending.TryRemove(reqId, out _); }
    }

    private static UaBinaryReader ParseResponse(UaIncoming msg, uint expectedType)
    {
        var r = new UaBinaryReader(msg.Body);
        if (msg.Aborted) throw new OpcUaServiceException(r.ReadStatusCode(), "Server aborted the response: " + r.ReadString());
        var type = r.ReadNodeId();
        uint id = type.IdType == NodeIdType.Numeric ? type.NumericId : 0;
        if (id == UaIds.ServiceFault)
        {
            var (_, fault) = ReadResponseHeader(r);
            throw new OpcUaServiceException(fault, "ServiceFault");
        }
        if (id != expectedType) throw new OpcUaServiceException(new StatusCode(0x80090000), $"Unexpected response type {type}");
        var (_, result) = ReadResponseHeader(r);
        if (result.IsBad) throw new OpcUaServiceException(result, "Service failed");
        return r;
    }

    private void EnsureConnected()
    {
        if (!IsConnected) throw new InvalidOperationException("OPC UA client is not connected.");
    }

    // ======================= Read / Write =======================

    public async ValueTask<DataValue> ReadAsync(NodeId node, CancellationToken ct = default) =>
        (await ReadAttributesAsync([new ReadValueId(node)], UaTimestampsToReturn.Both, ct).ConfigureAwait(false))[0];

    public async ValueTask<IReadOnlyList<DataValue>> ReadManyAsync(IReadOnlyList<NodeId> nodes, CancellationToken ct = default)
    {
        var ids = new ReadValueId[nodes.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = new ReadValueId(nodes[i]);
        return await ReadAttributesAsync(ids, UaTimestampsToReturn.Both, ct).ConfigureAwait(false);
    }

    /// <summary>Read any attributes (Value, DisplayName, DataType, ...).</summary>
    public async ValueTask<IReadOnlyList<DataValue>> ReadAttributesAsync(IReadOnlyList<ReadValueId> nodes, UaTimestampsToReturn timestamps = UaTimestampsToReturn.Both, CancellationToken ct = default)
    {
        EnsureConnected();
        if (nodes.Count == 0) return [];
        var r = await SendRequestAsync(UaIds.ReadRequest, w =>
        {
            w.WriteDouble(0);                      // maxAge
            w.WriteInt32((int)timestamps);
            w.WriteArray(nodes, WriteReadValueId);
        }, ct).ConfigureAwait(false);
        var results = r.ReadArray(static x => x.ReadDataValue()) ?? [];
        if (results.Length != nodes.Count) throw new OpcUaServiceException(StatusCode.BadUnexpectedError, "Read returned a wrong number of results");
        return results;
    }

    public async ValueTask<StatusCode> WriteAsync(NodeId node, object value, CancellationToken ct = default)
    {
        if (!IsConnected) return StatusCode.BadNotConnected;
        return (await WriteManyAsync([new WriteValue(node, new DataValue(value, StatusCode.Good, default, default))], ct).ConfigureAwait(false))[0];
    }

    public async ValueTask<IReadOnlyList<StatusCode>> WriteManyAsync(IReadOnlyList<WriteValue> values, CancellationToken ct = default)
    {
        EnsureConnected();
        if (values.Count == 0) return [];
        var r = await SendRequestAsync(UaIds.WriteRequest, w => w.WriteArray(values, static (x, v) =>
        {
            x.WriteNodeId(v.NodeId);
            x.WriteUInt32((uint)v.AttributeId);
            x.WriteString(v.IndexRange);
            x.WriteDataValue(v.Value);
        }), ct).ConfigureAwait(false);
        return r.ReadStatusCodeArray() ?? [];
    }

    // ======================= Browse =======================

    public async ValueTask<IReadOnlyList<BrowseNode>> BrowseAsync(NodeId parent, CancellationToken ct = default)
    {
        var refs = await BrowseReferencesAsync(parent, ct: ct).ConfigureAwait(false);
        var list = new List<BrowseNode>(refs.Count);
        foreach (var d in refs) list.Add(new BrowseNode(d.NodeId.NodeId, d.BrowseName.Name ?? "", d.DisplayName.Text ?? d.BrowseName.Name ?? "", d.NodeClass));
        return list;
    }

    /// <summary>Browse the references of a node, following continuation points (BrowseNext) until complete.</summary>
    public async ValueTask<IReadOnlyList<ReferenceDescription>> BrowseReferencesAsync(NodeId node, UaBrowseDirection direction = UaBrowseDirection.Forward,
        NodeId? referenceTypeId = null, bool includeSubtypes = true, uint nodeClassMask = 0, CancellationToken ct = default)
    {
        EnsureConnected();
        var refType = referenceTypeId ?? NodeId.Numeric(0, UaIds.HierarchicalReferences);
        var r = await SendRequestAsync(UaIds.BrowseRequest, w =>
        {
            w.WriteNodeId(NodeId.Null); w.WriteDateTime(default); w.WriteUInt32(0);   // view
            w.WriteUInt32(MaxReferencesPerNode);
            w.WriteInt32(1);
            w.WriteNodeId(node);
            w.WriteInt32((int)direction);
            w.WriteNodeId(refType);
            w.WriteBoolean(includeSubtypes);
            w.WriteUInt32(nodeClassMask);
            w.WriteUInt32(0x3F);                                                 // resultMask: all
        }, ct).ConfigureAwait(false);
        var all = new List<ReferenceDescription>();
        var cp = ReadBrowseResult(r, all);
        while (cp is { Length: > 0 })
        {
            var cpLocal = cp;
            var rn = await SendRequestAsync(UaIds.BrowseNextRequest, w =>
            {
                w.WriteBoolean(false);
                w.WriteInt32(1);
                w.WriteByteString(cpLocal);
            }, ct).ConfigureAwait(false);
            cp = ReadBrowseResult(rn, all);
        }
        return all;
    }

    private static byte[]? ReadBrowseResult(UaBinaryReader r, List<ReferenceDescription> into)
    {
        int n = r.ReadInt32();
        if (n < 1) throw new OpcUaServiceException(StatusCode.BadUnexpectedError, "Browse returned no result");
        var status = r.ReadStatusCode();
        var cp = r.ReadByteString();
        var refs = r.ReadArray(ReadReference);
        if (status.IsBad) throw new OpcUaServiceException(status, "Browse failed");
        if (refs is not null) into.AddRange(refs);
        return cp;
    }

    // ======================= Subscriptions =======================

    public IDisposable Subscribe(NodeId node, TimeSpan samplingInterval, Action<NodeId, DataValue> onChange) =>
        SubscribeCore(node, samplingInterval, onChange);

    /// <summary>Create a monitored item and wait until the server confirmed it (when connected).</summary>
    public async ValueTask<OpcUaMonitoredItem> SubscribeAsync(NodeId node, TimeSpan samplingInterval, Action<NodeId, DataValue> onChange, CancellationToken ct = default)
    {
        var item = SubscribeCore(node, samplingInterval, onChange);
        if (IsConnected) await item.Ready.WaitAsync(RequestTimeout, ct).ConfigureAwait(false);
        return item;
    }

    private OpcUaMonitoredItem SubscribeCore(NodeId node, TimeSpan samplingInterval, Action<NodeId, DataValue> onChange)
    {
        ArgumentNullException.ThrowIfNull(onChange);
        var item = new OpcUaMonitoredItem(this, node, samplingInterval, (uint)Interlocked.Increment(ref _clientHandle), onChange);
        _items[item.ClientHandle] = item;
        if (IsConnected) _ = CreateItemSafeAsync(item);
        return item;
    }

    private async Task CreateItemSafeAsync(OpcUaMonitoredItem item)
    {
        try { await CreateItemAsync(item, _cts?.Token ?? CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { item.Status = ex is OpcUaServiceException se ? se.Status : StatusCode.BadCommunicationError; item.Created.TrySetException(ex); }
    }

    private async Task CreateItemAsync(OpcUaMonitoredItem item, CancellationToken ct)
    {
        uint subId = await GetSubscriptionAsync(item.SamplingInterval, ct).ConfigureAwait(false);
        var r = await SendRequestAsync(UaIds.CreateMonitoredItemsRequest, w =>
        {
            w.WriteUInt32(subId);
            w.WriteInt32((int)UaTimestampsToReturn.Both);
            w.WriteInt32(1);
            WriteReadValueId(w, new ReadValueId(item.NodeId));
            w.WriteInt32(2);                                   // MonitoringMode.Reporting
            w.WriteUInt32(item.ClientHandle);
            w.WriteDouble(item.SamplingInterval.TotalMilliseconds);
            w.WriteExtensionObject((ExtensionObject?)null);     // filter
            w.WriteUInt32(1);                                  // queueSize
            w.WriteBoolean(true);                              // discardOldest
        }, ct).ConfigureAwait(false);
        int n = r.ReadInt32();
        if (n < 1) throw new OpcUaServiceException(StatusCode.BadUnexpectedError, "CreateMonitoredItems returned no result");
        var status = r.ReadStatusCode();
        uint monId = r.ReadUInt32();
        r.ReadDouble(); r.ReadUInt32(); r.ReadExtensionObject();
        item.Status = status;
        if (status.IsBad) throw new OpcUaServiceException(status, $"CreateMonitoredItems for {item.NodeId} failed");
        item.MonitoredItemId = monId;
        item.SubscriptionId = subId;
        if (item.Disposed) { await DeleteItemOnServerAsync(item).ConfigureAwait(false); return; }
        item.Created.TrySetResult();
    }

    private async Task<uint> GetSubscriptionAsync(TimeSpan interval, CancellationToken ct)
    {
        long key = (long)Math.Max(1, interval.TotalMilliseconds);
        await _subLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_subscriptions) if (_subscriptions.TryGetValue(key, out var s)) return s.Id;
            var r = await SendRequestAsync(UaIds.CreateSubscriptionRequest, w =>
            {
                w.WriteDouble(key);
                w.WriteUInt32(300);                            // lifetimeCount
                w.WriteUInt32(10);                             // maxKeepAliveCount
                w.WriteUInt32(0);                              // maxNotificationsPerPublish
                w.WriteBoolean(true);
                w.WriteByte(0);
            }, ct).ConfigureAwait(false);
            uint id = r.ReadUInt32();
            double revised = r.ReadDouble();
            lock (_subscriptions) _subscriptions[key] = (id, revised);
            if (_publishLoops.Count == 0 && _cts is not null)
                for (int i = 0; i < Math.Max(1, PublishRequestCount); i++) _publishLoops.Add(PublishLoopAsync(_cts.Token));
            return id;
        }
        finally { _subLock.Release(); }
    }

    internal async ValueTask RemoveItemAsync(OpcUaMonitoredItem item)
    {
        _items.TryRemove(item.ClientHandle, out _);
        if (IsConnected && item.MonitoredItemId != 0)
        {
            try { await DeleteItemOnServerAsync(item).ConfigureAwait(false); }
            catch (Exception) { /* best effort */ }
        }
    }

    private async Task DeleteItemOnServerAsync(OpcUaMonitoredItem item)
    {
        uint sub = item.SubscriptionId, mon = item.MonitoredItemId;
        if (mon == 0) return;
        item.MonitoredItemId = 0;
        await SendRequestAsync(UaIds.DeleteMonitoredItemsRequest, w =>
        {
            w.WriteUInt32(sub);
            w.WriteUInt32Array([mon]);
        }, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task PublishLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var acks = new List<(uint Sub, uint Seq)>();
            while (acks.Count < 64 && _acks.TryDequeue(out var a)) acks.Add(a);
            try
            {
                var r = await SendRequestAsync(UaIds.PublishRequest, w => w.WriteArray(acks, static (x, a) => { x.WriteUInt32(a.Sub); x.WriteUInt32(a.Seq); }),
                    ct, Timeout.InfiniteTimeSpan).ConfigureAwait(false);
                ProcessPublishResponse(r);
            }
            catch (OperationCanceledException) { break; }
            catch (OpcUaServiceException ex) when (ex.Status.Code is 0x80790000 or 0x80780000 or 0x800A0000)
            {
                foreach (var a in acks) _acks.Enqueue(a);
                try { await Task.Delay(100, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
            catch (Exception)
            {
                if (!IsConnected || ct.IsCancellationRequested) break;
                try { await Task.Delay(200, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private void ProcessPublishResponse(UaBinaryReader r)
    {
        uint subId = r.ReadUInt32();
        r.ReadUInt32Array();                                   // availableSequenceNumbers
        r.ReadBoolean();                                       // moreNotifications
        uint seq = r.ReadUInt32();
        r.ReadDateTime();
        var data = r.ReadArray(static x => x.ReadExtensionObject()) ?? [];
        if (data.Length > 0) _acks.Enqueue((subId, seq));
        foreach (var eo in data)
        {
            if (eo.Body is null || eo.TypeId.IdType != NodeIdType.Numeric || eo.TypeId.NumericId != UaIds.DataChangeNotification) continue;
            var nr = new UaBinaryReader(eo.Body);
            int n = nr.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                uint handle = nr.ReadUInt32();
                var dv = nr.ReadDataValue();
                if (_items.TryGetValue(handle, out var item) && !item.Disposed)
                {
                    try { item.Callback(item.NodeId, dv); } catch { /* user callback errors must not stop publishing */ }
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        _items.Clear();
    }
}
