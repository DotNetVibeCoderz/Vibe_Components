using System.Buffers.Binary;
using System.Text;

namespace OilGas.SCADA.Mqtt;

/// <summary>MQTT 3.1.1 control packet types.</summary>
public enum MqttPacketType : byte
{
    Connect = 1, ConnAck = 2, Publish = 3, PubAck = 4, PubRec = 5, PubRel = 6, PubComp = 7,
    Subscribe = 8, SubAck = 9, Unsubscribe = 10, UnsubAck = 11, PingReq = 12, PingResp = 13, Disconnect = 14,
}

public enum MqttQos : byte { AtMostOnce = 0, AtLeastOnce = 1, ExactlyOnce = 2 }

/// <summary>CONNACK return codes.</summary>
public enum MqttConnectReturnCode : byte
{
    Accepted = 0, UnacceptableProtocolVersion = 1, IdentifierRejected = 2, ServerUnavailable = 3, BadUserNameOrPassword = 4, NotAuthorized = 5,
}

/// <summary>An application message.</summary>
public sealed record MqttMessage(string Topic, byte[] Payload, MqttQos Qos = MqttQos.AtMostOnce, bool Retain = false)
{
    public string PayloadAsString => Encoding.UTF8.GetString(Payload);
    public static MqttMessage FromString(string topic, string payload, MqttQos qos = MqttQos.AtMostOnce, bool retain = false) =>
        new(topic, Encoding.UTF8.GetBytes(payload), qos, retain);
}

/// <summary>A raw decoded control packet (fixed header flags + body).</summary>
public readonly record struct MqttPacket(MqttPacketType Type, byte Flags, byte[] Body);

/// <summary>Parsed CONNECT packet.</summary>
public sealed record MqttConnectInfo(string ClientId, string? Username, string? Password, ushort KeepAliveSeconds, bool CleanSession, byte ProtocolLevel, MqttMessage? Will);

/// <summary>MQTT 3.1.1 wire codec (encode/decode of the packets used by client and broker).</summary>
public static class MqttCodec
{
    public const int MaxRemainingLength = 268_435_455;

    /// <summary>Read one control packet from the stream.</summary>
    public static async ValueTask<MqttPacket> ReadPacketAsync(Stream stream, CancellationToken ct)
    {
        var one = new byte[1];
        await stream.ReadExactlyAsync(one, ct).ConfigureAwait(false);
        byte header = one[0];
        int multiplier = 1, length = 0;
        for (int i = 0; ; i++)
        {
            if (i == 4) throw new FormatException("Malformed MQTT remaining length.");
            await stream.ReadExactlyAsync(one, ct).ConfigureAwait(false);
            length += (one[0] & 0x7F) * multiplier;
            if ((one[0] & 0x80) == 0) break;
            multiplier *= 128;
        }
        var body = length == 0 ? [] : new byte[length];
        if (length > 0) await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return new MqttPacket((MqttPacketType)(header >> 4), (byte)(header & 0x0F), body);
    }

    private static int VarIntSize(int v) => v < 128 ? 1 : v < 16_384 ? 2 : v < 2_097_152 ? 3 : 4;

    private static int WriteFixedHeader(Span<byte> dst, byte first, int remaining)
    {
        dst[0] = first;
        int i = 1;
        do
        {
            byte b = (byte)(remaining % 128);
            remaining /= 128;
            if (remaining > 0) b |= 0x80;
            dst[i++] = b;
        } while (remaining > 0);
        return i;
    }

    private static byte[] Packet(byte first, int remaining, out int offset)
    {
        if (remaining > MaxRemainingLength) throw new ArgumentException("MQTT packet too large.");
        var buf = new byte[1 + VarIntSize(remaining) + remaining];
        offset = WriteFixedHeader(buf, first, remaining);
        return buf;
    }

    private static int WriteString(Span<byte> dst, string s)
    {
        int n = Encoding.UTF8.GetBytes(s, dst[2..]);
        BinaryPrimitives.WriteUInt16BigEndian(dst, (ushort)n);
        return n + 2;
    }

    private static int StrLen(string? s) => s is null ? 0 : 2 + Encoding.UTF8.GetByteCount(s);

    public static string ReadString(ReadOnlySpan<byte> src, ref int pos)
    {
        int n = BinaryPrimitives.ReadUInt16BigEndian(src[pos..]);
        var s = Encoding.UTF8.GetString(src.Slice(pos + 2, n));
        pos += 2 + n;
        return s;
    }

    public static byte[] Connect(string clientId, string? username, string? password, ushort keepAliveSeconds, bool cleanSession, MqttMessage? will = null)
    {
        int len = 10 + StrLen(clientId) + StrLen(username) + StrLen(password);
        if (will is not null) len += StrLen(will.Topic) + 2 + will.Payload.Length;
        var buf = Packet(0x10, len, out int p);
        p += WriteString(buf.AsSpan(p), "MQTT");
        buf[p++] = 4;
        byte flags = 0;
        if (cleanSession) flags |= 0x02;
        if (will is not null) { flags |= 0x04; flags |= (byte)((byte)will.Qos << 3); if (will.Retain) flags |= 0x20; }
        if (password is not null) flags |= 0x40;
        if (username is not null) flags |= 0x80;
        buf[p++] = flags;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p), keepAliveSeconds); p += 2;
        p += WriteString(buf.AsSpan(p), clientId);
        if (will is not null)
        {
            p += WriteString(buf.AsSpan(p), will.Topic);
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p), (ushort)will.Payload.Length); p += 2;
            will.Payload.CopyTo(buf, p); p += will.Payload.Length;
        }
        if (username is not null) p += WriteString(buf.AsSpan(p), username);
        if (password is not null) WriteString(buf.AsSpan(p), password);
        return buf;
    }

    public static MqttConnectInfo ParseConnect(ReadOnlySpan<byte> body)
    {
        int p = 0;
        var proto = ReadString(body, ref p);
        if (proto != "MQTT" && proto != "MQIsdp") throw new FormatException($"Unknown protocol '{proto}'.");
        byte level = body[p++];
        byte flags = body[p++];
        ushort keepAlive = BinaryPrimitives.ReadUInt16BigEndian(body[p..]); p += 2;
        var clientId = ReadString(body, ref p);
        MqttMessage? will = null;
        if ((flags & 0x04) != 0)
        {
            var wt = ReadString(body, ref p);
            int wl = BinaryPrimitives.ReadUInt16BigEndian(body[p..]); p += 2;
            will = new MqttMessage(wt, body.Slice(p, wl).ToArray(), (MqttQos)((flags >> 3) & 3), (flags & 0x20) != 0);
            p += wl;
        }
        string? user = (flags & 0x80) != 0 ? ReadString(body, ref p) : null;
        string? pass = (flags & 0x40) != 0 ? ReadString(body, ref p) : null;
        return new MqttConnectInfo(clientId, user, pass, keepAlive, (flags & 0x02) != 0, level, will);
    }

    public static byte[] ConnAck(bool sessionPresent, MqttConnectReturnCode code) => [0x20, 2, sessionPresent ? (byte)1 : (byte)0, (byte)code];

    public static byte[] Publish(string topic, ReadOnlySpan<byte> payload, MqttQos qos, bool retain, ushort packetId, bool dup = false)
    {
        int len = StrLen(topic) + (qos > 0 ? 2 : 0) + payload.Length;
        byte first = (byte)(0x30 | ((byte)qos << 1) | (retain ? 1 : 0) | (dup ? 0x08 : 0));
        var buf = Packet(first, len, out int p);
        p += WriteString(buf.AsSpan(p), topic);
        if (qos > 0) { BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p), packetId); p += 2; }
        payload.CopyTo(buf.AsSpan(p));
        return buf;
    }

    /// <summary>Parse a PUBLISH body; returns the message and its packet id (0 for QoS 0).</summary>
    public static (MqttMessage Message, ushort PacketId) ParsePublish(byte flags, ReadOnlySpan<byte> body)
    {
        int p = 0;
        var topic = ReadString(body, ref p);
        var qos = (MqttQos)((flags >> 1) & 3);
        ushort id = 0;
        if (qos > 0) { id = BinaryPrimitives.ReadUInt16BigEndian(body[p..]); p += 2; }
        return (new MqttMessage(topic, body[p..].ToArray(), qos, (flags & 1) != 0), id);
    }

    public static byte[] PubAck(ushort packetId) => [0x40, 2, (byte)(packetId >> 8), (byte)packetId];

    public static byte[] Subscribe(ushort packetId, IReadOnlyList<(string Filter, MqttQos Qos)> filters)
    {
        int len = 2;
        foreach (var f in filters) len += StrLen(f.Filter) + 1;
        var buf = Packet(0x82, len, out int p);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p), packetId); p += 2;
        foreach (var f in filters) { p += WriteString(buf.AsSpan(p), f.Filter); buf[p++] = (byte)f.Qos; }
        return buf;
    }

    public static (ushort PacketId, List<(string Filter, MqttQos Qos)> Filters) ParseSubscribe(ReadOnlySpan<byte> body)
    {
        ushort id = BinaryPrimitives.ReadUInt16BigEndian(body);
        int p = 2;
        var list = new List<(string, MqttQos)>();
        while (p < body.Length) { var f = ReadString(body, ref p); list.Add((f, (MqttQos)(body[p++] & 3))); }
        return (id, list);
    }

    public static byte[] SubAck(ushort packetId, ReadOnlySpan<byte> returnCodes)
    {
        var buf = Packet(0x90, 2 + returnCodes.Length, out int p);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p), packetId);
        returnCodes.CopyTo(buf.AsSpan(p + 2));
        return buf;
    }

    public static byte[] Unsubscribe(ushort packetId, IReadOnlyList<string> filters)
    {
        int len = 2;
        foreach (var f in filters) len += StrLen(f);
        var buf = Packet(0xA2, len, out int p);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p), packetId); p += 2;
        foreach (var f in filters) p += WriteString(buf.AsSpan(p), f);
        return buf;
    }

    public static byte[] UnsubAck(ushort packetId) => [0xB0, 2, (byte)(packetId >> 8), (byte)packetId];
    public static byte[] PingReq() => [0xC0, 0];
    public static byte[] PingResp() => [0xD0, 0];
    public static byte[] Disconnect() => [0xE0, 0];

    public static ushort ReadPacketId(ReadOnlySpan<byte> body) => BinaryPrimitives.ReadUInt16BigEndian(body);
}

/// <summary>Topic filter matching with MQTT wildcards (<c>+</c> single level, <c>#</c> multi level).</summary>
public static class MqttTopic
{
    public static bool Matches(string filter, string topic)
    {
        if (filter == "#") return topic.Length == 0 || topic[0] != '$';
        if (topic.Length > 0 && topic[0] == '$' && filter.Length > 0 && (filter[0] == '+' || filter[0] == '#')) return false;
        var f = filter.AsSpan();
        var t = topic.AsSpan();
        while (true)
        {
            int fi = f.IndexOf('/'), ti = t.IndexOf('/');
            var fl = fi < 0 ? f : f[..fi];
            var tl = ti < 0 ? t : t[..ti];
            if (fl.SequenceEqual("#")) return true;
            if (!fl.SequenceEqual("+") && !fl.SequenceEqual(tl)) return false;
            if (fi < 0 && ti < 0) return true;
            if (fi < 0) return false;
            if (ti < 0) return f[(fi + 1)..].SequenceEqual("#"); // "a/#" matches "a"
            f = f[(fi + 1)..];
            t = t[(ti + 1)..];
        }
    }

    /// <summary>Validate a topic filter.</summary>
    public static bool IsValidFilter(string filter)
    {
        if (string.IsNullOrEmpty(filter)) return false;
        var levels = filter.Split('/');
        for (int i = 0; i < levels.Length; i++)
        {
            var l = levels[i];
            if (l.Contains('#') && (l != "#" || i != levels.Length - 1)) return false;
            if (l.Contains('+') && l != "+") return false;
        }
        return true;
    }
}
