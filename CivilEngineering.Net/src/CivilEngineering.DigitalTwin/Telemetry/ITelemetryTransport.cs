using System.Threading.Channels;

namespace CivilEngineering.DigitalTwin.Telemetry;

/// <summary>Delivery guarantee requested for a message (MQTT 3.1.1 §4.3).</summary>
public enum QualityOfService
{
    /// <summary>At most once (fire and forget).</summary>
    AtMostOnce = 0,
    /// <summary>At least once (acknowledged; duplicates possible).</summary>
    AtLeastOnce = 1,
}

/// <summary>A message on a telemetry transport.</summary>
/// <param name="Topic">Topic name (MQTT-style, levels separated by '/').</param>
/// <param name="Payload">Opaque payload bytes (the runtime uses <see cref="TelemetryCodec"/> JSON).</param>
/// <param name="Qos">Quality of service the message was delivered with.</param>
/// <param name="Retain">MQTT retain flag.</param>
public sealed record TelemetryMessage(string Topic, ReadOnlyMemory<byte> Payload, QualityOfService Qos = QualityOfService.AtMostOnce, bool Retain = false);

/// <summary>An active subscription. Read messages from <see cref="Reader"/>; dispose to unsubscribe.</summary>
public interface ITelemetrySubscription : IAsyncDisposable
{
    /// <summary>The topic filter (may contain the MQTT wildcards '+' and '#').</summary>
    string TopicFilter { get; }

    /// <summary>Messages matching the filter, in arrival order.</summary>
    ChannelReader<TelemetryMessage> Reader { get; }
}

/// <summary>
/// Publish/subscribe abstraction for telemetry. Implemented by <see cref="InMemoryTelemetryBus"/>,
/// <see cref="Mqtt.MqttTelemetryClient"/>, and the adapter transports for Kafka and Azure Event Hubs.
/// </summary>
public interface ITelemetryTransport : IAsyncDisposable
{
    /// <summary>Publishes a message. Completes when the transport has accepted it (QoS 1: when acknowledged).</summary>
    ValueTask PublishAsync(TelemetryMessage message, CancellationToken cancellationToken = default);

    /// <summary>Subscribes to a topic filter.</summary>
    ValueTask<ITelemetrySubscription> SubscribeAsync(string topicFilter, QualityOfService qos = QualityOfService.AtMostOnce, CancellationToken cancellationToken = default);
}
