using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Providers;

/// <summary>Options for <see cref="OpenAiCompatibleClient"/>. Use the factory methods for OpenAI, Azure OpenAI and Ollama.</summary>
public sealed record OpenAiCompatibleOptions
{
    /// <summary>Provider key reported by the client (<c>openai</c>, <c>azure-openai</c>, <c>ollama</c>, or any custom name).</summary>
    public string ProviderName { get; init; } = "openai";

    /// <summary>Base URL that ends before <c>/chat/completions</c>, e.g. <c>https://api.openai.com/v1</c>.</summary>
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";

    /// <summary>API key (Bearer token, or <c>api-key</c> header for Azure). Optional for local servers such as Ollama.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Default model id (for Azure, the deployment name).</summary>
    public string Model { get; init; } = "gpt-4o-mini";

    /// <summary>Azure OpenAI: when set, requests go to <c>{BaseUrl}/openai/deployments/{deployment}/chat/completions?api-version=...</c> with an <c>api-key</c> header.</summary>
    public string? AzureDeployment { get; init; }

    /// <summary>Azure OpenAI REST API version.</summary>
    public string AzureApiVersion { get; init; } = "2024-10-21";

    /// <summary>Name of the max-token field: <c>max_completion_tokens</c> (current OpenAI) or <c>max_tokens</c> (most compatible servers).</summary>
    public string MaxTokensField { get; init; } = "max_tokens";

    /// <summary>Extra headers sent with every request (e.g. <c>OpenAI-Organization</c>, router headers).</summary>
    public IReadOnlyDictionary<string, string>? ExtraHeaders { get; init; }

    /// <summary>OpenAI platform (https://platform.openai.com/docs/api-reference/chat).</summary>
    public static OpenAiCompatibleOptions OpenAI(string apiKey, string model = "gpt-4o-mini", string baseUrl = "https://api.openai.com/v1") =>
        new() { ProviderName = "openai", ApiKey = apiKey, Model = model, BaseUrl = baseUrl, MaxTokensField = "max_completion_tokens" };

    /// <summary>Azure OpenAI deployment (https://learn.microsoft.com/azure/ai-services/openai/reference).</summary>
    public static OpenAiCompatibleOptions Azure(string endpoint, string apiKey, string deployment, string apiVersion = "2024-10-21") =>
        new() { ProviderName = "azure-openai", BaseUrl = endpoint, ApiKey = apiKey, Model = deployment, AzureDeployment = deployment, AzureApiVersion = apiVersion, MaxTokensField = "max_completion_tokens" };

    /// <summary>Ollama's OpenAI-compatible endpoint (https://github.com/ollama/ollama/blob/main/docs/openai.md).</summary>
    public static OpenAiCompatibleOptions Ollama(string model = "llama3.1", string baseUrl = "http://localhost:11434") =>
        new() { ProviderName = "ollama", BaseUrl = baseUrl.TrimEnd('/').EndsWith("/v1", StringComparison.Ordinal) ? baseUrl : baseUrl.TrimEnd('/') + "/v1", Model = model };

    /// <summary>Any OpenAI-compatible endpoint (vLLM, LM Studio, OpenRouter, Groq, ...).</summary>
    public static OpenAiCompatibleOptions Compatible(string baseUrl, string model, string? apiKey = null, string providerName = "openai-compatible") =>
        new() { ProviderName = providerName, BaseUrl = baseUrl, Model = model, ApiKey = apiKey };
}

/// <summary>
/// Client for the OpenAI Chat Completions API (<c>POST /chat/completions</c>) and compatible servers:
/// OpenAI, Azure OpenAI, Ollama, vLLM, LM Studio and similar. Tools map to <c>tools[].function</c>;
/// tool results are sent as <c>role: "tool"</c> messages with <c>tool_call_id</c>.
/// </summary>
public sealed class OpenAiCompatibleClient : HttpLlmClientBase
{
    private readonly OpenAiCompatibleOptions _options;

    /// <summary>Creates the client.</summary>
    public OpenAiCompatibleClient(OpenAiCompatibleOptions options, HttpClient? httpClient = null) : base(httpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <inheritdoc />
    public override string Provider => _options.ProviderName;

    /// <inheritdoc />
    public override string Model => _options.Model;

    /// <summary>The resolved chat completions endpoint.</summary>
    public Uri Endpoint => _options.AzureDeployment is { } dep
        ? new Uri($"{_options.BaseUrl.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(dep)}/chat/completions?api-version={Uri.EscapeDataString(_options.AzureApiVersion)}")
        : Combine(_options.BaseUrl, "chat/completions");

    /// <inheritdoc />
    protected override void ApplyHeaders(HttpRequestMessage request)
    {
        if (!string.IsNullOrEmpty(_options.ApiKey))
        {
            if (_options.AzureDeployment is not null) request.Headers.TryAddWithoutValidation("api-key", _options.ApiKey);
            else request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _options.ApiKey);
        }
        if (_options.ExtraHeaders is { } extra)
            foreach (var (k, v) in extra) request.Headers.TryAddWithoutValidation(k, v);
    }

    /// <inheritdoc />
    public override async Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var body = BuildRequest(messages, options, stream: false);
        using var doc = await PostForJsonAsync(Endpoint, body, cancellationToken).ConfigureAwait(false);
        return ParseResponse(doc.RootElement, options);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var body = BuildRequest(messages, options, stream: true);
        using var response = await PostJsonAsync(Endpoint, body, stream: true, cancellationToken).ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var text = new StringBuilder();
        var calls = new SortedDictionary<int, (string Id, string Name, StringBuilder Args)>();
        string? finish = null;
        string model = options?.Model ?? _options.Model;
        ChatUsage usage = default;
        await foreach (var sse in SseReader.ReadAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            if (sse.Data == "[DONE]") break;
            using var doc = JsonDocument.Parse(sse.Data);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out _)) throw new LlmException(Provider, "Stream error: " + ExtractErrorMessage(sse.Data), responseBody: sse.Data);
            model = GetString(root, "model") ?? model;
            if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
                usage = new ChatUsage(GetInt(u, "prompt_tokens"), GetInt(u, "completion_tokens"));
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0) continue;
            var choice = choices[0];
            finish = GetString(choice, "finish_reason") ?? finish;
            if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object) continue;
            if (GetString(delta, "content") is { Length: > 0 } piece)
            {
                text.Append(piece);
                yield return new ChatStreamUpdate(piece);
            }
            if (delta.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
            {
                foreach (var tc in tcs.EnumerateArray())
                {
                    var index = GetInt(tc, "index");
                    if (!calls.TryGetValue(index, out var acc)) acc = (string.Empty, string.Empty, new StringBuilder());
                    var id = GetString(tc, "id");
                    var name = acc.Name;
                    if (tc.TryGetProperty("function", out var fn))
                    {
                        name = GetString(fn, "name") is { Length: > 0 } n ? n : name;
                        acc.Args.Append(GetString(fn, "arguments"));
                    }
                    calls[index] = (string.IsNullOrEmpty(id) ? acc.Id : id, name, acc.Args);
                }
            }
        }
        var toolCalls = new List<ToolCall>(calls.Count);
        foreach (var (index, c) in calls)
            toolCalls.Add(ToolCall.FromJsonText(string.IsNullOrEmpty(c.Id) ? $"call_{index}" : c.Id, c.Name, c.Args.ToString()));
        var message = new ChatMessage(ChatRole.Assistant, text.Length > 0 ? text.ToString() : null) { ToolCalls = toolCalls };
        var reason = MapFinishReason(finish);
        if (toolCalls.Count > 0 && reason == ChatFinishReason.Stop) reason = ChatFinishReason.ToolCalls;
        yield return new ChatStreamUpdate(null, new ChatResponse(message, reason, usage, model) { RawFinishReason = finish });
    }

    /// <summary>Maps an OpenAI <c>finish_reason</c>.</summary>
    public static ChatFinishReason MapFinishReason(string? reason) => reason switch
    {
        "stop" => ChatFinishReason.Stop,
        "length" => ChatFinishReason.Length,
        "tool_calls" or "function_call" => ChatFinishReason.ToolCalls,
        "content_filter" => ChatFinishReason.ContentFilter,
        null => ChatFinishReason.Stop,
        _ => ChatFinishReason.Other,
    };

    internal ChatResponse ParseResponse(JsonElement root, ChatOptions? options)
    {
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new LlmException(Provider, "Response has no choices.", responseBody: root.GetRawText());
        var choice = choices[0];
        var msg = choice.GetProperty("message");
        var calls = new List<ToolCall>();
        if (msg.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
        {
            foreach (var tc in tcs.EnumerateArray())
            {
                var fn = tc.GetProperty("function");
                string? args = null;
                if (fn.TryGetProperty("arguments", out var a))
                    args = a.ValueKind == JsonValueKind.String ? a.GetString() : a.GetRawText(); // Ollama may return an object
                calls.Add(ToolCall.FromJsonText(GetString(tc, "id") ?? $"call_{calls.Count}", GetString(fn, "name") ?? string.Empty, args));
            }
        }
        var refusal = GetString(msg, "refusal");
        var finish = GetString(choice, "finish_reason");
        var reason = refusal is not null ? ChatFinishReason.Refusal : MapFinishReason(finish);
        if (calls.Count > 0 && reason == ChatFinishReason.Stop) reason = ChatFinishReason.ToolCalls;
        var usage = root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object
            ? new ChatUsage(GetInt(u, "prompt_tokens"), GetInt(u, "completion_tokens"))
            : default;
        var message = new ChatMessage(ChatRole.Assistant, GetString(msg, "content") ?? refusal) { ToolCalls = calls };
        return new ChatResponse(message, reason, usage, GetString(root, "model") ?? options?.Model ?? _options.Model)
        {
            RawFinishReason = finish,
            RefusalDetail = refusal,
        };
    }

    internal byte[] BuildRequest(IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool stream)
    {
        ArgumentNullException.ThrowIfNull(messages);
        options ??= new ChatOptions();
        return JsonText.BuildBytes(w =>
        {
            w.WriteStartObject();
            w.WriteString("model", options.Model ?? _options.Model);
            w.WriteStartArray("messages");
            foreach (var m in messages) WriteMessage(w, m);
            w.WriteEndArray();
            if (options.MaxTokens is { } max) w.WriteNumber(_options.MaxTokensField, max);
            if (options.Temperature is { } temp) w.WriteNumber("temperature", temp);
            if (options.TopP is { } topP) w.WriteNumber("top_p", topP);
            if (options.StopSequences is { Count: > 0 } stops)
            {
                w.WriteStartArray("stop");
                foreach (var s in stops) w.WriteStringValue(s);
                w.WriteEndArray();
            }
            if (!string.IsNullOrEmpty(options.Effort)) w.WriteString("reasoning_effort", options.Effort);
            if (options.Tools is { Count: > 0 } tools)
            {
                w.WriteStartArray("tools");
                foreach (var t in tools)
                {
                    w.WriteStartObject();
                    w.WriteString("type", "function");
                    w.WriteStartObject("function");
                    w.WriteString("name", t.Name);
                    w.WriteString("description", t.Description);
                    w.WritePropertyName("parameters");
                    t.ParametersSchema.WriteTo(w);
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("tool_choice", options.ToolChoice switch
                {
                    ToolChoiceMode.None => "none",
                    ToolChoiceMode.Required => "required",
                    _ => "auto",
                });
            }
            if (stream)
            {
                w.WriteBoolean("stream", true);
                w.WriteStartObject("stream_options");
                w.WriteBoolean("include_usage", true);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        });
    }

    private static void WriteMessage(Utf8JsonWriter w, ChatMessage m)
    {
        w.WriteStartObject();
        switch (m.Role)
        {
            case ChatRole.System:
                w.WriteString("role", "system");
                w.WriteString("content", m.Text ?? string.Empty);
                break;
            case ChatRole.User:
                w.WriteString("role", "user");
                w.WriteString("content", m.Text ?? string.Empty);
                break;
            case ChatRole.Assistant:
                w.WriteString("role", "assistant");
                if (m.Text is null) w.WriteNull("content"); else w.WriteString("content", m.Text);
                if (m.ToolCalls.Count > 0)
                {
                    w.WriteStartArray("tool_calls");
                    foreach (var c in m.ToolCalls)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", c.Id);
                        w.WriteString("type", "function");
                        w.WriteStartObject("function");
                        w.WriteString("name", c.Name);
                        w.WriteString("arguments", c.ArgumentsValid ? c.Arguments.GetRawText() : "{}");
                        w.WriteEndObject();
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                break;
            case ChatRole.Tool:
                w.WriteString("role", "tool");
                w.WriteString("tool_call_id", m.ToolCallId ?? string.Empty);
                w.WriteString("content", m.IsError ? "ERROR: " + m.Text : m.Text ?? string.Empty);
                break;
        }
        w.WriteEndObject();
    }
}
