using System.Net;
using OilGas.Core.Data;
using OilGas.SCADA;
using OilGas.SCADA.OpcUa;
using OilGas.SCADA.Simulation;

namespace OilGas.Operations.Tests;

public class OpcUaTcpTests
{
    private static async Task<(OpcUaTcpServer Server, OpcUaTcpClient Client)> StartAsync(OpcUaAddressSpace? space = null, Func<string, OpcUaTcpClient>? makeClient = null, OpcUaTcpServer? server = null)
    {
        server ??= new OpcUaTcpServer(space);
        server.Start(IPAddress.Loopback, 0);
        var client = makeClient?.Invoke(server.EndpointUrl) ?? new OpcUaTcpClient(server.EndpointUrl);
        await client.ConnectAsync();
        return (server, client);
    }

    // ---------------------------------------------------------------- encoding

    [Fact]
    public void NodeIdUsesCompactBinaryForms()
    {
        static byte[] Enc(NodeId id) { var w = new UaBinaryWriter(); w.WriteNodeId(id); return w.ToArray(); }
        Assert.Equal(new byte[] { 0x00, 0x55 }, Enc(NodeId.Parse("i=85")));                       // two-byte
        Assert.Equal(new byte[] { 0x01, 0x02, 0xE8, 0x03 }, Enc(NodeId.Parse("ns=2;i=1000")));     // four-byte
        Assert.Equal(new byte[] { 0x02, 0x00, 0x00, 0x70, 0x11, 0x01, 0x00 }, Enc(NodeId.Numeric(0, 70000))); // numeric
        Assert.Equal(new byte[] { 0x03, 0x01, 0x00, 0x02, 0x00, 0x00, 0x00, (byte)'A', (byte)'B' }, Enc(NodeId.String(1, "AB")));
        var g = Enc(NodeId.FromGuid(4, Guid.Parse("72962b91-fa75-4ae6-8d28-b404dc7daf63")));
        Assert.Equal(new byte[] { 0x04, 0x04, 0x00, 0x91, 0x2B, 0x96, 0x72, 0x75, 0xFA, 0xE6, 0x4A, 0x8D, 0x28, 0xB4, 0x04, 0xDC, 0x7D, 0xAF, 0x63 }, g);
        Assert.Equal(new byte[] { 0x05, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 1, 2, 3 }, Enc(NodeId.FromOpaque(0, [1, 2, 3])));
        Assert.Equal(NodeId.Parse("i=0085"), NodeId.Numeric(0, 85)); // canonical text form
    }

    [Fact]
    public void NodeIdAndExpandedNodeIdRoundTripRandomized()
    {
        var rnd = new Random(42);
        for (int i = 0; i < 2000; i++)
        {
            ushort ns = (ushort)(rnd.Next(4) == 0 ? rnd.Next(0, 65536) : rnd.Next(0, 4));
            NodeId id = rnd.Next(4) switch
            {
                0 => NodeId.Numeric(ns, (uint)rnd.NextInt64(0, uint.MaxValue + 1L)),
                1 => NodeId.String(ns, "tag-" + rnd.Next() + (rnd.Next(2) == 0 ? "/üñî" : "")),
                2 => NodeId.FromGuid(ns, Guid.NewGuid()),
                _ => NodeId.FromOpaque(ns, RandomBytes(rnd, rnd.Next(0, 40))),
            };
            var w = new UaBinaryWriter();
            w.WriteNodeId(id);
            var ex = new ExpandedNodeId(id, rnd.Next(2) == 0 ? "urn:x:" + i : null, (uint)rnd.Next(0, 3));
            w.WriteExpandedNodeId(ex);
            var r = new UaBinaryReader(w.ToArray());
            Assert.Equal(id, r.ReadNodeId());
            Assert.Equal(ex, r.ReadExpandedNodeId());
            Assert.Equal(0, r.Remaining);
            Assert.Equal(id, NodeId.Parse(id.ToString()));
        }
    }

    private static byte[] RandomBytes(Random rnd, int n) { var b = new byte[n]; rnd.NextBytes(b); return b; }

    [Fact]
    public void VariantAndDataValueRoundTripRandomized()
    {
        var rnd = new Random(7);
        var t0 = new DateTime(2026, 12, 10, 8, 30, 15, DateTimeKind.Utc).AddTicks(1234567);
        Func<object?>[] gens =
        [
            () => rnd.Next(2) == 0, () => (sbyte)rnd.Next(-128, 128), () => (byte)rnd.Next(256), () => (short)rnd.Next(short.MinValue, short.MaxValue),
            () => (ushort)rnd.Next(65536), () => rnd.Next(int.MinValue, int.MaxValue), () => (uint)rnd.NextInt64(0, uint.MaxValue),
            () => rnd.NextInt64(long.MinValue, long.MaxValue), () => (ulong)rnd.NextInt64(), () => (float)rnd.NextDouble() * 1e6f,
            () => rnd.NextDouble() * 1e9 - 5e8, () => "s" + rnd.Next() + "-ñ", () => t0.AddSeconds(rnd.Next(1_000_000)), () => Guid.NewGuid(),
            () => RandomBytes(rnd, rnd.Next(0, 64)), () => NodeId.String(2, "n" + rnd.Next()), () => new ExpandedNodeId(NodeId.Numeric(1, 5), "urn:a", 2),
            () => new StatusCode(0x80340000), () => new QualifiedName(3, "Q" + rnd.Next()), () => new LocalizedText("en", "T" + rnd.Next()),
            () => new ExtensionObject(NodeId.Numeric(0, 811), RandomBytes(rnd, 9)),
            () => new double[] { 1.5, double.NaN, -3 }, () => new int[] { 1, -2, 3 }, () => new string?[] { "a", null, "c" },
            () => new bool[] { true, false }, () => new NodeId[] { NodeId.Numeric(0, 85), NodeId.String(2, "x") },
            () => new object?[] { 1.0, "two", 3, null }, () => new DateTime[] { t0 }, () => new LocalizedText[] { new("x") },
            () => new byte[]?[] { [1, 2], null }, () => null,
        ];
        for (int iter = 0; iter < 500; iter++)
        {
            var value = gens[rnd.Next(gens.Length)]();
            var status = rnd.Next(3) == 0 ? new StatusCode(0x40000000) : StatusCode.Good;
            var dv = new DataValue(value, status, rnd.Next(2) == 0 ? t0 : default, rnd.Next(2) == 0 ? t0.AddMinutes(1) : default);
            var w = new UaBinaryWriter();
            w.WriteVariantValue(value);
            w.WriteDataValue(dv);
            var r = new UaBinaryReader(w.ToArray());
            var v = r.ReadVariant();
            var back = r.ReadDataValue();
            Assert.Equal(0, r.Remaining);
            AssertSame(value, v.Value);
            AssertSame(value, back.Value);
            Assert.Equal(dv.Status, back.Status);
            Assert.Equal(dv.SourceTimestamp, back.SourceTimestamp);
            Assert.Equal(dv.ServerTimestamp, back.ServerTimestamp);
        }
    }

    private static void AssertSame(object? expected, object? actual)
    {
        if (expected is ExtensionObject eo)
        {
            var a = Assert.IsType<ExtensionObject>(actual);
            Assert.Equal(eo.TypeId, a.TypeId);
            Assert.Equal(eo.Body, a.Body);
        }
        else if (expected is double d && double.IsNaN(d)) Assert.True(actual is double x && double.IsNaN(x));
        else Assert.True(Variant.ValueEquals(expected, actual), $"{expected} != {actual}");
    }

    [Fact]
    public void MultiDimensionalVariantKeepsDimensions()
    {
        var w = new UaBinaryWriter();
        w.WriteVariant(new Variant(UaBuiltInType.Double, new double[] { 1, 2, 3, 4, 5, 6 }, true, [2, 3]));
        var v = new UaBinaryReader(w.ToArray()).ReadVariant();
        Assert.True(v.IsArray);
        Assert.Equal(new[] { 2, 3 }, v.ArrayDimensions);
        Assert.Equal(new double[] { 1, 2, 3, 4, 5, 6 }, (double[])v.Value!);
    }

    [Fact]
    public void TruncatedInputThrowsDecodingError()
    {
        var w = new UaBinaryWriter();
        w.WriteString("hello world");
        var bytes = w.ToArray()[..6];
        var ex = Assert.Throws<OpcUaServiceException>(() => new UaBinaryReader(bytes).ReadString());
        Assert.True(ex.Status.IsBad);
    }

    // ---------------------------------------------------------------- client <-> server

    private static OpcUaAddressSpace DemoSpace(out NodeId whp, out NodeId sp, out NodeId well)
    {
        var space = new OpcUaAddressSpace();
        ushort ns = space.RegisterNamespace("urn:test:field");
        well = space.AddFolder(new NodeId(ns, NodeIdType.String, "Well01"), "Well01", null, ns).NodeId;
        whp = space.AddVariable(new NodeId(ns, NodeIdType.String, "Well01.WHP"), "WHP", 1450.5, well, unit: "psi").NodeId;
        sp = space.AddVariable(new NodeId(ns, NodeIdType.String, "Well01.CHOKE_SP"), "CHOKE_SP", 40f, well, writable: true).NodeId;
        space.AddVariable(new NodeId(ns, NodeIdType.String, "Well01.Name"), "Name", "Well 01", well);
        space.AddVariable(new NodeId(ns, NodeIdType.String, "Well01.Running"), "Running", true, well, writable: true);
        return space;
    }

    [Fact]
    public async Task HandshakeEndpointsReadWriteBrowse()
    {
        var space = DemoSpace(out var whp, out var sp, out var well);
        var (server, client) = await StartAsync(space, url => new OpcUaTcpClient(url) { MaxReferencesPerNode = 2 });
        await using var _s = server;
        await using var _c = client;
        Assert.True(client.IsConnected);
        Assert.Equal(1, server.SessionCount);
        Assert.NotEqual(0u, client.SecureChannelId);
        Assert.False(client.SessionId.IsNull);

        var eps = await client.GetEndpointsAsync();
        var ep = Assert.Single(eps);
        Assert.Equal(UaIds.SecurityPolicyNone, ep.SecurityPolicyUri);
        Assert.Equal(UaMessageSecurityMode.None, ep.SecurityMode);
        Assert.Contains(ep.UserIdentityTokens, t => t.TokenType == UaUserTokenType.Anonymous);

        // standard nodes
        var nsArray = await client.ReadAsync(NodeId.Numeric(0, UaIds.Server_NamespaceArray));
        Assert.Contains("urn:test:field", (string?[])nsArray.Value!);
        var now = await client.ReadAsync(NodeId.Numeric(0, UaIds.Server_ServerStatus_CurrentTime));
        Assert.InRange((DateTime)now.Value!, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));

        // Read value + attributes
        var v = await client.ReadAsync(whp);
        Assert.True(v.Status.IsGood);
        Assert.Equal(1450.5, v.Value);
        var attrs = await client.ReadAttributesAsync([new ReadValueId(whp, UaAttributeId.DisplayName), new ReadValueId(whp, UaAttributeId.DataType),
            new ReadValueId(whp, UaAttributeId.NodeClass), new ReadValueId(well, UaAttributeId.Value), new ReadValueId(NodeId.String(2, "nope"))]);
        Assert.Equal("WHP", ((LocalizedText)attrs[0].Value!).Text);
        Assert.Equal(NodeId.Numeric(0, (uint)UaBuiltInType.Double), attrs[1].Value);
        Assert.Equal((int)NodeClass.Variable, attrs[2].Value);
        Assert.Equal(StatusCode.BadAttributeIdInvalid, attrs[3].Status);
        Assert.Equal(StatusCode.BadNodeIdUnknown, attrs[4].Status);

        // Write (double coerced to the Float variable), not-writable, unknown
        Assert.True((await client.WriteAsync(sp, 55.0)).IsGood);
        var spv = await client.ReadAsync(sp);
        Assert.IsType<float>(spv.Value);
        Assert.Equal(55f, spv.Value);
        Assert.Equal(StatusCode.BadNotWritable, await client.WriteAsync(whp, 1.0));
        Assert.Equal(StatusCode.BadNodeIdUnknown, await client.WriteAsync(NodeId.String(2, "nope"), 1.0));
        Assert.Equal(StatusCode.BadTypeMismatch, await client.WriteAsync(sp, "not a number"));

        // Browse with 2 refs per call ⇒ BrowseNext continuation points
        var children = await client.BrowseAsync(well);
        Assert.Equal(["WHP", "CHOKE_SP", "Name", "Running"], children.Select(c => c.BrowseName));
        Assert.All(children, c => Assert.Equal(NodeClass.Variable, c.NodeClass));
        var objects = await client.BrowseAsync(NodeId.ObjectsFolder);
        Assert.Contains(objects, o => o.BrowseName == "Server");
        Assert.Contains(objects, o => o.NodeId == well);
        var inverse = await client.BrowseReferencesAsync(whp, UaBrowseDirection.Inverse);
        Assert.Equal(well, Assert.Single(inverse).NodeId.NodeId);

        await client.DisconnectAsync();
        Assert.False(client.IsConnected);
        for (int i = 0; i < 50 && server.SessionCount > 0; i++) await Task.Delay(20);
        Assert.Equal(0, server.SessionCount);
    }

    [Fact]
    public async Task OpcUaDriverOverTcpClientWorksWithScanner()
    {
        var space = DemoSpace(out var whp, out var sp, out _);
        await using var server = new OpcUaTcpServer(space);
        server.Start(IPAddress.Loopback, 0);
        await using var driver = new OpcUaDriver("UA", new OpcUaTcpClient(server.EndpointUrl)) { SamplingInterval = TimeSpan.FromMilliseconds(20) };
        var got = new TaskCompletionSource<TagValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Subscribe(whp.ToString(), v => { if (v.Value == 1500) got.TrySetResult(v); }); // before connect: armed on connect
        await driver.ConnectAsync();
        var tv = await driver.ReadAsync(whp.ToString());
        Assert.Equal(1450.5, tv.Value);
        Assert.Equal(Quality.Good, tv.Quality);
        await driver.WriteAsync(sp.ToString(), 42);
        Assert.Equal(42, (await driver.ReadAsync(sp.ToString())).Value);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await driver.WriteAsync(whp.ToString(), 1));
        space.SetValue(whp, 1500.0);
        Assert.Equal(1500, (await got.Task.WaitAsync(TimeSpan.FromSeconds(10))).Value);
    }

    [Fact]
    public async Task SubscriptionDeliversDataChangesAndStopsAfterDispose()
    {
        var space = DemoSpace(out var whp, out _, out _);
        var (server, client) = await StartAsync(space);
        await using var _s = server;
        await using var _c = client;
        var values = new List<double>();
        var gotInitial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gotChanges = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = await client.SubscribeAsync(whp, TimeSpan.FromMilliseconds(20), (id, dv) =>
        {
            Assert.Equal(whp, id);
            lock (values)
            {
                values.Add(dv.AsDouble());
                if (values.Count == 1) gotInitial.TrySetResult();
                if (values.Contains(1600)) gotChanges.TrySetResult();
            }
        });
        Assert.True(item.Status.IsGood);
        Assert.NotEqual(0u, item.MonitoredItemId);
        await gotInitial.Task.WaitAsync(TimeSpan.FromSeconds(10));
        space.SetValue(whp, 1500.0);
        await Task.Delay(100);
        space.SetValue(whp, 1600.0);
        await gotChanges.Task.WaitAsync(TimeSpan.FromSeconds(10));
        lock (values)
        {
            Assert.Equal(1450.5, values[0]);
            Assert.Contains(1500.0, values);
        }
        await item.DisposeAsync();
        int count; lock (values) count = values.Count;
        space.SetValue(whp, 1700.0);
        await Task.Delay(300);
        lock (values) Assert.Equal(count, values.Count);

        // unknown node ⇒ Bad status from CreateMonitoredItems
        await Assert.ThrowsAsync<OpcUaServiceException>(async () => await client.SubscribeAsync(NodeId.String(2, "missing"), TimeSpan.FromMilliseconds(20), (_, _) => { }));
    }

    [Fact]
    public async Task ChunkedLargeReadAndByteStringRoundTrip()
    {
        var space = new OpcUaAddressSpace();
        ushort ns = space.RegisterNamespace("urn:test:bulk");
        var folder = space.AddFolder(new NodeId(ns, NodeIdType.String, "Bulk"), "Bulk", null, ns).NodeId;
        var ids = new NodeId[5000];
        for (int i = 0; i < ids.Length; i++) ids[i] = space.AddVariable(new NodeId(ns, NodeIdType.String, $"Bulk.V{i:0000}"), $"V{i:0000}", i * 0.5, folder).NodeId;
        var blobId = space.AddVariable(new NodeId(ns, NodeIdType.String, "Bulk.Blob"), "Blob", Array.Empty<byte>(), folder, writable: true).NodeId;

        // 8 KiB chunks in both directions ⇒ the 5,000-node request and response are split into many 'C' chunks
        var (server, client) = await StartAsync(space, url => new OpcUaTcpClient(url) { ReceiveBufferSize = 8192, SendBufferSize = 8192 });
        await using var _s = server;
        await using var _c = client;
        Assert.Equal((8192, 8192), client.NegotiatedBufferSizes);
        var values = await client.ReadManyAsync(ids);
        Assert.Equal(5000, values.Count);
        for (int i = 0; i < ids.Length; i++) Assert.Equal(i * 0.5, values[i].Value);

        var blob = new byte[1_000_003];
        new Random(3).NextBytes(blob);
        Assert.True((await client.WriteAsync(blobId, blob)).IsGood);
        Assert.Equal(blob, (byte[])(await client.ReadAsync(blobId)).Value!);

        // browse 5,000 children through server-side continuation points (MaxReferencesPerNode = 1000)
        var children = await client.BrowseAsync(folder);
        Assert.Equal(5001, children.Count);
    }

    [Fact]
    public async Task ResponseTooLargeBecomesServiceFault()
    {
        var space = new OpcUaAddressSpace();
        var blobId = space.AddVariable(NodeId.String(1, "Blob"), "Blob", new byte[300_000]).NodeId;
        var (server, client) = await StartAsync(space, url => new OpcUaTcpClient(url) { MaxMessageSize = 100_000 });
        await using var _s = server;
        await using var _c = client;
        var ex = await Assert.ThrowsAsync<OpcUaServiceException>(async () => await client.ReadAsync(blobId));
        Assert.Equal(StatusCode.BadResponseTooLarge, ex.Status);
        Assert.True((await client.ReadAsync(NodeId.Numeric(0, UaIds.Server_ServerStatus_State))).Status.IsGood); // channel still usable
    }

    [Fact]
    public async Task TagDatabaseBridgeServesSimulatedOilfield()
    {
        var sim = new SimulatedOilfieldDriver("SIM", new SimulatedOilfieldOptions { WellCount = 2 }) { AutoAdvance = false };
        var tags = new TagDatabase();
        tags.AddRange(sim.CreateTags());
        await using var scanner = new ScadaScanner(tags);
        scanner.AddDriver(sim);
        await sim.ConnectAsync();
        await scanner.ScanOnceAsync();

        var space = new OpcUaAddressSpace();
        using var bridge = new OpcUaTagBridge(space, tags, (t, v) => scanner.WriteAsync(t, v));
        Assert.Equal(tags.Count, bridge.VariableCount);
        var (server, client) = await StartAsync(space);
        await using var _s = server;
        await using var _c = client;

        var wells = await client.BrowseAsync(bridge.RootFolder);
        Assert.Contains(wells, w => w.BrowseName == "WELL-01");
        var whpId = bridge.NodeIdFor("WELL-01.WHP");
        var dv = await client.ReadAsync(whpId);
        Assert.Equal(tags.Get("WELL-01.WHP").Current.Value, dv.AsDouble(), 6);

        var history = new List<double>();
        tags.ValueChanged += (t, v) => { if (t.Name == "WELL-01.WHP") lock (history) history.Add(v.Value); };
        var changed = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        double initial = dv.AsDouble();
        using var sub = client.Subscribe(whpId, TimeSpan.FromMilliseconds(20), (_, d) => { if (d.AsDouble() != initial) changed.TrySetResult(d.AsDouble()); });
        for (int i = 0; i < 20 && !changed.Task.IsCompleted; i++)
        {
            sim.Advance(TimeSpan.FromMinutes(10));
            await scanner.ScanOnceAsync();
            await Task.Delay(30);
        }
        double notified = await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        lock (history) Assert.Contains(history, h => Math.Abs(h - notified) < 1e-6); // a value the tag really took

        var writable = tags.Get("WELL-01.CHOKE_SP");
        Assert.True(writable.Writable);
        Assert.True((await client.WriteAsync(bridge.NodeIdFor(writable.Name), 37.0)).IsGood);
        Assert.Equal(37, sim.GetValue(writable.Address), 6);
    }
}
