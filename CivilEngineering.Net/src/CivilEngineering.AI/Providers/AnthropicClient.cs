using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Providers;

/// <summary>Current Claude model ids.</summary>
public static class AnthropicModels
{
    /// <summary>Claude Sonnet 5.5.</summary>
    public const string Sonnet = "claude-sonnet-5-5";
    /// <summary>Claude Opus 5.5, the default for this framework.</summary>
    public const string Opus = "claude-opus-5-5";
    /// <summary>Claude Haiku 5.5.</summary>
    public const string Haiku = "claude-haiku-5-5";
}

/// <summary>Options for <see cref="AnthropicClient"/>.</summary>
/// <param name="ApiKey">Anthropic API key, sent as <c>x-api-key</c>.</param>
public sealed record AnthropicOptions(string ApiKey)
{
    /// <summary>Default model id.</summary>
    public string Model { get; init; } = AnthropicModels.Opus;

    /// <summary>API base URL (without <c>/v1</c>).</summary>
    public string BaseUrl { get; init; } = "https://api.anthropic.com";

    /// <summary>The <c>anthropic-version</c> header. From <c>2026-10-21</c> the API rejects <c>temperature</c>/<c>top_p</c>, so they are not sent.</summary>
    public string ApiVersion { get; init; } = "2026-10-21";

    /// <summary>Workspace id sent as <c>anthropic-workspace-id</c>. Needed only for API keys that are not scoped to one workspace.</summary>
    public string? WorkspaceId { get; init; }

    /// <summary>Default <c>max_tokens</c> when <see cref="ChatOptions.MaxTokens"/> is null.</summary>
    public int DefaultMaxTokens { get; init; } = 16000;

    /// <summary>Optional <c>anthropic-beta</c> flags.</summary>
    public IReadOnlyList<string> Betas { get; init; } = [];
}

/// <summary>
/// Claude client over the Anthropic Messages API (<c>POST /v1/messages</c>, https://platform.claude.com/docs/en/api/messages).
/// Maps tools to <c>tools[].input_schema</c>, tool calls to <c>tool_use</c> blocks and tool results to <c>tool_result</c> blocks
/// grouped into a single user message. Assistant content (including <c>thinking</c> blocks) is kept verbatim in
/// <see cref="ChatMessage.ProviderContent"/> and replayed unchanged on later turns, as the API requires for tool loops.
/// </summary>
public sealed class AnthropicClient : HttpLlmClientBase
{
    /// <summary>Provider key.</summary>
    public const string ProviderKey = "anthropic";

    private readonly AnthropicOptions _options;

    /// <summary>Creates the client.</summary>
    public AnthropicClient(AnthropicOptions options, HttpClient? httpClient = null) : base(httpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ApiKey)) throw new ArgumentException("An Anthropic API key is required.", nameof(options));
        _options = options;
    }

    /// <inheritdoc />
    public override string Provider => ProviderKey;

    /// <inheritdoc />
    public override string Model => _options.Model;

    private Uri Endpoint => Combine(_options.BaseUrl, "v1/messages");

    /// <inheritdoc />
    protected override void ApplyHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("x-api-key", _options.ApiKey);
        request.Headers.TryAddWithoutValidation("anthropic-version", _options.ApiVersion);
        if (!string.IsNullOrWhiteSpace(_options.WorkspaceId)) request.Headers.TryAddWithoutValidation("anthropic-workspace-id", _options.WorkspaceId);
        if (_options.Betas.Count > 0) request.Headers.TryAddWithoutValidation("anthropic-beta", string.Join(',', _options.Betas));
    }

    /// <inheritdoc />
    public override async Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var body = BuildRequest(messages, options, stream: false);
        using var doc = await PostForJsonAsync(Endpoint, body, cancellationToken).ConfigureAwait(false);
        return ParseResponse(doc.RootElement);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var body = BuildRequest(messages, options, stream: true);
        using var response = await PostJsonAsync(Endpoint, body, stream: true, cancellationToken).ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var blocks = new List<StreamBlock>();
        string model = options?.Model ?? _options.Model;
        string? stopReason = null;
        string? refusal = null;
        int input = 0, output = 0;
        await foreach (var sse in SseReader.ReadAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            using var doc = JsonDocument.Parse(sse.Data);
            var root = doc.RootElement;
            var type = GetString(root, "type") ?? sse.Event;
            switch (type)
            {
                case "message_start":
                    if (root.TryGetProperty("message", out var msg))
                    {
                        model = GetString(msg, "model") ?? model;
                        if (msg.TryGetProperty("usage", out var u0)) { input = GetInt(u0, "input_tokens"); output = GetInt(u0, "output_tokens"); }
                    }
                    break;
                case "content_block_start":
                {
                    var index = GetInt(root, "index");
                    var cb = root.GetProperty("content_block");
                    while (blocks.Count <= index) blocks.Add(new StreamBlock());
                    var block = blocks[index];
                    block.Type = GetString(cb, "type") ?? "text";
                    block.Start = cb.Clone();
                    block.Id = GetString(cb, "id");
                    block.Name = GetString(cb, "name");
                    if (block.Type == "text" && GetString(cb, "text") is { Length: > 0 } t0)
                    {
                        block.Text.Append(t0);
                        yield return new ChatStreamUpdate(t0);
                    }
                    if (block.Type == "thinking") { block.Text.Append(GetString(cb, "thinking")); block.Signature = GetString(cb, "signature"); }
                    break;
                }
                case "content_block_delta":
                {
                    var index = GetInt(root, "index");
                    if (index >= blocks.Count) break;
                    var block = blocks[index];
                    var delta = root.GetProperty("delta");
                    switch (GetString(delta, "type"))
                    {
                        case "text_delta":
                            var t = GetString(delta, "text") ?? string.Empty;
                            block.Text.Append(t);
                            if (t.Length > 0) yield return new ChatStreamUpdate(t);
                            break;
                        case "input_json_delta":
                            block.Json.Append(GetString(delta, "partial_json"));
                            break;
                        case "thinking_delta":
                            block.Text.Append(GetString(delta, "thinking"));
                            break;
                        case "signature_delta":
                            block.Signature = (block.Signature ?? string.Empty) + GetString(delta, "signature");
                            break;
                    }
                    break;
                }
                case "message_delta":
                    if (root.TryGetProperty("delta", out var md))
                    {
                        stopReason = GetString(md, "stop_reason") ?? stopReason;
                        if (md.TryGetProperty("stop_details", out var sd) && sd.ValueKind == JsonValueKind.Object)
                            refusal = GetString(sd, "category") ?? GetString(sd, "explanation");
                    }
                    if (root.TryGetProperty("usage", out var mu))
                    {
                        var o = GetInt(mu, "output_tokens");
                        if (o > 0) output = o;
                        var i = GetInt(mu, "input_tokens");
                        if (i > 0) input = i;
                    }
                    break;
                case "error":
                    var errMsg = root.TryGetProperty("error", out var err) ? GetString(err, "message") : null;
                    throw new LlmException(Provider, "Stream error: " + (errMsg ?? sse.Data), responseBody: sse.Data);
            }
        }

        // Rebuild the content array exactly as the non-streaming API would have returned it.
        var toolCalls = new List<ToolCall>();
        var text = new StringBuilder();
        var content = JsonText.Build(w =>
        {
            w.WriteStartArray();
            foreach (var b in blocks)
            {
                switch (b.Type)
                {
                    case "text":
                        w.WriteStartObject();
                        w.WriteString("type", "text");
                        w.WriteString("text", b.Text.ToString());
                        w.WriteEndObject();
                        text.Append(b.Text);
                        break;
                    case "tool_use":
                    case "server_tool_use":
                        var call = ToolCall.FromJsonText(b.Id ?? string.Empty, b.Name ?? string.Empty, b.Json.ToString());
                        w.WriteStartObject();
                        w.WriteString("type", b.Type);
                        w.WriteString("id", b.Id);
                        w.WriteString("name", b.Name);
                        w.WritePropertyName("input");
                        if (call.ArgumentsValid) call.Arguments.WriteTo(w); else { w.WriteStartObject(); w.WriteEndObject(); }
                        w.WriteEndObject();
                        if (b.Type == "tool_use") toolCalls.Add(call);
                        break;
                    case "thinking":
                        w.WriteStartObject();
                        w.WriteString("type", "thinking");
                        w.WriteString("thinking", b.Text.ToString());
                        if (b.Signature is not null) w.WriteString("signature", b.Signature);
                        w.WriteEndObject();
                        break;
                    default:
                        b.Start.WriteTo(w);
                        break;
                }
            }
            w.WriteEndArray();
        });
        var message = new ChatMessage(ChatRole.Assistant, text.Length > 0 ? text.ToString() : null)
        {
            ToolCalls = toolCalls,
            ProviderContent = new ProviderContent(ProviderKey, content),
        };
        yield return new ChatStreamUpdate(null, new ChatResponse(message, MapStopReason(stopReason), new ChatUsage(input, output), model)
        {
            RawFinishReason = stopReason,
            RefusalDetail = refusal,
        });
    }

    private sealed class StreamBlock
    {
        public string Type = "text";
        public string? Id;
        public string? Name;
        public string? Signature;
        public JsonElement Start;
        public readonly StringBuilder Text = new();
        public readonly StringBuilder Json = new();
    }

    /// <summary>Maps an Anthropic <c>stop_reason</c> to <see cref="ChatFinishReason"/>.</summary>
    public static ChatFinishReason MapStopReason(string? stopReason) => stopReason switch
    {
        "end_turn" or "stop_sequence" => ChatFinishReason.Stop,
        "max_tokens" or "model_context_window_exceeded" => ChatFinishReason.Length,
        "tool_use" => ChatFinishReason.ToolCalls,
        "refusal" => ChatFinishReason.Refusal,
        _ => ChatFinishReason.Other,
    };

    internal ChatResponse ParseResponse(JsonElement root)
    {
        var text = new StringBuilder();
        var calls = new List<ToolCall>();
        JsonElement content = default;
        if (root.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array)
        {
            content = c.Clone();
            foreach (var block in c.EnumerateArray())
            {
                switch (GetString(block, "type"))
                {
                    case "text":
                        text.Append(GetString(block, "text"));
                        break;
                    case "tool_use":
                        var input = block.TryGetProperty("input", out var inp) && inp.ValueKind == JsonValueKind.Object ? inp.Clone() : JsonText.EmptyObject();
                        calls.Add(new ToolCall(GetString(block, "id") ?? string.Empty, GetString(block, "name") ?? string.Empty, input));
                        break;
                }
            }
        }
        var stop = GetString(root, "stop_reason");
        string? refusal = null;
        if (root.TryGetProperty("stop_details", out var sd) && sd.ValueKind == JsonValueKind.Object)
            refusal = GetString(sd, "category") ?? GetString(sd, "explanation");
        var usage = root.TryGetProperty("usage", out var u) ? new ChatUsage(GetInt(u, "input_tokens"), GetInt(u, "output_tokens")) : default;
        var message = new ChatMessage(ChatRole.Assistant, text.Length > 0 ? text.ToString() : null)
        {
            ToolCalls = calls,
            ProviderContent = content.ValueKind == JsonValueKind.Array ? new ProviderContent(ProviderKey, content) : null,
        };
        return new ChatResponse(message, MapStopReason(stop), usage, GetString(root, "model") ?? _options.Model)
        {
            RawFinishReason = stop,
            RefusalDetail = refusal,
        };
    }

    internal byte[] BuildRequest(IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool stream)
    {
        ArgumentNullException.ThrowIfNull(messages);
        options ??= new ChatOptions();
        var samplingAllowed = string.CompareOrdinal(_options.ApiVersion, "2026-10-21") < 0;
        return JsonText.BuildBytes(w =>
        {
            w.WriteStartObject();
            w.WriteString("model", options.Model ?? _options.Model);
            w.WriteNumber("max_tokens", options.MaxTokens ?? _options.DefaultMaxTokens);

            var system = new StringBuilder();
            foreach (var m in messages)
            {
                if (m.Role != ChatRole.System || string.IsNullOrEmpty(m.Text)) continue;
                if (system.Length > 0) system.Append("\n\n");
                system.Append(m.Text);
            }
            if (system.Length > 0) w.WriteString("system", system.ToString());

            w.WriteStartArray("messages");
            WriteMessages(w, messages);
            w.WriteEndArray();

            if (options.Tools is { Count: > 0 } tools)
            {
                w.WriteStartArray("tools");
                foreach (var t in tools)
                {
                    w.WriteStartObject();
                    w.WriteString("name", t.Name);
                    w.WriteString("description", t.Description);
                    w.WritePropertyName("input_schema");
                    t.ParametersSchema.WriteTo(w);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartObject("tool_choice");
                w.WriteString("type", options.ToolChoice == ToolChoiceMode.None ? "none" : "auto");
                w.WriteEndObject();
            }
            if (options.StopSequences is { Count: > 0 } stops)
            {
                w.WriteStartArray("stop_sequences");
                foreach (var s in stops) w.WriteStringValue(s);
                w.WriteEndArray();
            }
            if (samplingAllowed)
            {
                if (options.Temperature is { } temp) w.WriteNumber("temperature", temp);
                if (options.TopP is { } topP) w.WriteNumber("top_p", topP);
            }
            if (!string.IsNullOrEmpty(options.Effort))
            {
                w.WriteStartObject("output_config");
                w.WriteString("effort", options.Effort);
                w.WriteEndObject();
            }
            if (stream) w.WriteBoolean("stream", true);
            w.WriteEndObject();
        });
    }

    private static void WriteMessages(Utf8JsonWriter w, IReadOnlyList<ChatMessage> messages)
    {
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
                    w.WriteString("content", m.Text ?? string.Empty);
                    w.WriteEndObject();
                    break;
                case ChatRole.Assistant:
                    w.WriteStartObject();
                    w.WriteString("role", "assistant");
                    w.WritePropertyName("content");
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
                            w.WriteString("type", "text");
                            w.WriteString("text", m.Text);
                            w.WriteEndObject();
                        }
                        foreach (var call in m.ToolCalls)
                        {
                            w.WriteStartObject();
                            w.WriteString("type", "tool_use");
                            w.WriteString("id", call.Id);
                            w.WriteString("name", call.Name);
                            w.WritePropertyName("input");
                            if (call.ArgumentsValid) call.Arguments.WriteTo(w); else { w.WriteStartObject(); w.WriteEndObject(); }
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                    }
                    w.WriteEndObject();
                    break;
                case ChatRole.Tool:
                    // All consecutive tool results go back in ONE user message (keeps parallel tool use working).
                    w.WriteStartObject();
                    w.WriteString("role", "user");
                    w.WriteStartArray("content");
                    while (i < messages.Count && messages[i].Role == ChatRole.Tool)
                    {
                        var r = messages[i];
                        w.WriteStartObject();
                        w.WriteString("type", "tool_result");
                        w.WriteString("tool_use_id", r.ToolCallId ?? string.Empty);
                        w.WriteString("content", r.Text ?? string.Empty);
                        if (r.IsError) w.WriteBoolean("is_error", true);
                        w.WriteEndObject();
                        i++;
                    }
                    i--;
                    w.WriteEndArray();
                    w.WriteEndObject();
                    break;
            }
        }
    }
}
