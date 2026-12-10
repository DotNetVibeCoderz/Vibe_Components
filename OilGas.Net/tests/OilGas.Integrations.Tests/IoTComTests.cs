using System.Text;
using System.Threading.Channels;
using IoTCom.Net;
using IoTCom.Net.Protocols.Modbus;
using IoTCom.Net.Transports;
using OilGas.Core.Data;
using OilGas.Integrations.IoTCom;
using OilGas.SCADA;
using Xunit;

namespace OilGas.Integrations.Tests;

public class IoTComModbusTests
{
    [Fact]
    public async Task Reads_Writes_And_Scans_Through_InMemory_Modbus()
    {
        var store = new ModbusDataStore(1000, 1000, 1000, 1000);
        store.HoldingRegisters.SetSingle(100, 1234.5f);
        store.InputRegisters[10] = 16000;
        store.InputRegisters[11] = 42;
        store.Coils[5] = true;
        await using var listener = new InMemoryTransportListener("plc");
        await using var server = ModbusServer.Create(o => o.ListenInMemory(listener).WithStore(store));
        await server.StartAsync();

        await using var driver = IoTComModbusDriver.CreateInMemory("PLC1", listener);
        await driver.ConnectAsync();
        Assert.True(driver.IsConnected);

        var whp = await driver.ReadAsync("hr:100:f32");
        Assert.Equal(1234.5, whp.Value, 3);
        Assert.Equal(Quality.Good, whp.Quality);

        var many = await driver.ReadManyAsync(["ir:10", "ir:11", "co:5", "hr:100:f32", "bogus"]);
        Assert.Equal([16000d, 42d, 1d], many.Take(3).Select(v => v.Value));
        Assert.Equal(1234.5, many[3].Value, 3);
        Assert.Equal(Quality.Bad, many[4].Quality);

        await driver.WriteAsync("hr:200:f32", 77.25);
        Assert.Equal(77.25f, store.HoldingRegisters.GetSingle(200));
        await driver.WriteAsync("co:6", 1);
        Assert.True(store.Coils[6]);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await driver.WriteAsync("ir:1", 1));

        // End to end with the OilGas SCADA scanner.
        var db = new TagDatabase();
        db.Add(new Tag("WHP", "hr:100:f32", "PLC1", TagDataType.Float32, "psi"));
        db.Add(new Tag("LEVEL", "ir:10", "PLC1", TagDataType.UInt16, "%") { Scaling = new LinearScaling(0, 32000, 0, 100) });
        await using var scanner = new ScadaScanner(db).AddDriver(driver);
        await scanner.ScanOnceAsync();
        Assert.Equal(1234.5, db.Get("WHP").Current.Value, 3);
        Assert.Equal(50, db.Get("LEVEL").Current.Value, 6);
    }
}

public class IoTComMqttTests
{
    [Fact]
    public async Task Caches_Decodes_Notifies_And_Publishes()
    {
        var bus = new FakeBus();
        await using var driver = new IoTComMqttDriver("MQTT", bus, bus, subscriptionFilter: "field/#");
        await driver.ConnectAsync();
        Assert.True(driver.IsConnected);

        Assert.Equal(Quality.Bad, (await driver.ReadAsync("field/w1/whp")).Quality);

        var seen = new List<TagValue>();
        using var sub = driver.Subscribe("field/w1/telemetry#flow.oil", v => { lock (seen) seen.Add(v); });
        await bus.PublishAsync("field/w1/whp", Encoding.UTF8.GetBytes("1520.5"));
        await bus.PublishAsync("field/w1/telemetry", Encoding.UTF8.GetBytes("""{"whp": 1500, "flow": {"oil": 812.5}, "running": true}"""));
        await bus.PublishAsync("field/w1/status", Encoding.UTF8.GetBytes("""{"value": 3}"""));
        await WaitUntil(() => driver.MessagesReceived >= 3);

        Assert.Equal(1520.5, (await driver.ReadAsync("field/w1/whp")).Value);
        Assert.Equal(1500, (await driver.ReadAsync("field/w1/telemetry#whp")).Value);
        Assert.Equal(1, (await driver.ReadAsync("field/w1/telemetry#running")).Value);
        Assert.Equal(3, (await driver.ReadAsync("field/w1/status")).Value);
        Assert.Equal(Quality.Bad, (await driver.ReadAsync("field/w1/telemetry#missing")).Quality);
        lock (seen) Assert.Equal(812.5, Assert.Single(seen).Value);

        await driver.WriteAsync("field/w1/choke/sp", 32);
        Assert.Contains(bus.Published, p => p.Topic == "field/w1/choke/sp" && p.Text == "32");
        await driver.WriteAsync("field/w1/cmd#setpoint", 1.5);
        Assert.Contains(bus.Published, p => p.Topic == "field/w1/cmd" && p.Text == """{"setpoint":1.5}""");

        await driver.DisconnectAsync();
        Assert.False(driver.IsConnected);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    /// <summary>In-process stand-in for an MQTT broker connection (no network).</summary>
    private sealed class FakeBus : ISubscriber<ReadOnlyMemory<byte>>, IPublisher<ReadOnlyMemory<byte>>
    {
        private readonly Channel<Message<ReadOnlyMemory<byte>>> _channel = Channel.CreateUnbounded<Message<ReadOnlyMemory<byte>>>();
        public List<(string Topic, string Text)> Published { get; } = [];

        public ValueTask PublishAsync(string topic, ReadOnlyMemory<byte> message, PublishOptions? options = null, CancellationToken ct = default)
        {
            lock (Published) Published.Add((topic, Encoding.UTF8.GetString(message.Span)));
            return _channel.Writer.WriteAsync(new Message<ReadOnlyMemory<byte>>(topic, message.ToArray(), DateTimeOffset.UtcNow), ct);
        }

        public IAsyncEnumerable<Message<ReadOnlyMemory<byte>>> SubscribeAsync(string filter, CancellationToken ct = default) =>
            _channel.Reader.ReadAllAsync(ct);
    }
}
