using System.Text.Json;

namespace CivilEngineering.AI.Chat;

/// <summary>Role of a <see cref="ChatMessage"/> in a provider-agnostic conversation.</summary>
public enum ChatRole
{
    /// <summary>Operator instructions. Anthropic and Gemini lift these into their dedicated system fields.</summary>
    System,
    /// <summary>End-user input.</summary>
    User,
    /// <summary>Model output, optionally carrying tool calls.</summary>
    Assistant,
    /// <summary>The result of executing one tool call, linked by <see cref="ChatMessage.ToolCallId"/>.</summary>
    Tool,
}

/// <summary>Why the model stopped generating.</summary>
public enum ChatFinishReason
{
    /// <summary>Natural end of turn or a stop sequence was hit.</summary>
    Stop,
    /// <summary>The output token limit was reached; the answer may be truncated.</summary>
    Length,
    /// <summary>The model wants the caller to execute one or more tool calls.</summary>
    ToolCalls,
    /// <summary>The model (or a provider safety classifier) declined the request, e.g. Anthropic <c>stop_reason: "refusal"</c>.</summary>
    Refusal,
    /// <summary>Output was filtered by the provider's content filter (OpenAI <c>content_filter</c>, Gemini <c>SAFETY</c>).</summary>
    ContentFilter,
    /// <summary>Any other provider-specific reason; see <see cref="ChatResponse.RawFinishReason"/>.</summary>
    Other,
}

/// <summary>Tool choice policy sent with a request.</summary>
public enum ToolChoiceMode
{
    /// <summary>The model decides whether to call tools.</summary>
    Auto,
    /// <summary>The model must not call tools.</summary>
    None,
    /// <summary>
    /// The model must call a tool. Sent as <c>required</c> (OpenAI) and <c>ANY</c> (Gemini). Current Claude models
    /// (Opus 5.5, Sonnet 5.5) reject forced tool choice with HTTP 400, so the Anthropic client sends <c>auto</c> instead.
    /// </summary>
    Required,
}

/// <summary>Token accounting for one or more requests.</summary>
/// <param name="InputTokens">Prompt tokens billed.</param>
/// <param name="OutputTokens">Completion tokens billed.</param>
public readonly record struct ChatUsage(int InputTokens, int OutputTokens)
{
    /// <summary>Input plus output tokens.</summary>
    public int TotalTokens => InputTokens + OutputTokens;

    /// <summary>Adds two usage records (used to aggregate agent loops).</summary>
    public static ChatUsage operator +(ChatUsage a, ChatUsage b) => new(a.InputTokens + b.InputTokens, a.OutputTokens + b.OutputTokens);
}

/// <summary>A tool (function) the model may call: name, description and a JSON Schema for the arguments.</summary>
/// <param name="Name">Tool name, <c>^[a-zA-Z0-9_-]{1,64}$</c>.</param>
/// <param name="Description">What the tool does and when to use it; the model reads this.</param>
/// <param name="ParametersSchema">JSON Schema (draft 2020-12 subset) of the argument object.</param>
public sealed record ToolDefinition(string Name, string Description, JsonElement ParametersSchema);

/// <summary>A tool call requested by the model.</summary>
/// <param name="Id">Provider call id (synthesised for Gemini when the API omits it).</param>
/// <param name="Name">Tool name.</param>
/// <param name="Arguments">Parsed argument object. When the provider sent invalid JSON this is a JSON string holding the raw text and <see cref="ArgumentsValid"/> is false.</param>
public sealed record ToolCall(string Id, string Name, JsonElement Arguments)
{
    /// <summary>False when the model's argument text could not be parsed as a JSON object.</summary>
    public bool ArgumentsValid { get; init; } = true;

    /// <summary>Creates a call from raw argument JSON text (OpenAI sends arguments as a string; streaming accumulates partial JSON).</summary>
    public static ToolCall FromJsonText(string id, string name, string? argumentsJson)
    {
        var text = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                return new ToolCall(id, name, doc.RootElement.Clone());
        }
        catch (JsonException)
        {
            // fall through: keep raw text so the agent can report it back to the model
        }
        return new ToolCall(id, name, JsonText.StringElement(text)) { ArgumentsValid = false };
    }
}

/// <summary>Provider-native content kept verbatim so it can be replayed unchanged on the next turn (e.g. Claude thinking blocks, Gemini thought signatures).</summary>
/// <param name="Provider">Provider key (<c>anthropic</c>, <c>gemini</c>, <c>openai</c>).</param>
/// <param name="Content">The provider's raw content JSON (Anthropic <c>content</c> array, Gemini <c>parts</c> array).</param>
public sealed record ProviderContent(string Provider, JsonElement Content);

/// <summary>One message in a provider-agnostic conversation.</summary>
/// <param name="Role">Message role.</param>
/// <param name="Text">Text content (null for an assistant message holding only tool calls).</param>
public sealed record ChatMessage(ChatRole Role, string? Text)
{
    /// <summary>Tool calls requested by an assistant message.</summary>
    public IReadOnlyList<ToolCall> ToolCalls { get; init; } = [];

    /// <summary>For <see cref="ChatRole.Tool"/> messages: the id of the call this result answers.</summary>
    public string? ToolCallId { get; init; }

    /// <summary>For <see cref="ChatRole.Tool"/> messages: the tool name (required by Gemini <c>functionResponse</c>).</summary>
    public string? ToolName { get; init; }

    /// <summary>For <see cref="ChatRole.Tool"/> messages: true when the tool failed (Anthropic <c>is_error</c>).</summary>
    public bool IsError { get; init; }

    /// <summary>Raw provider content to replay verbatim when the same provider receives this message again.</summary>
    public ProviderContent? ProviderContent { get; init; }

    /// <summary>Creates a system message.</summary>
    public static ChatMessage System(string text) => new(ChatRole.System, text);

    /// <summary>Creates a user message.</summary>
    public static ChatMessage User(string text) => new(ChatRole.User, text);

    /// <summary>Creates an assistant message, optionally with tool calls.</summary>
    public static ChatMessage Assistant(string? text, IReadOnlyList<ToolCall>? toolCalls = null) =>
        new(ChatRole.Assistant, text) { ToolCalls = toolCalls ?? [] };

    /// <summary>Creates a tool-result message answering <paramref name="toolCallId"/>.</summary>
    public static ChatMessage ToolResult(string toolCallId, string toolName, string content, bool isError = false) =>
        new(ChatRole.Tool, content) { ToolCallId = toolCallId, ToolName = toolName, IsError = isError };
}

/// <summary>Options for one chat request. Null members fall back to the client's defaults.</summary>
public sealed record ChatOptions
{
    /// <summary>Model id override.</summary>
    public string? Model { get; init; }

    /// <summary>Maximum output tokens.</summary>
    public int? MaxTokens { get; init; }

    /// <summary>Sampling temperature. Ignored by the Anthropic client on API version 2026-10-21 or later, which rejects sampling parameters.</summary>
    public double? Temperature { get; init; }

    /// <summary>Nucleus sampling. Same Anthropic caveat as <see cref="Temperature"/>.</summary>
    public double? TopP { get; init; }

    /// <summary>Stop sequences.</summary>
    public IReadOnlyList<string>? StopSequences { get; init; }

    /// <summary>Tools offered to the model.</summary>
    public IReadOnlyList<ToolDefinition>? Tools { get; init; }

    /// <summary>Tool choice policy (only sent when tools are present).</summary>
    public ToolChoiceMode ToolChoice { get; init; } = ToolChoiceMode.Auto;

    /// <summary>
    /// Reasoning effort (<c>low</c>, <c>medium</c>, <c>high</c>, ...). Sent as Anthropic <c>output_config.effort</c>
    /// and OpenAI <c>reasoning_effort</c>; ignored by Gemini.
    /// </summary>
    public string? Effort { get; init; }
}

/// <summary>Result of a non-streaming chat request.</summary>
/// <param name="Message">The assistant message (text, tool calls, raw provider content).</param>
/// <param name="FinishReason">Normalised finish reason.</param>
/// <param name="Usage">Token usage.</param>
/// <param name="Model">Model id the provider reports.</param>
public sealed record ChatResponse(ChatMessage Message, ChatFinishReason FinishReason, ChatUsage Usage, string Model)
{
    /// <summary>The provider's finish reason string, e.g. <c>end_turn</c>, <c>tool_calls</c>, <c>MAX_TOKENS</c>.</summary>
    public string? RawFinishReason { get; init; }

    /// <summary>Refusal category or explanation when <see cref="FinishReason"/> is <see cref="ChatFinishReason.Refusal"/>.</summary>
    public string? RefusalDetail { get; init; }

    /// <summary>The assistant text ("" when none).</summary>
    public string Text => Message.Text ?? string.Empty;

    /// <summary>Tool calls requested by the model.</summary>
    public IReadOnlyList<ToolCall> ToolCalls => Message.ToolCalls;
}

/// <summary>One streaming update: a text delta, or (last) the completed response.</summary>
/// <param name="TextDelta">Newly generated text, if any.</param>
/// <param name="Completed">The full response; set only on the final update.</param>
public sealed record ChatStreamUpdate(string? TextDelta, ChatResponse? Completed = null)
{
    /// <summary>True for the final update.</summary>
    public bool IsFinal => Completed is not null;
}

/// <summary>Raised when a provider returns a non-success HTTP status or an error event.</summary>
public sealed class LlmException : Exception
{
    /// <summary>Creates the exception.</summary>
    public LlmException(string provider, string message, int? statusCode = null, string? responseBody = null, Exception? inner = null)
        : base($"[{provider}] {message}", inner)
    {
        Provider = provider;
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    /// <summary>Provider key.</summary>
    public string Provider { get; }

    /// <summary>HTTP status code, when the error came from an HTTP response.</summary>
    public int? StatusCode { get; }

    /// <summary>Raw response body for diagnostics.</summary>
    public string? ResponseBody { get; }

    /// <summary>True for statuses that are usually safe to retry (408, 409, 429, 5xx).</summary>
    public bool IsTransient => StatusCode is 408 or 409 or 429 or >= 500;
}
