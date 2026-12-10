using System.Net;
using OilGas.Core.Data;
using OilGas.Core.Events;
using OilGas.SCADA;
using OilGas.SCADA.Dnp3;
using OilGas.SCADA.Modbus;
using OilGas.SCADA.Mqtt;
using OilGas.SCADA.OpcUa;
using OilGas.SCADA.Simulation;

namespace OilGas.Operations.Tests;

public class ScadaTests
{
    [Fact]
    public void ModbusRtuCrcMatchesReferenceFrame()
    {
        // classic example: read 10 holding registers from slave 1 → CRC bytes C5 CD
        var frame = ModbusRtuCodec.Encode(1, [0x03, 0x00, 0x00, 0x00, 0x0A]);
        Assert.Equal(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD }, frame);
        Assert.True(ModbusRtuCodec.TryDecode(frame, out var slave, out var pdu));
        Assert.Equal(1, slave);
        Assert.Equal(5, pdu.Length);
        frame[3] ^= 0xFF;
        Assert.False(ModbusRtuCodec.TryDecode(frame, out _, out _));
    }

    [Theory]
    [InlineData(WordOrder.BigEndian)]
    [InlineData(WordOrder.WordSwap)]
    [InlineData(WordOrder.ByteSwap)]
    [InlineData(WordOrder.LittleEndian)]
    public void WordOrdersRoundTrip(WordOrder order)
    {
        Assert.Equal(1234.5f, ModbusConvert.ToFloat32(ModbusConvert.FromFloat32(1234.5f, order), order));
        Assert.Equal(-987654, ModbusConvert.ToInt32(ModbusConvert.FromInt32(-987654, order), order));
        Assert.Equal(Math.PI, ModbusConvert.ToFloat64(ModbusConvert.FromFloat64(Math.PI, order), order));
    }

    [Fact]
    public void WordSwapProducesCdab()
    {
        var abcd = ModbusConvert.FromFloat32(1f, WordOrder.BigEndian); // 0x3F80 0x0000
        var cdab = ModbusConvert.FromFloat32(1f, WordOrder.WordSwap);
        Assert.Equal(new ushort[] { 0x3F80, 0x0000 }, abcd);
        Assert.Equal(new ushort[] { 0x0000, 0x3F80 }, cdab);
    }

    [Fact]
    public async Task ModbusRtuMasterOverLoopbackTransport()
    {
        var store = new ModbusDataStore();
        store.SetInputFloat32(10, 42.25f);
        await using var master = new ModbusRtuMaster(new LoopbackRtuTransport(store, 7));
        Assert.Equal(42.25f, await master.ReadFloat32Async(7, 10, inputRegisters: true));
        await master.WriteSingleRegisterAsync(7, 3, 999);
        Assert.Equal(999, store.GetHoldingRegister(3));
    }

    [Fact]
    public async Task ModbusTcpClientServerAllFunctionCodes()
    {
        var store = new ModbusDataStore();
        await using var server = new ModbusTcpServer(store);
        int port = server.Start(IPAddress.Loopback, 0);
        await using var client = new ModbusTcpClient("127.0.0.1", port);
        await client.ConnectAsync();

        store.SetDiscreteInput(5, true);
        store.SetInputRegister(0, 1234);
        await client.WriteSingleCoilAsync(1, 2, true);                                   // FC5
        await client.WriteMultipleCoilsAsync(1, 10, [true, false, true]);                // FC15
        await client.WriteSingleRegisterAsync(1, 100, 4321);                             // FC6
        await client.WriteMultipleRegistersAsync(1, 200, [1, 2, 3]);                     // FC16
        await client.WriteFloat32Async(1, 300, 3.5f, WordOrder.WordSwap);

        Assert.True((await client.ReadCoilsAsync(1, 2, 1))[0]);                          // FC1
        Assert.Equal(new[] { true, false, true }, await client.ReadCoilsAsync(1, 10, 3));
        Assert.True((await client.ReadDiscreteInputsAsync(1, 5, 1))[0]);                 // FC2
        Assert.Equal(4321, (await client.ReadHoldingRegistersAsync(1, 100, 1))[0]);      // FC3
        Assert.Equal(new ushort[] { 1, 2, 3 }, await client.ReadHoldingRegistersAsync(1, 200, 3));
        Assert.Equal(1234, (await client.ReadInputRegistersAsync(1, 0, 1))[0]);          // FC4
        Assert.Equal(3.5f, await client.ReadFloat32Async(1, 300, WordOrder.WordSwap));

        var ex = await Assert.ThrowsAsync<ModbusException>(async () => await client.ReadHoldingRegistersAsync(1, 0, 200));
        Assert.Equal(ModbusExceptionCode.IllegalDataValue, ex.Code);
    }

    [Fact]
    public async Task ModbusDriverBlockReadsWithScalingThroughScanner()
    {
        var store = new ModbusDataStore();
        store.SetHoldingFloat32(0, 1500f);
        store.SetInputRegister(10, 16000); // raw counts
        await using var server = new ModbusTcpServer(store);
        int port = server.Start(IPAddress.Loopback, 0);

        var db = new TagDatabase();
        db.Add(new Tag("WHP", "hr:0:f32", "PLC1", TagDataType.Float32, "psi") { Limits = new AlarmLimits { Hi = 1400 } });
        db.Add(new Tag("LEVEL", "ir:10", "PLC1", TagDataType.UInt16, "%") { Scaling = new LinearScaling(0, 32000, 0, 100) });
        var bus = new EventBus();
        int raised = 0;
        bus.Subscribe<AlarmRaisedEvent>(_ => raised++);
        var alarms = new AlarmEngine(bus);
        await using var scanner = new ScadaScanner(db, alarms);
        scanner.AddDriver(new ModbusDriver("PLC1", "127.0.0.1", port));
        var seen = new List<TagValue>();
        scanner.Subscribe(seen.Add);
        await scanner.ScanOnceAsync();

        Assert.Equal(1500, db.Get("WHP").Current.Value, 3);
        Assert.Equal(50, db.Get("LEVEL").Current.Value, 6);
        Assert.Equal(2, seen.Count);
        Assert.Equal(1, raised);
        Assert.Single(alarms.ActiveAlarms);
    }

    [Fact]
    public void AlarmEngineFollowsIsa182StateMachine()
    {
        var bus = new EventBus();
        var events = new List<string>();
        bus.Subscribe<AlarmRaisedEvent>(_ => events.Add("raised"));
        bus.Subscribe<AlarmClearedEvent>(_ => events.Add("cleared"));
        bus.Subscribe<AlarmAcknowledgedEvent>(_ => events.Add("acked"));
        var eng = new AlarmEngine(bus);
        var lim = new AlarmLimits { Hi = 100, HiHi = 120, Deadband = 5 };
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        eng.Evaluate("PT-1", 105, t, Quality.Good, lim);
        var a = eng.Find("PT-1", AlarmType.Hi)!;
        Assert.Equal(AlarmState.ActiveUnacked, a.State);
        eng.Evaluate("PT-1", 98, t.AddSeconds(1), Quality.Good, lim); // within deadband → still active
        Assert.True(a.ConditionActive);
        eng.Evaluate("PT-1", 90, t.AddSeconds(2), Quality.Good, lim);
        Assert.Equal(AlarmState.ReturnedUnacked, a.State);
        Assert.True(eng.Acknowledge(a.Id, "op1"));
        Assert.Equal(AlarmState.Normal, a.State);

        eng.Evaluate("PT-1", 125, t.AddSeconds(3), Quality.Good, lim);
        Assert.Equal(AlarmState.ActiveUnacked, a.State);
        Assert.Equal(AlarmPriority.High, eng.Find("PT-1", AlarmType.HiHi)!.Priority);
        eng.Acknowledge(a.Id);
        Assert.Equal(AlarmState.ActiveAcked, a.State);
        eng.Evaluate("PT-1", 80, t.AddSeconds(4), Quality.Good, lim);
        Assert.Equal(AlarmState.Normal, a.State);

        eng.Evaluate("PT-1", 110, t.AddSeconds(5), Quality.Good, lim);
        eng.Shelve(a.Id, TimeSpan.FromMinutes(10), "maintenance", t.AddSeconds(6));
        Assert.Equal(AlarmState.Shelved, a.State);
        Assert.DoesNotContain(a, eng.ActiveAlarms);
        eng.ProcessShelving(t.AddMinutes(11));
        Assert.Equal(AlarmState.ActiveUnacked, a.State);
        Assert.Contains("raised", events);
        Assert.Contains("cleared", events);
        Assert.Contains("acked", events);
    }

    [Fact]
    public void MqttTopicMatching()
    {
        Assert.True(MqttTopic.Matches("field/+/whp", "field/well1/whp"));
        Assert.False(MqttTopic.Matches("field/+/whp", "field/well1/wht"));
        Assert.True(MqttTopic.Matches("field/#", "field/well1/esp/amps"));
        Assert.True(MqttTopic.Matches("field/#", "field"));
        Assert.False(MqttTopic.Matches("#", "$SYS/broker"));
        Assert.False(MqttTopic.IsValidFilter("a/#/b"));
    }

    [Fact]
    public async Task MqttClientBrokerPublishSubscribeQos0And1()
    {
        await using var broker = new MqttBroker();
        int port = broker.Start(IPAddress.Loopback, 0);
        await using var sub = new MqttClient(new MqttClientOptions { Port = port, ClientId = "sub", KeepAlive = TimeSpan.FromSeconds(5) });
        await using var pub = new MqttClient(new MqttClientOptions { Port = port, ClientId = "pub" });
        var got = new List<MqttMessage>();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sub.MessageReceived += m => { lock (got) { got.Add(m); if (got.Count == 3) tcs.TrySetResult(); } };
        await sub.ConnectAsync();
        await pub.ConnectAsync();
        await pub.PublishAsync("field/well1/whp", "1450", MqttQos.AtLeastOnce, retain: true); // PUBACK ⇒ broker stored it
        Assert.Equal(MqttQos.AtLeastOnce, await sub.SubscribeAsync("field/+/whp", MqttQos.AtLeastOnce)); // receives retained
        await pub.PublishAsync("field/well2/whp", "1500.5", MqttQos.AtLeastOnce);
        await pub.PublishAsync("field/well2/wht", "180", MqttQos.AtMostOnce); // not matched
        await pub.PublishAsync("field/well3/whp", "990", MqttQos.AtMostOnce);
        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True((await sub.PingAsync()) < TimeSpan.FromSeconds(5));
        lock (got)
        {
            Assert.Equal("1450", got[0].PayloadAsString);
            Assert.True(got[0].Retain);
            Assert.Contains(got, m => m.Topic == "field/well2/whp" && m.Qos == MqttQos.AtLeastOnce);
            Assert.DoesNotContain(got, m => m.Topic.EndsWith("wht"));
        }
    }

    [Fact]
    public async Task MqttDriverReadsSparkplugMetrics()
    {
        await using var broker = new MqttBroker();
        int port = broker.Start(IPAddress.Loopback, 0);
        var topic = new SparkplugTopic("Field", SparkplugMessageType.DDATA, "Edge1", "Well01").ToString();
        Assert.Equal("spBv1.0/Field/DDATA/Edge1/Well01", topic);
        Assert.Equal("Well01", SparkplugTopic.Parse(topic).DeviceId);
        await using var driver = new MqttDriver("MQ", new MqttClientOptions { Port = port });
        await driver.ConnectAsync();
        var tcs = new TaskCompletionSource<TagValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Subscribe(topic + "#WHP", v => tcs.TrySetResult(v));
        await driver.EnsureSubscribedAsync(topic + "#WHP");
        var payload = SparkplugPayload.Encode([new SparkplugMetric("WHP", 1234.5, DateTime.UtcNow), new SparkplugMetric("WHT", 170, DateTime.UtcNow)], DateTime.UtcNow, 1);
        await broker.PublishAsync(new MqttMessage(topic, payload));
        var v = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1234.5, v.Value);
        Assert.Equal(170, (await driver.ReadAsync(topic + "#WHT")).Value);
    }

    [Fact]
    public void Dnp3CrcAndLinkFrameRoundTrip()
    {
        // Reset link states frame: 05 64 05 C0 01 00 00 04 E9 21
        var reset = new Dnp3LinkFrame(0xC0, 1, 1024, []);
        Assert.Equal(new byte[] { 0x05, 0x64, 0x05, 0xC0, 0x01, 0x00, 0x00, 0x04, 0xE9, 0x21 }, reset.Encode());

        var data = new byte[40];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 7);
        var f = Dnp3LinkFrame.UnconfirmedData(true, 10, 1, data);
        var bytes = f.Encode();
        Assert.Equal(Dnp3LinkFrame.EncodedLength(40), bytes.Length);
        Assert.True(Dnp3LinkFrame.TryDecode(bytes, out var back, out int used));
        Assert.Equal(bytes.Length, used);
        Assert.Equal(data, back!.UserData);
        Assert.Equal(10, back.Destination);
        bytes[15] ^= 1;
        Assert.Throws<FormatException>(() => Dnp3LinkFrame.TryDecode(bytes, out _, out _));
    }

    [Fact]
    public void Dnp3ResponseParsingThroughMasterCodec()
    {
        var apdu = Dnp3ApduBuilder.Response(3, iin: 0x0002)
            .BinaryInputs(0, [true, false, true])
            .AnalogInputs32(0, [100, -5])
            .AnalogInputsFloat(10, [1450.5f])
            .AnalogEventsFloat([(7, 12.5f)])
            .ToArray();
        int seq = 0;
        var frames = Dnp3Transport.EncodeFrames(apdu, false, 1, 10, ref seq);
        var master = new Dnp3MasterCodec(1, 10);
        var all = frames.SelectMany(x => x).ToArray();
        var frags = master.Receive(all.AsSpan(0, 7)); // partial
        Assert.Empty(frags);
        frags = master.Receive(all.AsSpan(7));
        var frag = Assert.Single(frags);
        Assert.True(frag.Complete, frag.Error);
        Assert.True(frag.Class1Events);
        Assert.Equal(Dnp3FunctionCode.Response, frag.Function);
        var bi = frag.Points.Where(p => p.Type == Dnp3PointType.BinaryInput).ToList();
        Assert.Equal(new double[] { 1, 0, 1 }, bi.Select(p => p.Value));
        Assert.Contains(frag.Points, p => p.Type == Dnp3PointType.AnalogInput && p.Index == 1 && p.Value == -5);
        Assert.Contains(frag.Points, p => p.Group == 30 && p.Variation == 5 && p.Index == 10 && p.Value == 1450.5);
        Assert.Contains(frag.Points, p => p.Type == Dnp3PointType.AnalogInputEvent && p.Index == 7 && p.Value == 12.5);

        var poll = Dnp3Parser.Parse(Dnp3ApduBuilder.IntegrityPoll(0));
        Assert.Equal(Dnp3FunctionCode.Read, poll.Function);
        Assert.Equal(4, poll.Headers.Count);
    }

    [Fact]
    public async Task OpcUaSimulatedClientThroughDriver()
    {
        Assert.Equal("ns=2;s=Well01.WHP", NodeId.Parse("ns=2;s=Well01.WHP").ToString());
        Assert.Equal(NodeIdType.Numeric, NodeId.Parse("i=2258").IdType);
        var sim = new SimulatedOpcUaClient();
        var folder = sim.AddObject(NodeId.String(2, "Well01"), "Well01");
        sim.AddVariable(NodeId.String(2, "Well01.WHP"), "WHP", 1200.0, folder, unit: "psi");
        sim.AddVariable(NodeId.String(2, "Well01.CHOKE_SP"), "CHOKE_SP", 50.0, folder, writable: true);
        await sim.ConnectAsync();
        var browse = await sim.BrowseAsync(folder);
        Assert.Equal(2, browse.Count);
        var driver = new OpcUaDriver("OPC", sim);
        Assert.Equal(1200, (await driver.ReadAsync("ns=2;s=Well01.WHP")).Value);
        await driver.WriteAsync("ns=2;s=Well01.CHOKE_SP", 65);
        Assert.Equal(65, (await driver.ReadAsync("ns=2;s=Well01.CHOKE_SP")).Value);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await driver.WriteAsync("ns=2;s=Well01.WHP", 1));
        Assert.Equal(Quality.Bad, (await driver.ReadAsync("ns=2;s=Missing")).Quality);
    }

    [Fact]
    public async Task SimulatedOilfieldProducesRealisticValuesAndFaults()
    {
        var sim = new SimulatedOilfieldDriver("SIM", new SimulatedOilfieldOptions { WellCount = 3, RandomUpsets = false, StartTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) });
        sim.AutoAdvance = false;
        await sim.ConnectAsync();
        var tags = sim.CreateTags();
        Assert.Contains(tags, t => t.Name == "WELL-01.ESP.AMPS" && t.Limits is not null);
        sim.Advance(TimeSpan.FromMinutes(10));
        double qo = sim.GetValue("FIELD.QO");
        Assert.InRange(qo, 1000, 10000);
        Assert.InRange(sim.GetValue("SEP-01.LEVEL"), 40, 60);
        Assert.InRange(sim.GetValue("WELL-01.WHP"), 200, 2400);
        double vib0 = sim.GetValue("WELL-01.ESP.VIB");

        await sim.WriteAsync("WELL-02.CHOKE_SP", 20);
        sim.InjectFault(FaultScenario.EspDegradation, 0, 5);
        sim.InjectFault(FaultScenario.PipelineLeak, 0, 1);
        sim.Advance(TimeSpan.FromHours(3));
        Assert.True(sim.GetValue("WELL-01.ESP.VIB") > vib0 + 1);
        Assert.True(sim.GetValue("PIPE-01.QOUT") < sim.GetValue("PIPE-01.QIN") * 0.97);
        Assert.InRange(sim.GetValue("WELL-02.CHOKE"), 19, 21);

        sim.InjectFault(FaultScenario.CompressorTrip);
        sim.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(0, sim.GetValue("COMP-01.RUN"));
        Assert.True(sim.GetValue("FLARE.QG") > 500);
        sim.ClearFaults();
        Assert.Empty(sim.ActiveFaults);
    }
}
