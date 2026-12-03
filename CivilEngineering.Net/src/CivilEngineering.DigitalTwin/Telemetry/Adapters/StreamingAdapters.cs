using System.Threading.Channels;

namespace CivilEngineering.DigitalTwin.Telemetry.Adapters;

/// <summary>A record consumed from Kafka.</summary>
/// <param name="Topic">Kafka topic.</param>
/// <param name="Key">Record key (the transport stores the MQTT-style topic here).</param>
/// <param name="Value">Record value.</param>
/// <param name="Partition">Partition number.</param>
/// <param name="Offset">Offset within the partition.</param>
public sealed record KafkaRecord(string Topic, string? Key, ReadOnlyMemory<byte> Value, int Partition = 0, long Offset = 0);

/// <summary>
/// Contract for plugging an Apache Kafka client into <see cref="KafkaTelemetryTransport"/> without this library
/// taking a package dependency. Implement it in your application with e.g. Confluent.Kafka:
/// <list type="bullet">
/// <item><see cref="ProduceAsync"/> → <c>IProducer&lt;string?, byte[]&gt;.ProduceAsync(topic, new Message { Key = key, Value = value.ToArray() }, ct)</c>
/// (use <c>Acks.All</c> and <c>EnableIdempotence = true</c> for at-least-once without duplicates on retry).</item>
/// <item><see cref="ConsumeAsync"/> → a loop over <c>IConsumer&lt;string?, byte[]&gt;.Consume(ct)</c> after <c>Subscribe(topics)</c>,
/// yielding a <see cref="KafkaRecord"/> per message and committing offsets after the yield returns.</item>
/// </list>
/// </summary>
public interface IKafkaClientAdapter
{
    /// <summary>Produces one record and completes when the broker has acknowledged it.</summary>
    ValueTask ProduceAsync(string topic, string? key, ReadOnlyMemory<byte> value, CancellationToken cancellationToken);

    /// <summary>Consumes records from the given topics as part of <paramref name="groupId"/> until cancelled.</summary>
    IAsyncEnumerable<KafkaRecord> ConsumeAsync(IReadOnlyList<string> topics, string groupId, CancellationToken cancellationToken);
}

/// <summary>An event sent to / received from Azure Event Hubs.</summary>
/// <param name="Body">Event body.</param>
/// <param name="Properties">Application properties (the transport stores the MQTT-style topic under <see cref="EventHubTelemetryTransport.TopicProperty"/>).</param>
public sealed record EventHubEvent(ReadOnlyMemory<byte> Body, IReadOnlyDictionary<string, string> Properties);

/// <summary>
/// Contract for plugging Azure Event Hubs into <see cref="EventHubTelemetryTransport"/>. Implement with
/// Azure.Messaging.EventHubs:
/// <list type="bullet">
/// <item><see cref="SendAsync"/> → <c>EventHubProducerClient.CreateBatchAsync(new CreateBatchOptions { PartitionKey = partitionKey })</c>,
/// <c>TryAdd(new EventData(body) { Properties = ... })</c>, then <c>SendAsync(batch, ct)</c>.</item>
/// <item><see cref="ReadAsync"/> → <c>EventHubConsumerClient.ReadEventsAsync(ct)</c> for prototypes, or an
/// <c>EventProcessorClient</c> with blob checkpointing for production, mapping <c>EventData.EventBody</c> and
/// <c>Properties</c> to <see cref="EventHubEvent"/>.</item>
/// </list>
/// Event Hubs also exposes a Kafka-compatible endpoint, so <see cref="IKafkaClientAdapter"/> can be used instead.
/// </summary>
public interface IEventHubAdapter
{
    /// <summary>Sends events (one batch) with an optional partition key.</summary>
    ValueTask SendAsync(IReadOnlyList<EventHubEvent> events, string? partitionKey, CancellationToken cancellationToken);

    /// <summary>Reads events for a consumer group until cancelled.</summary>
    IAsyncEnumerable<EventHubEvent> ReadAsync(string consumerGroup, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="ITelemetryTransport"/> over Kafka. All telemetry goes to one Kafka topic (default
/// <c>cenet-telemetry</c>) with the MQTT-style topic as record key, so readings from one sensor stay ordered
/// within a partition; subscriptions apply MQTT wildcard matching to the key client-side.
/// </summary>
public sealed class KafkaTelemetryTransport(IKafkaClientAdapter adapter, string kafkaTopic = "cenet-telemetry", string groupId = "cenet-runtime")
    : AdapterTransportBase
{
    /// <inheritdoc />
    public override ValueTask PublishAsync(TelemetryMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return adapter.ProduceAsync(kafkaTopic, message.Topic, message.Payload, cancellationToken);
    }

    /// <inheritdoc />
    protected override async IAsyncEnumerable<TelemetryMessage> Source([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var r in adapter.ConsumeAsync([kafkaTopic], groupId, cancellationToken).ConfigureAwait(false))
            if (r.Key is not null) yield return new TelemetryMessage(r.Key, r.Value, QualityOfService.AtLeastOnce);
    }
}

/// <summary>
/// <see cref="ITelemetryTransport"/> over Azure Event Hubs. The MQTT-style topic is sent as the partition key and
/// as the application property <see cref="TopicProperty"/>; subscriptions filter on it with MQTT wildcards.
/// </summary>
public sealed class EventHubTelemetryTransport(IEventHubAdapter adapter, string consumerGroup = "$Default") : AdapterTransportBase
{
    /// <summary>Application property carrying the topic.</summary>
    public const string TopicProperty = "cenet-topic";

    /// <inheritdoc />
    public override ValueTask PublishAsync(TelemetryMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var props = new Dictionary<string, string>(1) { [TopicProperty] = message.Topic };
        return adapter.SendAsync([new EventHubEvent(message.Payload, props)], message.Topic, cancellationToken);
    }

    /// <inheritdoc />
    protected override async IAsyncEnumerable<TelemetryMessage> Source([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var e in adapter.ReadAsync(consumerGroup, cancellationToken).ConfigureAwait(false))
            if (e.Properties.TryGetValue(TopicProperty, out var topic))
                yield return new TelemetryMessage(topic, e.Body, QualityOfService.AtLeastOnce);
    }
}

/// <summary>
/// Base class for transports built on an external streaming platform: each subscription runs a pump that
/// reads <see cref="Source"/>, filters by MQTT topic filter and writes into a bounded channel (back-pressure
/// propagates to the platform consumer).
/// </summary>
public abstract class AdapterTransportBase : ITelemetryTransport
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Task> _pumps = [];
    private readonly Lock _gate = new();

    /// <summary>Per-subscription queue length.</summary>
    public int SubscriberCapacity { get; init; } = 4096;

    /// <inheritdoc />
    public abstract ValueTask PublishAsync(TelemetryMessage message, CancellationToken cancellationToken = default);

    /// <summary>The platform's message stream for this consumer.</summary>
    protected abstract IAsyncEnumerable<TelemetryMessage> Source(CancellationToken cancellationToken);

    /// <inheritdoc />
    public ValueTask<ITelemetrySubscription> SubscribeAsync(string topicFilter, QualityOfService qos = QualityOfService.AtMostOnce, CancellationToken cancellationToken = default)
    {
        if (!MqttTopic.IsValidFilter(topicFilter)) throw new ArgumentException($"Invalid topic filter '{topicFilter}'.", nameof(topicFilter));
        var channel = Channel.CreateBounded<TelemetryMessage>(new BoundedChannelOptions(SubscriberCapacity) { SingleWriter = true });
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var pump = Task.Run(async () =>
        {
            Exception? fault = null;
            try
            {
                await foreach (var m in Source(cts.Token).ConfigureAwait(false))
                    if (MqttTopic.Matches(topicFilter, m.Topic))
                        await channel.Writer.WriteAsync(m, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception ex) { fault = ex; }
            channel.Writer.TryComplete(fault);
        });
        lock (_gate) _pumps.Add(pump);
        return ValueTask.FromResult<ITelemetrySubscription>(new PumpSubscription(topicFilter, channel, cts, pump));
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        Task[] pumps;
        lock (_gate) pumps = [.. _pumps];
        await Task.WhenAll(pumps).ConfigureAwait(false);
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class PumpSubscription(string filter, Channel<TelemetryMessage> channel, CancellationTokenSource cts, Task pump) : ITelemetrySubscription
    {
        public string TopicFilter { get; } = filter;
        public ChannelReader<TelemetryMessage> Reader => channel.Reader;

        public async ValueTask DisposeAsync()
        {
            await cts.CancelAsync().ConfigureAwait(false);
            await pump.ConfigureAwait(false);
            cts.Dispose();
        }
    }
}
