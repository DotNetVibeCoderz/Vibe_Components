using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using OilGas.SCADA;
using OilGas.SCADA.OpcUa;

namespace OilGas.Operations.Tests;

public class OpcUaSecurityTests
{
    private const string ServerUri = "urn:OilGas.Net:OpcUaServer";
    private const string ClientUri = "urn:OilGas.Net:test-client";

    private static readonly Lazy<X509Certificate2> ServerCert = new(() => OpcUaCertificateStore.CreateApplicationInstanceCertificate(ServerUri, "Test UA Server", ["localhost", "127.0.0.1"]));
    private static readonly Lazy<X509Certificate2> ClientCert = new(() => OpcUaCertificateStore.CreateApplicationInstanceCertificate(ClientUri, "Test UA Client"));
    private static readonly Lazy<X509Certificate2> RogueCert = new(() => OpcUaCertificateStore.CreateApplicationInstanceCertificate(ClientUri, "Rogue Client"));
    private static readonly Lazy<X509Certificate2> UserCert = new(() => OpcUaCertificateStore.CreateApplicationInstanceCertificate("urn:user:alice", "alice"));

    private static byte[] Hex(string h) => Convert.FromHexString(h.Replace(" ", ""));

    // ---------------------------------------------------------------- crypto known-answer tests

    [Fact]
    public void PSha256MatchesTls12PrfVector()
    {
        // TLS 1.2 PRF(secret, "test label", seed) = P_SHA256(secret, label + seed) (RFC 5246 §5); widely published
        // vector, cross-checked with an independent Python hmac/hashlib implementation.
        var secret = Hex("9bbe436ba940f017b17652849a71db35");
        var seed = Hex("a0ba9f936cda311827a6f796ffd5198c");
        var labelSeed = "test label"u8.ToArray().Concat(seed).ToArray();
        var expected = Hex("e3f229ba727be17b8d122620557cd453c2aab21d07c3d495329b52d4e61edb5a6b301791e90d35c9c9a46b4e14baf9af" +
                           "0fa022f7077def17abfd3797c0564bab4fbc91666e9def9b97fce34f796789baa48082d122ee42c5a72e5a5110fff70187347b66");
        Assert.Equal(expected, OpcUaSecurity.PSha256(secret, labelSeed, 100));
        Assert.Equal(expected[..37], OpcUaSecurity.PSha256(secret, labelSeed, 37)); // truncation is a prefix
    }

    [Fact]
    public void ChannelKeyDerivationKnownAnswer()
    {
        var clientNonce = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var serverNonce = Enumerable.Range(0x80, 32).Select(i => (byte)i).ToArray();
        // Expected values: Python P_SHA256 (hmac/hashlib) with secret/seed per IEC 62541-6 §6.7.5.
        var client = OpcUaSecurity.DeriveKeys(UaSecurityPolicies.Basic256Sha256, serverNonce, clientNonce);
        var clientAll = Hex("2af527aa718110faf5eb0d676e2a0985495125fd62e6ad63b129793f8f6f43161b4b5e8d4e842728e1f9a047e998615c" +
                            "9bd646d620ab90a6cf46eea29d6c9842c3c4f8750b47e94eac19e52a5439dd1e");
        Assert.Equal(clientAll[..32], client.SigningKey);
        Assert.Equal(clientAll[32..64], client.EncryptingKey);
        Assert.Equal(clientAll[64..80], client.InitializationVector);

        var server = OpcUaSecurity.DeriveKeys(UaSecurityPolicies.Aes256Sha256RsaPss, clientNonce, serverNonce);
        var serverAll = Hex("a32cfbeae0a5afe142dadbecb94195a2685c99541cf5b71e9efd592a4b3648ffe7689712d1babf38c6352b86e5c0881a" +
                            "52af7b418d551caa289df8cf84278e708081af129e631f1a8c56f073c2d50ce8");
        Assert.Equal(serverAll[..32], server.SigningKey);
        Assert.Equal(serverAll[32..64], server.EncryptingKey);
        Assert.Equal(serverAll[64..80], server.InitializationVector);

        var aes128 = OpcUaSecurity.DeriveKeys(UaSecurityPolicies.Aes128Sha256RsaOaep, serverNonce, clientNonce);
        Assert.Equal(clientAll[..32], aes128.SigningKey);
        Assert.Equal(clientAll[32..48], aes128.EncryptingKey);
        Assert.Equal(clientAll[48..64], aes128.InitializationVector);
    }

    // ---------------------------------------------------------------- certificates

    [Fact]
    public void SelfSignedCertificateCarriesApplicationUriAndStorePersistsTrust()
    {
        var cert = ClientCert.Value;
        Assert.True(cert.HasPrivateKey);
        Assert.Equal(ClientUri, OpcUaCertificateStore.GetApplicationUri(cert));
        using (var rsa = cert.GetRSAPublicKey()) Assert.Equal(2048, rsa!.KeySize);

        var root = Path.Combine(Path.GetTempPath(), "oilgas-ua-pki-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OpcUaCertificateStore(root);
            var own = store.GetOrCreateApplicationCertificate("urn:pki:test", "PKI Test");
            Assert.Single(Directory.GetFiles(store.OwnPath!, "*.pfx"));
            Assert.Equal(own.Thumbprint, new OpcUaCertificateStore(root).GetOrCreateApplicationCertificate("urn:pki:test", "PKI Test").Thumbprint);

            var peer = OpcUaCertificateStore.LoadDer(cert.RawData);
            Assert.Equal(StatusCode.BadCertificateUntrusted, store.Validate(peer));
            Assert.Single(Directory.GetFiles(store.RejectedPath!));
            store.AddTrusted(peer);
            Assert.Empty(Directory.GetFiles(store.RejectedPath!));
            Assert.Equal(StatusCode.Good, new OpcUaCertificateStore(root).Validate(peer)); // reloaded from trusted/

            var other = new OpcUaCertificateStore { ValidationCallback = (_, s) => s == StatusCode.BadCertificateUntrusted };
            Assert.Equal(StatusCode.Good, other.Validate(peer));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    // ---------------------------------------------------------------- loopback client <-> server

    private static OpcUaAddressSpace Space(out NodeId whp, out NodeId sp, out NodeId well)
    {
        var space = new OpcUaAddressSpace(ServerUri);
        ushort ns = space.RegisterNamespace("urn:test:secure");
        well = space.AddFolder(new NodeId(ns, NodeIdType.String, "Well01"), "Well01", null, ns).NodeId;
        whp = space.AddVariable(new NodeId(ns, NodeIdType.String, "Well01.WHP"), "WHP", 1450.5, well).NodeId;
        sp = space.AddVariable(new NodeId(ns, NodeIdType.String, "Well01.CHOKE_SP"), "CHOKE_SP", 40.0, well, writable: true).NodeId;
        return space;
    }

    private static OpcUaTcpServer SecureServer(OpcUaAddressSpace space, OpcUaEndpointSecurity[] configs, IUserValidator? users = null,
        bool allowAnonymous = true, string[]? writeRoles = null, TimeSpan? minLifetime = null)
    {
        var trust = new OpcUaCertificateStore();
        trust.AddTrusted(ClientCert.Value);
        trust.AddTrusted(UserCert.Value);
        var server = new OpcUaTcpServer(space)
        {
            Certificate = ServerCert.Value, CertificateStore = trust, SecurityConfigurations = configs, UserValidator = users,
            AllowAnonymous = allowAnonymous, WriteRoles = writeRoles, MinChannelLifetime = minLifetime ?? TimeSpan.FromSeconds(10),
        };
        server.Start(IPAddress.Loopback, 0);
        return server;
    }

    private static OpcUaTcpClient SecureClient(string url, OpcUaEndpointSecurity sec, OpcUaUserCredentials? user = null, X509Certificate2? cert = null)
    {
        var trust = new OpcUaCertificateStore();
        trust.AddTrusted(ServerCert.Value);
        return new OpcUaTcpClient(url)
        {
            SecurityPolicyUri = sec.SecurityPolicyUri, SecurityMode = sec.SecurityMode, ClientCertificate = cert ?? ClientCert.Value,
            CertificateStore = trust, UserIdentity = user ?? OpcUaUserCredentials.Anonymous, ApplicationUri = ClientUri,
        };
    }

    public static TheoryData<string, UaMessageSecurityMode> Policies => new()
    {
        { UaSecurityPolicies.Basic256Sha256, UaMessageSecurityMode.Sign },
        { UaSecurityPolicies.Basic256Sha256, UaMessageSecurityMode.SignAndEncrypt },
        { UaSecurityPolicies.Aes128Sha256RsaOaep, UaMessageSecurityMode.SignAndEncrypt },
        { UaSecurityPolicies.Aes256Sha256RsaPss, UaMessageSecurityMode.SignAndEncrypt },
        { UaSecurityPolicies.Aes256Sha256RsaPss, UaMessageSecurityMode.Sign },
    };

    [Theory]
    [MemberData(nameof(Policies))]
    public async Task SecureHandshakeReadWriteBrowseSubscribe(string policy, UaMessageSecurityMode mode)
    {
        var sec = new OpcUaEndpointSecurity(policy, mode);
        var space = Space(out var whp, out var sp, out var well);
        await using var server = SecureServer(space, [sec, OpcUaEndpointSecurity.Basic256Sha256SignAndEncrypt]);
        await using var client = SecureClient(server.EndpointUrl, sec);
        await client.ConnectAsync();   // discovers the endpoint over a None channel, validates the server certificate
        Assert.True(client.IsConnected);
        Assert.Equal(sec, client.Security);

        var eps = await client.GetEndpointsAsync();   // over the secure channel
        Assert.Contains(eps, e => e.SecurityPolicyUri == policy && e.SecurityMode == mode && e.ServerCertificate is { Length: > 0 });
        Assert.DoesNotContain(eps, e => e.SecurityMode == UaMessageSecurityMode.None);

        Assert.Equal(1450.5, (await client.ReadAsync(whp)).Value);
        Assert.True((await client.WriteAsync(sp, 55.0)).IsGood);
        Assert.Equal(55.0, (await client.ReadAsync(sp)).Value);
        var children = await client.BrowseAsync(well);
        Assert.Equal(["WHP", "CHOKE_SP"], children.Select(c => c.BrowseName));

        var got = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var item = await client.SubscribeAsync(whp, TimeSpan.FromMilliseconds(20), (_, dv) => { if (dv.AsDouble() == 1600) got.TrySetResult(1600); });
        space.SetValue(whp, 1600.0);
        Assert.Equal(1600, await got.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task SignAndEncryptChunkedLargeMessages()
    {
        var sec = OpcUaEndpointSecurity.Basic256Sha256SignAndEncrypt;
        var space = new OpcUaAddressSpace(ServerUri);
        var blob = space.AddVariable(NodeId.String(1, "Blob"), "Blob", Array.Empty<byte>(), writable: true).NodeId;
        await using var server = SecureServer(space, [sec]);
        var trust = new OpcUaCertificateStore();
        trust.AddTrusted(ServerCert.Value);
        await using var client = new OpcUaTcpClient(server.EndpointUrl)
        {
            SecurityPolicyUri = sec.SecurityPolicyUri, SecurityMode = sec.SecurityMode, ClientCertificate = ClientCert.Value, CertificateStore = trust,
            ReceiveBufferSize = 8192, SendBufferSize = 8192,
        };
        await client.ConnectAsync();
        var data = new byte[300_007];
        new Random(5).NextBytes(data);
        Assert.True((await client.WriteAsync(blob, data)).IsGood);
        Assert.Equal(data, (byte[])(await client.ReadAsync(blob)).Value!);
    }

    [Fact]
    public async Task UntrustedCertificatesAreRejected()
    {
        var sec = OpcUaEndpointSecurity.Basic256Sha256SignAndEncrypt;
        await using var server = SecureServer(Space(out _, out _, out _), [sec]);

        // client certificate not in the server trust list
        await using var rogue = SecureClient(server.EndpointUrl, sec, cert: RogueCert.Value);
        var ex = await Assert.ThrowsAsync<OpcUaServiceException>(async () => await rogue.ConnectAsync());
        Assert.Equal(StatusCode.BadCertificateUntrusted, ex.Status);
        Assert.Contains(server.CertificateStore!.RejectedCertificates, c => c.Thumbprint == RogueCert.Value.Thumbprint);
        Assert.False(rogue.IsConnected);

        // server certificate not in the client trust list
        await using var wary = new OpcUaTcpClient(server.EndpointUrl)
        {
            SecurityPolicyUri = sec.SecurityPolicyUri, SecurityMode = sec.SecurityMode, ClientCertificate = ClientCert.Value, CertificateStore = new OpcUaCertificateStore(),
        };
        ex = await Assert.ThrowsAsync<OpcUaServiceException>(async () => await wary.ConnectAsync());
        Assert.Equal(StatusCode.BadCertificateUntrusted, ex.Status);

        // ... unless explicitly auto-accepted (tests only)
        await using var lenient = new OpcUaTcpClient(server.EndpointUrl)
        {
            SecurityPolicyUri = sec.SecurityPolicyUri, SecurityMode = sec.SecurityMode, ClientCertificate = ClientCert.Value, AutoAcceptUntrusted = true,
        };
        await lenient.ConnectAsync();
        Assert.True(lenient.IsConnected);

        // a None session is refused when the server offers secure endpoints only
        await using var plain = new OpcUaTcpClient(server.EndpointUrl);
        ex = await Assert.ThrowsAsync<OpcUaServiceException>(async () => await plain.ConnectAsync());
        Assert.Equal(StatusCode.BadSecurityPolicyRejected, ex.Status);

        // a mode the server does not offer
        await using var signOnly = SecureClient(server.EndpointUrl, OpcUaEndpointSecurity.Basic256Sha256Sign);
        ex = await Assert.ThrowsAsync<OpcUaServiceException>(async () => await signOnly.ConnectAsync());
        Assert.Equal(StatusCode.BadSecurityPolicyRejected, ex.Status);
    }

    [Theory]
    [InlineData(UaMessageSecurityMode.Sign)]
    [InlineData(UaMessageSecurityMode.SignAndEncrypt)]
    public async Task TamperedChunkIsRejected(UaMessageSecurityMode mode)
    {
        var sec = new OpcUaEndpointSecurity(UaSecurityPolicies.Basic256Sha256, mode);
        var space = Space(out var whp, out _, out _);
        await using var server = SecureServer(space, [sec]);
        await using var proxy = new TamperingProxy(server.Port);
        await using var client = new OpcUaTcpClient($"opc.tcp://127.0.0.1:{proxy.Port}/OilGas")
        {
            SecurityPolicyUri = sec.SecurityPolicyUri, SecurityMode = sec.SecurityMode, ClientCertificate = ClientCert.Value, ServerCertificate = ServerCert.Value,
        };
        await client.ConnectAsync();
        Assert.Equal(1450.5, (await client.ReadAsync(whp)).Value);
        proxy.TamperNextMessage = true;
        var ex = await Assert.ThrowsAsync<OpcUaServiceException>(async () => await client.ReadAsync(whp));
        Assert.Equal(StatusCode.BadSecurityChecksFailed, ex.Status);
    }

    [Fact]
    public async Task UserNameAuthenticationAndRoleBasedWrites()
    {
        var sec = OpcUaEndpointSecurity.Aes256Sha256RsaPssSignAndEncrypt;
        var users = new InMemoryUserValidator()
            .AddUser("operator", "s3cret!", OpcUaRoles.Operator)
            .AddUser("viewer", "look-only", OpcUaRoles.Observer)
            .AddCertificate(UserCert.Value, "alice", OpcUaRoles.Engineer);
        var space = Space(out var whp, out var sp, out _);
        await using var server = SecureServer(space, [sec, OpcUaEndpointSecurity.None], users, allowAnonymous: false,
            writeRoles: [OpcUaRoles.Operator, OpcUaRoles.Engineer]);

        var ep = server.GetEndpointDescriptions().Single(e => e.SecurityMode == UaMessageSecurityMode.SignAndEncrypt);
        Assert.DoesNotContain(ep.UserIdentityTokens, t => t.TokenType == UaUserTokenType.Anonymous);
        Assert.Contains(ep.UserIdentityTokens, t => t.TokenType == UaUserTokenType.UserName);

        await using (var op = SecureClient(server.EndpointUrl, sec, OpcUaUserCredentials.FromUserName("operator", "s3cret!")))
        {
            await op.ConnectAsync();
            Assert.True((await op.WriteAsync(sp, 12.5)).IsGood);
            Assert.Equal(12.5, (await op.ReadAsync(sp)).Value);
        }

        await using (var viewer = SecureClient(server.EndpointUrl, sec, OpcUaUserCredentials.FromUserName("viewer", "look-only")))
        {
            await viewer.ConnectAsync();
            Assert.Equal(1450.5, (await viewer.ReadAsync(whp)).Value);
            Assert.Equal(StatusCode.BadUserAccessDenied, await viewer.WriteAsync(sp, 99.0));
            Assert.Equal(12.5, (await viewer.ReadAsync(sp)).Value);
        }

        await using (var wrong = SecureClient(server.EndpointUrl, sec, OpcUaUserCredentials.FromUserName("operator", "guess")))
        {
            var ex = await Assert.ThrowsAsync<OpcUaServiceException>(async () => await wrong.ConnectAsync());
            Assert.Equal(StatusCode.BadUserAccessDenied, ex.Status);
        }

        await using (var anon = SecureClient(server.EndpointUrl, sec))
        {
            var ex = await Assert.ThrowsAsync<OpcUaServiceException>(async () => await anon.ConnectAsync());
            Assert.Equal(StatusCode.BadIdentityTokenRejected, ex.Status);
        }

        // X.509 user identity token (userTokenSignature over serverCertificate + serverNonce)
        await using (var alice = SecureClient(server.EndpointUrl, sec, OpcUaUserCredentials.FromCertificate(UserCert.Value)))
        {
            await alice.ConnectAsync();
            Assert.True((await alice.WriteAsync(sp, 7.0)).IsGood);
        }

        // over a None channel the password is still RSA-OAEP encrypted with the server certificate (token policy Basic256Sha256)
        await using (var overNone = new OpcUaTcpClient(server.EndpointUrl) { UserIdentity = OpcUaUserCredentials.FromUserName("operator", "s3cret!") })
        {
            await overNone.ConnectAsync();
            var noneEp = overNone.ServerEndpoints.Single(e => e.SecurityMode == UaMessageSecurityMode.None);
            Assert.Equal(UaSecurityPolicies.Basic256Sha256, noneEp.UserIdentityTokens.Single(t => t.TokenType == UaUserTokenType.UserName).SecurityPolicyUri);
            Assert.True((await overNone.WriteAsync(sp, 8.0)).IsGood);
        }
    }

    [Fact]
    public async Task SecurityTokenIsRenewedBeforeExpiry()
    {
        var sec = OpcUaEndpointSecurity.Basic256Sha256SignAndEncrypt;
        var space = Space(out var whp, out _, out _);
        await using var server = SecureServer(space, [sec], minLifetime: TimeSpan.FromMilliseconds(500));
        await using var client = new OpcUaTcpClient(server.EndpointUrl)
        {
            SecurityPolicyUri = sec.SecurityPolicyUri, SecurityMode = sec.SecurityMode, ClientCertificate = ClientCert.Value, ServerCertificate = ServerCert.Value,
            RequestedChannelLifetime = TimeSpan.FromMilliseconds(1000),
        };
        await client.ConnectAsync();
        uint first = client.SecurityTokenId;
        var values = new List<double>();
        await using var item = await client.SubscribeAsync(whp, TimeSpan.FromMilliseconds(50), (_, dv) => { lock (values) values.Add(dv.AsDouble()); });
        var deadline = DateTime.UtcNow.AddSeconds(20);
        int i = 0;
        while (client.TokenRenewals < 3 && DateTime.UtcNow < deadline)
        {
            Assert.Equal(1450.5 + i, (await client.ReadAsync(whp)).Value);
            space.SetValue(whp, 1450.5 + ++i);
            await Task.Delay(100);
        }
        Assert.True(client.TokenRenewals >= 3, $"renewals: {client.TokenRenewals}");
        Assert.True(client.SecurityTokenId > first);
        // 4+ seconds after a 1 s token: still usable on renewed tokens, with publishes flowing across the renewals
        Assert.True(client.IsConnected);
        Assert.Equal(1450.5 + i, (await client.ReadAsync(whp)).Value);
        lock (values) Assert.True(values.Count >= 3, $"notifications: {values.Count}");
    }

    /// <summary>TCP proxy that flips one byte of the next client→server MSG chunk when asked.</summary>
    private sealed class TamperingProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly List<TcpClient> _sockets = [];
        public volatile bool TamperNextMessage;

        public TamperingProxy(int serverPort)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptAsync(serverPort);
        }

        public int Port { get; }

        private async Task AcceptAsync(int serverPort)
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var inbound = await _listener.AcceptTcpClientAsync(_cts.Token);
                    var outbound = new TcpClient();
                    await outbound.ConnectAsync(IPAddress.Loopback, serverPort, _cts.Token);
                    lock (_sockets) { _sockets.Add(inbound); _sockets.Add(outbound); }
                    _ = PumpFramesAsync(inbound.GetStream(), outbound.GetStream());
                    _ = PumpRawAsync(outbound.GetStream(), inbound.GetStream());
                }
            }
            catch (Exception) { }
        }

        private async Task PumpFramesAsync(NetworkStream from, NetworkStream to)
        {
            var header = new byte[8];
            try
            {
                while (true)
                {
                    await from.ReadExactlyAsync(header, _cts.Token);
                    int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                    var frame = new byte[size];
                    header.CopyTo(frame, 0);
                    await from.ReadExactlyAsync(frame.AsMemory(8), _cts.Token);
                    if (TamperNextMessage && frame[0] == 'M' && frame[1] == 'S' && frame[2] == 'G')
                    {
                        TamperNextMessage = false;
                        frame[size - 40] ^= 0x5A;   // inside the (encrypted) body or signature region
                    }
                    await to.WriteAsync(frame, _cts.Token);
                }
            }
            catch (Exception) { to.Close(); }
        }

        private async Task PumpRawAsync(NetworkStream from, NetworkStream to)
        {
            try { await from.CopyToAsync(to, _cts.Token); } catch (Exception) { }
            to.Close();
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            lock (_sockets) foreach (var s in _sockets) s.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
