using System.Collections.Concurrent;
using OilGas.Core.Data;

namespace OilGas.SCADA.Modbus;

/// <summary>Modbus data area.</summary>
public enum ModbusArea : byte { Coil, DiscreteInput, HoldingRegister, InputRegister }

/// <summary>
/// Parsed Modbus point address. Syntax: <c>[unit/]area:offset[:type[:order]]</c>, where area is
/// <c>co|di|hr|ir</c>, offset is 0-based, type is <c>bool|u16|i16|u32|i32|f32|f64</c> and order is
/// <c>abcd|cdab|badc|dcba</c>. Examples: <c>hr:100:f32</c>, <c>2/ir:0:i32:cdab</c>, <c>co:5</c>.
/// </summary>
public readonly record struct ModbusAddress(byte Unit, ModbusArea Area, ushort Offset, TagDataType Type, WordOrder Order)
{
    public int RegisterCount => Type switch
    {
        TagDataType.Int32 or TagDataType.UInt32 or TagDataType.Float32 => 2,
        TagDataType.Float64 => 4,
        _ => 1,
    };

    public static ModbusAddress Parse(string text, WordOrder defaultOrder = WordOrder.BigEndian)
    {
        byte unit = 1;
        var s = text.Trim();
        int slash = s.IndexOf('/');
        if (slash > 0) { unit = byte.Parse(s.AsSpan(0, slash)); s = s[(slash + 1)..]; }
        var parts = s.Split(':');
        if (parts.Length < 2) throw new FormatException($"Invalid Modbus address '{text}'.");
        var area = parts[0].ToLowerInvariant() switch
        {
            "co" or "coil" or "0x" => ModbusArea.Coil,
            "di" or "1x" => ModbusArea.DiscreteInput,
            "hr" or "4x" => ModbusArea.HoldingRegister,
            "ir" or "3x" => ModbusArea.InputRegister,
            _ => throw new FormatException($"Unknown Modbus area '{parts[0]}'."),
        };
        ushort offset = ushort.Parse(parts[1]);
        bool bitArea = area is ModbusArea.Coil or ModbusArea.DiscreteInput;
        var type = bitArea ? TagDataType.Bool : TagDataType.UInt16;
        if (parts.Length > 2)
            type = parts[2].ToLowerInvariant() switch
            {
                "bool" => TagDataType.Bool,
                "u16" => TagDataType.UInt16,
                "i16" => TagDataType.Int16,
                "u32" => TagDataType.UInt32,
                "i32" => TagDataType.Int32,
                "f32" or "float" => TagDataType.Float32,
                "f64" or "double" => TagDataType.Float64,
                _ => throw new FormatException($"Unknown Modbus type '{parts[2]}'."),
            };
        var order = defaultOrder;
        if (parts.Length > 3)
            order = parts[3].ToLowerInvariant() switch
            {
                "abcd" => WordOrder.BigEndian,
                "cdab" => WordOrder.WordSwap,
                "badc" => WordOrder.ByteSwap,
                "dcba" => WordOrder.LittleEndian,
                _ => throw new FormatException($"Unknown word order '{parts[3]}'."),
            };
        if (bitArea && type != TagDataType.Bool) throw new FormatException("Coils/discrete inputs must be bool.");
        return new ModbusAddress(unit, area, offset, type, order);
    }

    /// <summary>Decode a numeric value from registers according to <see cref="Type"/> and <see cref="Order"/>.</summary>
    public double Decode(ReadOnlySpan<ushort> regs) => Type switch
    {
        TagDataType.Int16 => (short)regs[0],
        TagDataType.UInt16 => regs[0],
        TagDataType.Int32 => ModbusConvert.ToInt32(regs, Order),
        TagDataType.UInt32 => ModbusConvert.ToUInt32(regs, Order),
        TagDataType.Float32 => ModbusConvert.ToFloat32(regs, Order),
        TagDataType.Float64 => ModbusConvert.ToFloat64(regs, Order),
        _ => regs[0],
    };

    public ushort[] Encode(double value) => Type switch
    {
        TagDataType.Int16 => [unchecked((ushort)(short)Math.Round(value))],
        TagDataType.Int32 => ModbusConvert.FromInt32((int)Math.Round(value), Order),
        TagDataType.UInt32 => ModbusConvert.FromInt32(unchecked((int)(uint)Math.Round(value)), Order),
        TagDataType.Float32 => ModbusConvert.FromFloat32((float)value, Order),
        TagDataType.Float64 => ModbusConvert.FromFloat64(value, Order),
        _ => [(ushort)Math.Round(value)],
    };
}

/// <summary>
/// SCADA driver over any <see cref="ModbusMaster"/> (TCP or RTU). Contiguous register addresses of the same
/// unit/area are coalesced into block reads in <see cref="ReadManyAsync"/>.
/// </summary>
public sealed class ModbusDriver : ScadaDriverBase
{
    private readonly ConcurrentDictionary<string, ModbusAddress> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ModbusDriver(string name, ModbusMaster master, WordOrder defaultOrder = WordOrder.BigEndian) : base(name)
    {
        Master = master;
        DefaultOrder = defaultOrder;
    }

    /// <summary>Convenience constructor for Modbus TCP.</summary>
    public ModbusDriver(string name, string host, int port = 502, WordOrder defaultOrder = WordOrder.BigEndian)
        : this(name, new ModbusTcpClient(host, port), defaultOrder) { }

    public ModbusMaster Master { get; }
    public WordOrder DefaultOrder { get; }
    public override bool IsConnected => Master.IsConnected;

    public override ValueTask ConnectAsync(CancellationToken ct = default) => Master.ConnectAsync(ct);
    public override ValueTask DisconnectAsync(CancellationToken ct = default) => Master.DisconnectAsync();

    private ModbusAddress Resolve(string address) => _cache.GetOrAdd(address, static (a, o) => ModbusAddress.Parse(a, o), DefaultOrder);

    public override async ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default)
    {
        var a = Resolve(address);
        double v;
        switch (a.Area)
        {
            case ModbusArea.Coil: v = (await Master.ReadCoilsAsync(a.Unit, a.Offset, 1, ct).ConfigureAwait(false))[0] ? 1 : 0; break;
            case ModbusArea.DiscreteInput: v = (await Master.ReadDiscreteInputsAsync(a.Unit, a.Offset, 1, ct).ConfigureAwait(false))[0] ? 1 : 0; break;
            case ModbusArea.HoldingRegister: v = a.Decode(await Master.ReadHoldingRegistersAsync(a.Unit, a.Offset, (ushort)a.RegisterCount, ct).ConfigureAwait(false)); break;
            default: v = a.Decode(await Master.ReadInputRegistersAsync(a.Unit, a.Offset, (ushort)a.RegisterCount, ct).ConfigureAwait(false)); break;
        }
        var tv = new TagValue(address, v, DateTime.UtcNow);
        Notify(tv);
        return tv;
    }

    /// <summary>Block-optimised multi-read: register points of the same unit/area within 125 registers are read together.</summary>
    public override async ValueTask<IReadOnlyList<TagValue>> ReadManyAsync(IReadOnlyList<string> addresses, CancellationToken ct = default)
    {
        var result = new TagValue[addresses.Count];
        var parsed = new ModbusAddress[addresses.Count];
        var order = new int[addresses.Count];
        for (int i = 0; i < parsed.Length; i++) { parsed[i] = Resolve(addresses[i]); order[i] = i; }
        Array.Sort(order, (x, y) =>
        {
            var a = parsed[x]; var b = parsed[y];
            int c = a.Unit.CompareTo(b.Unit);
            if (c == 0) c = a.Area.CompareTo(b.Area);
            return c != 0 ? c : a.Offset.CompareTo(b.Offset);
        });
        int k = 0;
        while (k < order.Length)
        {
            var first = parsed[order[k]];
            int end = k + 1;
            int maxSpan = first.Area is ModbusArea.Coil or ModbusArea.DiscreteInput ? ModbusPdu.MaxReadBits : ModbusPdu.MaxReadRegisters;
            int last = first.Offset + first.RegisterCount;
            while (end < order.Length)
            {
                var p = parsed[order[end]];
                if (p.Unit != first.Unit || p.Area != first.Area || p.Offset + p.RegisterCount - first.Offset > maxSpan) break;
                last = Math.Max(last, p.Offset + p.RegisterCount);
                end++;
            }
            ushort count = (ushort)(last - first.Offset);
            var now = DateTime.UtcNow;
            try
            {
                if (first.Area is ModbusArea.Coil or ModbusArea.DiscreteInput)
                {
                    var bits = first.Area == ModbusArea.Coil
                        ? await Master.ReadCoilsAsync(first.Unit, first.Offset, count, ct).ConfigureAwait(false)
                        : await Master.ReadDiscreteInputsAsync(first.Unit, first.Offset, count, ct).ConfigureAwait(false);
                    for (int j = k; j < end; j++)
                    {
                        int idx = order[j];
                        result[idx] = new TagValue(addresses[idx], bits[parsed[idx].Offset - first.Offset] ? 1 : 0, now);
                    }
                }
                else
                {
                    var regs = first.Area == ModbusArea.HoldingRegister
                        ? await Master.ReadHoldingRegistersAsync(first.Unit, first.Offset, count, ct).ConfigureAwait(false)
                        : await Master.ReadInputRegistersAsync(first.Unit, first.Offset, count, ct).ConfigureAwait(false);
                    for (int j = k; j < end; j++)
                    {
                        int idx = order[j];
                        var p = parsed[idx];
                        result[idx] = new TagValue(addresses[idx], p.Decode(regs.AsSpan(p.Offset - first.Offset, p.RegisterCount)), now);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                for (int j = k; j < end; j++) result[order[j]] = new TagValue(addresses[order[j]], double.NaN, now, Quality.Bad);
            }
            k = end;
        }
        foreach (var r in result) Notify(r);
        return result;
    }

    public override async ValueTask WriteAsync(string address, double value, CancellationToken ct = default)
    {
        var a = Resolve(address);
        switch (a.Area)
        {
            case ModbusArea.Coil: await Master.WriteSingleCoilAsync(a.Unit, a.Offset, value != 0, ct).ConfigureAwait(false); break;
            case ModbusArea.HoldingRegister:
                var regs = a.Encode(value);
                if (regs.Length == 1) await Master.WriteSingleRegisterAsync(a.Unit, a.Offset, regs[0], ct).ConfigureAwait(false);
                else await Master.WriteMultipleRegistersAsync(a.Unit, a.Offset, regs, ct).ConfigureAwait(false);
                break;
            default: throw new InvalidOperationException($"Address '{address}' is read-only.");
        }
    }
}
