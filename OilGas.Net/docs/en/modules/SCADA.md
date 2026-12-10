# OilGas.SCADA

## Overview

`OilGas.SCADA` is the field-connectivity layer of OilGas.Net: a thread-safe tag database with raw→EU scaling, reporting deadbands and alarm limits; an ISA-18.2 alarm engine; a polling scanner that pushes values to HMIs, the historian and the digital twin; and protocol drivers implemented directly over `System.Net.Sockets` (no third-party packages): Modbus TCP/RTU (client **and** server), MQTT 3.1.1 (client **and** an in-process broker) with Sparkplug-B-style topics, Sparkplug B protobuf (edge node + host driver), a DNP3 codec, a native OPC UA binary client **and** server (UA TCP; SecurityPolicy None, Basic256Sha256, Aes128_Sha256_RsaOaep, Aes256_Sha256_RsaPss with Sign/SignAndEncrypt, certificates and user authentication), and a realistic simulated oilfield driver used by the Gallery dashboards.

## Features

- **Tags**: `Tag` (address, data type, unit, `LinearScaling` raw→EU, deadband, `AlarmLimits` LL/L/H/HH with hysteresis and priorities, scan rate, writable), `TagDatabase` with change events and snapshots
- **Driver model**: `IScadaDriver` (Connect/Read/ReadMany/Write/Subscribe) + `ScadaDriverBase`
- **Modbus**: FC 1, 2, 3, 4, 5, 6, 15, 16; MBAP framing (`ModbusTcpClient`, multi-client `ModbusTcpServer` over `ModbusDataStore`); RTU frame codec with CRC-16 (`ModbusRtuCodec`), `ModbusRtuMaster` over any `IModbusRtuTransport` (stream/serial or loopback simulator); 32/64-bit values with ABCD/CDAB/BADC/DCBA word orders; `ModbusDriver` with block-read coalescing and address syntax `[unit/]hr:100:f32:cdab`
- **MQTT 3.1.1**: CONNECT, PUBLISH QoS 0/1, SUBSCRIBE/UNSUBSCRIBE, PINGREQ keep-alive, DISCONNECT, last will; `MqttBroker` with wildcards and retained messages; `SparkplugTopic` + JSON `SparkplugPayload`; `MqttDriver` (`topic` or `topic#metric` addresses)
- **Sparkplug B (protobuf)**: hand-written protobuf wire codec for the Eclipse Tahu `sparkplug_b.proto` Payload (`SparkplugBPayload`: timestamp, metrics with name/alias/timestamp/datatype/is_historical/is_transient/is_null/metadata/properties and int/long/float/double/boolean/string/bytes values, seq, uuid, body; unknown fields skipped; DataSet/Template values are skipped). `SparkplugEdgeNode` publishes NBIRTH (with `bdSeq` + `Node Control/Rebirth`), DBIRTH, NDATA, DDATA, DDEATH with the wrapping 0–255 `seq`, optional aliases, an NDEATH last will and answers rebirth requests. `SparkplugHostDriver : IScadaDriver` decodes births/data/deaths into `TagValue`s (alias resolution, `bdSeq` matching, seq-gap detection with NCMD rebirth requests, deaths → Bad quality, writes → NCMD/DCMD). Addresses: `group/edge#metric` or `group/edge/device#metric`. The JSON `SparkplugPayload` remains available.
- **DNP3 (codec scope)**: CRC-16/DNP, FT3 link frames with 16-byte block CRCs, transport segmentation/reassembly, application headers and objects g1v1/v2, g2v1/v2, g20, g30v1–6, g32v1–7 (qualifiers 0x00/01/06/07/08/17/28); `Dnp3ApduBuilder` (integrity poll, responses) and `Dnp3MasterCodec` (stream re-sync). Secure authentication, file transfer and outstation logic are out of scope.
- **OPC UA (native UA TCP binary)**: `OpcUaTcpClient : IOpcUaClient` implements Hello/Acknowledge, OpenSecureChannel (issue + renew, asymmetric + symmetric security, see *OPC UA security* below), CreateSession/ActivateSession (application signatures; Anonymous, UserName and X.509 identities), Read (any attribute), Write, Browse + BrowseNext, GetEndpoints, CreateSubscription/CreateMonitoredItems/DeleteMonitoredItems with a Publish loop delivering DataChangeNotifications, CloseSession and CloseSecureChannel. Message chunking on send ('C' + final 'F' chunks) and re-assembly on receive with negotiated buffer/message/chunk limits, sequence numbers, request handles, ServiceFault → `OpcUaServiceException`. `UaBinaryWriter`/`UaBinaryReader` encode all built-in types (Boolean … Double, String, DateTime, Guid, ByteString, NodeId in two-byte/four-byte/numeric/string/guid/opaque forms, ExpandedNodeId, StatusCode, QualifiedName, LocalizedText, ExtensionObject, Variant incl. (multi-dimensional) arrays, DataValue with mask, DiagnosticInfo skipping). `OpcUaTcpServer` serves an `OpcUaAddressSpace` (Root/Objects/Types/Views, Server.NamespaceArray, ServerStatus.CurrentTime, your folders/objects/variables with type-coercing writes) with the same services, sessions, continuation points and subscriptions (sampling, keep-alives, lifetime). `OpcUaTagBridge` exposes a `TagDatabase` (e.g. the `SimulatedOilfieldDriver` tags) as `ns=<n>;s=<tag>` variables and forwards client writes to the scanner. `SimulatedOpcUaClient` and `OpcUaDriver` are unchanged.
  - **Scope / limits:** security covers SecurityPolicy None, Basic256Sha256, Aes128_Sha256_RsaOaep and Aes256_Sha256_RsaPss in Sign / SignAndEncrypt with trust lists and user authentication (see below; no GDS, CRLs, ECC or reverse connect), no Republish/retransmission queue, no event/aggregate filters (any data change is reported), no method calls or history. Plug a full SDK in through `IOpcUaClient` when GDS certificate management or other missing features are required.
- **Alarms**: ISA-18.2 states Normal / Active-Unacked / Active-Acked / RTN-Unacked / Shelved, priorities, hysteresis, acknowledge, shelve/unshelve with expiry, journal, `AlarmRaisedEvent`/`AlarmClearedEvent`/`AlarmAcknowledgedEvent`/`AlarmShelvedEvent` on the `EventBus`
- **Scanner**: groups tags per driver and rate, `ScanOnceAsync` (deterministic) or background `Start()`, statistics, writes with reverse scaling
- **Simulation**: `SimulatedOilfieldDriver` — wells (WHP, WHT, choke, oil/gas/water, ESP amps/frequency/PIP/motor temperature/vibration/kW), manifold, separator, compressor, flare, export pipeline pressure profile, field totals; noise, decline, water-cut growth, diurnal temperature, random upsets and injectable faults (`EspDegradation`, `PipelineLeak`, `CompressorTrip`, `SeparatorHighLevel`, `WellSlugging`)

## Quick start

```csharp
using System.Net;
using OilGas.Core.Events;
using OilGas.SCADA;
using OilGas.SCADA.Modbus;
using OilGas.SCADA.Simulation;

// 1) A Modbus TCP "PLC" on loopback and a client
var store = new ModbusDataStore();
store.SetHoldingFloat32(0, 1450.5f, WordOrder.WordSwap);
await using var plc = new ModbusTcpServer(store);
int port = plc.Start(IPAddress.Loopback, 0);
await using var client = new ModbusTcpClient("127.0.0.1", port);
float whp = await client.ReadFloat32Async(1, 0, WordOrder.WordSwap);
Console.WriteLine($"WHP = {whp} psi");

// 2) Simulated oilfield → tag database → alarms → scanner
var bus = new EventBus();
bus.Subscribe<AlarmRaisedEvent>(e => Console.WriteLine($"ALARM {e.Alarm.Message}"));
var sim = new SimulatedOilfieldDriver("SIM", new SimulatedOilfieldOptions { WellCount = 4 });
var tags = new TagDatabase();
tags.AddRange(sim.CreateTags());
var alarms = new AlarmEngine(bus);
await using var scanner = new ScadaScanner(tags, alarms);
scanner.AddDriver(sim);
scanner.Subscribe(v => { if (v.Tag == "FIELD.QO") Console.WriteLine($"Oil {v.Value:F0} bbl/d"); });
sim.InjectFault(FaultScenario.EspDegradation, target: 0, severity: 3);
sim.AutoAdvance = false;
for (int i = 0; i < 60; i++) { sim.Advance(TimeSpan.FromMinutes(5)); await scanner.ScanOnceAsync(); }
foreach (var a in alarms.ActiveAlarms) Console.WriteLine(a);
await scanner.WriteAsync("WELL-02.CHOKE_SP", 40);   // set-point write through the driver
```

### OPC UA client ↔ server over loopback

```csharp
using OilGas.SCADA.OpcUa;

var tags = new TagDatabase();
tags.AddRange(sim.CreateTags());                                // e.g. the simulated oilfield above
var space = new OpcUaAddressSpace();
using var bridge = new OpcUaTagBridge(space, tags, (tag, v) => scanner.WriteAsync(tag, v));
await using var server = new OpcUaTcpServer(space);
server.Start(IPAddress.Loopback, 4840);                         // opc.tcp://127.0.0.1:4840/OilGas

await using var ua = new OpcUaTcpClient(server.EndpointUrl);
await ua.ConnectAsync();
var whp = await ua.ReadAsync(bridge.NodeIdFor("WELL-01.WHP"));
foreach (var n in await ua.BrowseAsync(bridge.RootFolder)) Console.WriteLine(n.BrowseName);
await using var item = await ua.SubscribeAsync(bridge.NodeIdFor("WELL-01.WHP"), TimeSpan.FromMilliseconds(250),
    (id, dv) => Console.WriteLine($"{id} = {dv.Value}"));
```

### OPC UA security (Basic256Sha256 / Aes128_Sha256_RsaOaep / Aes256_Sha256_RsaPss)

```csharp
using OilGas.SCADA.OpcUa;

// Server: certificate + trust list + endpoints + users with roles
var pki = new OpcUaCertificateStore(@"C:\ProgramData\OilGas\pki");          // own/, trusted/, rejected/
var users = new InMemoryUserValidator()
    .AddUser("operator", "s3cret!", OpcUaRoles.Operator)
    .AddUser("viewer", "look-only", OpcUaRoles.Observer);
await using var server = new OpcUaTcpServer(space)
{
    CertificateStore = pki,                                                 // own certificate created on Start if missing
    SecurityConfigurations = [OpcUaEndpointSecurity.Basic256Sha256SignAndEncrypt, OpcUaEndpointSecurity.Aes256Sha256RsaPssSignAndEncrypt],
    UserValidator = users, AllowAnonymous = false,
    WriteRoles = [OpcUaRoles.Operator, OpcUaRoles.Engineer],                // others get BadUserAccessDenied on Write
};
server.Start(IPAddress.Any, 4840);

// Client: discovers the endpoint (None channel, GetEndpoints), validates the server certificate, opens a signed+encrypted channel
var clientPki = new OpcUaCertificateStore(@"C:\ProgramData\OilGas\client-pki");
await using var ua = new OpcUaTcpClient("opc.tcp://scada01:4840/OilGas")
{
    SecurityPolicyUri = UaSecurityPolicies.Basic256Sha256, SecurityMode = UaMessageSecurityMode.SignAndEncrypt,
    CertificateStore = clientPki,                                           // trust list + own certificate (created if missing)
    UserIdentity = OpcUaUserCredentials.FromUserName("operator", "s3cret!"),
};
await ua.ConnectAsync();   // first run: BadCertificateUntrusted until each side moves the peer's cert from rejected/ to trusted/
```

- **Secure channel (IEC 62541-6 §6.7):** OPN messages are signed with the sender's private key and RSA-OAEP-encrypted with the receiver's public key (asymmetric security header with sender certificate + receiver SHA-1 thumbprint, sequence header, PaddingSize/padding/ExtraPaddingSize for > 2048-bit keys). Client and server exchange 32-byte nonces and derive signing key / encrypting key / IV per direction with P_SHA256 (client keys: secret = ServerNonce, seed = ClientNonce; server keys: the reverse). MSG/CLO/abort chunks are HMAC-SHA256-signed (Sign) or padded + signed + AES-CBC-encrypted (SignAndEncrypt); tampered chunks, bad padding, unknown/expired tokens and sequence gaps close the channel with `BadSecurityChecksFailed` / `BadSecureChannelTokenUnknown`. Tokens are renewed at 75 % of the revised lifetime; the server keeps the old token until the client uses the new one.
- **Policies:** Basic256Sha256 (RSA-PKCS#1-v1.5-SHA256 / RSA-OAEP-SHA1 / AES-256), Aes128_Sha256_RsaOaep (same, AES-128), Aes256_Sha256_RsaPss (RSA-PSS-SHA256 / RSA-OAEP-SHA256 / AES-256); 2048–4096-bit RSA keys. Each `(policy, mode)` in `SecurityConfigurations` becomes an endpoint with a SecurityLevel and its user token policies. A SecurityPolicy None channel is always accepted for GetEndpoints, but sessions on it are refused (`BadSecurityPolicyRejected`) unless `OpcUaEndpointSecurity.None` is configured.
- **Certificates:** `OpcUaCertificateStore` creates self-signed application-instance certificates (ApplicationUri in the SubjectAltName URI, DNS/IP host names, CA=false, key usage incl. KeyCertSign, server+client auth), loads PFX/DER, persists `own/` (PFX), `trusted/` and `rejected/` (DER), trusts thumbprints or chains to trusted CAs, checks validity periods and offers `ValidationCallback` and `AutoAcceptUntrusted` (tests only). The server checks the client cert against the trust list (`BadCertificateUntrusted`) and the ApplicationUri against the SAN (`BadCertificateUriInvalid`).
- **Sessions:** CreateSession returns `serverSignature = Sign(clientCertificate ‖ clientNonce)`, ActivateSession carries `clientSignature = Sign(serverCertificate ‖ serverNonce)`; both are verified (`BadApplicationSignatureInvalid`). User tokens: Anonymous, UserName (password encrypted with the server certificate under the token's SecurityPolicy using the length-prefixed `password ‖ serverNonce` layout — also on a None endpoint, whose username policy uses Basic256Sha256), X.509 (`userTokenSignature`). `IUserValidator` (e.g. `InMemoryUserValidator` with PBKDF2 hashes) maps credentials to an `OpcUaUserIdentity` with roles; `WriteRoles` restricts writes.
- **Interop checks (not run in CI):** UaExpert → add server `opc.tcp://<host>:4840/OilGas`, pick Basic256Sha256 – Sign & Encrypt, accept the server certificate, then move UaExpert's certificate from `<pki>/rejected` to `<pki>/trusted` and reconnect; log in with a configured user name. open62541 → `examples/client_encryption` (or `ua_client` built with `UA_ENABLE_ENCRYPTION`) with a certificate whose SAN URI matches its ApplicationUri; trust its DER in `trusted/` and use `OpcUaTcpClient` with `AutoAcceptUntrusted = true` or pin `ServerCertificate` against the open62541 `server_encryption` example.
- **Still missing:** no GDS / pull or push certificate management, no CRLs/revocation checks, no certificate chains in the sender-certificate field (leaf only), no ECC policies, no deprecated Basic128Rsa15/Basic256, no reverse connect, no IssuedToken (JWT/Kerberos) identities, no per-node role permissions (only a global write-role gate) and no session-less/Pub-Sub security.

### Sparkplug B edge node → host driver

```csharp
using OilGas.SCADA.Mqtt;

await using var host = new SparkplugHostDriver("SPB", new MqttClientOptions { Port = brokerPort }, "Field");
host.Subscribe("Field/Edge1/Well01#WHP", v => Console.WriteLine(v));
await host.ConnectAsync();

await using var edge = new SparkplugEdgeNode(new MqttClientOptions { Port = brokerPort }, "Field", "Edge1") { UseAliases = true };
await edge.ConnectAsync([SparkplugBMetric.Create("CabinetTemp", 31.5)]);          // NBIRTH (seq 0, bdSeq)
await edge.PublishDeviceBirthAsync("Well01", [SparkplugBMetric.Create("WHP", 1450.0)]);
await edge.PublishDeviceDataAsync("Well01", [SparkplugBMetric.Create("WHP", 1500.0)]);
```

## Key API

| Type | Key members |
|---|---|
| `Tag`, `TagDatabase` | `new Tag(name, address, driver, dataType, unit) { Scaling, Deadband, Limits, ScanRate, Writable }`, `Add`, `Get`, `UpdateValue`, `Snapshot()`, `ValueChanged` |
| `IScadaDriver` | `ConnectAsync`, `ReadAsync`, `ReadManyAsync`, `WriteAsync`, `Subscribe(address, callback)` |
| `ScadaScanner` | `AddDriver`, `Subscribe(Action<TagValue>)`, `ScanOnceAsync`, `Start`, `StopAsync`, `WriteAsync(tag, eu)`, `Statistics` |
| `AlarmEngine` | `Evaluate(...)`, `Acknowledge`, `AcknowledgeAll`, `Shelve`, `Unshelve`, `ProcessShelving`, `ActiveAlarms`, `History` |
| `ModbusTcpClient` / `ModbusRtuMaster` | `Read{Coils,DiscreteInputs,HoldingRegisters,InputRegisters}Async`, `Write{SingleCoil,SingleRegister,MultipleCoils,MultipleRegisters}Async`, `ReadFloat32Async`, `WriteFloat32Async` |
| `ModbusTcpServer`, `ModbusDataStore` | `Start(ip, port)`, `Store.Set*`/`Get*`, `Process(pdu)` |
| `ModbusRtuCodec` | `Crc16`, `Encode`, `TryDecode`, `ExpectedResponseLength` |
| `MqttClient`, `MqttBroker` | `ConnectAsync`, `PublishAsync`, `SubscribeAsync`, `PingAsync`, `MessageReceived`; `Start`, `PublishAsync`, `MessagePublished` |
| `SparkplugTopic`, `SparkplugPayload` | `ToString()`, `Parse`, `Encode`, `Decode` |
| `SparkplugBPayload`, `SparkplugBMetric` | `Encode()`, `Decode(span)`, `Metrics`, `Seq`, `Timestamp`, `SparkplugBMetric.Create`, `AsDouble()` |
| `SparkplugEdgeNode` | `ConnectAsync(nodeMetrics)`, `PublishDeviceBirthAsync`, `PublishNodeDataAsync`, `PublishDeviceDataAsync`, `PublishDeviceDeathAsync`, `RebirthAsync`, `CommandReceived`, `BdSeq`, `Seq` |
| `SparkplugHostDriver` | `Address(group, edge, device, metric)`, `ReadAsync`, `WriteAsync` (NCMD/DCMD), `RequestRebirthAsync`, `SequenceGaps`, `IsNodeOnline`, `PayloadReceived` |
| `OpcUaTcpClient` | `ConnectAsync`, `GetEndpointsAsync`, `ReadAsync`, `ReadAttributesAsync`, `WriteManyAsync`, `BrowseReferencesAsync`, `SubscribeAsync`, `DisconnectAsync` |
| `OpcUaTcpServer`, `OpcUaAddressSpace`, `OpcUaTagBridge` | `Start(ip, port)`, `EndpointUrl`; `RegisterNamespace`, `AddFolder`, `AddObject`, `AddVariable`, `SetValue`, `VariableWritten`; `NodeIdFor(tag)`, `Refresh()` |
| OPC UA security | `OpcUaTcpClient { SecurityPolicyUri, SecurityMode, ClientCertificate, CertificateStore, ServerCertificate, AutoAcceptUntrusted, UserIdentity }`, `SecurityTokenId`, `TokenRenewals`; `OpcUaTcpServer { SecurityConfigurations, Certificate, CertificateStore, UserValidator, AllowAnonymous, WriteRoles, MinChannelLifetime }`, `GetEndpointDescriptions()`; `OpcUaCertificateStore` (`CreateApplicationInstanceCertificate`, `GetOrCreateApplicationCertificate`, `LoadPfx`, `LoadDer`, `AddTrusted`, `Validate`, `GetApplicationUri`); `UaSecurityPolicies`, `OpcUaEndpointSecurity`, `OpcUaSecurity.PSha256`/`DeriveKeys`; `IUserValidator`, `InMemoryUserValidator`, `OpcUaUserIdentity`, `OpcUaRoles`, `OpcUaUserCredentials` |
| `UaBinaryWriter` / `UaBinaryReader` | `WriteNodeId`/`ReadNodeId`, `WriteVariant`/`ReadVariant`, `WriteDataValue`/`ReadDataValue`, ... |
| `Dnp3LinkFrame`, `Dnp3Parser`, `Dnp3ApduBuilder`, `Dnp3MasterCodec` | `Encode`, `TryDecode`, `Parse`, `IntegrityPoll`, `Receive` |
| `IOpcUaClient`, `SimulatedOpcUaClient`, `OpcUaDriver` | `BrowseAsync`, `ReadAsync`, `WriteAsync`, `Subscribe`, `AddVariable` |
| `SimulatedOilfieldDriver` | `CreateTags`, `Advance`, `InjectFault`, `ClearFaults`, `GetValue`, `Snapshot`, `AutoAdvance`, `SimulationTime` |

## References

- Modbus Organization, *MODBUS Application Protocol Specification V1.1b3* and *MODBUS over Serial Line V1.02*
- OASIS, *MQTT Version 3.1.1* (2014); Eclipse Foundation, *Sparkplug Specification 3.0*
- IEEE Std 1815-2012, *DNP3*
- IEC 62541, *OPC Unified Architecture*
- ANSI/ISA-18.2-2016, *Management of Alarm Systems for the Process Industries*

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
