using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.DigitalTwin.Telemetry.Mqtt;
using CivilEngineering.Integrations.Mqtt;
using MQTTnet.Formatter;
using MQTTnet.Server;
using DtMqtt = CivilEngineering.DigitalTwin.Telemetry.Mqtt;

namespace CivilEngineering.Integrations.Tests;

public class MqttTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    internal static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task<TelemetryMessage> ReceiveAsync(ITelemetrySubscription sub)
    {
        using var cts = new CancellationTokenSource(Wait);
        return await sub.Reader.ReadAsync(cts.Token);
    }

    private static byte[] Reading(string id, double value) =>
        TelemetryCodec.Encode(new SensorReading(id, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), value));

    [Fact]
    public async Task Interoperates_with_the_digital_twin_mini_broker_and_client()
    {
        await using var broker = new MqttMiniBroker().Start();
        await using var transport = await MqttNetTelemetryTransport.ConnectAsync(new MqttNetTransportOptions("127.0.0.1", broker.Port) { Protocol = MqttProtocol.V311 });
        await using var native = await MqttTelemetryClient.ConnectAsync(new DtMqtt.MqttClientOptions("127.0.0.1", broker.Port));

        // MQTTnet subscribes, the built-in client publishes.
        await using (var sub = await transport.SubscribeAsync("cenet/bridge1/+", QualityOfService.AtLeastOnce))
        {
            await native.PublishAsync(new TelemetryMessage("cenet/bridge1/strain_01", Reading("strain_01", 412.5), QualityOfService.AtLeastOnce));
            var m = await ReceiveAsync(sub);
            Assert.Equal("cenet/bridge1/strain_01", m.Topic);
            Assert.Equal(412.5, TelemetryCodec.DecodeSingle(m.Payload.Span, m.Topic).Value);
        }

        // The built-in client subscribes, MQTTnet publishes with QoS 1.
        await using var sub2 = await native.SubscribeAsync("cenet/#", QualityOfService.AtLeastOnce);
        await transport.PublishAsync(new TelemetryMessage("cenet/bridge1/temp_01", Reading("temp_01", 31.25), QualityOfService.AtLeastOnce));
        var m2 = await ReceiveAsync(sub2);
        Assert.Equal(31.25, TelemetryCodec.DecodeSingle(m2.Payload.Span).Value);
        Assert.True(broker.PublishCount >= 2);
    }

    [Fact]
    public async Task Speaks_mqtt5_to_the_mqttnet_server_with_wildcards_qos_and_retain()
    {
        int port = FreePort();
        var factory = new MqttServerFactory();
        using var server = factory.CreateMqttServer(new MqttServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).Build());
        await server.StartAsync();
        try
        {
            await using var a = await MqttNetTelemetryTransport.ConnectAsync(new MqttNetTransportOptions("127.0.0.1", port) { ClientId = "device-a" });
            await using var b = await MqttNetTelemetryTransport.ConnectAsync(new MqttNetTransportOptions("127.0.0.1", port));
            Assert.Equal(MqttProtocolVersion.V500, a.Client.Options.ProtocolVersion);
            Assert.Equal("device-a", a.ClientId);

            // Retained before subscribing: delivered on subscribe.
            await a.PublishAsync(new TelemetryMessage("cenet/district/status", "online"u8.ToArray(), QualityOfService.AtLeastOnce, Retain: true));
            await using var all = await b.SubscribeAsync("cenet/#", QualityOfService.AtLeastOnce);
            var retained = await ReceiveAsync(all);
            Assert.Equal("cenet/district/status", retained.Topic);
            Assert.True(retained.Retain);

            await using var strainOnly = await b.SubscribeAsync("cenet/+/strain_01");
            for (int i = 0; i < 20; i++)
                await a.PublishAsync(new TelemetryMessage(i % 2 == 0 ? "cenet/b1/strain_01" : "cenet/b1/temp_01", Reading("x", i), QualityOfService.AtLeastOnce));
            var got = new List<double>();
            for (int i = 0; i < 20; i++) got.Add(TelemetryCodec.DecodeSingle((await ReceiveAsync(all)).Payload.Span).Value);
            Assert.Equal(Enumerable.Range(0, 20).Select(i => (double)i), got); // QoS 1, in order
            for (int i = 0; i < 10; i++) Assert.Equal("cenet/b1/strain_01", (await ReceiveAsync(strainOnly)).Topic);
        }
        finally
        {
            await server.StopAsync(factory.CreateMqttServerStopOptionsBuilder().Build());
        }
    }

    [Fact]
    public async Task Reconnects_with_backoff_and_resubscribes_after_a_broker_restart()
    {
        int port = FreePort();
        var broker = new MqttMiniBroker(port).Start();
        await using var transport = await MqttNetTelemetryTransport.ConnectAsync(new MqttNetTransportOptions("127.0.0.1", port)
        {
            Protocol = MqttProtocol.V311,
            ReconnectDelay = TimeSpan.FromMilliseconds(100),
            MaxReconnectDelay = TimeSpan.FromMilliseconds(400),
        });
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = 0;
        transport.Reconnected += () => reconnected.TrySetResult();
        transport.Disconnected += _ => Interlocked.Increment(ref disconnected);
        await using var sub = await transport.SubscribeAsync("cenet/#", QualityOfService.AtLeastOnce);

        await broker.DisposeAsync();                    // broker goes away: the transport starts reconnecting
        await Task.Delay(300);
        await using var restarted = new MqttMiniBroker(port).Start();
        await reconnected.Task.WaitAsync(Wait);
        Assert.True(transport.IsConnected);
        Assert.Equal(1, transport.ReconnectCount);
        Assert.True(disconnected >= 1);

        // The new broker knows nothing about the old session: the transport must have resubscribed.
        await using var publisher = await MqttTelemetryClient.ConnectAsync(new DtMqtt.MqttClientOptions("127.0.0.1", port));
        await publisher.PublishAsync(new TelemetryMessage("cenet/b1/strain_01", Reading("strain_01", 99), QualityOfService.AtLeastOnce));
        Assert.Equal(99, TelemetryCodec.DecodeSingle((await ReceiveAsync(sub)).Payload.Span).Value);

        // Publishing also works again.
        await transport.PublishAsync(new TelemetryMessage("cenet/b1/temp_01", Reading("temp_01", 25), QualityOfService.AtLeastOnce));
        Assert.Equal(25, TelemetryCodec.DecodeSingle((await ReceiveAsync(sub)).Payload.Span).Value);
    }

    [Fact]
    public void Options_map_protocol_session_will_and_tls()
    {
        var o = MqttNetTelemetryTransport.BuildClientOptions(new MqttNetTransportOptions("broker.example", 8883)
        {
            ClientId = "c1",
            Protocol = MqttProtocol.V311,
            CleanSession = false,
            UserName = "u",
            Password = "p",
            KeepAlive = TimeSpan.FromSeconds(15),
            Will = new TelemetryMessage("cenet/c1/status", "offline"u8.ToArray(), QualityOfService.AtLeastOnce, true),
            Tls = new MqttTlsSettings { SslProtocols = System.Security.Authentication.SslProtocols.Tls12 },
        });
        Assert.Equal(MqttProtocolVersion.V311, o.ProtocolVersion);
        Assert.False(o.CleanSession);
        Assert.Equal("c1", o.ClientId);
        Assert.Equal(TimeSpan.FromSeconds(15), o.KeepAlivePeriod);
        Assert.Equal("cenet/c1/status", o.WillTopic);
        Assert.True(o.WillRetain);
        var tcp = Assert.IsType<MQTTnet.MqttClientTcpOptions>(o.ChannelOptions);
        Assert.True(tcp.TlsOptions.UseTls);
        Assert.Equal("broker.example", tcp.TlsOptions.TargetHost);
        Assert.Equal(System.Security.Authentication.SslProtocols.Tls12, tcp.TlsOptions.SslProtocol);

        var v5 = MqttNetTelemetryTransport.BuildClientOptions(new MqttNetTransportOptions("h") { SessionExpiry = TimeSpan.FromHours(1), CleanSession = false });
        Assert.Equal(MqttProtocolVersion.V500, v5.ProtocolVersion);
        Assert.Equal(3600u, v5.SessionExpiryInterval);
    }

    [Fact]
    public async Task Connects_over_tls_to_the_mqttnet_server()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        req.CertificateExtensions.Add(san.Build());
        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        using var cert = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);

        int port = FreePort();
        var factory = new MqttServerFactory();
        using var server = factory.CreateMqttServer(new MqttServerOptionsBuilder()
            .WithoutDefaultEndpoint().WithEncryptedEndpoint().WithEncryptedEndpointPort(port).WithEncryptionCertificate(cert).Build());
        await server.StartAsync();
        try
        {
            var options = new MqttNetTransportOptions("localhost", port)
            {
                Tls = new MqttTlsSettings { ValidateServerCertificate = (c, _, _) => c is not null && c.GetCertHashString() == cert.GetCertHashString() },
            };
            await using var t = await MqttNetTelemetryTransport.ConnectAsync(options);
            await using var sub = await t.SubscribeAsync("secure/#", QualityOfService.AtLeastOnce);
            await t.PublishAsync(new TelemetryMessage("secure/x", "ok"u8.ToArray(), QualityOfService.AtLeastOnce));
            Assert.Equal("ok"u8.ToArray(), (await ReceiveAsync(sub)).Payload.ToArray());
        }
        finally
        {
            await server.StopAsync(factory.CreateMqttServerStopOptionsBuilder().Build());
        }
    }

    [Fact]
    public async Task Publishing_before_connect_fails_clearly()
    {
        await using var t = new MqttNetTelemetryTransport(new MqttNetTransportOptions("127.0.0.1", FreePort()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await t.PublishAsync(new TelemetryMessage("a/b", new byte[1])));
        await Assert.ThrowsAsync<ArgumentException>(async () => await t.SubscribeAsync("a/#/b"));
    }
}
