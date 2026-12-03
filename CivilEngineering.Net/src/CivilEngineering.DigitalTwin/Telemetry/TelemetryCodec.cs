using System.Buffers;
using System.Text.Json;
using CivilEngineering.DigitalTwin.Sensors;

namespace CivilEngineering.DigitalTwin.Telemetry;

/// <summary>
/// Compact JSON payload codec for sensor readings, built on <see cref="Utf8JsonWriter"/>/<see cref="Utf8JsonReader"/>
/// (no reflection; AOT safe). A payload is either a single reading object or an array of them:
/// <code>{"sensorId":"strain_01","ts":1767225600000,"value":412.5}</code>
/// <c>ts</c> is Unix epoch milliseconds (UTC); on decode an ISO 8601 string is also accepted. When a payload omits
/// <c>sensorId</c>, the last topic level is used (topic convention <c>cenet/{twinId}/{sensorId}</c>).
/// </summary>
public static class TelemetryCodec
{
    /// <summary>Encodes one reading.</summary>
    public static byte[] Encode(SensorReading reading)
    {
        var buffer = new ArrayBufferWriter<byte>(96);
        using (var w = new Utf8JsonWriter(buffer)) Write(w, reading);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Encodes several readings as a JSON array.</summary>
    public static byte[] Encode(ReadOnlySpan<SensorReading> readings)
    {
        var buffer = new ArrayBufferWriter<byte>(64 * Math.Max(1, readings.Length));
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var r in readings) Write(w, r);
            w.WriteEndArray();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static void Write(Utf8JsonWriter w, SensorReading r)
    {
        w.WriteStartObject();
        w.WriteString("sensorId"u8, r.SensorId);
        w.WriteNumber("ts"u8, r.Timestamp.ToUnixTimeMilliseconds());
        w.WriteNumber("value"u8, r.Value);
        w.WriteEndObject();
    }

    /// <summary>Decodes a payload into <paramref name="output"/>. Returns the number of readings appended.</summary>
    /// <param name="payload">UTF-8 JSON.</param>
    /// <param name="topic">Topic used to infer the sensor id when the payload has none (may be null).</param>
    /// <param name="output">Destination list.</param>
    /// <exception cref="FormatException">Malformed payload.</exception>
    public static int Decode(ReadOnlySpan<byte> payload, string? topic, List<SensorReading> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        string? fallbackId = null;
        if (topic is not null)
        {
            int slash = topic.LastIndexOf('/');
            fallbackId = slash < 0 ? topic : topic[(slash + 1)..];
        }
        var reader = new Utf8JsonReader(payload);
        try
        {
            if (!reader.Read()) throw new FormatException("Empty telemetry payload.");
            int before = output.Count;
            if (reader.TokenType == JsonTokenType.StartArray)
            {
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    output.Add(ReadObject(ref reader, fallbackId));
            }
            else output.Add(ReadObject(ref reader, fallbackId));
            return output.Count - before;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("Malformed telemetry payload.", ex); }
    }

    /// <summary>Decodes a payload holding exactly one reading.</summary>
    public static SensorReading DecodeSingle(ReadOnlySpan<byte> payload, string? topic = null)
    {
        var list = new List<SensorReading>(1);
        Decode(payload, topic, list);
        return list.Count == 1 ? list[0] : throw new FormatException($"Expected one reading, found {list.Count}.");
    }

    private static SensorReading ReadObject(ref Utf8JsonReader reader, string? fallbackId)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new FormatException("Reading must be a JSON object.");
        string? id = null;
        DateTimeOffset? ts = null;
        double? value = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) throw new FormatException("Expected property name.");
            if (reader.ValueTextEquals("sensorId"u8)) { reader.Read(); id = reader.GetString(); }
            else if (reader.ValueTextEquals("ts"u8) || reader.ValueTextEquals("timestamp"u8))
            {
                reader.Read();
                ts = reader.TokenType == JsonTokenType.Number
                    ? DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64())
                    : reader.GetDateTimeOffset();
            }
            else if (reader.ValueTextEquals("value"u8)) { reader.Read(); value = reader.GetDouble(); }
            else { reader.Read(); reader.Skip(); }
        }
        id ??= fallbackId;
        if (id is null) throw new FormatException("Reading has no sensorId and no topic to infer it from.");
        if (value is null) throw new FormatException($"Reading for '{id}' has no value.");
        return new SensorReading(id, ts ?? DateTimeOffset.UtcNow, value.Value);
    }
}
