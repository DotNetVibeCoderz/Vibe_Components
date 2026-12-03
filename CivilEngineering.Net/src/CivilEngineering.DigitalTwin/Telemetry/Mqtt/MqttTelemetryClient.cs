using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading.Channels;

namespace CivilEngineering.DigitalTwin.Telemetry.Mqtt;

/// <summary>Connection options for <see cref="MqttTelemetryClient"/>.</summary>
/// <param name="Host">Broker host name or IP.</param>
/// <param name="Port">Broker TCP port (1883 = MQTT without TLS).</param>
/// <param name="ClientId">Client identifier (1–23 UTF-8 bytes is always accepted by 3.1.1 brokers).</param>
public sealed record MqttClientOptions(string Host, int Port = 1883, string? ClientId = null)
{
    /// <summary>Keep-alive interval (§3.1.2.10). <see cref="TimeSpan.Zero"/> disables keep-alive.</summary>
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Clean-session flag (§3.1.2.4).</summary>
    public bool CleanSession { get; init; } = true;

    /// <summary>Optional user name.</summary>
    public string? UserName { get; init; }

    /// <summary>Optional password.</summary>
    public string? Password { get; init; }

    /// <summary>Optional last-will message published by the broker on an unexpected disconnect.</summary>
    public TelemetryMessage? Will { get; init; }

    /// <summary>How long to wait for CONNACK / PUBACK / SUBACK before retrying or failing.</summary>
    public TimeSpan AckTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Number of QoS 1 re-transmissions (with the DUP flag) before failing a publish.</summary>
    public int MaxRetries { get; init; } = 2;

    /// <summary>Bounded queue length per local subscription; a full queue back-pressures the socket reader.</summary>
    public int SubscriberCapacity { get; init; } = 4096;

    /// <summary>Resolved client id (generated when <see cref="ClientId"/> is null).</summary>
    public string EffectiveClientId => ClientId ?? _generated;
    private readonly string _generated = "cenet-" + Guid.NewGuid().ToString("N")[..16];
}

/// <summary>
/// A dependency-free MQTT 3.1.1 client over TCP (OASIS Standard, 29 October 2014) implementing
/// <see cref="ITelemetryTransport"/>: CONNECT/CONNACK, PUBLISH at QoS 0 and 1 (PUBACK, DUP re-transmission),
/// SUBSCRIBE/SUBACK, UNSUBSCRIBE/UNSUBACK, PINGREQ/PINGRESP keep-alive and DISCONNECT. Incoming QoS 2 messages
/// are acknowledged with the PUBREC/PUBREL/PUBCOMP handshake. TLS is not included; wrap via a TLS-terminating
/// proxy or use port 1883 on a trusted network.
/// </summary>
public sealed class MqttTelemetryClient : ITelemetryTransport
{
    private readonly MqttClientOptions _options;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<ushort, TaskCompletionSource<MqttPacket>> _pending = new();
    private readonly Lock _subGate = new();
    private LocalSubscription[] _subscriptions = [];
    private readonly CancellationTokenSource _lifetime = new();
    private TcpClient? _tcp;
    private Stream? _stream;
    private Task? _readLoop, _keepAliveLoop;
    private int _nextPacketId;
    private long _lastSendTicks;
    private long _pingSentTicks;
    private int _state; // 0 new, 1 connected, 2 closed

    /// <summary>Creates a client (call <see cref="ConnectAsync(CancellationToken)"/> before use).</summary>
    public MqttTelemetryClient(MqttClientOptions options) => _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>Connects and returns a client in one call.</summary>
    public static async Task<MqttTelemetryClient> ConnectAsync(MqttClientOptions options, CancellationToken cancellationToken = default)
    {
        var c = new MqttTelemetryClient(options);
        await c.ConnectAsync(cancellationToken).ConfigureAwait(false);
        return c;
    }

    /// <summary>True while the session is connected.</summary>
    public bool IsConnected => Volatile.Read(ref _state) == 1;

    /// <summary>True when the broker reported an existing session on CONNACK.</summary>
    public bool SessionPresent { get; private set; }

    /// <summary>Number of PINGRESP packets received (diagnostics).</summary>
    public int PingResponses => Volatile.Read(ref _pingResponses);
    private int _pingResponses;

    /// <summary>Raised once when the connection drops or is closed; the argument is the fault (null for a clean close).</summary>
    public event Action<Exception?>? Disconnected;

    /// <summary>Opens the TCP connection and performs the CONNECT/CONNACK handshake.</summary>
    /// <exception cref="MqttException">The broker refused the connection.</exception>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _state, 1, 0) != 0) throw new InvalidOperationException("Client already connected or closed.");
        try
        {
            _tcp = new TcpClient { NoDelay = true };
            await _tcp.ConnectAsync(_options.Host, _options.Port, cancellationToken).ConfigureAwait(false);
            _stream = _tcp.GetStream();
            var keepAlive = (ushort)Math.Clamp(_options.KeepAlive.TotalSeconds, 0, ushort.MaxValue);
            await SendAsync(MqttCodec.Connect(_options.EffectiveClientId, keepAlive, _options.CleanSession, _options.UserName, _options.Password, _options.Will),
                cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.AckTimeout);
            var packet = await MqttCodec.ReadPacketAsync(_stream, timeout.Token).ConfigureAwait(false)
                ?? throw new MqttException("Connection closed before CONNACK.");
            if (packet.Type != MqttPacketType.ConnAck || packet.Body.Length != 2)
                throw new MqttException($"Expected CONNACK, received {packet.Type}.");
            var code = (MqttConnectReturnCode)packet.Body[1];
            if (code != MqttConnectReturnCode.Accepted) throw new MqttException($"Connection refused: {code}.", code);
            SessionPresent = (packet.Body[0] & 1) != 0;

            _readLoop = Task.Run(ReadLoopAsync);
            if (keepAlive > 0) _keepAliveLoop = Task.Run(KeepAliveLoopAsync);
        }
        catch
        {
            Volatile.Write(ref _state, 2);
            _tcp?.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public async ValueTask PublishAsync(TelemetryMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        EnsureConnected();
        if (!MqttTopic.IsValidTopic(message.Topic)) throw new ArgumentException($"Invalid topic '{message.Topic}'.", nameof(message));
        if (message.Qos == QualityOfService.AtMostOnce)
        {
            await SendAsync(MqttCodec.Publish(message.Topic, message.Payload.Span, message.Qos, message.Retain, 0), cancellationToken).ConfigureAwait(false);
            return;
        }
        var id = NextPacketId();
        var tcs = Register(id);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                var packet = MqttCodec.Publish(message.Topic, message.Payload.Span, message.Qos, message.Retain, id, dup: attempt > 0);
                await SendAsync(packet, cancellationToken).ConfigureAwait(false);
                if (await WaitAckAsync(tcs.Task, cancellationToken).ConfigureAwait(false)) return;
                if (attempt >= _options.MaxRetries) throw new TimeoutException($"No PUBACK for packet {id} after {attempt + 1} attempts.");
            }
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>Publishes a payload to a topic.</summary>
    public ValueTask PublishAsync(string topic, ReadOnlyMemory<byte> payload, QualityOfService qos = QualityOfService.AtMostOnce, bool retain = false, CancellationToken cancellationToken = default) =>
        PublishAsync(new TelemetryMessage(topic, payload, qos, retain), cancellationToken);

    /// <inheritdoc />
    public async ValueTask<ITelemetrySubscription> SubscribeAsync(string topicFilter, QualityOfService qos = QualityOfService.AtMostOnce, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        if (!MqttTopic.IsValidFilter(topicFilter)) throw new ArgumentException($"Invalid topic filter '{topicFilter}'.", nameof(topicFilter));
        var sub = new LocalSubscription(this, topicFilter, Channel.CreateBounded<TelemetryMessage>(new BoundedChannelOptions(_options.SubscriberCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
        }));
        // Register locally first so messages arriving right after SUBACK are not lost.
        lock (_subGate) _subscriptions = [.. _subscriptions, sub];
        var id = NextPacketId();
        var tcs = Register(id);
        try
        {
            await SendAsync(MqttCodec.Subscribe(id, topicFilter, qos), cancellationToken).ConfigureAwait(false);
            if (!await WaitAckAsync(tcs.Task, cancellationToken).ConfigureAwait(false))
                throw new TimeoutException($"No SUBACK for '{topicFilter}'.");
            var ack = tcs.Task.Result;
            if (ack.Body.Length < 3 || ack.Body[2] == 0x80) throw new MqttException($"Broker rejected subscription '{topicFilter}'.");
            return sub;
        }
        catch
        {
            RemoveLocal(sub);
            throw;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private async ValueTask UnsubscribeAsync(LocalSubscription sub)
    {
        RemoveLocal(sub);
        bool stillUsed = false;
        lock (_subGate)
            foreach (var s in _subscriptions)
                if (s.TopicFilter == sub.TopicFilter) stillUsed = true;
        if (stillUsed || !IsConnected) return;
        var id = NextPacketId();
        var tcs = Register(id);
        try
        {
            await SendAsync(MqttCodec.Unsubscribe(id, sub.TopicFilter), _lifetime.Token).ConfigureAwait(false);
            await WaitAckAsync(tcs.Task, _lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { /* closing */ }
        finally { _pending.TryRemove(id, out _); }
    }

    private void RemoveLocal(LocalSubscription sub)
    {
        lock (_subGate)
        {
            var list = new List<LocalSubscription>(_subscriptions);
            list.Remove(sub);
            _subscriptions = [.. list];
        }
        sub.Writer.TryComplete();
    }

    private async Task ReadLoopAsync()
    {
        Exception? fault = null;
        var stream = _stream!;
        var token = _lifetime.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var maybe = await MqttCodec.ReadPacketAsync(stream, token).ConfigureAwait(false);
                if (maybe is not { } packet) { fault = new IOException("Broker closed the connection."); break; }
                switch (packet.Type)
                {
                    case MqttPacketType.Publish:
                        await OnPublishAsync(packet, token).ConfigureAwait(false);
                        break;
                    case MqttPacketType.PubAck or MqttPacketType.SubAck or MqttPacketType.UnsubAck:
                        {
                            int o = 0;
                            var id = MqttCodec.ReadUInt16(packet.Body, ref o);
                            if (_pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(packet);
                            break;
                        }
                    case MqttPacketType.PubRel:
                        {
                            int o = 0;
                            var id = MqttCodec.ReadUInt16(packet.Body, ref o);
                            await SendAsync(MqttCodec.PacketIdOnly(MqttPacketType.PubComp, id), token).ConfigureAwait(false);
                            break;
                        }
                    case MqttPacketType.PingResp:
                        Interlocked.Exchange(ref _pingSentTicks, 0);
                        Interlocked.Increment(ref _pingResponses);
                        break;
                    default:
                        throw new MqttException($"Unexpected packet {packet.Type} from broker.");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { fault = ex; }
        Shutdown(fault);
    }

    private async ValueTask OnPublishAsync(MqttPacket packet, CancellationToken token)
    {
        int rawQos = (packet.Flags >> 1) & 0x03;
        var msg = MqttCodec.ParsePublish(packet, out var id);
        var subs = Volatile.Read(ref _subscriptions);
        foreach (var s in subs)
        {
            if (!MqttTopic.Matches(s.TopicFilter, msg.Topic)) continue;
            try { await s.Writer.WriteAsync(msg, token).ConfigureAwait(false); }
            catch (ChannelClosedException) { }
        }
        if (rawQos == 1) await SendAsync(MqttCodec.PacketIdOnly(MqttPacketType.PubAck, id), token).ConfigureAwait(false);
        else if (rawQos == 2) await SendAsync(MqttCodec.PacketIdOnly(MqttPacketType.PubRec, id), token).ConfigureAwait(false);
    }

    private async Task KeepAliveLoopAsync()
    {
        var keepAlive = _options.KeepAlive;
        var period = TimeSpan.FromMilliseconds(Math.Max(50, keepAlive.TotalMilliseconds / 4));
        using var timer = new PeriodicTimer(period);
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token).ConfigureAwait(false))
            {
                long now = Environment.TickCount64;
                long pingSent = Interlocked.Read(ref _pingSentTicks);
                if (pingSent != 0 && now - pingSent > keepAlive.TotalMilliseconds)
                {
                    Shutdown(new TimeoutException("No PINGRESP within the keep-alive interval."));
                    return;
                }
                // Send a PINGREQ when nothing was sent for half the interval, comfortably within the §3.1.2.10 limit.
                if (pingSent == 0 && now - Interlocked.Read(ref _lastSendTicks) >= keepAlive.TotalMilliseconds / 2)
                {
                    Interlocked.Exchange(ref _pingSentTicks, now);
                    await SendAsync(MqttCodec.PingReq(), _lifetime.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { Shutdown(ex); }
    }

    private async ValueTask SendAsync(byte[] packet, CancellationToken cancellationToken)
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected.");
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(packet, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastSendTicks, Environment.TickCount64);
        }
        finally { _writeLock.Release(); }
    }

    private async ValueTask<bool> WaitAckAsync(Task<MqttPacket> ack, CancellationToken cancellationToken)
    {
        try
        {
            await ack.WaitAsync(_options.AckTimeout, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException) { return false; }
    }

    private TaskCompletionSource<MqttPacket> Register(ushort id)
    {
        var tcs = new TaskCompletionSource<MqttPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        return tcs;
    }

    private ushort NextPacketId()
    {
        // Packet identifiers are non-zero 16-bit values (§2.3.1).
        while (true)
        {
            var id = (ushort)(Interlocked.Increment(ref _nextPacketId) & 0xFFFF);
            if (id != 0 && !_pending.ContainsKey(id)) return id;
        }
    }

    private void EnsureConnected()
    {
        if (!IsConnected) throw new InvalidOperationException("MQTT client is not connected.");
    }

    private void Shutdown(Exception? fault)
    {
        if (Interlocked.Exchange(ref _state, 2) == 2) return;
        _lifetime.Cancel();
        foreach (var p in _pending.Values) p.TrySetException(fault ?? new ObjectDisposedException(nameof(MqttTelemetryClient)));
        LocalSubscription[] subs;
        lock (_subGate) { subs = _subscriptions; _subscriptions = []; }
        foreach (var s in subs) s.Writer.TryComplete(fault);
        _tcp?.Dispose();
        Disconnected?.Invoke(fault);
    }

    /// <summary>Sends DISCONNECT and closes the socket.</summary>
    public async ValueTask DisposeAsync()
    {
        if (IsConnected)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await SendAsync(MqttCodec.Disconnect(), cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException) { }
        }
        Shutdown(null);
        if (_readLoop is not null) await _readLoop.ConfigureAwait(false);
        if (_keepAliveLoop is not null) await _keepAliveLoop.ConfigureAwait(false);
        _writeLock.Dispose();
        _lifetime.Dispose();
    }

    private sealed class LocalSubscription(MqttTelemetryClient owner, string filter, Channel<TelemetryMessage> channel) : ITelemetrySubscription
    {
        private int _disposed;
        public string TopicFilter { get; } = filter;
        public ChannelWriter<TelemetryMessage> Writer => channel.Writer;
        public ChannelReader<TelemetryMessage> Reader => channel.Reader;

        public ValueTask DisposeAsync() =>
            Interlocked.Exchange(ref _disposed, 1) == 0 ? owner.UnsubscribeAsync(this) : ValueTask.CompletedTask;
    }
}

/// <summary>An MQTT protocol-level failure.</summary>
public sealed class MqttException : Exception
{
    /// <summary>Creates the exception.</summary>
    public MqttException(string message, MqttConnectReturnCode? returnCode = null) : base(message) => ReturnCode = returnCode;

    /// <summary>The CONNACK return code, when the failure is a refused connection.</summary>
    public MqttConnectReturnCode? ReturnCode { get; }
}
