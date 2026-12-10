using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace OilGas.SCADA.Modbus;

/// <summary>Transport-independent Modbus master (client). Subclasses provide framing (TCP/MBAP or RTU/CRC).</summary>
public abstract class ModbusMaster : IAsyncDisposable
{
    /// <summary>Per-request timeout.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);

    public abstract bool IsConnected { get; }
    public abstract ValueTask ConnectAsync(CancellationToken ct = default);
    public abstract ValueTask DisconnectAsync();

    /// <summary>Send a request PDU to <paramref name="unitId"/> and return the response PDU.</summary>
    protected abstract ValueTask<byte[]> TransactAsync(byte unitId, byte[] pdu, CancellationToken ct);

    public async ValueTask<bool[]> ReadCoilsAsync(byte unitId, ushort start, ushort count, CancellationToken ct = default)
    {
        var r = await TransactAsync(unitId, ModbusPdu.ReadRequest(ModbusFunction.ReadCoils, start, count), ct).ConfigureAwait(false);
        return ModbusPdu.ParseBits(ModbusFunction.ReadCoils, r, count);
    }

    public async ValueTask<bool[]> ReadDiscreteInputsAsync(byte unitId, ushort start, ushort count, CancellationToken ct = default)
    {
        var r = await TransactAsync(unitId, ModbusPdu.ReadRequest(ModbusFunction.ReadDiscreteInputs, start, count), ct).ConfigureAwait(false);
        return ModbusPdu.ParseBits(ModbusFunction.ReadDiscreteInputs, r, count);
    }

    public async ValueTask<ushort[]> ReadHoldingRegistersAsync(byte unitId, ushort start, ushort count, CancellationToken ct = default)
    {
        var r = await TransactAsync(unitId, ModbusPdu.ReadRequest(ModbusFunction.ReadHoldingRegisters, start, count), ct).ConfigureAwait(false);
        return ModbusPdu.ParseRegisters(ModbusFunction.ReadHoldingRegisters, r, count);
    }

    public async ValueTask<ushort[]> ReadInputRegistersAsync(byte unitId, ushort start, ushort count, CancellationToken ct = default)
    {
        var r = await TransactAsync(unitId, ModbusPdu.ReadRequest(ModbusFunction.ReadInputRegisters, start, count), ct).ConfigureAwait(false);
        return ModbusPdu.ParseRegisters(ModbusFunction.ReadInputRegisters, r, count);
    }

    public async ValueTask WriteSingleCoilAsync(byte unitId, ushort address, bool value, CancellationToken ct = default)
    {
        var r = await TransactAsync(unitId, ModbusPdu.WriteSingleCoil(address, value), ct).ConfigureAwait(false);
        ModbusPdu.EnsureSuccess(ModbusFunction.WriteSingleCoil, r);
    }

    public async ValueTask WriteSingleRegisterAsync(byte unitId, ushort address, ushort value, CancellationToken ct = default)
    {
        var r = await TransactAsync(unitId, ModbusPdu.WriteSingleRegister(address, value), ct).ConfigureAwait(false);
        ModbusPdu.EnsureSuccess(ModbusFunction.WriteSingleRegister, r);
    }

    public async ValueTask WriteMultipleCoilsAsync(byte unitId, ushort start, bool[] values, CancellationToken ct = default)
    {
        var r = await TransactAsync(unitId, ModbusPdu.WriteMultipleCoils(start, values), ct).ConfigureAwait(false);
        ModbusPdu.EnsureSuccess(ModbusFunction.WriteMultipleCoils, r);
    }

    public async ValueTask WriteMultipleRegistersAsync(byte unitId, ushort start, ushort[] values, CancellationToken ct = default)
    {
        var r = await TransactAsync(unitId, ModbusPdu.WriteMultipleRegisters(start, values), ct).ConfigureAwait(false);
        ModbusPdu.EnsureSuccess(ModbusFunction.WriteMultipleRegisters, r);
    }

    /// <summary>Read a 32-bit float from two holding (or input) registers.</summary>
    public async ValueTask<float> ReadFloat32Async(byte unitId, ushort start, WordOrder order = WordOrder.BigEndian, bool inputRegisters = false, CancellationToken ct = default)
    {
        var regs = inputRegisters ? await ReadInputRegistersAsync(unitId, start, 2, ct).ConfigureAwait(false)
                                  : await ReadHoldingRegistersAsync(unitId, start, 2, ct).ConfigureAwait(false);
        return ModbusConvert.ToFloat32(regs, order);
    }

    public ValueTask WriteFloat32Async(byte unitId, ushort start, float value, WordOrder order = WordOrder.BigEndian, CancellationToken ct = default) =>
        WriteMultipleRegistersAsync(unitId, start, ModbusConvert.FromFloat32(value, order), ct);

    public async ValueTask<int> ReadInt32Async(byte unitId, ushort start, WordOrder order = WordOrder.BigEndian, bool inputRegisters = false, CancellationToken ct = default)
    {
        var regs = inputRegisters ? await ReadInputRegistersAsync(unitId, start, 2, ct).ConfigureAwait(false)
                                  : await ReadHoldingRegistersAsync(unitId, start, 2, ct).ConfigureAwait(false);
        return ModbusConvert.ToInt32(regs, order);
    }

    public ValueTask WriteInt32Async(byte unitId, ushort start, int value, WordOrder order = WordOrder.BigEndian, CancellationToken ct = default) =>
        WriteMultipleRegistersAsync(unitId, start, ModbusConvert.FromInt32(value, order), ct);

    public virtual async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}

/// <summary>Modbus TCP master using MBAP framing over a TCP socket. Requests are serialized (one outstanding transaction).</summary>
public sealed class ModbusTcpClient : ModbusMaster
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private int _transactionId;

    public ModbusTcpClient(string host, int port = 502)
    {
        Host = host;
        Port = port;
    }

    public string Host { get; }
    public int Port { get; }
    public override bool IsConnected => _tcp?.Connected == true;

    public override async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        if (IsConnected) return;
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(Host, Port, ct).ConfigureAwait(false);
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public override ValueTask DisconnectAsync()
    {
        _stream?.Dispose();
        _tcp?.Dispose();
        _stream = null;
        _tcp = null;
        return ValueTask.CompletedTask;
    }

    protected override async ValueTask<byte[]> TransactAsync(byte unitId, byte[] pdu, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsConnected) await ConnectAsync(ct).ConfigureAwait(false);
            var stream = _stream!;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            ushort tid = (ushort)Interlocked.Increment(ref _transactionId);
            var frame = new byte[7 + pdu.Length];
            BinaryPrimitives.WriteUInt16BigEndian(frame, tid);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), 0);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(pdu.Length + 1));
            frame[6] = unitId;
            pdu.CopyTo(frame, 7);
            try
            {
                await stream.WriteAsync(frame, cts.Token).ConfigureAwait(false);
                var header = new byte[7];
                while (true)
                {
                    await stream.ReadExactlyAsync(header, cts.Token).ConfigureAwait(false);
                    int len = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
                    if (len < 2 || len > 254) throw new FormatException($"Invalid MBAP length {len}.");
                    var resp = new byte[len - 1];
                    await stream.ReadExactlyAsync(resp, cts.Token).ConfigureAwait(false);
                    if (BinaryPrimitives.ReadUInt16BigEndian(header) == tid) return resp; // discard stale responses
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                await DisconnectAsync().ConfigureAwait(false); // force reconnect on next request
                throw;
            }
        }
        finally { _lock.Release(); }
    }
}

/// <summary>
/// Minimal multi-client Modbus TCP server (slave) backed by a <see cref="ModbusDataStore"/>.
/// Suitable for simulation, testing and gateways.
/// </summary>
public sealed class ModbusTcpServer : IAsyncDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private readonly List<TcpClient> _clients = [];

    public ModbusTcpServer(ModbusDataStore? store = null) => Store = store ?? new ModbusDataStore();

    public ModbusDataStore Store { get; }
    /// <summary>If set, only requests for this unit id are answered (others are ignored).</summary>
    public byte? UnitId { get; init; }
    /// <summary>Bound port (useful when started on port 0).</summary>
    public int Port { get; private set; }
    public int ConnectedClients { get { lock (_clients) return _clients.Count; } }

    /// <summary>Start listening; pass port 0 for an ephemeral port.</summary>
    public int Start(IPAddress? address = null, int port = 502)
    {
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(address ?? IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync(_cts.Token);
        return Port;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception) { break; }
            client.NoDelay = true;
            lock (_clients) _clients.Add(client);
            _ = HandleClientAsync(client, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        var header = new byte[7];
        try
        {
            var stream = client.GetStream();
            while (!ct.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
                int len = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
                if (len < 2 || len > 254) break;
                var pdu = new byte[len - 1];
                await stream.ReadExactlyAsync(pdu, ct).ConfigureAwait(false);
                if (UnitId is { } u && header[6] != u && header[6] != 0) continue;
                var resp = Store.Process(pdu);
                var frame = new byte[7 + resp.Length];
                header.AsSpan(0, 4).CopyTo(frame);
                BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(resp.Length + 1));
                frame[6] = header[6];
                resp.CopyTo(frame, 7);
                await stream.WriteAsync(frame, ct).ConfigureAwait(false);
            }
        }
        catch (Exception) { /* client disconnected */ }
        finally
        {
            lock (_clients) _clients.Remove(client);
            client.Dispose();
        }
    }

    public async ValueTask StopAsync()
    {
        _cts?.Cancel();
        _listener?.Stop();
        lock (_clients)
        {
            foreach (var c in _clients) c.Dispose();
            _clients.Clear();
        }
        if (_acceptLoop is not null) { try { await _acceptLoop.ConfigureAwait(false); } catch { } }
        _cts?.Dispose();
        _cts = null;
    }

    public ValueTask DisposeAsync() => StopAsync();
}
