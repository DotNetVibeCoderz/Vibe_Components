using System.Collections.Concurrent;
using IoTCom.Net;
using IoTCom.Net.Protocols.Modbus;
using IoTCom.Net.Transports;
using OilGas.Core.Data;
using OilGas.SCADA;
using OilGas.SCADA.Modbus;

namespace OilGas.Integrations.IoTCom;

/// <summary>
/// <see cref="IScadaDriver"/> over an IoTCom.Net <see cref="IModbusClient"/> (Modbus TCP, RTU/ASCII framing over any
/// IoTCom transport, or in-memory). Addresses use the OilGas Modbus syntax <c>[unit/]area:offset[:type[:order]]</c>
/// (see <see cref="ModbusAddress"/>), e.g. <c>hr:100:f32</c>, <c>2/ir:0:i32:cdab</c>, <c>co:5</c>.
/// <see cref="ReadManyAsync"/> coalesces contiguous points of the same unit/area into block reads.
/// </summary>
public sealed class IoTComModbusDriver : ScadaDriverBase
{
    private const int MaxRegistersPerRead = 125;
    private const int MaxBitsPerRead = 2000;
    private readonly ConcurrentDictionary<string, ModbusAddress> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _ownsClient;

    /// <summary>Wraps an IoTCom Modbus client.</summary>
    /// <param name="name">Driver name (referenced by <see cref="Tag.DriverName"/>).</param>
    /// <param name="client">IoTCom client (e.g. from <see cref="ModbusClient.Create"/>).</param>
    /// <param name="defaultOrder">Word order used when an address does not specify one.</param>
    /// <param name="ownsClient">Dispose the client with the driver.</param>
    public IoTComModbusDriver(string name, IModbusClient client, WordOrder defaultOrder = WordOrder.BigEndian, bool ownsClient = true) : base(name)
    {
        Client = client ?? throw new ArgumentNullException(nameof(client));
        DefaultOrder = defaultOrder;
        _ownsClient = ownsClient;
    }

    /// <summary>Modbus TCP driver (IoTCom <c>UseTcp</c> transport).</summary>
    public static IoTComModbusDriver CreateTcp(string name, string host, int port = 502, byte unitId = 1, TimeSpan? timeout = null, WordOrder defaultOrder = WordOrder.BigEndian) =>
        Create(name, o => { o.UseTcp(host, port).WithUnitId(unitId).WithName(name); if (timeout is { } t) o.WithTimeout(t); }, defaultOrder);

    /// <summary>Driver connected to an in-memory IoTCom listener (simulators, tests, digital twins).</summary>
    public static IoTComModbusDriver CreateInMemory(string name, InMemoryTransportListener listener, byte unitId = 1, WordOrder defaultOrder = WordOrder.BigEndian) =>
        Create(name, o => o.UseInMemory(listener).WithUnitId(unitId).WithName(name), defaultOrder);

    /// <summary>Driver over a fully configured IoTCom client (any transport, RTU/ASCII framing, retries, taps...).</summary>
    public static IoTComModbusDriver Create(string name, Action<ModbusClientOptions> configure, WordOrder defaultOrder = WordOrder.BigEndian) =>
        new(name, ModbusClient.Create(configure), defaultOrder);

    /// <summary>The wrapped IoTCom client.</summary>
    public IModbusClient Client { get; }

    /// <summary>Default word order.</summary>
    public WordOrder DefaultOrder { get; }

    /// <inheritdoc />
    public override bool IsConnected => Client.State == EndpointState.Connected;

    /// <inheritdoc />
    public override ValueTask ConnectAsync(CancellationToken ct = default) =>
        IsConnected ? ValueTask.CompletedTask : Client.ConnectAsync(ct);

    /// <inheritdoc />
    public override ValueTask DisconnectAsync(CancellationToken ct = default) =>
        Client.State is EndpointState.Disconnected ? ValueTask.CompletedTask : Client.DisconnectAsync(ct);

    /// <summary>Parses (and caches) an address.</summary>
    public ModbusAddress Parse(string address) => _cache.GetOrAdd(address, a => ModbusAddress.Parse(a, DefaultOrder));

    /// <inheritdoc />
    public override async ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default)
    {
        var a = Parse(address);
        double value;
        if (a.Area is ModbusArea.Coil or ModbusArea.DiscreteInput)
        {
            var bits = a.Area == ModbusArea.Coil
                ? await Client.ReadCoilsAsync(a.Offset, 1, a.Unit, ct).ConfigureAwait(false)
                : await Client.ReadDiscreteInputsAsync(a.Offset, 1, a.Unit, ct).ConfigureAwait(false);
            value = bits[0] ? 1 : 0;
        }
        else
        {
            var regs = await ReadRegistersAsync(a.Area, a.Unit, a.Offset, (ushort)a.RegisterCount, ct).ConfigureAwait(false);
            value = a.Decode(regs);
        }
        var tv = new TagValue(address, value, DateTime.UtcNow);
        Notify(tv);
        return tv;
    }

    /// <inheritdoc />
    public override async ValueTask<IReadOnlyList<TagValue>> ReadManyAsync(IReadOnlyList<string> addresses, CancellationToken ct = default)
    {
        var result = new TagValue[addresses.Count];
        var parsed = new List<(int Index, ModbusAddress A)>(addresses.Count);
        for (int i = 0; i < addresses.Count; i++)
        {
            try { parsed.Add((i, Parse(addresses[i]))); }
            catch (FormatException) { result[i] = Bad(addresses[i]); }
        }
        foreach (var group in parsed.GroupBy(p => (p.A.Unit, p.A.Area)))
        {
            bool bitArea = group.Key.Area is ModbusArea.Coil or ModbusArea.DiscreteInput;
            int maxSpan = bitArea ? MaxBitsPerRead : MaxRegistersPerRead;
            var sorted = group.OrderBy(p => p.A.Offset).ToList();
            int s = 0;
            while (s < sorted.Count)
            {
                int start = sorted[s].A.Offset, end = start + sorted[s].A.RegisterCount, e = s + 1;
                while (e < sorted.Count && sorted[e].A.Offset <= end && Math.Max(end, sorted[e].A.Offset + sorted[e].A.RegisterCount) - start <= maxSpan)
                {
                    end = Math.Max(end, sorted[e].A.Offset + sorted[e].A.RegisterCount);
                    e++;
                }
                var block = sorted.GetRange(s, e - s);
                try
                {
                    var now = DateTime.UtcNow;
                    if (bitArea)
                    {
                        var bits = group.Key.Area == ModbusArea.Coil
                            ? await Client.ReadCoilsAsync((ushort)start, (ushort)(end - start), group.Key.Unit, ct).ConfigureAwait(false)
                            : await Client.ReadDiscreteInputsAsync((ushort)start, (ushort)(end - start), group.Key.Unit, ct).ConfigureAwait(false);
                        foreach (var (idx, a) in block) result[idx] = new TagValue(addresses[idx], bits[a.Offset - start] ? 1 : 0, now);
                    }
                    else
                    {
                        var regs = await ReadRegistersAsync(group.Key.Area, group.Key.Unit, (ushort)start, (ushort)(end - start), ct).ConfigureAwait(false);
                        foreach (var (idx, a) in block) result[idx] = new TagValue(addresses[idx], a.Decode(regs.AsSpan(a.Offset - start, a.RegisterCount)), now);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception)
                {
                    foreach (var (idx, _) in block) result[idx] = Bad(addresses[idx]);
                }
                s = e;
            }
        }
        foreach (var tv in result) if (tv.Quality == Quality.Good) Notify(tv);
        return result;
    }

    /// <inheritdoc />
    public override async ValueTask WriteAsync(string address, double value, CancellationToken ct = default)
    {
        var a = Parse(address);
        switch (a.Area)
        {
            case ModbusArea.Coil:
                await Client.WriteSingleCoilAsync(a.Offset, value != 0, a.Unit, ct).ConfigureAwait(false);
                break;
            case ModbusArea.HoldingRegister:
                var regs = a.Encode(value);
                if (regs.Length == 1) await Client.WriteSingleRegisterAsync(a.Offset, regs[0], a.Unit, ct).ConfigureAwait(false);
                else await Client.WriteMultipleRegistersAsync(a.Offset, regs, a.Unit, ct).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"Modbus area {a.Area} is read-only ('{address}').");
        }
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        try { await DisconnectAsync().ConfigureAwait(false); }
        catch (Exception) { /* best effort */ }
        if (_ownsClient) await Client.DisposeAsync().ConfigureAwait(false);
    }

    private ValueTask<ushort[]> ReadRegistersAsync(ModbusArea area, byte unit, ushort offset, ushort count, CancellationToken ct) =>
        area == ModbusArea.HoldingRegister
            ? Client.ReadHoldingRegistersAsync(offset, count, unit, ct)
            : Client.ReadInputRegistersAsync(offset, count, unit, ct);

    private static TagValue Bad(string address) => new(address, double.NaN, DateTime.UtcNow, Quality.Bad);
}
