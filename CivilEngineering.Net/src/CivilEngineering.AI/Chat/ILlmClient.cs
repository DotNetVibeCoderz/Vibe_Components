using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace CivilEngineering.AI.Chat;

/// <summary>
/// Provider-agnostic chat client. Implemented by the OpenAI-compatible, Anthropic and Gemini clients.
/// The shape (messages, options, tool definitions, streaming updates) deliberately mirrors
/// <c>Microsoft.Extensions.AI.IChatClient</c> and Semantic Kernel's <c>IChatCompletionService</c> so a thin adapter package can bridge to them.
/// </summary>
public interface ILlmClient
{
    /// <summary>Provider key: <c>anthropic</c>, <c>openai</c>, <c>azure-openai</c>, <c>ollama</c>, <c>gemini</c>, ...</summary>
    string Provider { get; }

    /// <summary>Default model id used when <see cref="ChatOptions.Model"/> is null.</summary>
    string Model { get; }

    /// <summary>Sends the conversation and returns the complete assistant response.</summary>
    Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Streams the assistant response; the last update carries the completed <see cref="ChatResponse"/>.</summary>
    IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>Convenience extensions for <see cref="ILlmClient"/>.</summary>
public static class LlmClientExtensions
{
    /// <summary>One-shot question: optional system prompt plus one user message; returns the answer text.</summary>
    public static async Task<string> AskAsync(this ILlmClient client, string prompt, string? systemPrompt = null, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var messages = new List<ChatMessage>(2);
        if (!string.IsNullOrEmpty(systemPrompt)) messages.Add(ChatMessage.System(systemPrompt));
        messages.Add(ChatMessage.User(prompt));
        var response = await client.CompleteAsync(messages, options, cancellationToken).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>Consumes a stream, invoking <paramref name="onText"/> per delta, and returns the completed response.</summary>
    public static async Task<ChatResponse> CollectAsync(this IAsyncEnumerable<ChatStreamUpdate> stream, Action<string>? onText = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ChatResponse? final = null;
        await foreach (var update in stream.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (update.TextDelta is { Length: > 0 } delta) onText?.Invoke(delta);
            if (update.Completed is not null) final = update.Completed;
        }
        return final ?? throw new LlmException("stream", "The stream ended without a completed response.");
    }
}

/// <summary>Small JSON helpers that avoid reflection-based serialisation (AOT/trimming safe).</summary>
public static class JsonText
{
    /// <summary>Builds a <see cref="JsonElement"/> by writing with a <see cref="Utf8JsonWriter"/>.</summary>
    public static JsonElement Build(Action<Utf8JsonWriter> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    /// <summary>Writes JSON with a <see cref="Utf8JsonWriter"/> and returns UTF-8 bytes.</summary>
    public static byte[] BuildBytes(Action<Utf8JsonWriter> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes JSON and returns it as a string.</summary>
    public static string BuildString(Action<Utf8JsonWriter> write) => Encoding.UTF8.GetString(BuildBytes(write));

    /// <summary>Parses JSON text into a detached <see cref="JsonElement"/>.</summary>
    public static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>A JSON string element holding <paramref name="value"/>.</summary>
    public static JsonElement StringElement(string value) => Build(w => w.WriteStringValue(value));

    /// <summary>An empty JSON object element.</summary>
    public static JsonElement EmptyObject() => Build(w => { w.WriteStartObject(); w.WriteEndObject(); });

    /// <summary>Quotes and escapes a string as a JSON string literal.</summary>
    public static string Quote(string value) => BuildString(w => w.WriteStringValue(value));
}

/// <summary>Reads Server-Sent Events (text/event-stream, WHATWG HTML §9.2) from a response stream.</summary>
public static class SseReader
{
    /// <summary>One dispatched event.</summary>
    /// <param name="Event">Event name (null when no <c>event:</c> field was given).</param>
    /// <param name="Data">Data lines joined with <c>\n</c>.</param>
    public readonly record struct SseEvent(string? Event, string Data);

    /// <summary>Enumerates events until the stream ends.</summary>
    public static async IAsyncEnumerable<SseEvent> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? eventName = null;
        var data = new StringBuilder();
        var hasData = false;
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null) break;
            if (line.Length == 0)
            {
                if (hasData) yield return new SseEvent(eventName, data.ToString());
                eventName = null;
                data.Clear();
                hasData = false;
                continue;
            }
            if (line[0] == ':') continue; // comment / keep-alive
            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? string.Empty : line[(colon + 1)..];
            if (value.Length > 0 && value[0] == ' ') value = value[1..];
            switch (field)
            {
                case "event":
                    eventName = value;
                    break;
                case "data":
                    if (hasData) data.Append('\n');
                    data.Append(value);
                    hasData = true;
                    break;
            }
        }
        if (hasData) yield return new SseEvent(eventName, data.ToString());
    }
}
