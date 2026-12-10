using System.Net;
using OilGas.Core.Data;
using OilGas.SCADA;
using OilGas.SCADA.Mqtt;

namespace OilGas.Operations.Tests;

public class SparkplugBTests
{
    [Fact]
    public void EncodesKnownGoodVector()
    {
        // Payload { timestamp: 1, metrics: [{ name: "a", datatype: Double(10), double_value: 1.0 }], seq: 0 }
        // field 1 varint (08 01); field 2 len 14 (12 0E): name (0A 01 61), datatype (20 0A), double field 13 fixed64 (69 + 8 bytes);
        // field 3 varint (18 00)
        byte[] expected = [0x08, 0x01, 0x12, 0x0E, 0x0A, 0x01, 0x61, 0x20, 0x0A, 0x69, 0, 0, 0, 0, 0, 0, 0xF0, 0x3F, 0x18, 0x00];
        var p = new SparkplugBPayload { Timestamp = SparkplugPayload.FromEpochMs(1), Seq = 0 };
        p.Metrics.Add(new SparkplugBMetric { Name = "a", DataType = SparkplugDataType.Double, Value = 1.0 });
        Assert.Equal(expected, p.Encode());

        var d = SparkplugBPayload.Decode(expected);
        Assert.Equal(SparkplugPayload.FromEpochMs(1), d.Timestamp);
        Assert.Equal(0UL, d.Seq);
        var m = Assert.Single(d.Metrics);
        Assert.Equal("a", m.Name);
        Assert.Equal(SparkplugDataType.Double, m.DataType);
        Assert.Equal(1.0, m.Value);
        Assert.Null(m.Alias);
        Assert.Null(m.Timestamp);
    }

    [Fact]
    public void EncodesSignedIntsAliasesAndBooleansPerSpec()
    {
        // metric { alias: 5, datatype: Int32(3), int_value: (uint32)-1 } and metric { name: "b", datatype: Boolean(11), boolean_value: true }
        var p = new SparkplugBPayload();
        p.Metrics.Add(new SparkplugBMetric { Alias = 5, DataType = SparkplugDataType.Int32, Value = -1 });
        p.Metrics.Add(new SparkplugBMetric { Name = "b", DataType = SparkplugDataType.Boolean, Value = true });
        byte[] expected =
        [
            0x12, 0x0A, 0x10, 0x05, 0x20, 0x03, 0x50, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F,
            0x12, 0x07, 0x0A, 0x01, 0x62, 0x20, 0x0B, 0x70, 0x01,
        ];
        Assert.Equal(expected, p.Encode());
        var d = SparkplugBPayload.Decode(expected);
        Assert.Equal(-1, d.Metrics[0].Value);
        Assert.Equal(5UL, d.Metrics[0].Alias);
        Assert.Equal(true, d.Metrics[1].Value);
        Assert.Null(d.Timestamp);
        Assert.Null(d.Seq);
    }

    [Fact]
    public void RoundTripsAllScalarTypesPropertiesAndMetadata()
    {
        var ts = new DateTime(2026, 12, 10, 1, 2, 3, 456, DateTimeKind.Utc);
        var p = new SparkplugBPayload(ts, 255, [])
        {
            Uuid = "c0ffee", Body = [9, 8, 7],
        };
        (SparkplugDataType Type, object? Value)[] cases =
        [
            (SparkplugDataType.Int8, (sbyte)-5), (SparkplugDataType.Int16, (short)-300), (SparkplugDataType.Int32, int.MinValue),
            (SparkplugDataType.Int64, long.MinValue), (SparkplugDataType.UInt8, (byte)200), (SparkplugDataType.UInt16, (ushort)60000),
            (SparkplugDataType.UInt32, uint.MaxValue), (SparkplugDataType.UInt64, ulong.MaxValue), (SparkplugDataType.Float, 3.25f),
            (SparkplugDataType.Double, -1e300), (SparkplugDataType.Boolean, false), (SparkplugDataType.String, "héllo"),
            (SparkplugDataType.Text, "long text"), (SparkplugDataType.UUID, "72962b91-fa75-4ae6-8d28-b404dc7daf63"),
            (SparkplugDataType.DateTime, ts), (SparkplugDataType.Bytes, new byte[] { 1, 2, 3 }), (SparkplugDataType.Double, null),
        ];
        for (int i = 0; i < cases.Length; i++)
            p.Metrics.Add(new SparkplugBMetric
            {
                Name = $"m{i}", Alias = (ulong)i + 100, Timestamp = ts.AddSeconds(i), DataType = cases[i].Type, Value = cases[i].Value,
                IsNull = cases[i].Value is null, IsHistorical = i % 2 == 0, IsTransient = i % 3 == 0,
            });
        p.Metrics[0] = p.Metrics[0] with
        {
            Properties = new SparkplugBPropertySet().Add("engUnit", SparkplugDataType.String, "psi").Add("engHigh", SparkplugDataType.Double, 3000.0)
                .Add("quality", SparkplugDataType.Int32, 192).Add("nothing", SparkplugDataType.String, null)
                .Add("nested", SparkplugDataType.PropertySet, new SparkplugBPropertySet().Add("x", SparkplugDataType.Boolean, true)),
            MetaData = new SparkplugBMetaData { ContentType = "text/plain", Size = 42, IsMultiPart = false, Md5 = "abc", Description = "d" },
        };

        var d = SparkplugBPayload.Decode(p.Encode());
        Assert.Equal(ts, d.Timestamp);
        Assert.Equal(255UL, d.Seq);
        Assert.Equal("c0ffee", d.Uuid);
        Assert.Equal(new byte[] { 9, 8, 7 }, d.Body);
        Assert.Equal(cases.Length, d.Metrics.Count);
        for (int i = 0; i < cases.Length; i++)
        {
            var m = d.Metrics[i];
            Assert.Equal($"m{i}", m.Name);
            Assert.Equal((ulong)i + 100, m.Alias);
            Assert.Equal(ts.AddSeconds(i), m.Timestamp);
            Assert.Equal(cases[i].Type, m.DataType);
            Assert.Equal(i % 2 == 0, m.IsHistorical);
            Assert.Equal(i % 3 == 0, m.IsTransient);
            Assert.Equal(cases[i].Value is null, m.IsNull);
            Assert.Equal(cases[i].Value, m.Value);
        }
        var props = d.Metrics[0].Properties!;
        Assert.Equal(["engUnit", "engHigh", "quality", "nothing", "nested"], props.Keys);
        Assert.True(props.TryGet("engHigh", out var hi));
        Assert.Equal(3000.0, hi.Value);
        Assert.Equal(192, props.Values[2].Value);
        Assert.True(props.Values[3].IsNull);
        Assert.True(((SparkplugBPropertySet)props.Values[4].Value!).TryGet("x", out var x) && x.Value is true);
        Assert.Equal("text/plain", d.Metrics[0].MetaData!.ContentType);
        Assert.Equal(42UL, d.Metrics[0].MetaData!.Size);
        Assert.Equal(-5, d.Metrics[0].AsDouble());
    }

    [Fact]
    public void DecoderSkipsUnknownFieldsAndRejectsTruncation()
    {
        var p = new SparkplugBPayload(null, 3, [SparkplugBMetric.Create("x", 2.5)]);
        var bytes = p.Encode();
        // prepend unknown field 99 (varint) and append unknown field 6 (length-delimited)
        byte[] withUnknown = [0x98, 0x06, 0x2A, .. bytes, 0x32, 0x02, 0xAA, 0xBB];
        var d = SparkplugBPayload.Decode(withUnknown);
        Assert.Equal(2.5, d.Metrics[0].Value);
        Assert.Equal(3UL, d.Seq);
        Assert.Throws<FormatException>(() => SparkplugBPayload.Decode(bytes.AsSpan(0, bytes.Length - 3)));
    }

    [Fact]
    public void JsonSparkplugPayloadStillWorks()
    {
        var json = SparkplugPayload.Encode([new SparkplugMetric("WHP", 1450, DateTime.UtcNow)], DateTime.UtcNow, 7);
        var (_, seq, metrics) = SparkplugPayload.Decode(json);
        Assert.Equal(7UL, seq);
        Assert.Equal(1450, metrics[0].Value);
    }

    [Fact]
    public async Task EdgeNodeBirthDataDeathFlowIntoHostDriver()
    {
        await using var broker = new MqttBroker();
        int port = broker.Start(IPAddress.Loopback, 0);
        await using var host = new SparkplugHostDriver("SPB", new MqttClientOptions { Port = port, ClientId = "host" }, "Field");
        string whp = SparkplugHostDriver.Address("Field", "Edge1", "Well01", "WHP");
        string nodeTemp = SparkplugHostDriver.Address("Field", "Edge1", null, "CabinetTemp");
        var gotData = new TaskCompletionSource<TagValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gotDeath = new TaskCompletionSource<TagValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Subscribe(whp, v =>
        {
            if (v.Quality == Quality.Good && v.Value == 1500) gotData.TrySetResult(v);
            if (v.Quality == Quality.Bad) gotDeath.TrySetResult(v);
        });
        await host.ConnectAsync();

        var edge = new SparkplugEdgeNode(new MqttClientOptions { Port = port, ClientId = "edge1" }, "Field", "Edge1") { UseAliases = true };
        var commands = new TaskCompletionSource<SparkplugBPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        edge.CommandReceived += (t, p) => { if (t.MessageType == SparkplugMessageType.DCMD) commands.TrySetResult(p); };
        await edge.ConnectAsync([SparkplugBMetric.Create("CabinetTemp", 31.5)]);
        Assert.Equal(0UL, edge.Seq);
        await edge.PublishDeviceBirthAsync("Well01",
        [
            SparkplugBMetric.Create("WHP", 1450.0),
            SparkplugBMetric.Create("CHOKE_SP", SparkplugDataType.Float, 40f),
            SparkplugBMetric.Create("Running", SparkplugDataType.Boolean, true),
        ]);
        await edge.PublishDeviceDataAsync("Well01", [SparkplugBMetric.Create("WHP", 1500.0)]); // sent by alias only
        Assert.Equal(2UL, edge.Seq);

        var v = await gotData.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1500, v.Value);
        Assert.Equal(31.5, (await host.ReadAsync(nodeTemp)).Value);
        Assert.Equal(1, (await host.ReadAsync(SparkplugHostDriver.Address("Field", "Edge1", "Well01", "Running"))).Value);
        Assert.True(host.IsNodeOnline("Field", "Edge1"));
        Assert.Equal(0, host.SequenceGaps);

        // host write → DCMD with the birth data type (Float)
        await host.WriteAsync(SparkplugHostDriver.Address("Field", "Edge1", "Well01", "CHOKE_SP"), 55);
        var cmd = await commands.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("CHOKE_SP", cmd.Metrics[0].Name);
        Assert.Equal(55f, cmd.Metrics[0].Value);

        // rebirth request → NBIRTH/DBIRTH re-published (seq reset)
        var reborn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PayloadReceived += (t, _) => { if (t.MessageType == SparkplugMessageType.DBIRTH) reborn.TrySetResult(); };
        await host.RequestRebirthAsync("Field", "Edge1");
        await reborn.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, edge.RebirthCount);
        await edge.PublishDeviceDataAsync("Well01", [SparkplugBMetric.Create("WHP", 1510.0)]);

        // crash ⇒ broker publishes the NDEATH will (bdSeq matches the NBIRTH) ⇒ metrics go Bad
        await edge.AbortAsync();
        var dead = await gotDeath.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Quality.Bad, dead.Quality);
        Assert.False(host.IsNodeOnline("Field", "Edge1"));
        Assert.Equal(0, host.SequenceGaps);
        Assert.Equal(Quality.Bad, (await host.ReadAsync(nodeTemp)).Quality);
    }

    [Fact]
    public async Task HostDetectsSequenceGapAndRequestsRebirth()
    {
        await using var broker = new MqttBroker();
        int port = broker.Start(IPAddress.Loopback, 0);
        await using var host = new SparkplugHostDriver("SPB", new MqttClientOptions { Port = port, ClientId = "host2" });
        await host.ConnectAsync();
        await using var edge = new SparkplugEdgeNode(new MqttClientOptions { Port = port, ClientId = "edge2" }, "G", "E");
        var rebirth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        edge.CommandReceived += (t, p) => { if (p.Metrics.Any(m => m.Name == SparkplugEdgeNode.RebirthMetric)) rebirth.TrySetResult(); };
        await edge.ConnectAsync([SparkplugBMetric.Create("x", 1.0)]);

        for (int i = 0; i < 200 && !host.IsNodeOnline("G", "E"); i++) await Task.Delay(10); // NBIRTH seen first
        Assert.True(host.IsNodeOnline("G", "E"));
        // inject an out-of-sequence NDATA directly through the broker
        var bogus = new SparkplugBPayload(DateTime.UtcNow, 77, [SparkplugBMetric.Create("x", 2.0)]);
        await broker.PublishAsync(new MqttMessage(new SparkplugTopic("G", SparkplugMessageType.NDATA, "E").ToString(), bogus.Encode()));
        await rebirth.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, host.SequenceGaps);
        // value is 2 (bogus NDATA) or already 1 again (the rebirth NBIRTH may have arrived) — both are Good
        Assert.Equal(Quality.Good, (await host.ReadAsync(SparkplugHostDriver.Address("G", "E", null, "x"))).Quality);
    }
}
