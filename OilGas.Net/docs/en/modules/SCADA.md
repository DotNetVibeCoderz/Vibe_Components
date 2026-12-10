# OilGas.SCADA

## Overview

`OilGas.SCADA` is the field-connectivity layer of OilGas.Net: a thread-safe tag database with raw→EU scaling, reporting deadbands and alarm limits; an ISA-18.2 alarm engine; a polling scanner that pushes values to HMIs, the historian and the digital twin; and protocol drivers implemented directly over `System.Net.Sockets` (no third-party packages): Modbus TCP/RTU (client **and** server), MQTT 3.1.1 (client **and** an in-process broker) with Sparkplug-B-style topics, a DNP3 codec, an OPC UA abstraction, and a realistic simulated oilfield driver used by the Gallery dashboards.

## Features

- **Tags**: `Tag` (address, data type, unit, `LinearScaling` raw→EU, deadband, `AlarmLimits` LL/L/H/HH with hysteresis and priorities, scan rate, writable), `TagDatabase` with change events and snapshots
- **Driver model**: `IScadaDriver` (Connect/Read/ReadMany/Write/Subscribe) + `ScadaDriverBase`
- **Modbus**: FC 1, 2, 3, 4, 5, 6, 15, 16; MBAP framing (`ModbusTcpClient`, multi-client `ModbusTcpServer` over `ModbusDataStore`); RTU frame codec with CRC-16 (`ModbusRtuCodec`), `ModbusRtuMaster` over any `IModbusRtuTransport` (stream/serial or loopback simulator); 32/64-bit values with ABCD/CDAB/BADC/DCBA word orders; `ModbusDriver` with block-read coalescing and address syntax `[unit/]hr:100:f32:cdab`
- **MQTT 3.1.1**: CONNECT, PUBLISH QoS 0/1, SUBSCRIBE/UNSUBSCRIBE, PINGREQ keep-alive, DISCONNECT, last will; `MqttBroker` with wildcards and retained messages; `SparkplugTopic` + JSON `SparkplugPayload`; `MqttDriver` (`topic` or `topic#metric` addresses)
- **DNP3 (codec scope)**: CRC-16/DNP, FT3 link frames with 16-byte block CRCs, transport segmentation/reassembly, application headers and objects g1v1/v2, g2v1/v2, g20, g30v1–6, g32v1–7 (qualifiers 0x00/01/06/07/08/17/28); `Dnp3ApduBuilder` (integrity poll, responses) and `Dnp3MasterCodec` (stream re-sync). Secure authentication, file transfer and outstation logic are out of scope.
- **OPC UA**: `NodeId`, `StatusCode`, `DataValue`, `IOpcUaClient` (browse/read/write/subscribe), `SimulatedOpcUaClient`, `OpcUaDriver`. A full OPC UA binary stack is out of scope — plug a real SDK in by implementing `IOpcUaClient` (adapter).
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
