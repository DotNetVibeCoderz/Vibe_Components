using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.DigitalTwin.Telemetry.Adapters;
using CivilEngineering.DigitalTwin.Telemetry.Mqtt;

namespace CivilEngineering.DigitalTwin.Tests;

public class TelemetryTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Theory]
    // Examples from MQTT 3.1.1 §4.7.1.
    [InlineData("sport/tennis/player1/#", "sport/tennis/player1", true)]
    [InlineData("sport/tennis/player1/#", "sport/tennis/player1/ranking", true)]
    [InlineData("sport/tennis/player1/#", "sport/tennis/player1/score/wimbledon", true)]
    [InlineData("sport/#", "sport", true)]
    [InlineData("#", "sport/tennis", true)]
    [InlineData("sport/tennis/+", "sport/tennis/player1", true)]
    [InlineData("sport/tennis/+", "sport/tennis/player1/ranking", false)]
    [InlineData("sport/+", "sport", false)]
    [InlineData("sport/+", "sport/", true)]
    [InlineData("+/+", "/finance", true)]
    [InlineData("/+", "/finance", true)]
    [InlineData("+", "/finance", false)]
    [InlineData("#", "$SYS/broker", false)]
    [InlineData("+/monitor/Clients", "$SYS/monitor/Clients", false)]
    [InlineData("$SYS/#", "$SYS/broker", true)]
    [InlineData("cenet/+/strain_01", "cenet/br.span1/strain_01", true)]
    [InlineData("cenet/br", "cenet/br/x", false)]
    public void Topic_filter_matching_follows_mqtt_spec(string filter, string topic, bool expected)
    {
        Assert.True(MqttTopic.IsValidFilter(filter));
        Assert.Equal(expected, MqttTopic.Matches(filter, topic));
    }

    [Theory]
    [InlineData("sport/tennis#", false)]
    [InlineData("sport/#/ranking", false)]
    [InlineData("sport+", false)]
    [InlineData("+/tennis/#", true)]
    [InlineData("", false)]
    public void Topic_filter_validation(string filter, bool valid) => Assert.Equal(valid, MqttTopic.IsValidFilter(filter));

    [Theory]
    [InlineData(0, new byte[] { 0x00 })]
    [InlineData(127, new byte[] { 0x7F })]
    [InlineData(128, new byte[] { 0x80, 0x01 })]
    [InlineData(16_383, new byte[] { 0xFF, 0x7F })]
    [InlineData(16_384, new byte[] { 0x80, 0x80, 0x01 })]
    [InlineData(2_097_151, new byte[] { 0xFF, 0xFF, 0x7F })]
    [InlineData(2_097_152, new byte[] { 0x80, 0x80, 0x80, 0x01 })]
    [InlineData(268_435_455, new byte[] { 0xFF, 0xFF, 0xFF, 0x7F })]
    public void Remaining_length_varint_matches_spec_table(int value, byte[] encoded)
    {
        Span<byte> buf = stackalloc byte[4];
        int n = MqttCodec.WriteRemainingLength(buf, value);
        Assert.Equal(encoded, buf[..n].ToArray());
        Assert.Equal(n, MqttCodec.RemainingLengthSize(value));
        Assert.True(MqttCodec.TryReadRemainingLength(encoded, out var decoded, out var consumed));
        Assert.Equal((value, encoded.Length), (decoded, consumed));
    }

    [Fact]
    public void Remaining_length_rejects_malformed_and_detects_incomplete()
    {
        Assert.Throws<FormatException>(() => MqttCodec.TryReadRemainingLength(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x01 }, out _, out _));
        Assert.False(MqttCodec.TryReadRemainingLength(new byte[] { 0x80, 0x80 }, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => MqttCodec.WriteRemainingLength(new byte[4], 268_435_456));
    }

    [Fact]
    public void Connect_packet_layout_matches_spec()
    {
        var p = MqttCodec.Connect("c1", 60, true, "user", "pw");
        Assert.Equal(0x10, p[0]);
        Assert.Equal(p.Length - 2, p[1]);
        Assert.Equal(new byte[] { 0, 4, (byte)'M', (byte)'Q', (byte)'T', (byte)'T', 4, 0xC2, 0, 60 }, p[2..12]);
        var sub = MqttCodec.Subscribe(10, "a/#", QualityOfService.AtLeastOnce);
        Assert.Equal(new byte[] { 0x82, 8, 0, 10, 0, 3, (byte)'a', (byte)'/', (byte)'#', 1 }, sub);
        Assert.Equal(new byte[] { 0x62, 2, 0x12, 0x34 }, MqttCodec.PacketIdOnly(MqttPacketType.PubRel, 0x1234));
    }

    [Fact]
    public void Telemetry_codec_round_trips_single_and_batch_and_infers_sensor_from_topic()
    {
        var t = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var r = new SensorReading("strain_01", t, 412.5);
        Assert.Equal(r, TelemetryCodec.DecodeSingle(TelemetryCodec.Encode(r)));

        var batch = new[] { r, r with { Timestamp = t.AddSeconds(1), Value = -3e-5 } };
        var list = new List<SensorReading>();
        Assert.Equal(2, TelemetryCodec.Decode(TelemetryCodec.Encode(batch), null, list));
        Assert.Equal(batch, list);

        var inferred = TelemetryCodec.DecodeSingle("""{"timestamp":"2026-01-01T00:00:00Z","value":7}"""u8, "cenet/br/temp_01");
        Assert.Equal(new SensorReading("temp_01", t, 7), inferred);
        Assert.Throws<FormatException>(() => TelemetryCodec.DecodeSingle("""{"ts":1}"""u8, "x"));
        Assert.Throws<FormatException>(() => TelemetryCodec.DecodeSingle("{not json"u8, "x"));
    }

    [Fact]
    public async Task In_memory_bus_routes_by_wildcards_and_delivers_retained()
    {
        await using var bus = new InMemoryTelemetryBus();
        await using var all = await bus.SubscribeAsync("cenet/#");
        await using var strain = await bus.SubscribeAsync("cenet/+/strain_01");
        await bus.PublishAsync("cenet/br/strain_01", "a"u8.ToArray());
        await bus.PublishAsync("cenet/br/temp_01", "b"u8.ToArray());
        await bus.PublishAsync("other/x", "c"u8.ToArray());

        Assert.Equal(2, Drain(all.Reader).Count);
        var s = Drain(strain.Reader);
        Assert.Equal("cenet/br/strain_01", Assert.Single(s).Topic);

        await bus.PublishAsync(new TelemetryMessage("cenet/br/status", "online"u8.ToArray(), Retain: true));
        await using var late = await bus.SubscribeAsync("cenet/+/status");
        var retained = Assert.Single(Drain(late.Reader));
        Assert.True(retained.Retain);
        Assert.Equal("online", Encoding.UTF8.GetString(retained.Payload.Span));

        await strain.DisposeAsync();
        Assert.Equal(2, bus.SubscriberCount);
        await Assert.ThrowsAsync<ArgumentException>(async () => await bus.SubscribeAsync("bad#"));
    }

    [Fact]
    public async Task In_memory_bus_applies_back_pressure_when_subscriber_is_full()
    {
        await using var bus = new InMemoryTelemetryBus(new InMemoryBusOptions(SubscriberCapacity: 2));
        await using var sub = await bus.SubscribeAsync("#");
        await bus.PublishAsync("t", new byte[] { 1 });
        await bus.PublishAsync("t", new byte[] { 2 });
        var blocked = bus.PublishAsync("t", new byte[] { 3 }).AsTask();
        await Task.Delay(100);
        Assert.False(blocked.IsCompleted); // publisher waits for the slow consumer
        Assert.True(sub.Reader.TryRead(out var first));
        Assert.Equal(1, first.Payload.Span[0]);
        await blocked.WaitAsync(Timeout);
        Assert.Equal(2, Drain(sub.Reader).Count);
    }

    [Fact]
    public async Task Mqtt_client_publishes_and_subscribes_through_loopback_broker()
    {
        await using var broker = new MqttMiniBroker().Start();
        await using var pub = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port, "pub"));
        await using var subClient = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port, "sub"));
        await using var sub = await subClient.SubscribeAsync("cenet/+/strain_01", QualityOfService.AtLeastOnce);

        var reading = new SensorReading("strain_01", DateTimeOffset.FromUnixTimeMilliseconds(1_767_225_600_000), 512.25);
        await pub.PublishAsync("cenet/br/strain_01", TelemetryCodec.Encode(reading), QualityOfService.AtLeastOnce); // waits for PUBACK
        await pub.PublishAsync("cenet/br/strain_01", TelemetryCodec.Encode(reading with { Value = 1 }), QualityOfService.AtMostOnce);
        await pub.PublishAsync("cenet/br/temp_01", TelemetryCodec.Encode(reading with { SensorId = "temp_01" }));

        var m1 = await sub.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(reading, TelemetryCodec.DecodeSingle(m1.Payload.Span));
        Assert.Equal(QualityOfService.AtLeastOnce, m1.Qos);
        var m2 = await sub.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(1, TelemetryCodec.DecodeSingle(m2.Payload.Span).Value);
        Assert.Equal(QualityOfService.AtMostOnce, m2.Qos);
        await Task.Delay(100);
        Assert.False(sub.Reader.TryRead(out _)); // temp_01 does not match the filter
        Assert.Equal(3, broker.PublishCount);
    }

    [Fact]
    public async Task Mqtt_client_receives_large_payload_and_retained_messages()
    {
        await using var broker = new MqttMiniBroker().Start();
        await using var client = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port, "c"));
        var big = new byte[200_000]; // 3-byte Remaining Length
        new Random(1).NextBytes(big);
        await client.PublishAsync("cenet/blob", big, QualityOfService.AtLeastOnce, retain: true);
        await using var sub = await client.SubscribeAsync("cenet/#");
        var m = await sub.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.True(m.Retain);
        Assert.Equal(big, m.Payload.ToArray());
    }

    [Fact]
    public async Task Mqtt_keep_alive_sends_pingreq_and_gets_pingresp()
    {
        await using var broker = new MqttMiniBroker().Start();
        await using var client = await MqttTelemetryClient.ConnectAsync(
            new MqttClientOptions("127.0.0.1", broker.Port, "idle") { KeepAlive = TimeSpan.FromSeconds(1) });
        var deadline = DateTime.UtcNow + Timeout;
        while (client.PingResponses < 2 && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.True(client.PingResponses >= 2);
        Assert.True(broker.PingCount >= 2);
        Assert.True(client.IsConnected); // broker did not drop the idle client (1.5 x keep-alive rule)
    }

    [Fact]
    public async Task Mqtt_broker_refuses_bad_credentials_with_connack_code()
    {
        await using var broker = new MqttMiniBroker { Authenticate = (u, p) => u == "cenet" && p == "secret" }.Start();
        var ex = await Assert.ThrowsAsync<MqttException>(() =>
            MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port) { UserName = "cenet", Password = "wrong" }));
        Assert.Equal(MqttConnectReturnCode.BadUserNameOrPassword, ex.ReturnCode);
        await using var ok = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port) { UserName = "cenet", Password = "secret" });
        Assert.True(ok.IsConnected);
    }

    [Fact]
    public async Task Mqtt_last_will_is_published_when_client_drops_and_disconnect_is_clean()
    {
        await using var broker = new MqttMiniBroker().Start();
        await using var watcher = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port, "watcher"));
        await using var wills = await watcher.SubscribeAsync("cenet/status/#");

        // Raw TCP client that sends CONNECT with a will and then vanishes without DISCONNECT.
        using (var tcp = new System.Net.Sockets.TcpClient())
        {
            await tcp.ConnectAsync("127.0.0.1", broker.Port);
            var s = tcp.GetStream();
            await s.WriteAsync(MqttCodec.Connect("gw", 30, true, null, null, new TelemetryMessage("cenet/status/gw", "offline"u8.ToArray())));
            var connack = await MqttCodec.ReadPacketAsync(s, CancellationToken.None);
            Assert.Equal(MqttPacketType.ConnAck, connack!.Value.Type);
        }
        var will = await wills.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal("offline", Encoding.UTF8.GetString(will.Payload.Span));

        // A clean DISCONNECT does not publish the will.
        var graceful = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port, "gw2")
        { Will = new TelemetryMessage("cenet/status/gw2", "offline"u8.ToArray()) });
        await graceful.DisposeAsync();
        await Task.Delay(200);
        Assert.False(wills.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Mqtt_unsubscribe_stops_delivery_and_disconnect_event_fires()
    {
        var broker = new MqttMiniBroker().Start();
        var client = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port, "u"));
        var sub = await client.SubscribeAsync("a/b");
        await sub.DisposeAsync();
        await using var other = await client.SubscribeAsync("x");
        await client.PublishAsync("a/b", new byte[] { 1 }, QualityOfService.AtLeastOnce);
        await client.PublishAsync("x", new byte[] { 2 }, QualityOfService.AtLeastOnce);
        var m = await other.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal("x", m.Topic);

        var dropped = new TaskCompletionSource<Exception?>();
        client.Disconnected += e => dropped.TrySetResult(e);
        await broker.DisposeAsync(); // broker goes away
        var fault = await dropped.Task.WaitAsync(Timeout);
        Assert.NotNull(fault);
        Assert.False(client.IsConnected);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task Kafka_and_event_hub_adapters_map_topics_and_filter_with_wildcards()
    {
        var kafka = new FakeKafka();
        await using (var t = new KafkaTelemetryTransport(kafka, "telemetry"))
        {
            await using var sub = await t.SubscribeAsync("cenet/+/strain_01");
            await t.PublishAsync(new TelemetryMessage("cenet/br/strain_01", new byte[] { 1 }));
            await t.PublishAsync(new TelemetryMessage("cenet/br/temp_01", new byte[] { 2 }));
            Assert.Equal(("telemetry", "cenet/br/strain_01"), (kafka.Produced[0].Topic, kafka.Produced[0].Key));
            var m = await sub.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
            Assert.Equal("cenet/br/strain_01", m.Topic);
            await Task.Delay(50);
            Assert.False(sub.Reader.TryRead(out _));
        }

        var hub = new FakeEventHub();
        await using var eh = new EventHubTelemetryTransport(hub);
        await using var s2 = await eh.SubscribeAsync("cenet/#");
        await eh.PublishAsync(new TelemetryMessage("cenet/tn/conv_01", new byte[] { 9 }));
        Assert.Equal("cenet/tn/conv_01", hub.PartitionKeys[0]);
        var e = await s2.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(9, e.Payload.Span[0]);
    }

    private static List<TelemetryMessage> Drain(ChannelReader<TelemetryMessage> reader)
    {
        var list = new List<TelemetryMessage>();
        while (reader.TryRead(out var m)) list.Add(m);
        return list;
    }

    private sealed class FakeKafka : IKafkaClientAdapter
    {
        private readonly Channel<KafkaRecord> _log = Channel.CreateUnbounded<KafkaRecord>();
        public List<KafkaRecord> Produced { get; } = [];

        public ValueTask ProduceAsync(string topic, string? key, ReadOnlyMemory<byte> value, CancellationToken cancellationToken)
        {
            var r = new KafkaRecord(topic, key, value, 0, Produced.Count);
            Produced.Add(r);
            _log.Writer.TryWrite(r);
            return ValueTask.CompletedTask;
        }

        public async IAsyncEnumerable<KafkaRecord> ConsumeAsync(IReadOnlyList<string> topics, string groupId, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var r in _log.Reader.ReadAllAsync(cancellationToken))
                if (topics.Contains(r.Topic)) yield return r;
        }
    }

    private sealed class FakeEventHub : IEventHubAdapter
    {
        private readonly Channel<EventHubEvent> _log = Channel.CreateUnbounded<EventHubEvent>();
        public List<string?> PartitionKeys { get; } = [];

        public ValueTask SendAsync(IReadOnlyList<EventHubEvent> events, string? partitionKey, CancellationToken cancellationToken)
        {
            PartitionKeys.Add(partitionKey);
            foreach (var e in events) _log.Writer.TryWrite(e);
            return ValueTask.CompletedTask;
        }

        public IAsyncEnumerable<EventHubEvent> ReadAsync(string consumerGroup, CancellationToken cancellationToken) =>
            _log.Reader.ReadAllAsync(cancellationToken);
    }
}
