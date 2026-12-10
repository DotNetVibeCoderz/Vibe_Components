using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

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
    /// <summary>OPN with a SecurityPolicy other than None: the verified sender certificate.</summary>
    public X509Certificate2? SenderCertificate;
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

    // ---------------- security state ----------------

    private readonly object _tokenLock = new();
    private readonly List<UaSecurityToken> _tokens = [];
    private UaSecurityToken? _sendToken;
    private X509Certificate2? _localCert, _remoteCert;
    private RSA? _localKey, _remoteKey;

    /// <summary>SecurityPolicy of the channel (None until an OpenSecureChannel with another policy was accepted).</summary>
    public UaSecurityPolicy Policy { get; set; } = UaSecurityPolicy.None;
    /// <summary>Message security mode applied to MSG/CLO chunks.</summary>
    public UaMessageSecurityMode Mode { get; set; } = UaMessageSecurityMode.None;
    /// <summary>True on the server side (switches the sending token when the client starts using a renewed one).</summary>
    public bool IsServerSide { get; init; }

    /// <summary>Our application-instance certificate (with private key).</summary>
    public X509Certificate2? LocalCertificate
    {
        get => _localCert;
        set { _localCert = value; _localKey?.Dispose(); _localKey = null; }
    }

    /// <summary>The peer application-instance certificate.</summary>
    public X509Certificate2? RemoteCertificate
    {
        get => _remoteCert;
        set { _remoteCert = value; _remoteKey?.Dispose(); _remoteKey = null; }
    }

    private RSA LocalKey => _localKey ??= _localCert?.GetRSAPrivateKey() ?? throw new OpcUaServiceException(StatusCode.BadSecurityPolicyRejected, "No application certificate with an RSA private key");
    private RSA RemoteKey => _remoteKey ??= _remoteCert?.GetRSAPublicKey() ?? throw new OpcUaServiceException(StatusCode.BadCertificateInvalid, "No RSA peer certificate");

    private bool SignChunks => !Policy.IsNone && Mode is UaMessageSecurityMode.Sign or UaMessageSecurityMode.SignAndEncrypt;
    private bool EncryptChunks => !Policy.IsNone && Mode == UaMessageSecurityMode.SignAndEncrypt;

    /// <summary>Sign a payload with our private key using the channel policy (CreateSession/ActivateSession signatures).</summary>
    public byte[] SignWithLocalKey(ReadOnlySpan<byte> data) => Policy.Sign(LocalKey, data);

    /// <summary>Verify a payload signed by the peer using the channel policy.</summary>
    public bool VerifyWithRemoteKey(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature) => Policy.Verify(RemoteKey, data, signature);

    /// <summary>Highest token id issued so far.</summary>
    public uint LatestTokenId { get { lock (_tokenLock) return _tokens.Count == 0 ? TokenId : _tokens.Max(t => t.TokenId); } }

    /// <summary>Derive and install the keys of a new SecurityToken; <paramref name="activateForSend"/> makes it the sending token now.</summary>
    public void InstallToken(uint tokenId, uint lifetimeMs, byte[] clientNonce, byte[] serverNonce, bool activateForSend)
    {
        var t = new UaSecurityToken(Policy, tokenId, lifetimeMs, clientNonce, serverNonce, isClient: !IsServerSide);
        lock (_tokenLock)
        {
            _tokens.Add(t);
            if (activateForSend) { _sendToken = t; TokenId = tokenId; }
        }
    }

    private UaSecurityToken? CurrentSendToken() { lock (_tokenLock) return _sendToken; }

    private UaSecurityToken ReceiveToken(uint tokenId)
    {
        lock (_tokenLock)
        {
            var t = _tokens.Find(x => x.TokenId == tokenId) ?? throw new OpcUaServiceException(StatusCode.BadSecureChannelTokenUnknown, $"Unknown security token {tokenId}");
            if (DateTime.UtcNow > t.ExpiresAt) throw new OpcUaServiceException(StatusCode.BadSecureChannelTokenUnknown, $"Security token {tokenId} expired");
            // The peer uses this token now: older tokens are obsolete (not disposed: a concurrent send may still hold one).
            _tokens.RemoveAll(x => x.TokenId < tokenId);
            if (IsServerSide && (_sendToken is null || tokenId > _sendToken.TokenId)) { _sendToken = t; TokenId = tokenId; }
            return t;
        }
    }

    // ---------------- secure-channel messages ----------------

    /// <summary>Send an OPN message (single chunk): plain for SecurityPolicy None, otherwise asymmetrically signed and encrypted.</summary>
    public async ValueTask SendOpenAsync(uint requestId, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            byte[] frame;
            if (Policy.IsNone)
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
                frame = w.ToArray();
            }
            else frame = EncodeAsymmetric(++_sendSeq, requestId, body.Span);
            await Stream.WriteAsync(frame, ct).ConfigureAwait(false);
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>
    /// Asymmetric security header + sequence header + body + padding (+ ExtraPaddingSize for &gt; 2048-bit receiver keys),
    /// signed with our private key over header..padding, then RSA-OAEP-encrypted with the receiver's public key from the
    /// sequence header on (IEC 62541-6 §6.7.2).
    /// </summary>
    private byte[] EncodeAsymmetric(uint seq, uint requestId, ReadOnlySpan<byte> body)
    {
        var pol = Policy;
        RSA local = LocalKey, remote = RemoteKey;
        var w = new UaBinaryWriter(2048 + 2 * body.Length);
        WriteHeader(w, UaMsg.Opn, UaMsg.Final);
        w.WriteUInt32(ChannelId);
        w.WriteString(pol.Uri);
        w.WriteByteString(_localCert!.RawData);
        w.WriteByteString(_remoteCert!.GetCertHash());           // SHA-1 thumbprint of the receiver certificate
        int headerLen = w.Length;
        int plainBlock = pol.PlainTextBlockSize(remote), cipherBlock = remote.KeySize / 8, sigLen = local.KeySize / 8;
        bool extra = cipherBlock > 256;
        int data = 8 + body.Length, overhead = extra ? 2 : 1;
        int padding = (plainBlock - (data + overhead + sigLen) % plainBlock) % plainBlock;
        int plainLen = data + overhead + padding + sigLen;
        int size = headerLen + plainLen / plainBlock * cipherBlock;
        if (size > SendBufferSize) throw new OpcUaServiceException(StatusCode.BadTcpMessageTooLarge, "OpenSecureChannel message exceeds the peer buffer");
        w.PatchUInt32(4, (uint)size);
        w.WriteUInt32(seq);
        w.WriteUInt32(requestId);
        w.WriteBytes(body);
        byte pad = (byte)padding;
        w.WriteByte(pad);
        for (int i = 0; i < padding; i++) w.WriteByte(pad);
        if (extra) w.WriteByte((byte)(padding >> 8));
        w.WriteBytes(pol.Sign(local, w.WrittenSpan));
        var cipher = pol.Encrypt(remote, w.WrittenSpan[headerLen..]);
        var frame = new byte[headerLen + cipher.Length];
        w.WrittenSpan[..headerLen].CopyTo(frame);
        cipher.CopyTo(frame, headerLen);
        return frame;
    }

    private int MaxChunkBody()
    {
        if (EncryptChunks) return (SendBufferSize - 16) / 16 * 16 - 8 - Policy.SymSignatureLength - 1;
        if (SignChunks) return SendBufferSize - UaMsg.SymmetricHeaderSize - Policy.SymSignatureLength;
        return SendBufferSize - UaMsg.SymmetricHeaderSize;
    }

    /// <summary>Build one MSG/CLO chunk: header, token id, sequence header, body, then (Sign) HMAC-SHA256 or (SignAndEncrypt) padding + HMAC + AES-CBC.</summary>
    private byte[] EncodeChunk(uint messageType, byte chunkType, uint seq, uint requestId, ReadOnlySpan<byte> part)
    {
        bool sign = SignChunks, enc = EncryptChunks;
        var tok = sign ? CurrentSendToken() ?? throw new OpcUaServiceException(StatusCode.BadSecureChannelTokenUnknown, "No security token") : null;
        int sigLen = sign ? Policy.SymSignatureLength : 0;
        int padding = enc ? (Policy.SymBlockSize - (8 + part.Length + 1 + sigLen) % Policy.SymBlockSize) % Policy.SymBlockSize : 0;
        int size = UaMsg.SymmetricHeaderSize + part.Length + (enc ? 1 + padding : 0) + sigLen;
        var f = new byte[size];
        f[0] = (byte)messageType; f[1] = (byte)(messageType >> 8); f[2] = (byte)(messageType >> 16);
        f[3] = chunkType;
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(4), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(8), ChannelId);
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(12), tok?.TokenId ?? TokenId);
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(16), seq);
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(20), requestId);
        part.CopyTo(f.AsSpan(24));
        if (enc) f.AsSpan(24 + part.Length, 1 + padding).Fill((byte)padding);
        if (tok is null) return f;
        HMACSHA256.HashData(tok.Send.SigningKey, f.AsSpan(0, size - sigLen), f.AsSpan(size - sigLen));
        if (enc)
        {
            var cipher = tok.SendAes.EncryptCbc(f.AsSpan(16), tok.Send.InitializationVector, PaddingMode.None);
            cipher.CopyTo(f, 16);
        }
        return f;
    }

    /// <summary>Send a symmetric MSG/CLO message, split into 'C' chunks + a final 'F' chunk as needed.</summary>
    public async ValueTask SendSymmetricAsync(uint messageType, uint requestId, ReadOnlyMemory<byte> body, CancellationToken ct, bool isResponse = false)
    {
        int maxBody = MaxChunkBody();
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
            for (int c = 0; c < chunks; c++)
            {
                int off = c * maxBody;
                int len = Math.Min(maxBody, body.Length - off);
                var frame = EncodeChunk(messageType, c == chunks - 1 ? UaMsg.Final : UaMsg.Intermediate, ++_sendSeq, requestId, body.Span.Slice(off, len));
                await Stream.WriteAsync(frame, ct).ConfigureAwait(false);
            }
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>Send an 'A' (abort) chunk for a request whose response could not be sent.</summary>
    public async ValueTask SendAbortAsync(uint requestId, StatusCode code, string reason, CancellationToken ct)
    {
        var w = new UaBinaryWriter(64);
        w.WriteStatusCode(code);
        w.WriteString(reason);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var frame = EncodeChunk(UaMsg.Msg, UaMsg.Abort, ++_sendSeq, requestId, w.WrittenSpan);
            await Stream.WriteAsync(frame, ct).ConfigureAwait(false);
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
            if (!ok) throw new OpcUaServiceException(Policy.IsNone ? StatusCode.BadCommunicationError : StatusCode.BadSecurityChecksFailed, $"Sequence number {seq} does not follow {_lastRecvSeq}");
        }
        _lastRecvSeq = seq;
        _haveRecvSeq = true;
    }

    private static OpcUaServiceException SecurityFailure(string what) => new(StatusCode.BadSecurityChecksFailed, what);

    /// <summary>Decrypt and verify an asymmetric OPN chunk; returns (policy, sender certificate, plaintext sequence header + body).</summary>
    private (UaSecurityPolicy Policy, X509Certificate2 Sender, byte[] Plain, int BodyEnd) OpenAsymmetric(byte[] frame, int headerLen, string? policyUri, byte[]? senderDer, byte[]? thumbprint)
    {
        var pol = UaSecurityPolicy.Find(policyUri);
        if (pol is null || pol.IsNone) throw new OpcUaServiceException(StatusCode.BadSecurityPolicyRejected, $"Unsupported security policy {policyUri}");
        if (!Policy.IsNone && pol != Policy) throw new OpcUaServiceException(StatusCode.BadSecurityPolicyRejected, "Security policy changed on an open channel");
        if (_localCert is null) throw new OpcUaServiceException(StatusCode.BadSecurityPolicyRejected, $"{policyUri} needs an application certificate");
        if (senderDer is null || senderDer.Length == 0) throw new OpcUaServiceException(StatusCode.BadCertificateInvalid, "Missing sender certificate");
        if (thumbprint is null || !thumbprint.AsSpan().SequenceEqual(_localCert.GetCertHash()))
            throw SecurityFailure("Receiver certificate thumbprint does not match our certificate");
        X509Certificate2 sender;
        try { sender = X509CertificateLoader.LoadCertificate(senderDer); }
        catch (CryptographicException) { throw new OpcUaServiceException(StatusCode.BadCertificateInvalid, "Malformed sender certificate"); }
        if (_remoteCert is not null && !sender.RawData.AsSpan().SequenceEqual(_remoteCert.RawData))
            throw new OpcUaServiceException(StatusCode.BadCertificateInvalid, "Peer certificate changed on an open channel");
        using var senderKey = sender.GetRSAPublicKey() ?? throw new OpcUaServiceException(StatusCode.BadCertificateInvalid, "Sender certificate has no RSA key");
        var plain = pol.Decrypt(LocalKey, frame.AsSpan(headerLen));
        int sigLen = senderKey.KeySize / 8;
        if (plain.Length < 8 + 1 + sigLen) throw SecurityFailure("Asymmetric message too short");
        var signed = UaSecurityPolicy.Concat(frame.AsSpan(0, headerLen), plain.AsSpan(0, plain.Length - sigLen));
        if (!pol.Verify(senderKey, signed, plain.AsSpan(plain.Length - sigLen))) throw SecurityFailure("Asymmetric signature is invalid");
        int end = plain.Length - sigLen;
        bool extra = LocalKey.KeySize / 8 > 256;
        int count, start;
        if (extra)
        {
            count = plain[end - 2] | (plain[end - 1] << 8);
            start = end - 2 - count;
        }
        else
        {
            count = plain[end - 1];
            start = end - 1 - count;
        }
        if (start < 8) throw SecurityFailure("Invalid padding");
        byte low = (byte)count;
        for (int i = start; i <= start + count; i++) if (plain[i] != low) throw SecurityFailure("Invalid padding");
        return (pol, sender, plain, start);
    }

    /// <summary>Verify (and decrypt) a symmetric chunk in place; returns the end of the body.</summary>
    private int OpenSymmetric(byte[] frame, uint tokenId)
    {
        if (!SignChunks) return frame.Length;
        var tok = ReceiveToken(tokenId);
        int sigLen = Policy.SymSignatureLength;
        if (EncryptChunks)
        {
            if ((frame.Length - 16) % Policy.SymBlockSize != 0 || frame.Length < 16 + 8 + 1 + sigLen) throw SecurityFailure("Encrypted chunk has an invalid length");
            var plain = tok.ReceiveAes.DecryptCbc(frame.AsSpan(16), tok.Receive.InitializationVector, PaddingMode.None);
            plain.CopyTo(frame, 16);
        }
        else if (frame.Length < UaMsg.SymmetricHeaderSize + sigLen) throw SecurityFailure("Signed chunk too short");
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(tok.Receive.SigningKey, frame.AsSpan(0, frame.Length - sigLen), mac);
        if (!CryptographicOperations.FixedTimeEquals(mac, frame.AsSpan(frame.Length - sigLen))) throw SecurityFailure("Chunk signature is invalid");
        int end = frame.Length - sigLen;
        if (EncryptChunks)
        {
            int pad = frame[end - 1];
            int start = end - 1 - pad;
            if (start < UaMsg.SymmetricHeaderSize) throw SecurityFailure("Invalid padding");
            for (int i = start; i < end; i++) if (frame[i] != pad) throw SecurityFailure("Invalid padding");
            end = start;
        }
        return end;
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
                var senderCert = r.ReadByteString();
                var thumb = r.ReadByteString();
                if (chunk != UaMsg.Final) throw new OpcUaServiceException(StatusCode.BadCommunicationError, "Chunked OpenSecureChannel messages are not supported");
                if (UaSecurityPolicy.Find(policy) is { IsNone: true })
                {
                    if (!Policy.IsNone) throw new OpcUaServiceException(StatusCode.BadSecurityPolicyRejected, "Security policy changed on an open channel");
                    CheckSequence(r.ReadUInt32());
                    uint req = r.ReadUInt32();
                    return new UaIncoming { MessageType = type, ChannelId = channel, RequestId = req, SecurityPolicyUri = policy, Body = frame[r.Position..] };
                }
                var (pol, sender, plain, bodyEnd) = OpenAsymmetric(frame, r.Position, policy, senderCert, thumb);
                CheckSequence(BinaryPrimitives.ReadUInt32LittleEndian(plain));
                return new UaIncoming
                {
                    MessageType = type, ChannelId = channel, RequestId = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(4)),
                    SecurityPolicyUri = pol.Uri, SenderCertificate = sender, Body = plain[8..bodyEnd],
                };
            }
            if (type is not (UaMsg.Msg or UaMsg.Clo))
                throw new OpcUaServiceException(StatusCode.BadTcpMessageTypeInvalid, $"Unexpected UA TCP message type '{UaMsg.Name(type)}'");
            if (frame.Length < UaMsg.SymmetricHeaderSize) throw new OpcUaServiceException(StatusCode.BadDecodingError, "Truncated chunk");

            uint ch = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(8));
            uint token = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(12));
            int end = OpenSymmetric(frame, token);
            CheckSequence(BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(16)));
            uint requestId = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(20));
            var part = frame[UaMsg.SymmetricHeaderSize..end];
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
        _localKey?.Dispose();
        _remoteKey?.Dispose();
        lock (_tokenLock) { foreach (var t in _tokens) t.Dispose(); _tokens.Clear(); }
        return ValueTask.CompletedTask;
    }
}
