using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace OilGas.SCADA.Mqtt;

/// <summary>
/// Minimal in-process MQTT 3.1.1 broker for testing, demos and edge gateways: CONNECT/CONNACK, PUBLISH QoS 0/1
/// (QoS 2 requests are downgraded to QoS 1), SUBSCRIBE/UNSUBSCRIBE with wildcards, retained messages,
/// last-will, PINGREQ and DISCONNECT. No persistence, no TLS.
/// </summary>
public sealed class MqttBroker : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Session, byte> _sessions = new();
    private readonly ConcurrentDictionary<string, MqttMessage> _retained = new(StringComparer.Ordinal);
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    /// <summary>Optional authentication callback (clientId, username, password) → accepted.</summary>
    public Func<string, string?, string?, bool>? Authenticate { get; init; }
    public int Port { get; private set; }
    public int ClientCount => _sessions.Count;
    public IReadOnlyCollection<string> RetainedTopics => [.. _retained.Keys];

    /// <summary>Raised for every message published to the broker (by clients or <see cref="PublishAsync"/>).</summary>
    public event Action<MqttMessage>? MessagePublished;

    /// <summary>Start listening; returns the bound port (pass 0 for an ephemeral port).</summary>
    public int Start(IPAddress? address = null, int port = 1883)
    {
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(address ?? IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptAsync(_cts.Token);
        return Port;
    }

    private async Task AcceptAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception) { break; }
            c.NoDelay = true;
            _ = RunSessionAsync(new Session(c), ct);
        }
    }

    private async Task RunSessionAsync(Session s, CancellationToken ct)
    {
        bool graceful = false;
        try
        {
            var stream = s.Stream;
            var first = await MqttCodec.ReadPacketAsync(stream, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            if (first.Type != MqttPacketType.Connect) return;
            var info = MqttCodec.ParseConnect(first.Body);
            if (info.ProtocolLevel != 4 && info.ProtocolLevel != 3)
            {
                await s.SendAsync(MqttCodec.ConnAck(false, MqttConnectReturnCode.UnacceptableProtocolVersion), ct).ConfigureAwait(false);
                return;
            }
            if (Authenticate is not null && !Authenticate(info.ClientId, info.Username, info.Password))
            {
                await s.SendAsync(MqttCodec.ConnAck(false, MqttConnectReturnCode.BadUserNameOrPassword), ct).ConfigureAwait(false);
                return;
            }
            s.ClientId = info.ClientId.Length > 0 ? info.ClientId : "anon-" + Guid.NewGuid().ToString("N")[..8];
            s.Will = info.Will;
            _sessions[s] = 0;
            await s.SendAsync(MqttCodec.ConnAck(false, MqttConnectReturnCode.Accepted), ct).ConfigureAwait(false);
            var keepAlive = info.KeepAliveSeconds > 0 ? TimeSpan.FromSeconds(info.KeepAliveSeconds * 1.5) : Timeout.InfiniteTimeSpan;

            while (!ct.IsCancellationRequested)
            {
                var pkt = await MqttCodec.ReadPacketAsync(stream, ct).AsTask().WaitAsync(keepAlive, ct).ConfigureAwait(false);
                switch (pkt.Type)
                {
                    case MqttPacketType.Publish:
                        {
                            var (msg, id) = MqttCodec.ParsePublish(pkt.Flags, pkt.Body);
                            if (msg.Qos == MqttQos.ExactlyOnce) msg = msg with { Qos = MqttQos.AtLeastOnce };
                            if (msg.Qos == MqttQos.AtLeastOnce) await s.SendAsync(MqttCodec.PubAck(id), ct).ConfigureAwait(false);
                            await RouteAsync(msg, ct).ConfigureAwait(false);
                            break;
                        }
                    case MqttPacketType.Subscribe:
                        {
                            var (id, filters) = MqttCodec.ParseSubscribe(pkt.Body);
                            var codes = new byte[filters.Count];
                            // Hold the delivery gate so live messages routed by other sessions cannot overtake the
                            // SUBACK + retained messages of this subscription (ordering guarantee).
                            await s.DeliveryGate.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                for (int i = 0; i < filters.Count; i++)
                                {
                                    var (f, q) = filters[i];
                                    if (!MqttTopic.IsValidFilter(f)) { codes[i] = 0x80; continue; }
                                    var granted = q > MqttQos.AtLeastOnce ? MqttQos.AtLeastOnce : q;
                                    lock (s.Subscriptions) { s.Subscriptions[f] = granted; }
                                    codes[i] = (byte)granted;
                                }
                                await s.SendAsync(MqttCodec.SubAck(id, codes), ct).ConfigureAwait(false);
                                foreach (var r in _retained.Values)
                                    for (int i = 0; i < filters.Count; i++)
                                        if (codes[i] != 0x80 && MqttTopic.Matches(filters[i].Filter, r.Topic))
                                        {
                                            await DeliverAsync(s, r, (MqttQos)Math.Min(codes[i], (byte)r.Qos), true, ct).ConfigureAwait(false);
                                            break;
                                        }
                            }
                            finally { s.DeliveryGate.Release(); }
                            break;
                        }
                    case MqttPacketType.Unsubscribe:
                        {
                            ushort id = MqttCodec.ReadPacketId(pkt.Body);
                            int p = 2;
                            while (p < pkt.Body.Length)
                            {
                                var f = MqttCodec.ReadString(pkt.Body, ref p);
                                lock (s.Subscriptions) s.Subscriptions.Remove(f);
                            }
                            await s.SendAsync(MqttCodec.UnsubAck(id), ct).ConfigureAwait(false);
                            break;
                        }
                    case MqttPacketType.PingReq:
                        await s.SendAsync(MqttCodec.PingResp(), ct).ConfigureAwait(false);
                        break;
                    case MqttPacketType.Disconnect:
                        graceful = true;
                        return;
                    case MqttPacketType.PubAck:
                        break; // QoS 1 delivery acknowledged by subscriber (no redelivery store)
                    default:
                        return; // protocol violation → close
                }
            }
        }
        catch (Exception) { /* disconnect / timeout */ }
        finally
        {
            _sessions.TryRemove(s, out _);
            s.Dispose();
            if (!graceful && s.Will is { } will && !ct.IsCancellationRequested)
            {
                try { await RouteAsync(will, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
        }
    }

    /// <summary>Publish a message from the broker itself (e.g. an embedded edge application).</summary>
    public ValueTask PublishAsync(MqttMessage message, CancellationToken ct = default) => RouteAsync(message, ct);

    private async ValueTask RouteAsync(MqttMessage msg, CancellationToken ct)
    {
        if (msg.Retain)
        {
            if (msg.Payload.Length == 0) _retained.TryRemove(msg.Topic, out _);
            else _retained[msg.Topic] = msg;
        }
        MessagePublished?.Invoke(msg);
        foreach (var s in _sessions.Keys)
        {
            MqttQos? best = null;
            lock (s.Subscriptions)
                foreach (var kv in s.Subscriptions)
                    if (MqttTopic.Matches(kv.Key, msg.Topic) && (best is null || kv.Value > best)) best = kv.Value;
            if (best is { } q)
            {
                bool gated = false;
                try
                {
                    await s.DeliveryGate.WaitAsync(ct).ConfigureAwait(false);
                    gated = true;
                    await DeliverAsync(s, msg, q < msg.Qos ? q : msg.Qos, false, ct).ConfigureAwait(false);
                }
                catch (Exception) { /* drop for failing subscriber */ }
                finally { if (gated) s.DeliveryGate.Release(); }
            }
        }
    }

    private static ValueTask DeliverAsync(Session s, MqttMessage msg, MqttQos qos, bool retainFlag, CancellationToken ct)
    {
        ushort id = qos > 0 ? s.NextId() : (ushort)0;
        return s.SendAsync(MqttCodec.Publish(msg.Topic, msg.Payload, qos, retainFlag, id), ct);
    }

    public async ValueTask StopAsync()
    {
        _cts?.Cancel();
        _listener?.Stop();
        foreach (var s in _sessions.Keys) s.Dispose();
        _sessions.Clear();
        if (_acceptLoop is not null) { try { await _acceptLoop.ConfigureAwait(false); } catch { } }
        _cts?.Dispose();
        _cts = null;
    }

    public ValueTask DisposeAsync() => StopAsync();

    private sealed class Session(TcpClient tcp) : IDisposable
    {
        private readonly SemaphoreSlim _write = new(1, 1);
        private int _id;
        public NetworkStream Stream { get; } = tcp.GetStream();
        public string ClientId { get; set; } = "";
        public MqttMessage? Will { get; set; }
        public Dictionary<string, MqttQos> Subscriptions { get; } = new(StringComparer.Ordinal);
        /// <summary>Serialises SUBACK + retained delivery against live routing to this session.</summary>
        public SemaphoreSlim DeliveryGate { get; } = new(1, 1);

        public ushort NextId()
        {
            while (true) { ushort id = (ushort)Interlocked.Increment(ref _id); if (id != 0) return id; }
        }

        public async ValueTask SendAsync(byte[] data, CancellationToken ct)
        {
            await _write.WaitAsync(ct).ConfigureAwait(false);
            try { await Stream.WriteAsync(data, ct).ConfigureAwait(false); }
            finally { _write.Release(); }
        }

        public void Dispose() => tcp.Dispose();
    }
}
