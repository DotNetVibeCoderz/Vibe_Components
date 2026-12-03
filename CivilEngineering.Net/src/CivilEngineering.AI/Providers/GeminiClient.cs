using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Providers;

/// <summary>Options for <see cref="GeminiClient"/>.</summary>
/// <param name="ApiKey">Gemini API key, sent as <c>x-goog-api-key</c>.</param>
public sealed record GeminiOptions(string ApiKey)
{
    /// <summary>Default model id.</summary>
    public string Model { get; init; } = "gemini-2.5-flash";

    /// <summary>API base URL including the version segment.</summary>
    public string BaseUrl { get; init; } = "https://generativelanguage.googleapis.com/v1beta";
}

/// <summary>
/// Google Gemini client over <c>models/{model}:generateContent</c> and <c>:streamGenerateContent?alt=sse</c>
/// (https://ai.google.dev/api/generate-content). Tools map to <c>tools[].functionDeclarations</c>, calls arrive as
/// <c>functionCall</c> parts and results go back as <c>functionResponse</c> parts. Model parts (including
/// <c>thoughtSignature</c>) are kept in <see cref="ChatMessage.ProviderContent"/> and replayed verbatim.
/// </summary>
public sealed class GeminiClient : HttpLlmClientBase
{
    /// <summary>Provider key.</summary>
    public const string ProviderKey = "gemini";

    private readonly GeminiOptions _options;

    /// <summary>Creates the client.</summary>
    public GeminiClient(GeminiOptions options, HttpClient? httpClient = null) : base(httpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ApiKey)) throw new ArgumentException("A Gemini API key is required.", nameof(options));
        _options = options;
    }

    /// <inheritdoc />
    public override string Provider => ProviderKey;

    /// <inheritdoc />
    public override string Model => _options.Model;

    /// <inheritdoc />
    protected override void ApplyHeaders(HttpRequestMessage request) =>
        request.Headers.TryAddWithoutValidation("x-goog-api-key", _options.ApiKey);

    private Uri EndpointFor(string model, bool stream) =>
        Combine(_options.BaseUrl, $"models/{Uri.EscapeDataString(model)}:" + (stream ? "streamGenerateContent?alt=sse" : "generateContent"));

    /// <inheritdoc />
    public override async Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var model = options?.Model ?? _options.Model;
        using var doc = await PostForJsonAsync(EndpointFor(model, false), BuildRequest(messages, options), cancellationToken).ConfigureAwait(false);
        var acc = new Accumulator();
        acc.Add(doc.RootElement);
        return acc.Build(model);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var model = options?.Model ?? _options.Model;
        using var response = await PostJsonAsync(EndpointFor(model, true), BuildRequest(messages, options), stream: true, cancellationToken).ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var acc = new Accumulator();
        await foreach (var sse in SseReader.ReadAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            using var doc = JsonDocument.Parse(sse.Data);
            if (doc.RootElement.TryGetProperty("error", out _))
                throw new LlmException(Provider, "Stream error: " + ExtractErrorMessage(sse.Data), responseBody: sse.Data);
            var delta = acc.Add(doc.RootElement);
            if (delta.Length > 0) yield return new ChatStreamUpdate(delta);
        }
        yield return new ChatStreamUpdate(null, acc.Build(model));
    }

    /// <summary>Maps a Gemini <c>finishReason</c>.</summary>
    public static ChatFinishReason MapFinishReason(string? reason) => reason switch
    {
        null or "STOP" => ChatFinishReason.Stop,
        "MAX_TOKENS" => ChatFinishReason.Length,
        "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII" or "IMAGE_SAFETY" => ChatFinishReason.ContentFilter,
        _ => ChatFinishReason.Other,
    };

    private sealed class Accumulator
    {
        private readonly StringBuilder _text = new();
        private readonly List<ToolCall> _calls = [];
        private readonly List<JsonElement> _parts = [];
        private string? _finish;
        private string? _block;
        private string? _model;
        private ChatUsage _usage;

        public string Add(JsonElement root)
        {
            var delta = new StringBuilder();
            _model = GetString(root, "modelVersion") ?? _model;
            if (root.TryGetProperty("usageMetadata", out var u))
                _usage = new ChatUsage(GetInt(u, "promptTokenCount"), GetInt(u, "candidatesTokenCount") + GetInt(u, "thoughtsTokenCount"));
            if (root.TryGetProperty("promptFeedback", out var pf) && GetString(pf, "blockReason") is { } br) _block = br;
            if (!root.TryGetProperty("candidates", out var cands) || cands.ValueKind != JsonValueKind.Array || cands.GetArrayLength() == 0)
                return string.Empty;
            var cand = cands[0];
            _finish = GetString(cand, "finishReason") ?? _finish;
            if (cand.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    _parts.Add(part.Clone());
                    var isThought = part.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True;
                    if (!isThought && GetString(part, "text") is { } t)
                    {
                        _text.Append(t);
                        delta.Append(t);
                    }
                    if (part.TryGetProperty("functionCall", out var fc))
                    {
                        var args = fc.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object ? a.Clone() : JsonText.EmptyObject();
                        var id = GetString(fc, "id") ?? $"call_{_calls.Count}";
                        _calls.Add(new ToolCall(id, GetString(fc, "name") ?? string.Empty, args));
                    }
                }
            }
            return delta.ToString();
        }

        public ChatResponse Build(string model)
        {
            var parts = JsonText.Build(w =>
            {
                w.WriteStartArray();
                foreach (var p in _parts) p.WriteTo(w);
                w.WriteEndArray();
            });
            var message = new ChatMessage(ChatRole.Assistant, _text.Length > 0 ? _text.ToString() : null)
            {
                ToolCalls = _calls.ToArray(),
                ProviderContent = new ProviderContent(ProviderKey, parts),
            };
            var reason = _block is not null ? ChatFinishReason.ContentFilter : MapFinishReason(_finish);
            if (_calls.Count > 0 && reason == ChatFinishReason.Stop) reason = ChatFinishReason.ToolCalls;
            return new ChatResponse(message, reason, _usage, _model ?? model)
            {
                RawFinishReason = _block ?? _finish,
                RefusalDetail = _block,
            };
        }
    }

    internal static byte[] BuildRequest(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(messages);
        options ??= new ChatOptions();
        return JsonText.BuildBytes(w =>
        {
            w.WriteStartObject();
            var system = new StringBuilder();
            foreach (var m in messages)
            {
                if (m.Role != ChatRole.System || string.IsNullOrEmpty(m.Text)) continue;
                if (system.Length > 0) system.Append("\n\n");
                system.Append(m.Text);
            }
            if (system.Length > 0)
            {
                w.WriteStartObject("systemInstruction");
                w.WriteStartArray("parts");
                w.WriteStartObject();
                w.WriteString("text", system.ToString());
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteStartArray("contents");
            for (var i = 0; i < messages.Count; i++)
            {
                var m = messages[i];
                switch (m.Role)
                {
                    case ChatRole.System:
                        continue;
                    case ChatRole.User:
                        w.WriteStartObject();
                        w.WriteString("role", "user");
                        w.WriteStartArray("parts");
                        w.WriteStartObject();
                        w.WriteString("text", m.Text ?? string.Empty);
                        w.WriteEndObject();
                        w.WriteEndArray();
                        w.WriteEndObject();
                        break;
                    case ChatRole.Assistant:
                        w.WriteStartObject();
                        w.WriteString("role", "model");
                        w.WritePropertyName("parts");
                        if (m.ProviderContent is { Provider: ProviderKey } raw)
                        {
                            raw.Content.WriteTo(w);
                        }
                        else
                        {
                            w.WriteStartArray();
                            if (!string.IsNullOrEmpty(m.Text))
                            {
                                w.WriteStartObject();
                                w.WriteString("text", m.Text);
                                w.WriteEndObject();
                            }
                            foreach (var c in m.ToolCalls)
                            {
                                w.WriteStartObject();
                                w.WriteStartObject("functionCall");
                                w.WriteString("name", c.Name);
                                w.WritePropertyName("args");
                                if (c.ArgumentsValid) c.Arguments.WriteTo(w); else { w.WriteStartObject(); w.WriteEndObject(); }
                                w.WriteEndObject();
                                w.WriteEndObject();
                            }
                            w.WriteEndArray();
                        }
                        w.WriteEndObject();
                        break;
                    case ChatRole.Tool:
                        w.WriteStartObject();
                        w.WriteString("role", "user");
                        w.WriteStartArray("parts");
                        while (i < messages.Count && messages[i].Role == ChatRole.Tool)
                        {
                            var r = messages[i];
                            w.WriteStartObject();
                            w.WriteStartObject("functionResponse");
                            w.WriteString("name", r.ToolName ?? string.Empty);
                            w.WritePropertyName("response");
                            WriteFunctionResponse(w, r);
                            w.WriteEndObject();
                            w.WriteEndObject();
                            i++;
                        }
                        i--;
                        w.WriteEndArray();
                        w.WriteEndObject();
                        break;
                }
            }
            w.WriteEndArray();

            if (options.Tools is { Count: > 0 } tools)
            {
                w.WriteStartArray("tools");
                w.WriteStartObject();
                w.WriteStartArray("functionDeclarations");
                foreach (var t in tools)
                {
                    w.WriteStartObject();
                    w.WriteString("name", t.Name);
                    w.WriteString("description", t.Description);
                    w.WritePropertyName("parameters");
                    WriteSanitisedSchema(w, t.ParametersSchema);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteStartObject("toolConfig");
                w.WriteStartObject("functionCallingConfig");
                w.WriteString("mode", options.ToolChoice switch
                {
                    ToolChoiceMode.None => "NONE",
                    ToolChoiceMode.Required => "ANY",
                    _ => "AUTO",
                });
                w.WriteEndObject();
                w.WriteEndObject();
            }

            if (options.MaxTokens is not null || options.Temperature is not null || options.TopP is not null || options.StopSequences is { Count: > 0 })
            {
                w.WriteStartObject("generationConfig");
                if (options.MaxTokens is { } max) w.WriteNumber("maxOutputTokens", max);
                if (options.Temperature is { } temp) w.WriteNumber("temperature", temp);
                if (options.TopP is { } topP) w.WriteNumber("topP", topP);
                if (options.StopSequences is { Count: > 0 } stops)
                {
                    w.WriteStartArray("stopSequences");
                    foreach (var s in stops) w.WriteStringValue(s);
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();
        });
    }

    private static void WriteFunctionResponse(Utf8JsonWriter w, ChatMessage r)
    {
        var text = r.Text ?? string.Empty;
        if (!r.IsError && text.Length > 0 && text[0] == '{')
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    doc.RootElement.WriteTo(w);
                    return;
                }
            }
            catch (JsonException)
            {
                // not an object: wrap below
            }
        }
        w.WriteStartObject();
        w.WriteString(r.IsError ? "error" : "result", text);
        w.WriteEndObject();
    }

    /// <summary>Writes a JSON Schema without keywords Gemini's OpenAPI-subset <c>parameters</c> rejects (<c>additionalProperties</c>, <c>$schema</c>, <c>$id</c>).</summary>
    internal static void WriteSanitisedSchema(Utf8JsonWriter w, JsonElement schema)
    {
        switch (schema.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var p in schema.EnumerateObject())
                {
                    if (p.NameEquals("additionalProperties") || p.NameEquals("$schema") || p.NameEquals("$id")) continue;
                    w.WritePropertyName(p.Name);
                    WriteSanitisedSchema(w, p.Value);
                }
                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var item in schema.EnumerateArray()) WriteSanitisedSchema(w, item);
                w.WriteEndArray();
                break;
            default:
                schema.WriteTo(w);
                break;
        }
    }
}
