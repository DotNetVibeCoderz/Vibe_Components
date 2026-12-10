using System.Buffers;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace OilGas.AI.Llm;

/// <summary>
/// Settings for an OpenAI-compatible Chat Completions endpoint (OpenAI, Azure OpenAI-compatible gateways, OpenRouter,
/// Ollama, vLLM, LM Studio, ...). Keys are never hard-coded: pass them explicitly or use <see cref="FromEnvironment"/>.
/// </summary>
public sealed record LlmOptions
{
    public const string ApiKeyVariable = "OILGAS_LLM_API_KEY";
    public const string BaseUrlVariable = "OILGAS_LLM_BASE_URL";
    public const string ModelVariable = "OILGAS_LLM_MODEL";

    public string BaseUrl { get; init; } = "https://api.openai.com/v1";
    public string Model { get; init; } = "gpt-4o-mini";
    public string? ApiKey { get; init; }
    public double? Temperature { get; init; } = 0.2;
    public int? MaxTokens { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>True for Azure OpenAI endpoints (base URL like <c>https://name.openai.azure.com/openai/v1</c>).</summary>
    public bool IsAzure => BaseUrl.Contains(".azure.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for reasoning models (gpt-5*, o1, o3, o4) that do not accept a custom temperature.</summary>
    public bool IsReasoningModel =>
        Model.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase) ||
        Model.StartsWith("o1", StringComparison.OrdinalIgnoreCase) ||
        Model.StartsWith("o3", StringComparison.OrdinalIgnoreCase) ||
        Model.StartsWith("o4", StringComparison.OrdinalIgnoreCase);

    /// <summary>Read <c>OILGAS_LLM_API_KEY</c>, <c>OILGAS_LLM_BASE_URL</c> and <c>OILGAS_LLM_MODEL</c> (unset values keep defaults).</summary>
    public static LlmOptions FromEnvironment()
    {
        var o = new LlmOptions { ApiKey = Environment.GetEnvironmentVariable(ApiKeyVariable) };
        var url = Environment.GetEnvironmentVariable(BaseUrlVariable);
        var model = Environment.GetEnvironmentVariable(ModelVariable);
        if (!string.IsNullOrWhiteSpace(url)) o = o with { BaseUrl = url };
        if (!string.IsNullOrWhiteSpace(model)) o = o with { Model = model };
        return o;
    }
}

public enum ChatRole : byte { System, User, Assistant, Tool }

/// <summary>A tool invocation requested by the model.</summary>
public sealed record ToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>A chat message.</summary>
public sealed record ChatMessage(ChatRole Role, string? Content, IReadOnlyList<ToolCall>? ToolCalls = null, string? ToolCallId = null)
{
    public static ChatMessage System(string content) => new(ChatRole.System, content);
    public static ChatMessage User(string content) => new(ChatRole.User, content);
    public static ChatMessage Assistant(string content) => new(ChatRole.Assistant, content);
    public static ChatMessage Tool(string toolCallId, string content) => new(ChatRole.Tool, content, null, toolCallId);
}

public sealed record ChatUsage(int PromptTokens, int CompletionTokens, int TotalTokens);

public sealed record ChatCompletion(ChatMessage Message, string? FinishReason, ChatUsage? Usage, string? Model);

/// <summary>A C# function exposed to the model. <paramref name="ParametersSchemaJson"/> is a JSON Schema object.</summary>
public sealed record CopilotTool(string Name, string Description, string ParametersSchemaJson, Func<JsonElement, string> Handler);

/// <summary>Registry of callable tools.</summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, CopilotTool> _tools = new(StringComparer.Ordinal);

    public IReadOnlyList<CopilotTool> Tools => [.. _tools.Values];
    public int Count => _tools.Count;

    public ToolRegistry Register(CopilotTool tool)
    {
        using (JsonDocument.Parse(tool.ParametersSchemaJson)) { } // validate schema JSON
        _tools[tool.Name] = tool;
        return this;
    }

    public ToolRegistry Register(string name, string description, string parametersSchemaJson, Func<JsonElement, string> handler) =>
        Register(new CopilotTool(name, description, parametersSchemaJson, handler));

    public bool TryGet(string name, out CopilotTool tool) => _tools.TryGetValue(name, out tool!);

    /// <summary>Invoke a tool with JSON arguments; errors are returned as <c>{"error": "..."}</c> so the model can recover.</summary>
    public string Invoke(string name, string argumentsJson)
    {
        if (!_tools.TryGetValue(name, out var tool)) return ErrorJson($"Unknown tool '{name}'.");
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            return tool.Handler(doc.RootElement);
        }
        catch (Exception ex) { return ErrorJson(ex.Message); }
    }

    internal static string ErrorJson(string message)
    {
        var buf = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buf)) { w.WriteStartObject(); w.WriteString("error", message); w.WriteEndObject(); }
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }
}

/// <summary>
/// Minimal AOT-friendly client for OpenAI-compatible <c>/chat/completions</c> (Utf8JsonWriter + JsonDocument;
/// tool calling and SSE streaming).
/// </summary>
public sealed class OpenAiChatClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public OpenAiChatClient(LlmOptions options, HttpClient? httpClient = null)
    {
        Options = options;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = options.Timeout };
    }

    public LlmOptions Options { get; }
    public Uri Endpoint => new(Options.BaseUrl.TrimEnd('/') + "/chat/completions");

    /// <summary>Serialize a chat request body.</summary>
    public static byte[] BuildRequestJson(LlmOptions o, IReadOnlyList<ChatMessage> messages, IReadOnlyList<CopilotTool>? tools, bool stream)
    {
        var buf = new ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buf))
        {
            w.WriteStartObject();
            w.WriteString("model", o.Model);
            w.WriteStartArray("messages");
            foreach (var m in messages)
            {
                w.WriteStartObject();
                w.WriteString("role", m.Role switch { ChatRole.System => "system", ChatRole.User => "user", ChatRole.Assistant => "assistant", _ => "tool" });
                if (m.Content is null) w.WriteNull("content"); else w.WriteString("content", m.Content);
                if (m.ToolCallId is not null) w.WriteString("tool_call_id", m.ToolCallId);
                if (m.ToolCalls is { Count: > 0 })
                {
                    w.WriteStartArray("tool_calls");
                    foreach (var tc in m.ToolCalls)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", tc.Id);
                        w.WriteString("type", "function");
                        w.WriteStartObject("function");
                        w.WriteString("name", tc.Name);
                        w.WriteString("arguments", tc.ArgumentsJson);
                        w.WriteEndObject();
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            // Reasoning models (gpt-5*, o1/o3/o4) reject a custom temperature and use max_completion_tokens.
            bool reasoning = o.IsReasoningModel;
            if (!reasoning && o.Temperature is { } t) w.WriteNumber("temperature", t);
            if (o.MaxTokens is { } mt) w.WriteNumber(reasoning ? "max_completion_tokens" : "max_tokens", mt);
            if (tools is { Count: > 0 })
            {
                w.WriteStartArray("tools");
                foreach (var tool in tools)
                {
                    w.WriteStartObject();
                    w.WriteString("type", "function");
                    w.WriteStartObject("function");
                    w.WriteString("name", tool.Name);
                    w.WriteString("description", tool.Description);
                    w.WritePropertyName("parameters");
                    w.WriteRawValue(tool.ParametersSchemaJson);
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            if (stream) w.WriteBoolean("stream", true);
            w.WriteEndObject();
        }
        return buf.WrittenSpan.ToArray();
    }

    /// <summary>Parse a (non-streaming) completion response body.</summary>
    public static ChatCompletion ParseResponse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err))
            throw new HttpRequestException("LLM error: " + (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var em) ? em.GetString() : err.ToString()));
        var choice = root.GetProperty("choices")[0];
        var msg = choice.GetProperty("message");
        string? content = msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        List<ToolCall>? calls = null;
        if (msg.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
        {
            calls = [];
            foreach (var tc in tcs.EnumerateArray())
            {
                var f = tc.GetProperty("function");
                var args = f.TryGetProperty("arguments", out var a) ? (a.ValueKind == JsonValueKind.String ? a.GetString() ?? "{}" : a.GetRawText()) : "{}";
                calls.Add(new ToolCall(tc.TryGetProperty("id", out var id) ? id.GetString() ?? "" : Guid.NewGuid().ToString("N"), f.GetProperty("name").GetString() ?? "", args));
            }
        }
        ChatUsage? usage = null;
        if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
            usage = new ChatUsage(Int(u, "prompt_tokens"), Int(u, "completion_tokens"), Int(u, "total_tokens"));
        string? finish = choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String ? fr.GetString() : null;
        string? model = root.TryGetProperty("model", out var mo) && mo.ValueKind == JsonValueKind.String ? mo.GetString() : null;
        return new ChatCompletion(new ChatMessage(ChatRole.Assistant, content, calls), finish, usage, model);
    }

    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;

    private HttpRequestMessage CreateRequest(byte[] body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new ByteArrayContent(body) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (!string.IsNullOrEmpty(Options.ApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Options.ApiKey);
            // Azure OpenAI (…openai.azure.com/openai/v1) authenticates API keys with the api-key header.
            if (Options.IsAzure) req.Headers.TryAddWithoutValidation("api-key", Options.ApiKey);
        }
        return req;
    }

    /// <summary>Request a completion (optionally offering tools).</summary>
    public async Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<CopilotTool>? tools = null, CancellationToken ct = default)
    {
        using var req = CreateRequest(BuildRequestJson(Options, messages, tools, false));
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"LLM request failed ({(int)resp.StatusCode}): {Encoding.UTF8.GetString(bytes)}", null, resp.StatusCode);
        return ParseResponse(bytes);
    }

    /// <summary>Stream content deltas (server-sent events).</summary>
    public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatMessage> messages, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var req = CreateRequest(BuildRequestJson(Options, messages, null, true));
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"LLM request failed ({(int)resp.StatusCode}): {await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)}", null, resp.StatusCode);
        using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? line;
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line.AsSpan(5).Trim();
            if (data.SequenceEqual("[DONE]")) yield break;
            string? delta = null;
            using (var doc = JsonDocument.Parse(data.ToString()))
            {
                if (doc.RootElement.TryGetProperty("choices", out var ch) && ch.GetArrayLength() > 0
                    && ch[0].TryGetProperty("delta", out var d) && d.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                    delta = c.GetString();
            }
            if (!string.IsNullOrEmpty(delta)) yield return delta;
        }
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

/// <summary>
/// Petroleum-engineering copilot: keeps a conversation, sends it to an OpenAI-compatible model with a domain system
/// prompt, executes requested tool calls against registered C# functions and loops until a final answer.
/// </summary>
public sealed class OilGasCopilot
{
    public const string DefaultSystemPrompt =
        "You are OilGas Copilot, an expert petroleum engineering assistant (reservoir, drilling, production, " +
        "facilities, pipelines, SCADA, reliability and HSE). Answer concisely and quantitatively, state units " +
        "(oilfield units unless asked otherwise), show key equations and assumptions, and flag safety-critical " +
        "issues. You have calibrated OilGas.Net engineering models available as tools. Whenever the user supplies the " +
        "required inputs of a tool, call that tool first (convert units to the tool's units, e.g. ksi to psi) and base " +
        "your answer on its result; do not ask for optional inputs the tool does not require. If a required input is " +
        "missing, state a clearly labelled assumption. Never invent measured data.";

    private readonly List<ChatMessage> _history = [];

    public OilGasCopilot(OpenAiChatClient client, ToolRegistry? tools = null, string? systemPrompt = null)
    {
        Client = client;
        Tools = tools ?? new ToolRegistry();
        SystemPrompt = systemPrompt ?? DefaultSystemPrompt;
        Reset();
    }

    public OpenAiChatClient Client { get; }
    public ToolRegistry Tools { get; }
    public string SystemPrompt { get; }
    public int MaxToolRounds { get; init; } = 5;
    public IReadOnlyList<ChatMessage> History => _history;
    public ChatUsage? LastUsage { get; private set; }

    /// <summary>Raised after each tool execution (call, result JSON).</summary>
    public event Action<ToolCall, string>? ToolInvoked;

    /// <summary>Create a copilot configured from environment variables (see <see cref="LlmOptions.FromEnvironment"/>).</summary>
    public static OilGasCopilot FromEnvironment(ToolRegistry? tools = null, HttpClient? http = null) =>
        new(new OpenAiChatClient(LlmOptions.FromEnvironment(), http), tools);

    public void Reset()
    {
        _history.Clear();
        _history.Add(ChatMessage.System(SystemPrompt));
    }

    /// <summary>Ask a question; tool calls are executed automatically. Returns the final assistant text.</summary>
    public async Task<string> AskAsync(string question, CancellationToken ct = default)
    {
        _history.Add(ChatMessage.User(question));
        var tools = Tools.Count > 0 ? Tools.Tools : null;
        for (int round = 0; round <= MaxToolRounds; round++)
        {
            var completion = await Client.CompleteAsync(_history, round < MaxToolRounds ? tools : null, ct).ConfigureAwait(false);
            LastUsage = completion.Usage;
            var msg = completion.Message;
            _history.Add(msg);
            if (msg.ToolCalls is not { Count: > 0 }) return msg.Content ?? "";
            foreach (var call in msg.ToolCalls)
            {
                var result = Tools.Invoke(call.Name, call.ArgumentsJson);
                ToolInvoked?.Invoke(call, result);
                _history.Add(ChatMessage.Tool(call.Id, result));
            }
        }
        return _history[^1].Content ?? "";
    }

    /// <summary>Streamed answer (no tool calling); the full answer is appended to the history at the end.</summary>
    public async IAsyncEnumerable<string> AskStreamingAsync(string question, [EnumeratorCancellation] CancellationToken ct = default)
    {
        _history.Add(ChatMessage.User(question));
        var sb = new StringBuilder();
        await foreach (var d in Client.StreamAsync(_history, ct).ConfigureAwait(false))
        {
            sb.Append(d);
            yield return d;
        }
        _history.Add(ChatMessage.Assistant(sb.ToString()));
    }
}

/// <summary>Hugging Face Inference API client (text generation and feature extraction). Token from parameter or <c>HF_TOKEN</c>.</summary>
public sealed class HuggingFaceClient : IDisposable
{
    public const string TokenVariable = "HF_TOKEN";
    public const string DefaultBaseUrl = "https://router.huggingface.co/hf-inference/models/";

    private readonly HttpClient _http;
    private readonly bool _owns;

    public HuggingFaceClient(string? token = null, HttpClient? httpClient = null, string baseUrl = DefaultBaseUrl)
    {
        Token = token ?? Environment.GetEnvironmentVariable(TokenVariable);
        BaseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        _owns = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    }

    public string? Token { get; }
    public string BaseUrl { get; }

    private async Task<byte[]> PostAsync(string model, byte[] body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + model) { Content = new ByteArrayContent(body) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (!string.IsNullOrEmpty(Token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"Hugging Face request failed ({(int)resp.StatusCode}): {Encoding.UTF8.GetString(bytes)}", null, resp.StatusCode);
        return bytes;
    }

    private static byte[] Body(Action<Utf8JsonWriter> write)
    {
        var buf = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buf)) write(w);
        return buf.WrittenSpan.ToArray();
    }

    /// <summary>Text generation; returns the generated text (without the prompt).</summary>
    public async Task<string> TextGenerationAsync(string model, string prompt, int maxNewTokens = 200, double temperature = 0.7, CancellationToken ct = default)
    {
        var body = Body(w =>
        {
            w.WriteStartObject();
            w.WriteString("inputs", prompt);
            w.WriteStartObject("parameters");
            w.WriteNumber("max_new_tokens", maxNewTokens);
            w.WriteNumber("temperature", temperature);
            w.WriteBoolean("return_full_text", false);
            w.WriteEndObject();
            w.WriteEndObject();
        });
        var bytes = await PostAsync(model, body, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        var item = root.ValueKind == JsonValueKind.Array ? root[0] : root;
        return item.TryGetProperty("generated_text", out var g) ? g.GetString() ?? "" : root.GetRawText();
    }

    /// <summary>Sentence embedding via feature extraction (token embeddings are mean-pooled).</summary>
    public async Task<float[]> FeatureExtractionAsync(string model, string text, CancellationToken ct = default)
    {
        var body = Body(w => { w.WriteStartObject(); w.WriteString("inputs", text); w.WriteEndObject(); });
        var bytes = await PostAsync(model, body, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(bytes);
        return Pool(doc.RootElement);
    }

    internal static float[] Pool(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() == 0) return [];
        if (e[0].ValueKind == JsonValueKind.Number)
        {
            var r = new float[e.GetArrayLength()];
            int i = 0;
            foreach (var v in e.EnumerateArray()) r[i++] = v.GetSingle();
            return r;
        }
        if (e.GetArrayLength() == 1) return Pool(e[0]);
        // 2-D: mean-pool rows
        float[]? acc = null; int n = 0;
        foreach (var row in e.EnumerateArray())
        {
            var v = Pool(row);
            acc ??= new float[v.Length];
            for (int i = 0; i < v.Length && i < acc.Length; i++) acc[i] += v[i];
            n++;
        }
        if (acc is not null) for (int i = 0; i < acc.Length; i++) acc[i] /= n;
        return acc ?? [];
    }

    public void Dispose()
    {
        if (_owns) _http.Dispose();
    }
}
