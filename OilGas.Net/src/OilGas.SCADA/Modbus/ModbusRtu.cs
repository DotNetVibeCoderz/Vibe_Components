namespace OilGas.SCADA.Modbus;

/// <summary>Modbus RTU frame codec: [slave][PDU][CRC-16 lo][CRC-16 hi] with CRC-16/MODBUS (poly 0xA001 reflected, init 0xFFFF).</summary>
public static class ModbusRtuCodec
{
    private static readonly ushort[] Table = BuildTable();

    private static ushort[] BuildTable()
    {
        var t = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            ushort c = (ushort)i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (ushort)((c >> 1) ^ 0xA001) : (ushort)(c >> 1);
            t[i] = c;
        }
        return t;
    }

    /// <summary>CRC-16/MODBUS of <paramref name="data"/>.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data) crc = (ushort)((crc >> 8) ^ Table[(crc ^ b) & 0xFF]);
        return crc;
    }

    /// <summary>Build an RTU frame for <paramref name="slave"/> and <paramref name="pdu"/>.</summary>
    public static byte[] Encode(byte slave, ReadOnlySpan<byte> pdu)
    {
        var f = new byte[pdu.Length + 3];
        f[0] = slave;
        pdu.CopyTo(f.AsSpan(1));
        ushort crc = Crc16(f.AsSpan(0, pdu.Length + 1));
        f[^2] = (byte)crc;
        f[^1] = (byte)(crc >> 8);
        return f;
    }

    /// <summary>Validate CRC and split an RTU frame. Returns false on CRC/length error.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> frame, out byte slave, out byte[] pdu)
    {
        slave = 0; pdu = [];
        if (frame.Length < 4) return false;
        ushort crc = Crc16(frame[..^2]);
        if (frame[^2] != (byte)crc || frame[^1] != (byte)(crc >> 8)) return false;
        slave = frame[0];
        pdu = frame[1..^2].ToArray();
        return true;
    }

    /// <summary>
    /// Expected total length of a response frame given its first bytes, or -1 if more bytes are needed.
    /// Used by stream transports to delimit frames without relying on inter-character timing.
    /// </summary>
    public static int ExpectedResponseLength(ReadOnlySpan<byte> head)
    {
        if (head.Length < 2) return -1;
        byte fc = head[1];
        if ((fc & 0x80) != 0) return 5;
        return fc switch
        {
            1 or 2 or 3 or 4 => head.Length < 3 ? -1 : 5 + head[2],
            5 or 6 or 15 or 16 => 8,
            _ => throw new FormatException($"Unsupported function code {fc}."),
        };
    }
}

/// <summary>Byte transport for RTU frames (serial port, TCP-to-serial gateway, simulator).</summary>
public interface IModbusRtuTransport
{
    /// <summary>Send a complete request frame and return the complete response frame.</summary>
    ValueTask<byte[]> TransactAsync(byte[] requestFrame, CancellationToken ct);
}

/// <summary>RTU transport over any <see cref="Stream"/> (e.g. <c>SerialPort.BaseStream</c> or a serial gateway socket).</summary>
public sealed class StreamRtuTransport(Stream stream) : IModbusRtuTransport
{
    public async ValueTask<byte[]> TransactAsync(byte[] requestFrame, CancellationToken ct)
    {
        await stream.WriteAsync(requestFrame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
        var buf = new byte[256];
        int n = 0, expected;
        while ((expected = ModbusRtuCodec.ExpectedResponseLength(buf.AsSpan(0, n))) < 0 || n < expected)
        {
            int want = expected < 0 ? 1 : expected - n;
            int r = await stream.ReadAsync(buf.AsMemory(n, want), ct).ConfigureAwait(false);
            if (r == 0) throw new EndOfStreamException();
            n += r;
        }
        return buf.AsSpan(0, n).ToArray();
    }
}

/// <summary>In-process slave simulator transport: decodes the frame, processes it against a data store and returns the response frame.</summary>
public sealed class LoopbackRtuTransport(ModbusDataStore store, byte slaveId = 1) : IModbusRtuTransport
{
    public ModbusDataStore Store { get; } = store;

    public ValueTask<byte[]> TransactAsync(byte[] requestFrame, CancellationToken ct)
    {
        if (!ModbusRtuCodec.TryDecode(requestFrame, out var slave, out var pdu)) throw new IOException("CRC error in request frame.");
        if (slave != slaveId) throw new TimeoutException($"No response from slave {slave}.");
        return ValueTask.FromResult(ModbusRtuCodec.Encode(slave, Store.Process(pdu)));
    }
}

/// <summary>Modbus RTU master over an <see cref="IModbusRtuTransport"/>.</summary>
public sealed class ModbusRtuMaster(IModbusRtuTransport transport) : ModbusMaster
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public override bool IsConnected => true;
    public override ValueTask ConnectAsync(CancellationToken ct = default) => ValueTask.CompletedTask;
    public override ValueTask DisconnectAsync() => ValueTask.CompletedTask;

    protected override async ValueTask<byte[]> TransactAsync(byte unitId, byte[] pdu, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            var resp = await transport.TransactAsync(ModbusRtuCodec.Encode(unitId, pdu), cts.Token).ConfigureAwait(false);
            if (!ModbusRtuCodec.TryDecode(resp, out var slave, out var rpdu)) throw new IOException("CRC error in response frame.");
            if (slave != unitId) throw new IOException($"Response from unexpected slave {slave}.");
            return rpdu;
        }
        finally { _lock.Release(); }
    }
}
