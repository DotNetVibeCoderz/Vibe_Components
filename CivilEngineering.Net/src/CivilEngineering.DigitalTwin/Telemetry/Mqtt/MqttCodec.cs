using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace CivilEngineering.DigitalTwin.Telemetry.Mqtt;

/// <summary>MQTT 3.1.1 control packet types (OASIS Standard, §2.2.1).</summary>
public enum MqttPacketType : byte
{
    /// <summary>Client request to connect.</summary>
    Connect = 1,
    /// <summary>Connect acknowledgement.</summary>
    ConnAck = 2,
    /// <summary>Publish message.</summary>
    Publish = 3,
    /// <summary>QoS 1 publish acknowledgement.</summary>
    PubAck = 4,
    /// <summary>QoS 2 publish received.</summary>
    PubRec = 5,
    /// <summary>QoS 2 publish release.</summary>
    PubRel = 6,
    /// <summary>QoS 2 publish complete.</summary>
    PubComp = 7,
    /// <summary>Subscribe request.</summary>
    Subscribe = 8,
    /// <summary>Subscribe acknowledgement.</summary>
    SubAck = 9,
    /// <summary>Unsubscribe request.</summary>
    Unsubscribe = 10,
    /// <summary>Unsubscribe acknowledgement.</summary>
    UnsubAck = 11,
    /// <summary>Ping request.</summary>
    PingReq = 12,
    /// <summary>Ping response.</summary>
    PingResp = 13,
    /// <summary>Client is disconnecting.</summary>
    Disconnect = 14,
}

/// <summary>CONNACK return codes (MQTT 3.1.1 §3.2.2.3).</summary>
public enum MqttConnectReturnCode : byte
{
    /// <summary>Connection accepted.</summary>
    Accepted = 0,
    /// <summary>Unacceptable protocol version.</summary>
    UnacceptableProtocolVersion = 1,
    /// <summary>Client identifier rejected.</summary>
    IdentifierRejected = 2,
    /// <summary>Server unavailable.</summary>
    ServerUnavailable = 3,
    /// <summary>Bad user name or password.</summary>
    BadUserNameOrPassword = 4,
    /// <summary>Not authorised.</summary>
    NotAuthorized = 5,
}

/// <summary>A decoded MQTT control packet: the first header byte and the variable header + payload.</summary>
/// <param name="Header">Fixed-header byte 1 (type in the high nibble, flags in the low nibble).</param>
/// <param name="Body">Variable header and payload (Remaining Length bytes).</param>
public readonly record struct MqttPacket(byte Header, byte[] Body)
{
    /// <summary>Packet type.</summary>
    public MqttPacketType Type => (MqttPacketType)(Header >> 4);

    /// <summary>Fixed-header flags.</summary>
    public int Flags => Header & 0x0F;
}

/// <summary>
/// Low-level MQTT 3.1.1 encoding helpers: Remaining Length variable-byte integer (§2.2.3), UTF-8 strings with a
/// two-byte big-endian length prefix (§1.5.3), and packet framing over a <see cref="Stream"/>.
/// </summary>
public static class MqttCodec
{
    /// <summary>Maximum Remaining Length value (268,435,455 = 0xFF,0xFF,0xFF,0x7F).</summary>
    public const int MaxRemainingLength = 268_435_455;

    /// <summary>Writes a Remaining Length varint; returns the number of bytes written (1–4).</summary>
    public static int WriteRemainingLength(Span<byte> destination, int value)
    {
        if ((uint)value > MaxRemainingLength) throw new ArgumentOutOfRangeException(nameof(value));
        int i = 0;
        do
        {
            byte encoded = (byte)(value % 128);
            value /= 128;
            if (value > 0) encoded |= 0x80;
            destination[i++] = encoded;
        } while (value > 0);
        return i;
    }

    /// <summary>Number of bytes needed to encode <paramref name="value"/> as Remaining Length.</summary>
    public static int RemainingLengthSize(int value) => value < 128 ? 1 : value < 16_384 ? 2 : value < 2_097_152 ? 3 : 4;

    /// <summary>
    /// Decodes a Remaining Length varint. Returns false when <paramref name="source"/> does not yet hold a complete
    /// value. Throws <see cref="FormatException"/> for a malformed (more than 4 bytes) encoding.
    /// </summary>
    public static bool TryReadRemainingLength(ReadOnlySpan<byte> source, out int value, out int consumed)
    {
        value = 0; consumed = 0;
        int multiplier = 1;
        for (int i = 0; i < 4; i++)
        {
            if (i >= source.Length) return false;
            byte b = source[i];
            value += (b & 0x7F) * multiplier;
            consumed = i + 1;
            if ((b & 0x80) == 0) return true;
            multiplier *= 128;
        }
        throw new FormatException("Malformed Remaining Length (more than 4 bytes).");
    }

    /// <summary>Builds a complete packet: fixed header + Remaining Length + body.</summary>
    public static byte[] Frame(byte header, ReadOnlySpan<byte> body)
    {
        var packet = new byte[1 + RemainingLengthSize(body.Length) + body.Length];
        packet[0] = header;
        int n = WriteRemainingLength(packet.AsSpan(1), body.Length);
        body.CopyTo(packet.AsSpan(1 + n));
        return packet;
    }

    /// <summary>Writes a length-prefixed UTF-8 string.</summary>
    public static void WriteString(IBufferWriter<byte> writer, string value)
    {
        int len = Encoding.UTF8.GetByteCount(value);
        if (len > ushort.MaxValue) throw new ArgumentException("MQTT strings are limited to 65,535 bytes.", nameof(value));
        var span = writer.GetSpan(2 + len);
        BinaryPrimitives.WriteUInt16BigEndian(span, (ushort)len);
        Encoding.UTF8.GetBytes(value, span[2..]);
        writer.Advance(2 + len);
    }

    /// <summary>Writes length-prefixed binary data.</summary>
    public static void WriteBinary(IBufferWriter<byte> writer, ReadOnlySpan<byte> value)
    {
        if (value.Length > ushort.MaxValue) throw new ArgumentException("MQTT binary fields are limited to 65,535 bytes.", nameof(value));
        var span = writer.GetSpan(2 + value.Length);
        BinaryPrimitives.WriteUInt16BigEndian(span, (ushort)value.Length);
        value.CopyTo(span[2..]);
        writer.Advance(2 + value.Length);
    }

    /// <summary>Writes a big-endian 16-bit integer.</summary>
    public static void WriteUInt16(IBufferWriter<byte> writer, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(writer.GetSpan(2), value);
        writer.Advance(2);
    }

    /// <summary>Writes one byte.</summary>
    public static void WriteByte(IBufferWriter<byte> writer, byte value)
    {
        writer.GetSpan(1)[0] = value;
        writer.Advance(1);
    }

    /// <summary>Reads a length-prefixed UTF-8 string at <paramref name="offset"/> and advances it.</summary>
    public static string ReadString(ReadOnlySpan<byte> body, ref int offset)
    {
        int len = ReadUInt16(body, ref offset);
        if (offset + len > body.Length) throw new FormatException("String exceeds packet length.");
        var s = Encoding.UTF8.GetString(body.Slice(offset, len));
        offset += len;
        return s;
    }

    /// <summary>Reads length-prefixed binary data.</summary>
    public static byte[] ReadBinary(ReadOnlySpan<byte> body, ref int offset)
    {
        int len = ReadUInt16(body, ref offset);
        if (offset + len > body.Length) throw new FormatException("Binary field exceeds packet length.");
        var b = body.Slice(offset, len).ToArray();
        offset += len;
        return b;
    }

    /// <summary>Reads a big-endian 16-bit integer.</summary>
    public static ushort ReadUInt16(ReadOnlySpan<byte> body, ref int offset)
    {
        if (offset + 2 > body.Length) throw new FormatException("Truncated packet.");
        var v = BinaryPrimitives.ReadUInt16BigEndian(body[offset..]);
        offset += 2;
        return v;
    }

    /// <summary>Reads one complete packet from a stream; returns null on a clean end of stream before a packet.</summary>
    public static async ValueTask<MqttPacket?> ReadPacketAsync(Stream stream, CancellationToken cancellationToken)
    {
        var one = new byte[1];
        if (await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false) == 0) return null;
        byte header = one[0];
        int value = 0, multiplier = 1;
        for (int i = 0; ; i++)
        {
            if (i == 4) throw new FormatException("Malformed Remaining Length (more than 4 bytes).");
            await stream.ReadExactlyAsync(one, cancellationToken).ConfigureAwait(false);
            value += (one[0] & 0x7F) * multiplier;
            if ((one[0] & 0x80) == 0) break;
            multiplier *= 128;
        }
        var body = value == 0 ? [] : new byte[value];
        if (value > 0) await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return new MqttPacket(header, body);
    }

    // ---- packet builders -------------------------------------------------------------------------------

    /// <summary>Builds a CONNECT packet (§3.1).</summary>
    public static byte[] Connect(string clientId, ushort keepAliveSeconds, bool cleanSession, string? userName, string? password,
        TelemetryMessage? will = null)
    {
        var w = new ArrayBufferWriter<byte>(64);
        WriteString(w, "MQTT");
        WriteByte(w, 4); // protocol level 3.1.1
        byte flags = 0;
        if (cleanSession) flags |= 0x02;
        if (will is not null)
        {
            flags |= 0x04;
            flags |= (byte)((int)will.Qos << 3);
            if (will.Retain) flags |= 0x20;
        }
        if (password is not null) flags |= 0x40;
        if (userName is not null) flags |= 0x80;
        WriteByte(w, flags);
        WriteUInt16(w, keepAliveSeconds);
        WriteString(w, clientId);
        if (will is not null)
        {
            WriteString(w, will.Topic);
            WriteBinary(w, will.Payload.Span);
        }
        if (userName is not null) WriteString(w, userName);
        if (password is not null) WriteBinary(w, Encoding.UTF8.GetBytes(password));
        return Frame(0x10, w.WrittenSpan);
    }

    /// <summary>Builds a CONNACK packet (§3.2).</summary>
    public static byte[] ConnAck(bool sessionPresent, MqttConnectReturnCode code) =>
        [0x20, 0x02, (byte)(sessionPresent ? 1 : 0), (byte)code];

    /// <summary>Builds a PUBLISH packet (§3.3). <paramref name="packetId"/> is ignored for QoS 0.</summary>
    public static byte[] Publish(string topic, ReadOnlySpan<byte> payload, QualityOfService qos, bool retain, ushort packetId, bool dup = false)
    {
        var w = new ArrayBufferWriter<byte>(topic.Length + payload.Length + 8);
        WriteString(w, topic);
        if (qos != QualityOfService.AtMostOnce) WriteUInt16(w, packetId);
        payload.CopyTo(w.GetSpan(payload.Length));
        w.Advance(payload.Length);
        byte header = (byte)(0x30 | ((int)qos << 1) | (retain ? 1 : 0) | (dup ? 0x08 : 0));
        return Frame(header, w.WrittenSpan);
    }

    /// <summary>Builds a packet whose body is just a packet identifier (PUBACK, PUBREC, PUBREL, PUBCOMP, UNSUBACK).</summary>
    public static byte[] PacketIdOnly(MqttPacketType type, ushort packetId)
    {
        byte flags = type == MqttPacketType.PubRel ? (byte)0x02 : (byte)0;
        return [(byte)(((int)type << 4) | flags), 0x02, (byte)(packetId >> 8), (byte)packetId];
    }

    /// <summary>Builds a SUBSCRIBE packet (§3.8; fixed-header flags must be 0b0010).</summary>
    public static byte[] Subscribe(ushort packetId, string topicFilter, QualityOfService qos)
    {
        var w = new ArrayBufferWriter<byte>(topicFilter.Length + 8);
        WriteUInt16(w, packetId);
        WriteString(w, topicFilter);
        WriteByte(w, (byte)qos);
        return Frame(0x82, w.WrittenSpan);
    }

    /// <summary>Builds a SUBACK packet (§3.9).</summary>
    public static byte[] SubAck(ushort packetId, ReadOnlySpan<byte> returnCodes)
    {
        var body = new byte[2 + returnCodes.Length];
        BinaryPrimitives.WriteUInt16BigEndian(body, packetId);
        returnCodes.CopyTo(body.AsSpan(2));
        return Frame(0x90, body);
    }

    /// <summary>Builds an UNSUBSCRIBE packet (§3.10; flags 0b0010).</summary>
    public static byte[] Unsubscribe(ushort packetId, string topicFilter)
    {
        var w = new ArrayBufferWriter<byte>(topicFilter.Length + 6);
        WriteUInt16(w, packetId);
        WriteString(w, topicFilter);
        return Frame(0xA2, w.WrittenSpan);
    }

    /// <summary>PINGREQ (§3.12).</summary>
    public static byte[] PingReq() => [0xC0, 0x00];

    /// <summary>PINGRESP (§3.13).</summary>
    public static byte[] PingResp() => [0xD0, 0x00];

    /// <summary>DISCONNECT (§3.14).</summary>
    public static byte[] Disconnect() => [0xE0, 0x00];

    /// <summary>Parses the body of a PUBLISH packet.</summary>
    public static TelemetryMessage ParsePublish(MqttPacket packet, out ushort packetId)
    {
        var qos = (QualityOfService)((packet.Flags >> 1) & 0x03);
        if ((int)qos > 2) throw new FormatException("Invalid QoS 3 in PUBLISH.");
        bool retain = (packet.Flags & 0x01) != 0;
        int offset = 0;
        var topic = ReadString(packet.Body, ref offset);
        packetId = 0;
        if (qos != QualityOfService.AtMostOnce) packetId = ReadUInt16(packet.Body, ref offset);
        var payload = packet.Body.AsMemory(offset);
        return new TelemetryMessage(topic, payload, (int)qos >= 1 ? QualityOfService.AtLeastOnce : QualityOfService.AtMostOnce, retain);
    }
}
