using System.Buffers.Binary;

namespace OilGas.SCADA.Modbus;

/// <summary>Supported Modbus function codes.</summary>
public enum ModbusFunction : byte
{
    ReadCoils = 1,
    ReadDiscreteInputs = 2,
    ReadHoldingRegisters = 3,
    ReadInputRegisters = 4,
    WriteSingleCoil = 5,
    WriteSingleRegister = 6,
    WriteMultipleCoils = 15,
    WriteMultipleRegisters = 16,
}

/// <summary>Modbus exception codes returned by a slave.</summary>
public enum ModbusExceptionCode : byte
{
    IllegalFunction = 1,
    IllegalDataAddress = 2,
    IllegalDataValue = 3,
    SlaveDeviceFailure = 4,
}

/// <summary>Raised when a slave answers with an exception response.</summary>
public sealed class ModbusException(ModbusFunction function, ModbusExceptionCode code)
    : Exception($"Modbus exception {code} ({(byte)code}) for function {function}.")
{
    public ModbusFunction Function { get; } = function;
    public ModbusExceptionCode Code { get; } = code;
}

/// <summary>Register word/byte order for 32/64-bit values spread over multiple 16-bit registers.</summary>
public enum WordOrder : byte
{
    /// <summary>ABCD — big-endian (Modbus standard, high word first).</summary>
    BigEndian,
    /// <summary>CDAB — low word first, big-endian bytes within words (common in PLCs).</summary>
    WordSwap,
    /// <summary>BADC — high word first, bytes swapped within words.</summary>
    ByteSwap,
    /// <summary>DCBA — fully little-endian.</summary>
    LittleEndian,
}

/// <summary>Conversions between register arrays and 32/64-bit values.</summary>
public static class ModbusConvert
{
    /// <summary>Map big-endian value bytes (ABCD...) to registers according to <paramref name="order"/>.</summary>
    public static void ToRegisters(ReadOnlySpan<byte> bigEndian, WordOrder order, Span<ushort> regs)
    {
        int words = bigEndian.Length / 2;
        for (int w = 0; w < words; w++)
        {
            int src = order is WordOrder.WordSwap or WordOrder.LittleEndian ? words - 1 - w : w;
            byte hi = bigEndian[2 * src], lo = bigEndian[2 * src + 1];
            if (order is WordOrder.ByteSwap or WordOrder.LittleEndian) (hi, lo) = (lo, hi);
            regs[w] = (ushort)(hi << 8 | lo);
        }
    }

    /// <summary>Inverse of <see cref="ToRegisters"/>.</summary>
    public static void FromRegisters(ReadOnlySpan<ushort> regs, WordOrder order, Span<byte> bigEndian)
    {
        int words = regs.Length;
        for (int w = 0; w < words; w++)
        {
            int dst = order is WordOrder.WordSwap or WordOrder.LittleEndian ? words - 1 - w : w;
            byte hi = (byte)(regs[w] >> 8), lo = (byte)regs[w];
            if (order is WordOrder.ByteSwap or WordOrder.LittleEndian) (hi, lo) = (lo, hi);
            bigEndian[2 * dst] = hi;
            bigEndian[2 * dst + 1] = lo;
        }
    }

    public static ushort[] FromFloat32(float value, WordOrder order = WordOrder.BigEndian)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteSingleBigEndian(b, value);
        var r = new ushort[2];
        ToRegisters(b, order, r);
        return r;
    }

    public static float ToFloat32(ReadOnlySpan<ushort> regs, WordOrder order = WordOrder.BigEndian)
    {
        Span<byte> b = stackalloc byte[4];
        FromRegisters(regs[..2], order, b);
        return BinaryPrimitives.ReadSingleBigEndian(b);
    }

    public static ushort[] FromInt32(int value, WordOrder order = WordOrder.BigEndian)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, value);
        var r = new ushort[2];
        ToRegisters(b, order, r);
        return r;
    }

    public static int ToInt32(ReadOnlySpan<ushort> regs, WordOrder order = WordOrder.BigEndian)
    {
        Span<byte> b = stackalloc byte[4];
        FromRegisters(regs[..2], order, b);
        return BinaryPrimitives.ReadInt32BigEndian(b);
    }

    public static uint ToUInt32(ReadOnlySpan<ushort> regs, WordOrder order = WordOrder.BigEndian) => unchecked((uint)ToInt32(regs, order));

    public static ushort[] FromFloat64(double value, WordOrder order = WordOrder.BigEndian)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(b, value);
        var r = new ushort[4];
        ToRegisters(b, order, r);
        return r;
    }

    public static double ToFloat64(ReadOnlySpan<ushort> regs, WordOrder order = WordOrder.BigEndian)
    {
        Span<byte> b = stackalloc byte[8];
        FromRegisters(regs[..4], order, b);
        return BinaryPrimitives.ReadDoubleBigEndian(b);
    }
}

/// <summary>Builders/parsers for Modbus PDUs (function code + data, no framing).</summary>
public static class ModbusPdu
{
    public const int MaxReadBits = 2000, MaxReadRegisters = 125, MaxWriteBits = 1968, MaxWriteRegisters = 123;

    public static byte[] ReadRequest(ModbusFunction fc, ushort start, ushort count)
    {
        var p = new byte[5];
        p[0] = (byte)fc;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), start);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), count);
        return p;
    }

    public static byte[] WriteSingleCoil(ushort address, bool value)
    {
        var p = new byte[5];
        p[0] = (byte)ModbusFunction.WriteSingleCoil;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), value ? (ushort)0xFF00 : (ushort)0);
        return p;
    }

    public static byte[] WriteSingleRegister(ushort address, ushort value)
    {
        var p = new byte[5];
        p[0] = (byte)ModbusFunction.WriteSingleRegister;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), value);
        return p;
    }

    public static byte[] WriteMultipleCoils(ushort start, ReadOnlySpan<bool> values)
    {
        if (values.Length is 0 or > MaxWriteBits) throw new ArgumentOutOfRangeException(nameof(values));
        int byteCount = (values.Length + 7) / 8;
        var p = new byte[6 + byteCount];
        p[0] = (byte)ModbusFunction.WriteMultipleCoils;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), start);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), (ushort)values.Length);
        p[5] = (byte)byteCount;
        PackBits(values, p.AsSpan(6));
        return p;
    }

    public static byte[] WriteMultipleRegisters(ushort start, ReadOnlySpan<ushort> values)
    {
        if (values.Length is 0 or > MaxWriteRegisters) throw new ArgumentOutOfRangeException(nameof(values));
        var p = new byte[6 + values.Length * 2];
        p[0] = (byte)ModbusFunction.WriteMultipleRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), start);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), (ushort)values.Length);
        p[5] = (byte)(values.Length * 2);
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(6 + 2 * i), values[i]);
        return p;
    }

    public static void PackBits(ReadOnlySpan<bool> values, Span<byte> dest)
    {
        dest.Clear();
        for (int i = 0; i < values.Length; i++)
            if (values[i]) dest[i >> 3] |= (byte)(1 << (i & 7));
    }

    public static bool[] UnpackBits(ReadOnlySpan<byte> src, int count)
    {
        var r = new bool[count];
        for (int i = 0; i < count; i++) r[i] = (src[i >> 3] & (1 << (i & 7))) != 0;
        return r;
    }

    /// <summary>Throws <see cref="ModbusException"/> if the response is an exception response, or a format error if malformed.</summary>
    public static void EnsureSuccess(ModbusFunction fc, ReadOnlySpan<byte> response)
    {
        if (response.Length < 2) throw new FormatException("Modbus response too short.");
        if (response[0] == ((byte)fc | 0x80)) throw new ModbusException(fc, (ModbusExceptionCode)response[1]);
        if (response[0] != (byte)fc) throw new FormatException($"Unexpected function code {response[0]} in response to {fc}.");
    }

    public static bool[] ParseBits(ModbusFunction fc, ReadOnlySpan<byte> response, int count)
    {
        EnsureSuccess(fc, response);
        int bc = response[1];
        if (response.Length < 2 + bc || bc < (count + 7) / 8) throw new FormatException("Truncated bit response.");
        return UnpackBits(response.Slice(2, bc), count);
    }

    public static ushort[] ParseRegisters(ModbusFunction fc, ReadOnlySpan<byte> response, int count)
    {
        EnsureSuccess(fc, response);
        int bc = response[1];
        if (bc != count * 2 || response.Length < 2 + bc) throw new FormatException("Unexpected register byte count.");
        var r = new ushort[count];
        for (int i = 0; i < count; i++) r[i] = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(2 + 2 * i));
        return r;
    }

    public static byte[] Exception(byte fc, ModbusExceptionCode code) => [(byte)(fc | 0x80), (byte)code];
}

/// <summary>
/// Thread-safe Modbus slave data model (coils, discrete inputs, holding and input registers; 65536 each)
/// with a PDU processor implementing FC 1,2,3,4,5,6,15,16.
/// </summary>
public sealed class ModbusDataStore
{
    private readonly object _gate = new();
    private readonly bool[] _coils = new bool[65536];
    private readonly bool[] _discrete = new bool[65536];
    private readonly ushort[] _holding = new ushort[65536];
    private readonly ushort[] _input = new ushort[65536];

    /// <summary>Raised after a master writes coils or holding registers (function, start, count).</summary>
    public event Action<ModbusFunction, ushort, ushort>? Written;

    public void SetCoil(int address, bool value) { lock (_gate) _coils[address] = value; }
    public bool GetCoil(int address) { lock (_gate) return _coils[address]; }
    public void SetDiscreteInput(int address, bool value) { lock (_gate) _discrete[address] = value; }
    public bool GetDiscreteInput(int address) { lock (_gate) return _discrete[address]; }
    public void SetHoldingRegister(int address, ushort value) { lock (_gate) _holding[address] = value; }
    public ushort GetHoldingRegister(int address) { lock (_gate) return _holding[address]; }
    public void SetInputRegister(int address, ushort value) { lock (_gate) _input[address] = value; }
    public ushort GetInputRegister(int address) { lock (_gate) return _input[address]; }

    public void SetHoldingRegisters(int start, ReadOnlySpan<ushort> values) { lock (_gate) values.CopyTo(_holding.AsSpan(start)); }
    public void SetInputRegisters(int start, ReadOnlySpan<ushort> values) { lock (_gate) values.CopyTo(_input.AsSpan(start)); }
    public void SetHoldingFloat32(int start, float value, WordOrder order = WordOrder.BigEndian) => SetHoldingRegisters(start, ModbusConvert.FromFloat32(value, order));
    public void SetInputFloat32(int start, float value, WordOrder order = WordOrder.BigEndian) => SetInputRegisters(start, ModbusConvert.FromFloat32(value, order));
    public float GetHoldingFloat32(int start, WordOrder order = WordOrder.BigEndian)
    {
        lock (_gate) return ModbusConvert.ToFloat32(_holding.AsSpan(start, 2), order);
    }

    /// <summary>Process a request PDU and return the response PDU (normal or exception).</summary>
    public byte[] Process(ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length == 0) return ModbusPdu.Exception(0, ModbusExceptionCode.IllegalFunction);
        byte fc = pdu[0];
        if (pdu.Length < 5) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataValue);
        ushort addr = BinaryPrimitives.ReadUInt16BigEndian(pdu[1..]);
        ushort qty = BinaryPrimitives.ReadUInt16BigEndian(pdu[3..]);
        switch ((ModbusFunction)fc)
        {
            case ModbusFunction.ReadCoils:
            case ModbusFunction.ReadDiscreteInputs:
                {
                    if (qty is 0 or > ModbusPdu.MaxReadBits) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataValue);
                    if (addr + qty > 65536) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataAddress);
                    int bc = (qty + 7) / 8;
                    var r = new byte[2 + bc];
                    r[0] = fc; r[1] = (byte)bc;
                    lock (_gate)
                        ModbusPdu.PackBits((fc == 1 ? _coils : _discrete).AsSpan(addr, qty), r.AsSpan(2));
                    return r;
                }
            case ModbusFunction.ReadHoldingRegisters:
            case ModbusFunction.ReadInputRegisters:
                {
                    if (qty is 0 or > ModbusPdu.MaxReadRegisters) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataValue);
                    if (addr + qty > 65536) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataAddress);
                    var r = new byte[2 + qty * 2];
                    r[0] = fc; r[1] = (byte)(qty * 2);
                    lock (_gate)
                    {
                        var src = fc == 3 ? _holding : _input;
                        for (int i = 0; i < qty; i++) BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(2 + 2 * i), src[addr + i]);
                    }
                    return r;
                }
            case ModbusFunction.WriteSingleCoil:
                {
                    if (qty != 0xFF00 && qty != 0) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataValue);
                    lock (_gate) _coils[addr] = qty == 0xFF00;
                    Written?.Invoke(ModbusFunction.WriteSingleCoil, addr, 1);
                    return pdu[..5].ToArray();
                }
            case ModbusFunction.WriteSingleRegister:
                lock (_gate) _holding[addr] = qty;
                Written?.Invoke(ModbusFunction.WriteSingleRegister, addr, 1);
                return pdu[..5].ToArray();
            case ModbusFunction.WriteMultipleCoils:
                {
                    if (pdu.Length < 6) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataValue);
                    int bc = pdu[5];
                    if (qty is 0 or > ModbusPdu.MaxWriteBits || bc != (qty + 7) / 8 || pdu.Length < 6 + bc)
                        return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataValue);
                    if (addr + qty > 65536) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataAddress);
                    var bits = ModbusPdu.UnpackBits(pdu.Slice(6, bc), qty);
                    lock (_gate) bits.CopyTo(_coils.AsSpan(addr));
                    Written?.Invoke(ModbusFunction.WriteMultipleCoils, addr, qty);
                    return pdu[..5].ToArray();
                }
            case ModbusFunction.WriteMultipleRegisters:
                {
                    if (pdu.Length < 6) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataValue);
                    int bc = pdu[5];
                    if (qty is 0 or > ModbusPdu.MaxWriteRegisters || bc != qty * 2 || pdu.Length < 6 + bc)
                        return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataValue);
                    if (addr + qty > 65536) return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalDataAddress);
                    lock (_gate)
                        for (int i = 0; i < qty; i++) _holding[addr + i] = BinaryPrimitives.ReadUInt16BigEndian(pdu[(6 + 2 * i)..]);
                    Written?.Invoke(ModbusFunction.WriteMultipleRegisters, addr, qty);
                    return pdu[..5].ToArray();
                }
            default:
                return ModbusPdu.Exception(fc, ModbusExceptionCode.IllegalFunction);
        }
    }
}
