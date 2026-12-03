using System.Globalization;
using System.Runtime.CompilerServices;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;
using Azure.Messaging.EventHubs.Producer;
using CivilEngineering.DigitalTwin.Telemetry.Adapters;

namespace CivilEngineering.Integrations.Azure;

/// <summary>
/// <see cref="IEventHubAdapter"/> on Azure.Messaging.EventHubs, completing the DigitalTwin module's
/// <see cref="EventHubTelemetryTransport"/>. Sending packs events into as few <see cref="EventDataBatch"/>es as the size
/// limit allows (one partition key per call keeps a sensor's readings ordered); reading uses
/// <see cref="EventHubConsumerClient.ReadEventsAsync(bool, ReadEventOptions, CancellationToken)"/> from the latest event
/// across all partitions, which suits dashboards and prototypes. For checkpointed, load-balanced production processing
/// use an <c>EventProcessorClient</c> and feed the runtime directly.
/// </summary>
public sealed class AzureEventHubAdapter : IEventHubAdapter, IAsyncDisposable
{
    private readonly EventHubProducerClient _producer;
    private readonly Func<string, EventHubConsumerClient> _consumerFactory;
    private readonly Dictionary<string, EventHubConsumerClient> _consumers = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly bool _ownsClients;

    /// <summary>Creates an adapter from an Event Hubs connection string (namespace-level, with <paramref name="eventHubName"/>).</summary>
    public AzureEventHubAdapter(string connectionString, string eventHubName)
        : this(new EventHubProducerClient(connectionString, eventHubName), group => new EventHubConsumerClient(group, connectionString, eventHubName), ownsClients: true)
    {
    }

    /// <summary>Creates an adapter on existing clients (for Entra ID credentials, custom options or mocks).</summary>
    /// <param name="producer">Producer client.</param>
    /// <param name="consumerFactory">Creates a consumer client for a consumer group (called once per group).</param>
    /// <param name="ownsClients">Dispose the clients with the adapter.</param>
    public AzureEventHubAdapter(EventHubProducerClient producer, Func<string, EventHubConsumerClient> consumerFactory, bool ownsClients = false)
    {
        _producer = producer ?? throw new ArgumentNullException(nameof(producer));
        _consumerFactory = consumerFactory ?? throw new ArgumentNullException(nameof(consumerFactory));
        _ownsClients = ownsClients;
    }

    /// <summary>Wait time after which an idle read loop checks for cancellation.</summary>
    public TimeSpan MaximumWaitTime { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Maps one of our events to an SDK event (body and string application properties).</summary>
    public static EventData ToEventData(EventHubEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var data = new EventData(e.Body);
        foreach (var (k, v) in e.Properties) data.Properties[k] = v;
        return data;
    }

    /// <summary>Maps an SDK event back (application properties are converted to invariant strings).</summary>
    public static EventHubEvent FromEventData(EventData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in data.Properties)
            if (v is not null) props[k] = v is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : v.ToString() ?? "";
        return new EventHubEvent(data.EventBody.ToMemory(), props);
    }

    /// <inheritdoc />
    public async ValueTask SendAsync(IReadOnlyList<EventHubEvent> events, string? partitionKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0) return;
        var options = new CreateBatchOptions { PartitionKey = partitionKey };
        var batch = await _producer.CreateBatchAsync(options, cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var e in events)
            {
                var data = ToEventData(e);
                if (batch.TryAdd(data)) continue;
                if (batch.Count == 0) throw new InvalidOperationException($"An event of {e.Body.Length} bytes exceeds the Event Hubs batch size limit ({batch.MaximumSizeInBytes} bytes).");
                await _producer.SendAsync(batch, cancellationToken).ConfigureAwait(false);
                batch.Dispose();
                batch = await _producer.CreateBatchAsync(options, cancellationToken).ConfigureAwait(false);
                if (!batch.TryAdd(data)) throw new InvalidOperationException($"An event of {e.Body.Length} bytes exceeds the Event Hubs batch size limit.");
            }
            if (batch.Count > 0) await _producer.SendAsync(batch, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            batch.Dispose();
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<EventHubEvent> ReadAsync(string consumerGroup, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(consumerGroup);
        EventHubConsumerClient consumer;
        lock (_gate)
        {
            if (!_consumers.TryGetValue(consumerGroup, out consumer!))
                _consumers[consumerGroup] = consumer = _consumerFactory(consumerGroup);
        }
        var read = new ReadEventOptions { MaximumWaitTime = MaximumWaitTime };
        await foreach (var pe in consumer.ReadEventsAsync(startReadingAtEarliestEvent: false, read, cancellationToken).ConfigureAwait(false))
            if (pe.Data is { } data) yield return FromEventData(data);
    }

    /// <summary>Disposes owned clients.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_ownsClients) return;
        EventHubConsumerClient[] consumers;
        lock (_gate) consumers = [.. _consumers.Values];
        foreach (var c in consumers) await c.DisposeAsync().ConfigureAwait(false);
        await _producer.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Factory helpers for Event Hubs telemetry.</summary>
public static class AzureTelemetry
{
    /// <summary>
    /// Creates an <c>ITelemetryTransport</c> over Event Hubs: <see cref="EventHubTelemetryTransport"/> on an
    /// <see cref="AzureEventHubAdapter"/>. Dispose the returned adapter after the transport.
    /// </summary>
    public static (EventHubTelemetryTransport Transport, AzureEventHubAdapter Adapter) CreateEventHubTransport(
        string connectionString, string eventHubName, string consumerGroup = EventHubConsumerClient.DefaultConsumerGroupName)
    {
        var adapter = new AzureEventHubAdapter(connectionString, eventHubName);
        return (new EventHubTelemetryTransport(adapter, consumerGroup), adapter);
    }
}
