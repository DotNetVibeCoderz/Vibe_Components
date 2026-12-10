# OilGas.SCADA

## Ringkasan

`OilGas.SCADA` adalah lapisan konektivitas lapangan pada OilGas.Net: basis data tag yang thread-safe dengan penskalaan raw→EU, deadband pelaporan dan batas alarm; mesin alarm sesuai ISA-18.2; scanner polling yang meneruskan nilai ke HMI, historian dan digital twin; serta driver protokol yang diimplementasikan langsung di atas `System.Net.Sockets` (tanpa paket pihak ketiga): Modbus TCP/RTU (klien **dan** server), MQTT 3.1.1 (klien **dan** broker in-process) dengan topik bergaya Sparkplug-B, Sparkplug B protobuf (edge node + host driver), codec DNP3, klien **dan** server biner OPC UA native (UA TCP; SecurityPolicy None, Basic256Sha256, Aes128_Sha256_RsaOaep, Aes256_Sha256_RsaPss dengan Sign/SignAndEncrypt, sertifikat dan autentikasi pengguna), serta driver simulasi lapangan minyak yang realistis untuk dasbor Gallery.

## Fitur

- **Tag**: `Tag` (alamat, tipe data, satuan, penskalaan `LinearScaling` raw→EU, deadband, `AlarmLimits` LL/L/H/HH dengan histeresis dan prioritas, laju scan, dapat ditulis), `TagDatabase` dengan event perubahan dan snapshot
- **Model driver**: `IScadaDriver` (Connect/Read/ReadMany/Write/Subscribe) + `ScadaDriverBase`
- **Modbus**: FC 1, 2, 3, 4, 5, 6, 15, 16; framing MBAP (`ModbusTcpClient`, `ModbusTcpServer` multi-klien di atas `ModbusDataStore`); codec frame RTU dengan CRC-16 (`ModbusRtuCodec`), `ModbusRtuMaster` di atas `IModbusRtuTransport` apa pun (stream/serial atau simulator loopback); nilai 32/64-bit dengan urutan word ABCD/CDAB/BADC/DCBA; `ModbusDriver` dengan penggabungan block-read dan sintaks alamat `[unit/]hr:100:f32:cdab`
- **MQTT 3.1.1**: CONNECT, PUBLISH QoS 0/1, SUBSCRIBE/UNSUBSCRIBE, keep-alive PINGREQ, DISCONNECT, last will; `MqttBroker` dengan wildcard dan retained message; `SparkplugTopic` + `SparkplugPayload` berformat JSON; `MqttDriver` (alamat `topic` atau `topic#metric`)
- **Sparkplug B (protobuf)**: codec wire-format protobuf yang ditulis tangan untuk Payload `sparkplug_b.proto` Eclipse Tahu (`SparkplugBPayload`: timestamp, metrik dengan name/alias/timestamp/datatype/is_historical/is_transient/is_null/metadata/properties dan nilai int/long/float/double/boolean/string/bytes, seq, uuid, body; field tak dikenal dilewati; nilai DataSet/Template dilewati). `SparkplugEdgeNode` menerbitkan NBIRTH (dengan `bdSeq` + `Node Control/Rebirth`), DBIRTH, NDATA, DDATA, DDEATH dengan `seq` 0–255 yang berputar, alias opsional, last will NDEATH, dan menjawab permintaan rebirth. `SparkplugHostDriver : IScadaDriver` mengubah birth/data/death menjadi `TagValue` (resolusi alias, pencocokan `bdSeq`, deteksi celah seq dengan permintaan rebirth NCMD, death → kualitas Bad, penulisan → NCMD/DCMD). Alamat: `group/edge#metric` atau `group/edge/device#metric`. `SparkplugPayload` JSON tetap tersedia.
- **DNP3 (cakupan codec)**: CRC-16/DNP, frame link FT3 dengan CRC per blok 16 byte, segmentasi/penyusunan ulang transport, header aplikasi serta objek g1v1/v2, g2v1/v2, g20, g30v1–6, g32v1–7 (qualifier 0x00/01/06/07/08/17/28); `Dnp3ApduBuilder` (integrity poll, respons) dan `Dnp3MasterCodec` (sinkronisasi ulang stream). Secure authentication, transfer file dan logika outstation berada di luar cakupan.
- **OPC UA (biner UA TCP native)**: `OpcUaTcpClient : IOpcUaClient` mengimplementasikan Hello/Acknowledge, OpenSecureChannel (issue + renew, keamanan asimetris + simetris, lihat *Keamanan OPC UA* di bawah), CreateSession/ActivateSession (tanda tangan aplikasi; identitas Anonymous, UserName dan X.509), Read (atribut apa pun), Write, Browse + BrowseNext, GetEndpoints, CreateSubscription/CreateMonitoredItems/DeleteMonitoredItems dengan loop Publish yang mengirim DataChangeNotification, CloseSession dan CloseSecureChannel. Chunking pesan saat kirim (chunk 'C' + 'F' final) dan perakitan ulang saat terima dengan batas buffer/pesan/chunk hasil negosiasi, nomor urut, request handle, ServiceFault → `OpcUaServiceException`. `UaBinaryWriter`/`UaBinaryReader` meng-encode semua tipe bawaan (Boolean … Double, String, DateTime, Guid, ByteString, NodeId dalam bentuk two-byte/four-byte/numeric/string/guid/opaque, ExpandedNodeId, StatusCode, QualifiedName, LocalizedText, ExtensionObject, Variant termasuk array (multi-dimensi), DataValue dengan mask, DiagnosticInfo dilewati). `OpcUaTcpServer` melayani `OpcUaAddressSpace` (Root/Objects/Types/Views, Server.NamespaceArray, ServerStatus.CurrentTime, folder/objek/variabel Anda dengan penulisan yang mengonversi tipe) dengan layanan, sesi, continuation point dan subscription yang sama (sampling, keep-alive, lifetime). `OpcUaTagBridge` mengekspos `TagDatabase` (mis. tag `SimulatedOilfieldDriver`) sebagai variabel `ns=<n>;s=<tag>` dan meneruskan penulisan klien ke scanner. `SimulatedOpcUaClient` dan `OpcUaDriver` tidak berubah.
  - **Cakupan / batasan:** keamanan mencakup SecurityPolicy None, Basic256Sha256, Aes128_Sha256_RsaOaep dan Aes256_Sha256_RsaPss dalam Sign / SignAndEncrypt dengan trust list dan autentikasi pengguna (lihat di bawah; tanpa GDS, CRL, ECC atau reverse connect), tanpa Republish/antrean retransmisi, tanpa filter event/agregat (setiap perubahan data dilaporkan), tanpa pemanggilan method atau history. Hubungkan SDK lengkap melalui `IOpcUaClient` bila manajemen sertifikat GDS atau fitur lain yang belum ada diperlukan.
- **Alarm**: state ISA-18.2 Normal / Active-Unacked / Active-Acked / RTN-Unacked / Shelved, prioritas, histeresis, acknowledge, shelve/unshelve dengan kedaluwarsa, jurnal, serta `AlarmRaisedEvent`/`AlarmClearedEvent`/`AlarmAcknowledgedEvent`/`AlarmShelvedEvent` di `EventBus`
- **Scanner**: mengelompokkan tag per driver dan laju scan, `ScanOnceAsync` (deterministik) atau `Start()` di latar belakang, statistik, penulisan dengan penskalaan balik
- **Simulasi**: `SimulatedOilfieldDriver` — sumur (WHP, WHT, choke, minyak/gas/air, arus/frekuensi/PIP/suhu motor/getaran/kW ESP), manifold, separator, kompresor, flare, profil tekanan pipa ekspor, total lapangan; noise, decline, kenaikan water cut, suhu harian, gangguan acak dan fault yang dapat diinjeksi (`EspDegradation`, `PipelineLeak`, `CompressorTrip`, `SeparatorHighLevel`, `WellSlugging`)

## Mulai cepat

```csharp
using System.Net;
using OilGas.Core.Events;
using OilGas.SCADA;
using OilGas.SCADA.Modbus;
using OilGas.SCADA.Simulation;

// 1) "PLC" Modbus TCP di loopback dan sebuah klien
var store = new ModbusDataStore();
store.SetHoldingFloat32(0, 1450.5f, WordOrder.WordSwap);
await using var plc = new ModbusTcpServer(store);
int port = plc.Start(IPAddress.Loopback, 0);
await using var client = new ModbusTcpClient("127.0.0.1", port);
float whp = await client.ReadFloat32Async(1, 0, WordOrder.WordSwap);
Console.WriteLine($"WHP = {whp} psi");

// 2) Lapangan simulasi → basis data tag → alarm → scanner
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
await scanner.WriteAsync("WELL-02.CHOKE_SP", 40);   // penulisan set-point melalui driver
```

### Klien ↔ server OPC UA melalui loopback

```csharp
using OilGas.SCADA.OpcUa;

var tags = new TagDatabase();
tags.AddRange(sim.CreateTags());                                // mis. simulasi lapangan minyak di atas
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

### Keamanan OPC UA (Basic256Sha256 / Aes128_Sha256_RsaOaep / Aes256_Sha256_RsaPss)

```csharp
using OilGas.SCADA.OpcUa;

// Server: sertifikat + trust list + endpoint + pengguna dengan peran
var pki = new OpcUaCertificateStore(@"C:\ProgramData\OilGas\pki");          // own/, trusted/, rejected/
var users = new InMemoryUserValidator()
    .AddUser("operator", "s3cret!", OpcUaRoles.Operator)
    .AddUser("viewer", "look-only", OpcUaRoles.Observer);
await using var server = new OpcUaTcpServer(space)
{
    CertificateStore = pki,                                                 // sertifikat sendiri dibuat saat Start bila belum ada
    SecurityConfigurations = [OpcUaEndpointSecurity.Basic256Sha256SignAndEncrypt, OpcUaEndpointSecurity.Aes256Sha256RsaPssSignAndEncrypt],
    UserValidator = users, AllowAnonymous = false,
    WriteRoles = [OpcUaRoles.Operator, OpcUaRoles.Engineer],                // selain itu Write → BadUserAccessDenied
};
server.Start(IPAddress.Any, 4840);

// Klien: menemukan endpoint (kanal None, GetEndpoints), memvalidasi sertifikat server, membuka kanal bertanda tangan + terenkripsi
var clientPki = new OpcUaCertificateStore(@"C:\ProgramData\OilGas\client-pki");
await using var ua = new OpcUaTcpClient("opc.tcp://scada01:4840/OilGas")
{
    SecurityPolicyUri = UaSecurityPolicies.Basic256Sha256, SecurityMode = UaMessageSecurityMode.SignAndEncrypt,
    CertificateStore = clientPki,
    UserIdentity = OpcUaUserCredentials.FromUserName("operator", "s3cret!"),
};
await ua.ConnectAsync();   // pertama kali: BadCertificateUntrusted sampai sertifikat lawan dipindah dari rejected/ ke trusted/
```

- **Secure channel (IEC 62541-6 §6.7):** pesan OPN ditandatangani dengan kunci privat pengirim dan dienkripsi RSA-OAEP dengan kunci publik penerima (header keamanan asimetris berisi sertifikat pengirim + thumbprint SHA-1 penerima, sequence header, PaddingSize/padding/ExtraPaddingSize untuk kunci > 2048 bit). Klien dan server bertukar nonce 32 byte lalu menurunkan kunci tanda tangan / kunci enkripsi / IV per arah dengan P_SHA256 (kunci klien: secret = ServerNonce, seed = ClientNonce; kunci server: kebalikannya). Chunk MSG/CLO/abort ditandatangani HMAC-SHA256 (Sign) atau diberi padding + ditandatangani + dienkripsi AES-CBC (SignAndEncrypt); chunk yang diubah, padding salah, token tak dikenal/kedaluwarsa dan loncatan nomor urut menutup kanal dengan `BadSecurityChecksFailed` / `BadSecureChannelTokenUnknown`. Token diperbarui pada 75 % lifetime; server mempertahankan token lama sampai klien memakai token baru.
- **Policy:** Basic256Sha256 (RSA-PKCS#1-v1.5-SHA256 / RSA-OAEP-SHA1 / AES-256), Aes128_Sha256_RsaOaep (sama, AES-128), Aes256_Sha256_RsaPss (RSA-PSS-SHA256 / RSA-OAEP-SHA256 / AES-256); kunci RSA 2048–4096 bit. Setiap `(policy, mode)` di `SecurityConfigurations` menjadi endpoint dengan SecurityLevel dan user token policy-nya. Kanal SecurityPolicy None selalu diterima untuk GetEndpoints, tetapi sesi di atasnya ditolak (`BadSecurityPolicyRejected`) kecuali `OpcUaEndpointSecurity.None` dikonfigurasi.
- **Sertifikat:** `OpcUaCertificateStore` membuat sertifikat application-instance self-signed (ApplicationUri di URI SubjectAltName, nama host DNS/IP, CA=false, key usage termasuk KeyCertSign, server+client auth), memuat PFX/DER, menyimpan `own/` (PFX), `trusted/` dan `rejected/` (DER), memercayai thumbprint atau rantai ke CA tepercaya, memeriksa masa berlaku serta menyediakan `ValidationCallback` dan `AutoAcceptUntrusted` (khusus pengujian). Server memeriksa sertifikat klien terhadap trust list (`BadCertificateUntrusted`) dan ApplicationUri terhadap SAN (`BadCertificateUriInvalid`).
- **Sesi:** CreateSession mengembalikan `serverSignature = Sign(clientCertificate ‖ clientNonce)`, ActivateSession membawa `clientSignature = Sign(serverCertificate ‖ serverNonce)`; keduanya diverifikasi (`BadApplicationSignatureInvalid`). Token pengguna: Anonymous, UserName (kata sandi dienkripsi dengan sertifikat server menurut SecurityPolicy token memakai tata letak `panjang ‖ password ‖ serverNonce` — juga pada endpoint None, yang policy username-nya memakai Basic256Sha256), X.509 (`userTokenSignature`). `IUserValidator` (mis. `InMemoryUserValidator` dengan hash PBKDF2) memetakan kredensial ke `OpcUaUserIdentity` beserta perannya; `WriteRoles` membatasi penulisan.
- **Uji interop (tidak dijalankan di CI):** UaExpert → tambahkan server `opc.tcp://<host>:4840/OilGas`, pilih Basic256Sha256 – Sign & Encrypt, terima sertifikat server, lalu pindahkan sertifikat UaExpert dari `<pki>/rejected` ke `<pki>/trusted` dan sambungkan ulang; login dengan user name yang dikonfigurasi. open62541 → `examples/client_encryption` (atau `ua_client` yang dibangun dengan `UA_ENABLE_ENCRYPTION`) dengan sertifikat yang URI SAN-nya sama dengan ApplicationUri; percayai DER-nya di `trusted/`, dan gunakan `OpcUaTcpClient` dengan `AutoAcceptUntrusted = true` atau `ServerCertificate` yang di-pin terhadap contoh `server_encryption` open62541.
- **Belum tersedia:** tanpa GDS / manajemen sertifikat pull atau push, tanpa CRL/pemeriksaan pencabutan, tanpa rantai sertifikat di field sender-certificate (hanya leaf), tanpa policy ECC, tanpa Basic128Rsa15/Basic256 yang sudah usang, tanpa reverse connect, tanpa identitas IssuedToken (JWT/Kerberos), tanpa izin peran per node (hanya gerbang write-role global) dan tanpa keamanan Pub-Sub.

### Edge node Sparkplug B → host driver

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

## API utama

| Tipe | Anggota utama |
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
| Keamanan OPC UA | `OpcUaTcpClient { SecurityPolicyUri, SecurityMode, ClientCertificate, CertificateStore, ServerCertificate, AutoAcceptUntrusted, UserIdentity }`, `SecurityTokenId`, `TokenRenewals`; `OpcUaTcpServer { SecurityConfigurations, Certificate, CertificateStore, UserValidator, AllowAnonymous, WriteRoles, MinChannelLifetime }`, `GetEndpointDescriptions()`; `OpcUaCertificateStore` (`CreateApplicationInstanceCertificate`, `GetOrCreateApplicationCertificate`, `LoadPfx`, `LoadDer`, `AddTrusted`, `Validate`, `GetApplicationUri`); `UaSecurityPolicies`, `OpcUaEndpointSecurity`, `OpcUaSecurity.PSha256`/`DeriveKeys`; `IUserValidator`, `InMemoryUserValidator`, `OpcUaUserIdentity`, `OpcUaRoles`, `OpcUaUserCredentials` |
| `UaBinaryWriter` / `UaBinaryReader` | `WriteNodeId`/`ReadNodeId`, `WriteVariant`/`ReadVariant`, `WriteDataValue`/`ReadDataValue`, ... |
| `Dnp3LinkFrame`, `Dnp3Parser`, `Dnp3ApduBuilder`, `Dnp3MasterCodec` | `Encode`, `TryDecode`, `Parse`, `IntegrityPoll`, `Receive` |
| `IOpcUaClient`, `SimulatedOpcUaClient`, `OpcUaDriver` | `BrowseAsync`, `ReadAsync`, `WriteAsync`, `Subscribe`, `AddVariable` |
| `SimulatedOilfieldDriver` | `CreateTags`, `Advance`, `InjectFault`, `ClearFaults`, `GetValue`, `Snapshot`, `AutoAdvance`, `SimulationTime` |

## Referensi

- Modbus Organization, *MODBUS Application Protocol Specification V1.1b3* dan *MODBUS over Serial Line V1.02*
- OASIS, *MQTT Version 3.1.1* (2014); Eclipse Foundation, *Sparkplug Specification 3.0*
- IEEE Std 1815-2012, *DNP3*
- IEC 62541, *OPC Unified Architecture*
- ANSI/ISA-18.2-2016, *Management of Alarm Systems for the Process Industries*

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
