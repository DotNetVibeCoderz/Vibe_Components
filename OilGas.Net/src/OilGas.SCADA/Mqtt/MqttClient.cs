using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;

namespace OilGas.SCADA.Mqtt;

/// <summary>MQTT client connection options.</summary>
public sealed record MqttClientOptions
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 1883;
    public string ClientId { get; init; } = "oilgas-" + Guid.NewGuid().ToString("N")[..8];
    public string? Username { get; init; }
    public string? Password { get; init; }
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(60);
    public bool CleanSession { get; init; } = true;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
    public MqttMessage? Will { get; init; }
}

/// <summary>
/// MQTT 3.1.1 client over TCP: CONNECT, PUBLISH (QoS 0/1), SUBSCRIBE/UNSUBSCRIBE, PINGREQ keep-alive, DISCONNECT.
/// Thread-safe; incoming messages are dispatched on the receive loop via <see cref="MessageReceived"/>.
/// </summary>
public sealed class MqttClient : IAsyncDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<ushort, TaskCompletionSource<byte[]>> _pending = new();
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;
    private Task? _receiveLoop, _keepAliveLoop;
    private TaskCompletionSource<byte[]>? _connAck;
    private TaskCompletionSource<bool>? _pingResp;
    private int _packetId;
    private long _lastSendTicks;

    public MqttClient(MqttClientOptions options) => Options = options;

    public MqttClientOptions Options { get; }
    public bool IsConnected { get; private set; }

    /// <summary>Raised for each received application message.</summary>
    public event Action<MqttMessage>? MessageReceived;
    /// <summary>Raised when the connection drops unexpectedly.</summary>
    public event Action<Exception?>? Disconnected;

    private ushort NextId()
    {
        while (true)
        {
            ushort id = (ushort)Interlocked.Increment(ref _packetId);
            if (id != 0) return id;
        }
    }

    /// <summary>Open the TCP connection and perform the CONNECT/CONNACK handshake.</summary>
    public async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        if (IsConnected) return;
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(Options.Host, Options.Port, ct).ConfigureAwait(false);
        _tcp = tcp;
        _stream = tcp.GetStream();
        _cts = new CancellationTokenSource();
        _connAck = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _receiveLoop = ReceiveLoopAsync(_stream, _cts.Token);
        await SendAsync(MqttCodec.Connect(Options.ClientId, Options.Username, Options.Password,
            (ushort)Math.Clamp(Options.KeepAlive.TotalSeconds, 0, 65535), Options.CleanSession, Options.Will), ct).ConfigureAwait(false);
        var ack = await _connAck.Task.WaitAsync(Options.Timeout, ct).ConfigureAwait(false);
        var code = (MqttConnectReturnCode)ack[1];
        if (code != MqttConnectReturnCode.Accepted)
        {
            await CloseAsync().ConfigureAwait(false);
            throw new IOException($"MQTT connection refused: {code}.");
        }
        IsConnected = true;
        if (Options.KeepAlive > TimeSpan.Zero) _keepAliveLoop = KeepAliveLoopAsync(_cts.Token);
    }

    private async ValueTask SendAsync(byte[] packet, CancellationToken ct)
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected.");
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(packet, ct).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastSendTicks, Environment.TickCount64);
        }
        finally { _writeLock.Release(); }
    }

    /// <summary>Publish a message. For QoS 1 the call completes when PUBACK is received.</summary>
    public async ValueTask PublishAsync(string topic, ReadOnlyMemory<byte> payload, MqttQos qos = MqttQos.AtMostOnce, bool retain = false, CancellationToken ct = default)
    {
        if (qos == MqttQos.ExactlyOnce) throw new NotSupportedException("QoS 2 is not supported by this client.");
        if (topic.Contains('+') || topic.Contains('#')) throw new ArgumentException("Wildcards are not allowed in publish topics.", nameof(topic));
        if (qos == MqttQos.AtMostOnce)
        {
            await SendAsync(MqttCodec.Publish(topic, payload.Span, qos, retain, 0), ct).ConfigureAwait(false);
            return;
        }
        ushort id = NextId();
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendAsync(MqttCodec.Publish(topic, payload.Span, qos, retain, id), ct).ConfigureAwait(false);
            await tcs.Task.WaitAsync(Options.Timeout, ct).ConfigureAwait(false);
        }
        finally { _pending.TryRemove(id, out _); }
    }

    public ValueTask PublishAsync(string topic, string payload, MqttQos qos = MqttQos.AtMostOnce, bool retain = false, CancellationToken ct = default) =>
        PublishAsync(topic, Encoding.UTF8.GetBytes(payload), qos, retain, ct);

    /// <summary>Subscribe to a topic filter; returns the granted QoS (throws if the broker rejected it).</summary>
    public async ValueTask<MqttQos> SubscribeAsync(string filter, MqttQos qos = MqttQos.AtMostOnce, CancellationToken ct = default)
    {
        if (!MqttTopic.IsValidFilter(filter)) throw new ArgumentException($"Invalid topic filter '{filter}'.", nameof(filter));
        ushort id = NextId();
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendAsync(MqttCodec.Subscribe(id, [(filter, qos)]), ct).ConfigureAwait(false);
            var body = await tcs.Task.WaitAsync(Options.Timeout, ct).ConfigureAwait(false);
            byte rc = body.Length > 2 ? body[2] : (byte)0x80;
            if (rc == 0x80) throw new IOException($"Subscription to '{filter}' rejected.");
            return (MqttQos)rc;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    public async ValueTask UnsubscribeAsync(string filter, CancellationToken ct = default)
    {
        ushort id = NextId();
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendAsync(MqttCodec.Unsubscribe(id, [filter]), ct).ConfigureAwait(false);
            await tcs.Task.WaitAsync(Options.Timeout, ct).ConfigureAwait(false);
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>Send PINGREQ and wait for PINGRESP; returns the round-trip time.</summary>
    public async ValueTask<TimeSpan> PingAsync(CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pingResp = tcs;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await SendAsync(MqttCodec.PingReq(), ct).ConfigureAwait(false);
        await tcs.Task.WaitAsync(Options.Timeout, ct).ConfigureAwait(false);
        return sw.Elapsed;
    }

    private async Task KeepAliveLoopAsync(CancellationToken ct)
    {
        var period = TimeSpan.FromTicks(Math.Max(Options.KeepAlive.Ticks / 2, TimeSpan.FromMilliseconds(100).Ticks));
        using var timer = new PeriodicTimer(period);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                long idle = Environment.TickCount64 - Interlocked.Read(ref _lastSendTicks);
                if (idle >= period.TotalMilliseconds) await PingAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception) { /* loop ends on disconnect/cancel */ }
    }

    private async Task ReceiveLoopAsync(NetworkStream stream, CancellationToken ct)
    {
        Exception? error = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var pkt = await MqttCodec.ReadPacketAsync(stream, ct).ConfigureAwait(false);
                switch (pkt.Type)
                {
                    case MqttPacketType.ConnAck: _connAck?.TrySetResult(pkt.Body); break;
                    case MqttPacketType.Publish:
                        var (msg, id) = MqttCodec.ParsePublish(pkt.Flags, pkt.Body);
                        if (msg.Qos == MqttQos.AtLeastOnce) await SendAsync(MqttCodec.PubAck(id), ct).ConfigureAwait(false);
                        try { MessageReceived?.Invoke(msg); } catch { /* user handler errors must not kill the loop */ }
                        break;
                    case MqttPacketType.PubAck:
                    case MqttPacketType.SubAck:
                    case MqttPacketType.UnsubAck:
                        if (_pending.TryGetValue(MqttCodec.ReadPacketId(pkt.Body), out var tcs)) tcs.TrySetResult(pkt.Body);
                        break;
                    case MqttPacketType.PingResp: _pingResp?.TrySetResult(true); break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { error = ex; }
        catch (OperationCanceledException) { }
        bool wasConnected = IsConnected;
        IsConnected = false;
        _connAck?.TrySetException(error ?? new IOException("Connection closed."));
        foreach (var p in _pending.Values) p.TrySetException(new IOException("Connection closed."));
        if (wasConnected && !ct.IsCancellationRequested) Disconnected?.Invoke(error);
    }

    /// <summary>Send DISCONNECT and close the socket.</summary>
    public async ValueTask DisconnectAsync()
    {
        if (IsConnected)
        {
            try { await SendAsync(MqttCodec.Disconnect(), CancellationToken.None).ConfigureAwait(false); } catch { }
        }
        IsConnected = false;
        await CloseAsync().ConfigureAwait(false);
    }

    /// <summary>Close the socket without sending DISCONNECT (the broker then publishes the last will).</summary>
    internal async ValueTask AbortAsyncInternal()
    {
        IsConnected = false;
        await CloseAsync().ConfigureAwait(false);
    }

    private async ValueTask CloseAsync()
    {
        _cts?.Cancel();
        _stream?.Dispose();
        _tcp?.Dispose();
        if (_receiveLoop is not null) { try { await _receiveLoop.ConfigureAwait(false); } catch { } }
        if (_keepAliveLoop is not null) { try { await _keepAliveLoop.ConfigureAwait(false); } catch { } }
        _cts?.Dispose();
        _cts = null; _stream = null; _tcp = null; _receiveLoop = null; _keepAliveLoop = null;
    }

    public ValueTask DisposeAsync() => DisconnectAsync();
}
