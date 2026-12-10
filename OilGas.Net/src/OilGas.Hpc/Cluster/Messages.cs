using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;

namespace OilGas.Hpc.Cluster;

/// <summary>A unit of work: a named job kind (resolved through the worker's <see cref="JobHandlerRegistry"/>) and a JSON payload.</summary>
/// <param name="Id">Unique job id within the coordinator.</param>
/// <param name="Kind">Handler name, e.g. <c>reservoir-sim</c>.</param>
/// <param name="Payload">Handler-specific JSON parameters.</param>
public sealed record JobSpec(string Id, string Kind, JsonElement Payload)
{
    /// <summary>Create a job whose payload is written with a <see cref="Utf8JsonWriter"/> (the writer is positioned to write one value).</summary>
    public static JobSpec Create(string id, string kind, Action<Utf8JsonWriter> writePayload)
    {
        var buf = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buf)) writePayload(w);
        return new JobSpec(id, kind, JsonWire.ParseElement(buf.WrittenSpan));
    }

    /// <summary>Create a job from raw JSON text.</summary>
    public static JobSpec FromJson(string id, string kind, string payloadJson)
    {
        using var doc = JsonDocument.Parse(payloadJson);
        return new JobSpec(id, kind, doc.RootElement.Clone());
    }
}

/// <summary>Outcome of one job.</summary>
/// <param name="JobId">Job id.</param>
/// <param name="Kind">Job kind.</param>
/// <param name="Success">True if the handler returned normally.</param>
/// <param name="Payload">Handler result (undefined <see cref="JsonElement"/> on failure).</param>
/// <param name="Error">Error message when <paramref name="Success"/> is false.</param>
/// <param name="Worker">Name of the worker that produced the result (empty if the job was abandoned).</param>
/// <param name="Attempts">Dispatch attempts (&gt; 1 when the job was reassigned after a worker loss).</param>
/// <param name="Elapsed">Handler run time reported by the worker.</param>
public sealed record JobResult(string JobId, string Kind, bool Success, JsonElement Payload, string? Error, string Worker, int Attempts, TimeSpan Elapsed);

/// <summary>Progress snapshot of a batch.</summary>
/// <param name="Total">Jobs in the batch.</param>
/// <param name="Completed">Jobs finished successfully.</param>
/// <param name="Failed">Jobs finished with an error (or abandoned).</param>
/// <param name="Reassigned">Dispatches that were retried after a worker disconnected.</param>
/// <param name="Workers">Connected workers.</param>
/// <param name="Elapsed">Time since the batch started.</param>
public readonly record struct ClusterProgress(int Total, int Completed, int Failed, int Reassigned, int Workers, TimeSpan Elapsed)
{
    /// <summary>Finished fraction (0–1).</summary>
    public double Fraction => Total == 0 ? 1 : (double)(Completed + Failed) / Total;
}

/// <summary>Snapshot of a connected worker.</summary>
/// <param name="Name">Worker name (from its hello message).</param>
/// <param name="RemoteEndPoint">Remote socket address.</param>
/// <param name="Slots">Concurrent jobs the worker accepts.</param>
/// <param name="Handlers">Job kinds the worker can execute.</param>
/// <param name="InFlight">Jobs currently assigned.</param>
/// <param name="Completed">Jobs completed by the worker.</param>
public sealed record WorkerInfo(string Name, string RemoteEndPoint, int Slots, string[] Handlers, int InFlight, int Completed);

/// <summary>
/// Wire format: each message is a 4-byte little-endian length followed by that many bytes of UTF-8 JSON (an object with a
/// <c>type</c> member: <c>hello</c>, <c>job</c>, <c>result</c>, <c>shutdown</c>).
/// </summary>
public static class JsonWire
{
    /// <summary>Largest accepted message, bytes.</summary>
    public const int MaxMessageBytes = 256 * 1024 * 1024;

    /// <summary>Write one framed message produced by <paramref name="write"/>.</summary>
    public static async Task WriteMessageAsync(Stream stream, Action<Utf8JsonWriter> write, CancellationToken ct = default)
    {
        var buf = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buf)) write(w);
        var frame = new byte[buf.WrittenCount + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame, buf.WrittenCount);
        buf.WrittenSpan.CopyTo(frame.AsSpan(4));
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Read one framed message; returns null on a clean end of stream.</summary>
    public static async Task<JsonDocument?> ReadMessageAsync(Stream stream, CancellationToken ct = default)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false)) return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (len < 0 || len > MaxMessageBytes) throw new InvalidDataException($"Invalid message length {len}.");
        var body = new byte[len];
        if (!await ReadExactAsync(stream, body, ct).ConfigureAwait(false)) throw new EndOfStreamException("Connection closed mid-message.");
        return JsonDocument.Parse(body);
    }

    /// <summary>Parse UTF-8 JSON into a detached (cloned) element.</summary>
    public static JsonElement ParseElement(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8);
        return JsonElement.ParseValue(ref reader);
    }

    /// <summary>Parse JSON text into a detached element.</summary>
    public static JsonElement ParseElement(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>Build a detached element with a <see cref="Utf8JsonWriter"/>.</summary>
    public static JsonElement Build(Action<Utf8JsonWriter> write)
    {
        var buf = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buf)) write(w);
        return ParseElement(buf.WrittenSpan);
    }

    private static async Task<bool> ReadExactAsync(Stream s, Memory<byte> buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await s.ReadAsync(buffer[read..], ct).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0) return false;
                throw new EndOfStreamException("Connection closed mid-message.");
            }
            read += n;
        }
        return true;
    }
}
