using System.Threading.Channels;

namespace CivilEngineering.DigitalTwin.Telemetry;

/// <summary>Options for <see cref="InMemoryTelemetryBus"/>.</summary>
/// <param name="SubscriberCapacity">Bounded queue length per subscriber.</param>
/// <param name="FullMode">
/// What to do when a subscriber's queue is full: <see cref="BoundedChannelFullMode.Wait"/> applies
/// back-pressure to publishers (default); the drop modes shed load instead.
/// </param>
public sealed record InMemoryBusOptions(int SubscriberCapacity = 4096, BoundedChannelFullMode FullMode = BoundedChannelFullMode.Wait);

/// <summary>
/// An in-process publish/subscribe bus with MQTT 3.1.1 topic-filter semantics ('+' and '#') and
/// <see cref="System.Threading.Channels"/> back-pressure. Retained messages are kept per topic and delivered
/// to new matching subscribers (MQTT §3.3.1.3).
/// </summary>
public sealed class InMemoryTelemetryBus : ITelemetryTransport
{
    private readonly InMemoryBusOptions _options;
    private readonly Lock _gate = new();
    private Subscription[] _subscriptions = [];
    private readonly Dictionary<string, TelemetryMessage> _retained = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Creates a bus.</summary>
    public InMemoryTelemetryBus(InMemoryBusOptions? options = null) => _options = options ?? new InMemoryBusOptions();

    /// <summary>Number of active subscriptions.</summary>
    public int SubscriberCount => Volatile.Read(ref _subscriptions).Length;

    /// <summary>Total messages published.</summary>
    public long PublishedCount => Interlocked.Read(ref _published);
    private long _published;

    /// <inheritdoc />
    public async ValueTask PublishAsync(TelemetryMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!MqttTopic.IsValidTopic(message.Topic)) throw new ArgumentException($"Invalid topic '{message.Topic}'.", nameof(message));
        if (message.Retain)
            lock (_gate)
            {
                if (message.Payload.IsEmpty) _retained.Remove(message.Topic); // MQTT: zero-length retained clears
                else _retained[message.Topic] = message with { Retain = false };
            }
        Interlocked.Increment(ref _published);
        var subs = Volatile.Read(ref _subscriptions); // copy-on-write snapshot: lock-free hot path
        for (int i = 0; i < subs.Length; i++)
        {
            var s = subs[i];
            if (!MqttTopic.Matches(s.TopicFilter, message.Topic)) continue;
            var delivered = s.Qos < message.Qos ? message with { Qos = s.Qos } : message;
            if (!s.Writer.TryWrite(delivered))
            {
                try { await s.Writer.WriteAsync(delivered, cancellationToken).ConfigureAwait(false); }
                catch (ChannelClosedException) { /* subscriber went away concurrently */ }
            }
        }
    }

    /// <summary>Convenience: publishes UTF-8/binary payload to a topic.</summary>
    public ValueTask PublishAsync(string topic, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default) =>
        PublishAsync(new TelemetryMessage(topic, payload), cancellationToken);

    /// <inheritdoc />
    public ValueTask<ITelemetrySubscription> SubscribeAsync(string topicFilter, QualityOfService qos = QualityOfService.AtMostOnce, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!MqttTopic.IsValidFilter(topicFilter)) throw new ArgumentException($"Invalid topic filter '{topicFilter}'.", nameof(topicFilter));
        var channel = Channel.CreateBounded<TelemetryMessage>(new BoundedChannelOptions(_options.SubscriberCapacity)
        {
            FullMode = _options.FullMode,
            SingleReader = false,
            SingleWriter = false,
        });
        var sub = new Subscription(this, topicFilter, qos, channel);
        lock (_gate)
        {
            _subscriptions = [.. _subscriptions, sub];
            foreach (var (topic, msg) in _retained)
                if (MqttTopic.Matches(topicFilter, topic)) channel.Writer.TryWrite(msg with { Retain = true });
        }
        return ValueTask.FromResult<ITelemetrySubscription>(sub);
    }

    private void Remove(Subscription sub)
    {
        lock (_gate)
        {
            var list = new List<Subscription>(_subscriptions);
            list.Remove(sub);
            _subscriptions = [.. list];
        }
        sub.Writer.TryComplete();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        Subscription[] subs;
        lock (_gate) { subs = _subscriptions; _subscriptions = []; }
        foreach (var s in subs) s.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private sealed class Subscription(InMemoryTelemetryBus bus, string filter, QualityOfService qos, Channel<TelemetryMessage> channel) : ITelemetrySubscription
    {
        private int _disposed;
        public string TopicFilter { get; } = filter;
        public QualityOfService Qos { get; } = qos;
        public ChannelWriter<TelemetryMessage> Writer => channel.Writer;
        public ChannelReader<TelemetryMessage> Reader => channel.Reader;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) bus.Remove(this);
            return ValueTask.CompletedTask;
        }
    }
}
