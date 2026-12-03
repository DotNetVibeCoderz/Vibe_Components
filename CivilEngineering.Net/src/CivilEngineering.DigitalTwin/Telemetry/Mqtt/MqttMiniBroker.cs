using System.Net;
using System.Net.Sockets;

namespace CivilEngineering.DigitalTwin.Telemetry.Mqtt;

/// <summary>
/// A minimal in-process MQTT 3.1.1 broker for development, demos and tests (loopback by default).
/// Supports CONNECT (with optional authentication), PUBLISH QoS 0/1 with PUBACK, retained messages,
/// SUBSCRIBE (granted QoS ≤ 1) / UNSUBSCRIBE, PINGREQ, DISCONNECT, last-will delivery and keep-alive
/// enforcement (1.5 × keep-alive, §3.1.2.10). Sessions are not persisted (every session is clean).
/// Not intended for production traffic.
/// </summary>
public sealed class MqttMiniBroker : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();
    private readonly List<Session> _sessions = [];
    private readonly Dictionary<string, TelemetryMessage> _retained = new(StringComparer.Ordinal);
    private Task? _acceptLoop;

    /// <summary>Creates a broker bound to <paramref name="address"/> (default loopback) and <paramref name="port"/> (0 = ephemeral).</summary>
    public MqttMiniBroker(int port = 0, IPAddress? address = null) => _listener = new TcpListener(address ?? IPAddress.Loopback, port);

    /// <summary>Optional credential check; return false to refuse with <see cref="MqttConnectReturnCode.BadUserNameOrPassword"/>.</summary>
    public Func<string?, string?, bool>? Authenticate { get; init; }

    /// <summary>The bound TCP port (valid after <see cref="Start"/>).</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Number of connected clients.</summary>
    public int ClientCount { get { lock (_gate) return _sessions.Count; } }

    /// <summary>Number of PUBLISH packets received from clients.</summary>
    public long PublishCount => Interlocked.Read(ref _publishCount);
    private long _publishCount;

    /// <summary>Number of PINGREQ packets received.</summary>
    public long PingCount => Interlocked.Read(ref _pingCount);
    private long _pingCount;

    /// <summary>Starts listening and returns the broker for chaining.</summary>
    public MqttMiniBroker Start()
    {
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoopAsync);
        return this;
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var tcp = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                tcp.NoDelay = true;
                _ = Task.Run(() => HandleClientAsync(tcp));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }

    private async Task HandleClientAsync(TcpClient tcp)
    {
        using var _ = tcp;
        var stream = tcp.GetStream();
        Session? session = null;
        bool graceful = false;
        try
        {
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            var first = await MqttCodec.ReadPacketAsync(stream, connectTimeout.Token).ConfigureAwait(false);
            if (first is not { Type: MqttPacketType.Connect } connect) return; // §3.1: first packet must be CONNECT
            session = ParseConnect(connect, stream, out var code);
            if (code != MqttConnectReturnCode.Accepted)
            {
                await stream.WriteAsync(MqttCodec.ConnAck(false, code), _cts.Token).ConfigureAwait(false);
                return;
            }
            await session.SendAsync(MqttCodec.ConnAck(false, MqttConnectReturnCode.Accepted), _cts.Token).ConfigureAwait(false);
            lock (_gate)
            {
                // §3.1.4: a second connection with the same client id disconnects the existing one.
                foreach (var s in _sessions.ToArray())
                    if (s.ClientId == session.ClientId) { s.Close(); _sessions.Remove(s); }
                _sessions.Add(session);
            }

            while (!_cts.IsCancellationRequested)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                if (session.KeepAliveSeconds > 0) idle.CancelAfter(TimeSpan.FromSeconds(session.KeepAliveSeconds * 1.5));
                var maybe = await MqttCodec.ReadPacketAsync(stream, idle.Token).ConfigureAwait(false);
                if (maybe is not { } p) break;
                switch (p.Type)
                {
                    case MqttPacketType.Publish:
                        {
                            Interlocked.Increment(ref _publishCount);
                            var msg = MqttCodec.ParsePublish(p, out var id);
                            if (msg.Qos == QualityOfService.AtLeastOnce)
                                await session.SendAsync(MqttCodec.PacketIdOnly(MqttPacketType.PubAck, id), _cts.Token).ConfigureAwait(false);
                            await RouteAsync(msg).ConfigureAwait(false);
                            break;
                        }
                    case MqttPacketType.Subscribe:
                        await OnSubscribeAsync(session, p).ConfigureAwait(false);
                        break;
                    case MqttPacketType.Unsubscribe:
                        {
                            int o = 0;
                            var id = MqttCodec.ReadUInt16(p.Body, ref o);
                            while (o < p.Body.Length) session.Unsubscribe(MqttCodec.ReadString(p.Body, ref o));
                            await session.SendAsync(MqttCodec.PacketIdOnly(MqttPacketType.UnsubAck, id), _cts.Token).ConfigureAwait(false);
                            break;
                        }
                    case MqttPacketType.PingReq:
                        Interlocked.Increment(ref _pingCount);
                        await session.SendAsync(MqttCodec.PingResp(), _cts.Token).ConfigureAwait(false);
                        break;
                    case MqttPacketType.PubAck:
                        break; // outbound QoS 1 acknowledgements are not tracked by this minimal broker
                    case MqttPacketType.Disconnect:
                        graceful = true;
                        return;
                    default:
                        return; // protocol violation: close the network connection (§4.8)
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or FormatException or SocketException or ObjectDisposedException) { }
        finally
        {
            if (session is not null)
            {
                lock (_gate) _sessions.Remove(session);
                session.Close();
                if (!graceful && session.Will is { } will && !_cts.IsCancellationRequested)
                    await RouteAsync(will).ConfigureAwait(false);
            }
        }
    }

    private Session ParseConnect(MqttPacket p, NetworkStream stream, out MqttConnectReturnCode code)
    {
        int o = 0;
        var protocol = MqttCodec.ReadString(p.Body, ref o);
        byte level = p.Body[o++];
        byte flags = p.Body[o++];
        var keepAlive = MqttCodec.ReadUInt16(p.Body, ref o);
        var clientId = MqttCodec.ReadString(p.Body, ref o);
        TelemetryMessage? will = null;
        if ((flags & 0x04) != 0)
        {
            var topic = MqttCodec.ReadString(p.Body, ref o);
            var payload = MqttCodec.ReadBinary(p.Body, ref o);
            will = new TelemetryMessage(topic, payload, (QualityOfService)Math.Min(1, (flags >> 3) & 0x03), (flags & 0x20) != 0);
        }
        string? user = (flags & 0x80) != 0 ? MqttCodec.ReadString(p.Body, ref o) : null;
        string? password = (flags & 0x40) != 0 ? System.Text.Encoding.UTF8.GetString(MqttCodec.ReadBinary(p.Body, ref o)) : null;

        code = MqttConnectReturnCode.Accepted;
        if (protocol != "MQTT" || level != 4) code = MqttConnectReturnCode.UnacceptableProtocolVersion;
        else if (clientId.Length == 0 && (flags & 0x02) == 0) code = MqttConnectReturnCode.IdentifierRejected; // §3.1.3.1
        else if (Authenticate is not null && !Authenticate(user, password)) code = MqttConnectReturnCode.BadUserNameOrPassword;
        if (clientId.Length == 0) clientId = "anon-" + Guid.NewGuid().ToString("N")[..12];
        return new Session(clientId, keepAlive, will, stream);
    }

    private async Task OnSubscribeAsync(Session session, MqttPacket p)
    {
        int o = 0;
        var id = MqttCodec.ReadUInt16(p.Body, ref o);
        var codes = new List<byte>();
        var granted = new List<(string Filter, QualityOfService Qos)>();
        while (o < p.Body.Length)
        {
            var filter = MqttCodec.ReadString(p.Body, ref o);
            var requested = p.Body[o++] & 0x03;
            if (!MqttTopic.IsValidFilter(filter)) { codes.Add(0x80); continue; }
            var qos = requested >= 1 ? QualityOfService.AtLeastOnce : QualityOfService.AtMostOnce;
            session.Subscribe(filter, qos);
            granted.Add((filter, qos));
            codes.Add((byte)qos);
        }
        await session.SendAsync(MqttCodec.SubAck(id, codes.ToArray()), _cts.Token).ConfigureAwait(false);
        // §3.3.1.3: deliver matching retained messages after the SUBACK.
        List<TelemetryMessage> retained = [];
        lock (_gate)
            foreach (var (topic, msg) in _retained)
                foreach (var (filter, qos) in granted)
                    if (MqttTopic.Matches(filter, topic))
                    {
                        retained.Add(msg with { Qos = (QualityOfService)Math.Min((int)msg.Qos, (int)qos) });
                        break;
                    }
        foreach (var msg in retained) await session.DeliverAsync(msg, retain: true, _cts.Token).ConfigureAwait(false);
    }

    private async Task RouteAsync(TelemetryMessage msg)
    {
        Session[] sessions;
        lock (_gate)
        {
            if (msg.Retain)
            {
                if (msg.Payload.IsEmpty) _retained.Remove(msg.Topic);
                else _retained[msg.Topic] = msg;
            }
            sessions = [.. _sessions];
        }
        foreach (var s in sessions)
        {
            var qos = s.Match(msg.Topic);
            if (qos is null) continue;
            var effective = msg with { Qos = (QualityOfService)Math.Min((int)msg.Qos, (int)qos.Value) };
            try { await s.DeliverAsync(effective, retain: false, _cts.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException) { s.Close(); }
        }
    }

    /// <summary>Stops listening and closes all client connections.</summary>
    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        lock (_gate) { foreach (var s in _sessions) s.Close(); _sessions.Clear(); }
        if (_acceptLoop is not null) await _acceptLoop.ConfigureAwait(false);
        _cts.Dispose();
    }

    private sealed class Session(string clientId, ushort keepAlive, TelemetryMessage? will, NetworkStream stream)
    {
        private readonly SemaphoreSlim _write = new(1, 1);
        private readonly Lock _subGate = new();
        private readonly Dictionary<string, QualityOfService> _subs = new(StringComparer.Ordinal);
        private int _nextId;

        public string ClientId { get; } = clientId;
        public ushort KeepAliveSeconds { get; } = keepAlive;
        public TelemetryMessage? Will { get; } = will;

        public void Subscribe(string filter, QualityOfService qos) { lock (_subGate) _subs[filter] = qos; }
        public void Unsubscribe(string filter) { lock (_subGate) _subs.Remove(filter); }

        /// <summary>Highest granted QoS over all matching filters (§3.3.5), or null when none matches.</summary>
        public QualityOfService? Match(string topic)
        {
            QualityOfService? best = null;
            lock (_subGate)
                foreach (var (f, q) in _subs)
                    if (MqttTopic.Matches(f, topic) && (best is null || q > best)) best = q;
            return best;
        }

        public Task DeliverAsync(TelemetryMessage msg, bool retain, CancellationToken ct)
        {
            ushort id = 0;
            if (msg.Qos == QualityOfService.AtLeastOnce)
            {
                id = (ushort)(Interlocked.Increment(ref _nextId) & 0xFFFF);
                if (id == 0) id = (ushort)(Interlocked.Increment(ref _nextId) & 0xFFFF);
            }
            return SendAsync(MqttCodec.Publish(msg.Topic, msg.Payload.Span, msg.Qos, retain, id), ct);
        }

        public async Task SendAsync(byte[] packet, CancellationToken ct)
        {
            await _write.WaitAsync(ct).ConfigureAwait(false);
            try { await stream.WriteAsync(packet, ct).ConfigureAwait(false); }
            finally { _write.Release(); }
        }

        public void Close()
        {
            try { stream.Close(); } catch (IOException) { }
        }
    }
}
