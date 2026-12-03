using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure;
using Azure.Core;
using Azure.DigitalTwins.Core;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;
using Azure.Messaging.EventHubs.Producer;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Dtdl;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.DigitalTwin.Telemetry.Adapters;
using CivilEngineering.Integrations.Azure;

namespace CivilEngineering.Integrations.Tests;

public class AzureTests
{
    private sealed class FakeResponse(int status = 200) : Response
    {
        public override int Status => status;
        public override string ReasonPhrase => "OK";
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = "test";
        public override void Dispose() { }
        protected override bool ContainsHeader(string name) => false;
        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];
        protected override bool TryGetHeader(string name, [NotNullWhen(true)] out string? value) { value = null; return false; }
        protected override bool TryGetHeaderValues(string name, [NotNullWhen(true)] out IEnumerable<string>? values) { values = null; return false; }
    }

    /// <summary>Mock built on the SDK's protected constructor and virtual methods; records the JSON the SDK would send.</summary>
    private sealed class RecordingTwinsClient : DigitalTwinsClient
    {
        public List<string[]> ModelCalls { get; } = [];
        public HashSet<string> ExistingModels { get; } = [];
        public Dictionary<string, string> Twins { get; } = [];
        public Dictionary<string, string> Relationships { get; } = [];
        public List<(string Id, string Patch)> Patches { get; } = [];
        public string? FailTwin { get; init; }

        public override Task<Response<DigitalTwinsModelData[]>> CreateModelsAsync(IEnumerable<string> dtdlModels, CancellationToken cancellationToken = default)
        {
            var models = dtdlModels.ToArray();
            ModelCalls.Add(models);
            var ids = models.Select(m => JsonNode.Parse(m)!["@id"]!.GetValue<string>()).ToArray();
            if (ids.Any(ExistingModels.Contains)) throw new RequestFailedException(409, "ModelIdAlreadyExists");
            foreach (var id in ids) ExistingModels.Add(id);
            return Task.FromResult(Response.FromValue(ids.Select(id => DigitalTwinsModelFactory.DigitalTwinsModelData(id: id)).ToArray(), new FakeResponse(201)));
        }

        public override Task<Response<T>> CreateOrReplaceDigitalTwinAsync<T>(string digitalTwinId, T digitalTwin, ETag? ifNoneMatch = null, CancellationToken cancellationToken = default)
        {
            if (digitalTwinId == FailTwin) throw new RequestFailedException(400, "ValidationFailed");
            lock (Twins) Twins[digitalTwinId] = JsonSerializer.Serialize(digitalTwin);
            return Task.FromResult(Response.FromValue(digitalTwin, new FakeResponse()));
        }

        public override Task<Response<T>> CreateOrReplaceRelationshipAsync<T>(string digitalTwinId, string relationshipId, T relationship, ETag? ifNoneMatch = null, CancellationToken cancellationToken = default)
        {
            lock (Relationships) Relationships[relationshipId] = JsonSerializer.Serialize(relationship);
            return Task.FromResult(Response.FromValue(relationship, new FakeResponse()));
        }

        public override Task<Response> UpdateDigitalTwinAsync(string digitalTwinId, JsonPatchDocument jsonPatchDocument, ETag? ifMatch = null, CancellationToken cancellationToken = default)
        {
            Patches.Add((digitalTwinId, jsonPatchDocument.ToString()));
            return Task.FromResult<Response>(new FakeResponse(204));
        }
    }

    private static TwinGraph SmallGraph()
    {
        var g = new TwinGraph();
        var b = g.Add("bridge1", CenetModels.Bridge, TwinKind.Bridge, "Kali Code bridge");
        b.Location = new Vec3(10, 20, 3);
        b.Set("totalLength", 40.0);
        b.AddComponent("maintenance", CenetModels.Maintenance).Set("inspector", "Dinas PU");
        g.Add("bridge1.span1", CenetModels.Span, TwinKind.Element).Set("length", 40.0);
        g.Add("lamp", "dtmi:example:Lamp;1");
        var r = g.Relate("bridge1", TwinGraph.HasPart, "bridge1.span1");
        r.Properties["order"] = JsonValue.Create(1);
        return g;
    }

    [Fact]
    public void Twin_payload_matches_the_azure_digital_twins_instance_shape()
    {
        var sync = new AzureDigitalTwinsSync(new RecordingTwinsClient());
        var json = JsonNode.Parse(JsonSerializer.Serialize(sync.ToBasicTwin(SmallGraph()["bridge1"])))!;
        Assert.Equal("bridge1", json["$dtId"]!.GetValue<string>());
        Assert.Equal(CenetModels.Bridge, json["$metadata"]!["$model"]!.GetValue<string>());
        Assert.Equal(40.0, json["totalLength"]!.GetValue<double>());
        Assert.Equal("Kali Code bridge", json["name"]!.GetValue<string>());
        Assert.Equal(20.0, json["y"]!.GetValue<double>());
        Assert.NotNull(json["maintenance"]!["$metadata"]);
        Assert.Equal("Dinas PU", json["maintenance"]!["inspector"]!.GetValue<string>());

        // Non-cenet models get no location properties their model may not define.
        var lamp = JsonNode.Parse(JsonSerializer.Serialize(sync.ToBasicTwin(SmallGraph()["lamp"])))!.AsObject();
        Assert.False(lamp.ContainsKey("x"));

        var rel = JsonNode.Parse(JsonSerializer.Serialize(AzureDigitalTwinsSync.ToBasicRelationship(SmallGraph().Relationships.Single())))!;
        Assert.Equal("bridge1", rel["$sourceId"]!.GetValue<string>());
        Assert.Equal("bridge1.span1", rel["$targetId"]!.GetValue<string>());
        Assert.Equal("hasPart", rel["$relationshipName"]!.GetValue<string>());
        Assert.Equal(1, rel["order"]!.GetValue<int>());
    }

    [Fact]
    public async Task Models_upload_in_dependency_order_and_skip_existing_ones()
    {
        var payloads = AzureDigitalTwinsSync.ModelPayloads(CenetModels.All.Reverse());
        var order = payloads.Select(p => JsonNode.Parse(p)!["@id"]!.GetValue<string>()).ToList();
        Assert.True(order.IndexOf(CenetModels.Asset) < order.IndexOf(CenetModels.Bridge));
        Assert.True(order.IndexOf(CenetModels.Maintenance) < order.IndexOf(CenetModels.Asset)); // component schema first
        Assert.Equal(CenetModels.All.Count, DtdlSerializer.Parse("[" + string.Join(",", payloads) + "]").Count);

        var client = new RecordingTwinsClient();
        var sync = new AzureDigitalTwinsSync(client);
        Assert.Equal(CenetModels.All.Count, (await sync.UploadModelsAsync()).Count);
        Assert.Single(client.ModelCalls); // one batch

        client.ExistingModels.Remove(CenetModels.Tunnel);
        var second = await sync.UploadModelsAsync();
        Assert.Equal([CenetModels.Tunnel], second);
    }

    [Fact]
    public async Task Graph_sync_writes_twins_then_relationships_and_collects_failures()
    {
        var client = new RecordingTwinsClient { FailTwin = "lamp" };
        var result = await new AzureDigitalTwinsSync(client).SyncGraphAsync(SmallGraph());
        Assert.Equal(2, result.TwinsWritten);
        Assert.Equal(1, result.RelationshipsWritten);
        Assert.False(result.Success);
        Assert.Equal("lamp", Assert.Single(result.Failures).Id);
        Assert.Contains("\"$model\":\"dtmi:cenet:bridge:Span;1\"", client.Twins["bridge1.span1"]);
        Assert.Contains("bridge1-hasPart-bridge1.span1", client.Relationships.Keys);
    }

    [Fact]
    public async Task Telemetry_derived_properties_are_patched_with_json_patch()
    {
        var twin = SmallGraph()["bridge1"];
        twin.LatestTelemetry["strain_01"] = new TelemetryValue(DateTimeOffset.UtcNow, 412.5);
        twin.LatestTelemetry["temp_01"] = new TelemetryValue(DateTimeOffset.UtcNow, double.NaN);
        var map = new Dictionary<string, string> { ["strain_01"] = "latestStrain", ["temp_01"] = "maintenance/airTemp", ["acc_01"] = "rmsAcc" };

        var patch = JsonNode.Parse(AzureDigitalTwinsSync.BuildTelemetryPatch(twin, map).ToString())!.AsArray();
        var op = Assert.Single(patch)!;
        Assert.Equal("add", op["op"]!.GetValue<string>());
        Assert.Equal("/latestStrain", op["path"]!.GetValue<string>());
        Assert.Equal(412.5, op["value"]!.GetValue<double>());

        var client = new RecordingTwinsClient();
        var sync = new AzureDigitalTwinsSync(client);
        Assert.True(await sync.PatchFromTelemetryAsync(twin, map));
        Assert.False(await sync.PatchFromTelemetryAsync(SmallGraph()["lamp"], map));
        await sync.PatchPropertiesAsync("bridge1", [new("maintenance/score", 3), new("firstNaturalFrequency", 2.05)]);
        Assert.Equal(2, client.Patches.Count);
        Assert.Contains("\"/maintenance/score\"", client.Patches[1].Patch);
    }

    // ------------------------------------------------------------------ Event Hubs

    private sealed class RecordingProducer(int eventsPerBatch) : EventHubProducerClient
    {
        public List<(string? PartitionKey, List<EventData> Events)> Sent { get; } = [];
        private readonly Dictionary<EventDataBatch, (string?, List<EventData>)> _stores = [];

        public override ValueTask<EventDataBatch> CreateBatchAsync(CreateBatchOptions options, CancellationToken cancellationToken = default)
        {
            var store = new List<EventData>();
            var batch = EventHubsModelFactory.EventDataBatch(1024 * 1024, store, options, _ => store.Count < eventsPerBatch);
            _stores[batch] = (options.PartitionKey, store);
            return ValueTask.FromResult(batch);
        }

        public override Task SendAsync(EventDataBatch eventBatch, CancellationToken cancellationToken = default)
        {
            var (key, store) = _stores[eventBatch];
            Sent.Add((key, [.. store]));
            return Task.CompletedTask;
        }

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ScriptedConsumer(IReadOnlyList<EventData> events) : EventHubConsumerClient
    {
        public override async IAsyncEnumerable<PartitionEvent> ReadEventsAsync(bool startReadingAtEarliestEvent, ReadEventOptions? readOptions = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var e in events) yield return new PartitionEvent(EventHubsModelFactory.PartitionContext("0"), e);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Event_hub_adapter_batches_by_size_and_keeps_topic_and_partition_key()
    {
        var producer = new RecordingProducer(eventsPerBatch: 2);
        await using var adapter = new AzureEventHubAdapter(producer, _ => throw new InvalidOperationException());
        var events = Enumerable.Range(0, 5).Select(i => new EventHubEvent(new byte[] { (byte)i }, new Dictionary<string, string> { ["k"] = $"v{i}" })).ToList();
        await adapter.SendAsync(events, "cenet/b1/strain_01", CancellationToken.None);
        Assert.Equal([2, 2, 1], producer.Sent.Select(s => s.Events.Count));
        Assert.All(producer.Sent, s => Assert.Equal("cenet/b1/strain_01", s.PartitionKey));
        Assert.Equal("v4", producer.Sent[2].Events[0].Properties["k"]);

        // Through the DigitalTwin transport: the topic travels as partition key and application property.
        await using var transport = new EventHubTelemetryTransport(adapter);
        await transport.PublishAsync(new TelemetryMessage("cenet/b1/temp_01", "{}"u8.ToArray()));
        var last = producer.Sent[^1];
        Assert.Equal("cenet/b1/temp_01", last.PartitionKey);
        Assert.Equal("cenet/b1/temp_01", last.Events.Single().Properties[EventHubTelemetryTransport.TopicProperty]);
    }

    [Fact]
    public async Task Event_hub_transport_delivers_matching_events_to_subscribers()
    {
        EventData Ev(string topic, byte b)
        {
            var e = new EventData(new BinaryData(new[] { b }));
            e.Properties[EventHubTelemetryTransport.TopicProperty] = topic;
            return e;
        }
        var consumer = new ScriptedConsumer([Ev("cenet/b1/strain_01", 1), Ev("cenet/b1/temp_01", 2), Ev("cenet/b2/strain_01", 3)]);
        string? group = null;
        await using var adapter = new AzureEventHubAdapter(new RecordingProducer(10), g => { group = g; return consumer; });
        await using var transport = new EventHubTelemetryTransport(adapter, "dashboards");
        await using var sub = await transport.SubscribeAsync("cenet/+/strain_01");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var a = await sub.Reader.ReadAsync(cts.Token);
        var b = await sub.Reader.ReadAsync(cts.Token);
        Assert.Equal(("cenet/b1/strain_01", (byte)1), (a.Topic, a.Payload.Span[0]));
        Assert.Equal(("cenet/b2/strain_01", (byte)3), (b.Topic, b.Payload.Span[0]));
        Assert.Equal("dashboards", group);
    }

    [EnvFact("CENET_EVENTHUBS_CS")]
    public async Task Live_event_hub_round_trip()
    {
        var cs = System.Environment.GetEnvironmentVariable("CENET_EVENTHUBS_CS")!;
        var hub = System.Environment.GetEnvironmentVariable("CENET_EVENTHUB_NAME") ?? "cenet-telemetry";
        var (transport, adapter) = AzureTelemetry.CreateEventHubTransport(cs, hub);
        await using (adapter)
        await using (transport)
        {
            await using var sub = await transport.SubscribeAsync("cenet/live/#");
            await Task.Delay(TimeSpan.FromSeconds(5)); // let the reader attach before publishing
            var topic = $"cenet/live/{Guid.NewGuid():N}";
            await transport.PublishAsync(new TelemetryMessage(topic, "{\"value\":1}"u8.ToArray()));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (true)
                if ((await sub.Reader.ReadAsync(cts.Token)).Topic == topic) break;
        }
    }
}
