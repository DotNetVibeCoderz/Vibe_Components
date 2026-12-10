# OilGas.SCADA

## Overview

`OilGas.SCADA` is the field-connectivity layer of OilGas.Net: a thread-safe tag database with raw→EU scaling, reporting deadbands and alarm limits; an ISA-18.2 alarm engine; a polling scanner that pushes values to HMIs, the historian and the digital twin; and protocol drivers implemented directly over `System.Net.Sockets` (no third-party packages): Modbus TCP/RTU (client **and** server), MQTT 3.1.1 (client **and** an in-process broker) with Sparkplug-B-style topics, Sparkplug B protobuf (edge node + host driver), a DNP3 codec, a native OPC UA binary client **and** server (UA TCP, SecurityPolicy None), and a realistic simulated oilfield driver used by the Gallery dashboards.

## Features

- **Tags**: `Tag` (address, data type, unit, `LinearScaling` raw→EU, deadband, `AlarmLimits` LL/L/H/HH with hysteresis and priorities, scan rate, writable), `TagDatabase` with change events and snapshots
- **Driver model**: `IScadaDriver` (Connect/Read/ReadMany/Write/Subscribe) + `ScadaDriverBase`
- **Modbus**: FC 1, 2, 3, 4, 5, 6, 15, 16; MBAP framing (`ModbusTcpClient`, multi-client `ModbusTcpServer` over `ModbusDataStore`); RTU frame codec with CRC-16 (`ModbusRtuCodec`), `ModbusRtuMaster` over any `IModbusRtuTransport` (stream/serial or loopback simulator); 32/64-bit values with ABCD/CDAB/BADC/DCBA word orders; `ModbusDriver` with block-read coalescing and address syntax `[unit/]hr:100:f32:cdab`
- **MQTT 3.1.1**: CONNECT, PUBLISH QoS 0/1, SUBSCRIBE/UNSUBSCRIBE, PINGREQ keep-alive, DISCONNECT, last will; `MqttBroker` with wildcards and retained messages; `SparkplugTopic` + JSON `SparkplugPayload`; `MqttDriver` (`topic` or `topic#metric` addresses)
- **Sparkplug B (protobuf)**: hand-written protobuf wire codec for the Eclipse Tahu `sparkplug_b.proto` Payload (`SparkplugBPayload`: timestamp, metrics with name/alias/timestamp/datatype/is_historical/is_transient/is_null/metadata/properties and int/long/float/double/boolean/string/bytes values, seq, uuid, body; unknown fields skipped; DataSet/Template values are skipped). `SparkplugEdgeNode` publishes NBIRTH (with `bdSeq` + `Node Control/Rebirth`), DBIRTH, NDATA, DDATA, DDEATH with the wrapping 0–255 `seq`, optional aliases, an NDEATH last will and answers rebirth requests. `SparkplugHostDriver : IScadaDriver` decodes births/data/deaths into `TagValue`s (alias resolution, `bdSeq` matching, seq-gap detection with NCMD rebirth requests, deaths → Bad quality, writes → NCMD/DCMD). Addresses: `group/edge#metric` or `group/edge/device#metric`. The JSON `SparkplugPayload` remains available.
- **DNP3 (codec scope)**: CRC-16/DNP, FT3 link frames with 16-byte block CRCs, transport segmentation/reassembly, application headers and objects g1v1/v2, g2v1/v2, g20, g30v1–6, g32v1–7 (qualifiers 0x00/01/06/07/08/17/28); `Dnp3ApduBuilder` (integrity poll, responses) and `Dnp3MasterCodec` (stream re-sync). Secure authentication, file transfer and outstation logic are out of scope.
- **OPC UA (native UA TCP binary)**: `OpcUaTcpClient : IOpcUaClient` implements Hello/Acknowledge, OpenSecureChannel (issue + renew), CreateSession/ActivateSession (anonymous), Read (any attribute), Write, Browse + BrowseNext, GetEndpoints, CreateSubscription/CreateMonitoredItems/DeleteMonitoredItems with a Publish loop delivering DataChangeNotifications, CloseSession and CloseSecureChannel. Message chunking on send ('C' + final 'F' chunks) and re-assembly on receive with negotiated buffer/message/chunk limits, sequence numbers, request handles, ServiceFault → `OpcUaServiceException`. `UaBinaryWriter`/`UaBinaryReader` encode all built-in types (Boolean … Double, String, DateTime, Guid, ByteString, NodeId in two-byte/four-byte/numeric/string/guid/opaque forms, ExpandedNodeId, StatusCode, QualifiedName, LocalizedText, ExtensionObject, Variant incl. (multi-dimensional) arrays, DataValue with mask, DiagnosticInfo skipping). `OpcUaTcpServer` serves an `OpcUaAddressSpace` (Root/Objects/Types/Views, Server.NamespaceArray, ServerStatus.CurrentTime, your folders/objects/variables with type-coercing writes) with the same services, sessions, continuation points and subscriptions (sampling, keep-alives, lifetime). `OpcUaTagBridge` exposes a `TagDatabase` (e.g. the `SimulatedOilfieldDriver` tags) as `ns=<n>;s=<tag>` variables and forwards client writes to the scanner. `SimulatedOpcUaClient` and `OpcUaDriver` are unchanged.
  - **Scope / limits:** SecurityPolicy **None** and MessageSecurityMode **None** only (no signing/encryption, no certificates, no user-name/X.509 identity), no Republish/retransmission queue, no event/aggregate filters (any data change is reported), no method calls or history. Use it on trusted networks or behind a VPN; plug a full SDK in through `IOpcUaClient` when security policies are required.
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
