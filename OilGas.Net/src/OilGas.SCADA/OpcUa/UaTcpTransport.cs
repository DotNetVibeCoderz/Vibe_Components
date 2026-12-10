using System.Buffers.Binary;
using System.Net.Sockets;

namespace OilGas.SCADA.OpcUa;

/// <summary>UA TCP / UA Secure Conversation message types (3-byte ASCII tags packed little-endian).</summary>
internal static class UaMsg
{
    public const uint Hel = 'H' | ('E' << 8) | ('L' << 16);
    public const uint Ack = 'A' | ('C' << 8) | ('K' << 16);
    public const uint Err = 'E' | ('R' << 8) | ('R' << 16);
    public const uint Rhe = 'R' | ('H' << 8) | ('E' << 16);
    public const uint Opn = 'O' | ('P' << 8) | ('N' << 16);
    public const uint Msg = 'M' | ('S' << 8) | ('G' << 16);
    public const uint Clo = 'C' | ('L' << 8) | ('O' << 16);

    public const byte Final = (byte)'F', Intermediate = (byte)'C', Abort = (byte)'A';
    public const uint ProtocolVersion = 0;
    public const int MinBufferSize = 8192;
    /// <summary>MSG/CLO chunk header: 8 (header) + 4 channel + 4 token + 4 sequence + 4 request.</summary>
    public const int SymmetricHeaderSize = 24;

    public static string Name(uint t) => new([(char)(t & 0xFF), (char)((t >> 8) & 0xFF), (char)((t >> 16) & 0xFF)]);
}

/// <summary>A complete (re-assembled) message received on a UA TCP connection.</summary>
internal sealed class UaIncoming
{
    public uint MessageType;
    public uint RequestId;
    public uint ChannelId;
    public uint TokenId;
    public bool Aborted;
    public string? SecurityPolicyUri;
    /// <summary>Body (for MSG/OPN/CLO: after the sequence header; for HEL/ACK/ERR: after the 8-byte header).</summary>
    public byte[] Body = [];
}

/// <summary>
/// One UA TCP connection (either side): Hello/Acknowledge, OpenSecureChannel framing with SecurityPolicy None,
/// symmetric MSG/CLO chunking with sequence numbers, receive-side chunk re-assembly with size/count limits.
/// Sends are serialised (sequence numbers are allocated under the send lock, so chunks stay in order).
/// </summary>
internal sealed class UaTcpConnection : IAsyncDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly Dictionary<uint, (List<byte[]> Parts, long Size)> _partial = [];
    private readonly byte[] _header = new byte[8];
    private uint _sendSeq;
    private uint _lastRecvSeq;
    private bool _haveRecvSeq;

    public UaTcpConnection(TcpClient tcp)
    {
        Tcp = tcp;
        Stream = tcp.GetStream();
        _sendSeq = 0;
    }

    public TcpClient Tcp { get; }
    public NetworkStream Stream { get; }
    public uint ChannelId { get; set; }
    public uint TokenId { get; set; }

    /// <summary>Our receive buffer (max incoming chunk size).</summary>
    public int ReceiveBufferSize { get; set; } = 65535;
    /// <summary>Peer receive buffer = max outgoing chunk size.</summary>
    public int SendBufferSize { get; set; } = 65535;
    /// <summary>Max assembled incoming message size (0 = unlimited).</summary>
    public uint MaxReceiveMessageSize { get; set; } = 16 * 1024 * 1024;
    /// <summary>Max incoming chunks per message (0 = unlimited).</summary>
    public uint MaxReceiveChunkCount { get; set; } = 4096;
    /// <summary>Peer limit on outgoing message size (0 = unlimited).</summary>
    public uint MaxSendMessageSize { get; set; }
    /// <summary>Peer limit on outgoing chunk count (0 = unlimited).</summary>
    public uint MaxSendChunkCount { get; set; }

    public async ValueTask WriteRawAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try { await Stream.WriteAsync(data, ct).ConfigureAwait(false); }
        finally { _sendLock.Release(); }
    }

    // ---------------- connection-level messages ----------------

    public static byte[] EncodeHello(uint recvBuf, uint sendBuf, uint maxMsg, uint maxChunks, string endpointUrl)
    {
        var w = new UaBinaryWriter(64 + endpointUrl.Length);
        WriteHeader(w, UaMsg.Hel, UaMsg.Final);
        w.WriteUInt32(UaMsg.ProtocolVersion);
        w.WriteUInt32(recvBuf); w.WriteUInt32(sendBuf); w.WriteUInt32(maxMsg); w.WriteUInt32(maxChunks);
        w.WriteString(endpointUrl);
        w.PatchUInt32(4, (uint)w.Length);
        return w.ToArray();
    }

    public static byte[] EncodeAck(uint recvBuf, uint sendBuf, uint maxMsg, uint maxChunks)
    {
        var w = new UaBinaryWriter(28);
        WriteHeader(w, UaMsg.Ack, UaMsg.Final);
        w.WriteUInt32(UaMsg.ProtocolVersion);
        w.WriteUInt32(recvBuf); w.WriteUInt32(sendBuf); w.WriteUInt32(maxMsg); w.WriteUInt32(maxChunks);
        w.PatchUInt32(4, (uint)w.Length);
        return w.ToArray();
    }

    public static byte[] EncodeError(StatusCode code, string reason)
    {
        var w = new UaBinaryWriter(32 + reason.Length);
        WriteHeader(w, UaMsg.Err, UaMsg.Final);
        w.WriteStatusCode(code);
        w.WriteString(reason);
        w.PatchUInt32(4, (uint)w.Length);
        return w.ToArray();
    }

    private static void WriteHeader(UaBinaryWriter w, uint type, byte chunk)
    {
        w.WriteByte((byte)type); w.WriteByte((byte)(type >> 8)); w.WriteByte((byte)(type >> 16));
        w.WriteByte(chunk);
        w.WriteUInt32(0); // size, patched
    }

    // ---------------- secure-channel messages ----------------

    /// <summary>Send an OPN message (SecurityPolicy None asymmetric header, single chunk).</summary>
    public async ValueTask SendOpenAsync(uint requestId, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var w = new UaBinaryWriter(96 + body.Length);
            WriteHeader(w, UaMsg.Opn, UaMsg.Final);
            w.WriteUInt32(ChannelId);
            w.WriteString(UaIds.SecurityPolicyNone);
            w.WriteByteString((byte[]?)null);
            w.WriteByteString((byte[]?)null);
            w.WriteUInt32(++_sendSeq);
            w.WriteUInt32(requestId);
            w.WriteBytes(body.Span);
            if (w.Length > SendBufferSize) throw new OpcUaServiceException(StatusCode.BadTcpMessageTooLarge, "OpenSecureChannel message exceeds the peer buffer");
            w.PatchUInt32(4, (uint)w.Length);
            await Stream.WriteAsync(w.WrittenMemory, ct).ConfigureAwait(false);
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>Send a symmetric MSG/CLO message, split into 'C' chunks + a final 'F' chunk as needed.</summary>
    public async ValueTask SendSymmetricAsync(uint messageType, uint requestId, ReadOnlyMemory<byte> body, CancellationToken ct, bool isResponse = false)
    {
        int maxBody = SendBufferSize - UaMsg.SymmetricHeaderSize;
        if (maxBody <= 0) throw new InvalidOperationException("Send buffer too small.");
        int chunks = Math.Max(1, (body.Length + maxBody - 1) / maxBody);
        var tooLarge = isResponse ? StatusCode.BadResponseTooLarge : StatusCode.BadRequestTooLarge;
        if (MaxSendMessageSize != 0 && body.Length > MaxSendMessageSize)
            throw new OpcUaServiceException(tooLarge, $"Message of {body.Length} bytes exceeds the peer MaxMessageSize {MaxSendMessageSize}");
        if (MaxSendChunkCount != 0 && chunks > MaxSendChunkCount)
            throw new OpcUaServiceException(tooLarge, $"Message needs {chunks} chunks; the peer accepts {MaxSendChunkCount}");

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var frame = new byte[UaMsg.SymmetricHeaderSize + Math.Min(maxBody, body.Length)];
            for (int c = 0; c < chunks; c++)
            {
                int off = c * maxBody;
                int len = Math.Min(maxBody, body.Length - off);
                int size = UaMsg.SymmetricHeaderSize + len;
                var f = frame.AsSpan(0, size);
                f[0] = (byte)messageType; f[1] = (byte)(messageType >> 8); f[2] = (byte)(messageType >> 16);
                f[3] = c == chunks - 1 ? UaMsg.Final : UaMsg.Intermediate;
                BinaryPrimitives.WriteUInt32LittleEndian(f[4..], (uint)size);
                BinaryPrimitives.WriteUInt32LittleEndian(f[8..], ChannelId);
                BinaryPrimitives.WriteUInt32LittleEndian(f[12..], TokenId);
                BinaryPrimitives.WriteUInt32LittleEndian(f[16..], ++_sendSeq);
                BinaryPrimitives.WriteUInt32LittleEndian(f[20..], requestId);
                body.Span.Slice(off, len).CopyTo(f[24..]);
                await Stream.WriteAsync(frame.AsMemory(0, size), ct).ConfigureAwait(false);
            }
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>Send an 'A' (abort) chunk for a request whose response could not be sent.</summary>
    public async ValueTask SendAbortAsync(uint requestId, StatusCode code, string reason, CancellationToken ct)
    {
        var w = new UaBinaryWriter(64);
        WriteHeader(w, UaMsg.Msg, UaMsg.Abort);
        w.WriteUInt32(ChannelId); w.WriteUInt32(TokenId);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            w.WriteUInt32(++_sendSeq); w.WriteUInt32(requestId);
            w.WriteStatusCode(code); w.WriteString(reason);
            w.PatchUInt32(4, (uint)w.Length);
            await Stream.WriteAsync(w.WrittenMemory, ct).ConfigureAwait(false);
        }
        finally { _sendLock.Release(); }
    }

    // ---------------- receive ----------------

    private async ValueTask<byte[]> ReadFrameAsync(CancellationToken ct)
    {
        await Stream.ReadExactlyAsync(_header, ct).ConfigureAwait(false);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(_header.AsSpan(4));
        if (size < 8 || size > (uint)Math.Max(ReceiveBufferSize, UaMsg.MinBufferSize))
            throw new OpcUaServiceException(StatusCode.BadTcpMessageTooLarge, $"Invalid UA TCP chunk size {size}");
        var frame = new byte[size];
        _header.CopyTo(frame, 0);
        await Stream.ReadExactlyAsync(frame.AsMemory(8), ct).ConfigureAwait(false);
        return frame;
    }

    private void CheckSequence(uint seq)
    {
        if (_haveRecvSeq)
        {
            bool ok = seq == unchecked(_lastRecvSeq + 1) || (_lastRecvSeq > uint.MaxValue - 1024 && seq < 1024);
            if (!ok) throw new OpcUaServiceException(StatusCode.BadCommunicationError, $"Sequence number {seq} does not follow {_lastRecvSeq}");
        }
        _lastRecvSeq = seq;
        _haveRecvSeq = true;
    }

    /// <summary>Receive the next complete message (re-assembling chunks). Must be called from a single reader.</summary>
    public async ValueTask<UaIncoming> ReceiveAsync(CancellationToken ct)
    {
        while (true)
        {
            var frame = await ReadFrameAsync(ct).ConfigureAwait(false);
            uint type = frame[0] | ((uint)frame[1] << 8) | ((uint)frame[2] << 16);
            byte chunk = frame[3];
            if (type is UaMsg.Hel or UaMsg.Ack or UaMsg.Err or UaMsg.Rhe)
                return new UaIncoming { MessageType = type, Body = frame[8..] };

            var r = new UaBinaryReader(frame, 8, frame.Length - 8);
            if (type == UaMsg.Opn)
            {
                uint channel = r.ReadUInt32();
                var policy = r.ReadString();
                r.ReadByteString(); r.ReadByteString();
                CheckSequence(r.ReadUInt32());
                uint req = r.ReadUInt32();
                if (chunk != UaMsg.Final) throw new OpcUaServiceException(StatusCode.BadCommunicationError, "Chunked OpenSecureChannel messages are not supported");
                return new UaIncoming { MessageType = type, ChannelId = channel, RequestId = req, SecurityPolicyUri = policy, Body = frame[r.Position..] };
            }
            if (type is not (UaMsg.Msg or UaMsg.Clo))
                throw new OpcUaServiceException(StatusCode.BadTcpMessageTypeInvalid, $"Unexpected UA TCP message type '{UaMsg.Name(type)}'");

            uint ch = r.ReadUInt32();
            uint token = r.ReadUInt32();
            CheckSequence(r.ReadUInt32());
            uint requestId = r.ReadUInt32();
            var part = frame[r.Position..];
            switch (chunk)
            {
                case UaMsg.Intermediate:
                    {
                        if (!_partial.TryGetValue(requestId, out var p)) p = ([], 0);
                        p.Parts.Add(part);
                        p.Size += part.Length;
                        if (MaxReceiveChunkCount != 0 && p.Parts.Count >= MaxReceiveChunkCount)
                            throw new OpcUaServiceException(StatusCode.BadTcpMessageTooLarge, "Too many chunks");
                        if (MaxReceiveMessageSize != 0 && p.Size > MaxReceiveMessageSize)
                            throw new OpcUaServiceException(StatusCode.BadTcpMessageTooLarge, "Message too large");
                        _partial[requestId] = p;
                        continue;
                    }
                case UaMsg.Abort:
                    _partial.Remove(requestId);
                    return new UaIncoming { MessageType = type, ChannelId = ch, TokenId = token, RequestId = requestId, Aborted = true, Body = part };
                case UaMsg.Final:
                    {
                        byte[] body = part;
                        if (_partial.Remove(requestId, out var p))
                        {
                            long total = p.Size + part.Length;
                            if (MaxReceiveMessageSize != 0 && total > MaxReceiveMessageSize)
                                throw new OpcUaServiceException(StatusCode.BadTcpMessageTooLarge, "Message too large");
                            body = new byte[total];
                            int o = 0;
                            foreach (var x in p.Parts) { x.CopyTo(body, o); o += x.Length; }
                            part.CopyTo(body, o);
                        }
                        return new UaIncoming { MessageType = type, ChannelId = ch, TokenId = token, RequestId = requestId, Body = body };
                    }
                default:
                    throw new OpcUaServiceException(StatusCode.BadTcpMessageTypeInvalid, $"Invalid chunk type 0x{chunk:X2}");
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        try { Stream.Dispose(); } catch { }
        Tcp.Dispose();
        return ValueTask.CompletedTask;
    }
}
