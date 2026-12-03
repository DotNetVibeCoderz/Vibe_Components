using System.Text.Json;
using CivilEngineering.AI.Chat;
using Meai = Microsoft.Extensions.AI;

namespace CivilEngineering.Integrations.SemanticKernel;

/// <summary>
/// Conversions between the CivilEngineering.AI chat types and Microsoft.Extensions.AI (MEAI). Messages, tool calls,
/// tool results, options, usage and finish reasons are mapped field by field; messages that came from this library keep
/// the original as <c>RawRepresentation</c>, so a round trip returns the same object (including provider content such as
/// Claude thinking blocks).
/// </summary>
public static class MeaiConversions
{
    /// <summary>Additional-property key marking a tool result as an error (Anthropic <c>is_error</c>).</summary>
    public const string IsErrorProperty = "cenet.is_error";

    /// <summary>Additional-property key carrying a tool name on a function result (needed by Gemini).</summary>
    public const string ToolNameProperty = "cenet.tool_name";

    // ------------------------------------------------------------------ messages

    /// <summary>Converts one of our messages to an MEAI message.</summary>
    public static Meai.ChatMessage ToMeai(this ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var contents = new List<Meai.AIContent>();
        switch (message.Role)
        {
            case ChatRole.Tool:
                var result = new Meai.FunctionResultContent(message.ToolCallId ?? "", message.Text ?? "");
                if (message.IsError || message.ToolName is not null)
                {
                    result.AdditionalProperties = [];
                    if (message.IsError) result.AdditionalProperties[IsErrorProperty] = true;
                    if (message.ToolName is not null) result.AdditionalProperties[ToolNameProperty] = message.ToolName;
                }
                contents.Add(result);
                break;
            default:
                if (!string.IsNullOrEmpty(message.Text)) contents.Add(new Meai.TextContent(message.Text));
                foreach (var call in message.ToolCalls)
                    contents.Add(new Meai.FunctionCallContent(call.Id, call.Name, ToDictionary(call.Arguments)));
                break;
        }
        return new Meai.ChatMessage(ToMeai(message.Role), contents) { RawRepresentation = message };
    }

    /// <summary>
    /// Converts an MEAI message to one or more of ours: text and function calls form one message; every
    /// <see cref="Meai.FunctionResultContent"/> becomes its own tool-result message.
    /// </summary>
    public static IEnumerable<ChatMessage> ToCenet(this Meai.ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.RawRepresentation is ChatMessage original)
        {
            yield return original;
            yield break;
        }
        var role = ToCenet(message.Role);
        var calls = new List<ToolCall>();
        var text = new System.Text.StringBuilder();
        var results = new List<ChatMessage>();
        foreach (var content in message.Contents)
        {
            switch (content)
            {
                case Meai.TextContent t:
                    text.Append(t.Text);
                    break;
                case Meai.FunctionCallContent call:
                    calls.Add(new ToolCall(call.CallId, call.Name, ToElement(call.Arguments)));
                    break;
                case Meai.FunctionResultContent r:
                    bool isError = r.Exception is not null || r.AdditionalProperties?.TryGetValue(IsErrorProperty, out var e) == true && e is true;
                    string name = r.AdditionalProperties?.TryGetValue(ToolNameProperty, out var n) == true && n is string s ? s : "";
                    string resultText = r.Exception is { } ex && r.Result is null ? $"Error: {ex.Message}" : ResultText(r.Result);
                    results.Add(ChatMessage.ToolResult(r.CallId, name, resultText, isError));
                    break;
            }
        }
        if (text.Length > 0 || calls.Count > 0 || results.Count == 0)
            yield return new ChatMessage(role == ChatRole.Tool ? ChatRole.User : role, text.Length > 0 ? text.ToString() : null) { ToolCalls = calls };
        foreach (var r in results) yield return r;
    }

    /// <summary>Converts a whole MEAI conversation.</summary>
    public static List<ChatMessage> ToCenet(this IEnumerable<Meai.ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var list = new List<ChatMessage>();
        foreach (var m in messages) list.AddRange(m.ToCenet());
        return list;
    }

    /// <summary>Maps a role.</summary>
    public static Meai.ChatRole ToMeai(this ChatRole role) => role switch
    {
        ChatRole.System => Meai.ChatRole.System,
        ChatRole.Assistant => Meai.ChatRole.Assistant,
        ChatRole.Tool => Meai.ChatRole.Tool,
        _ => Meai.ChatRole.User,
    };

    /// <summary>Maps a role (unknown MEAI roles become <see cref="ChatRole.User"/>).</summary>
    public static ChatRole ToCenet(this Meai.ChatRole role) =>
        role == Meai.ChatRole.System ? ChatRole.System
        : role == Meai.ChatRole.Assistant ? ChatRole.Assistant
        : role == Meai.ChatRole.Tool ? ChatRole.Tool
        : ChatRole.User;

    // ------------------------------------------------------------------ options

    /// <summary>Converts our options (tools become declaration-only MEAI functions).</summary>
    public static Meai.ChatOptions ToMeai(this ChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var o = new Meai.ChatOptions
        {
            ModelId = options.Model,
            MaxOutputTokens = options.MaxTokens,
            Temperature = options.Temperature is { } t ? (float)t : null,
            TopP = options.TopP is { } p ? (float)p : null,
            StopSequences = options.StopSequences is { Count: > 0 } s ? [.. s] : null,
        };
        if (options.Tools is { Count: > 0 } tools)
        {
            o.Tools = [.. tools.Select(d => (Meai.AITool)Meai.AIFunctionFactory.CreateDeclaration(d.Name, d.Description, d.ParametersSchema))];
            o.ToolMode = options.ToolChoice switch
            {
                ToolChoiceMode.None => Meai.ChatToolMode.None,
                ToolChoiceMode.Required => Meai.ChatToolMode.RequireAny,
                _ => Meai.ChatToolMode.Auto,
            };
        }
        if (options.Effort is { } effort && ParseEffort(effort) is { } e)
            o.Reasoning = new Meai.ReasoningOptions { Effort = e };
        return o;
    }

    /// <summary>
    /// Converts MEAI options. Tools must be <see cref="Meai.AIFunctionDeclaration"/>s (functions or declarations);
    /// other tool kinds (hosted tools) are skipped.
    /// </summary>
    public static ChatOptions ToCenet(this Meai.ChatOptions? options)
    {
        if (options is null) return new ChatOptions();
        List<ToolDefinition>? tools = null;
        if (options.Tools is { Count: > 0 })
        {
            tools = [];
            foreach (var t in options.Tools)
                if (t is Meai.AIFunctionDeclaration f)
                    tools.Add(new ToolDefinition(f.Name, string.IsNullOrWhiteSpace(f.Description) ? f.Name : f.Description, f.JsonSchema));
        }
        return new ChatOptions
        {
            Model = options.ModelId,
            MaxTokens = options.MaxOutputTokens,
            Temperature = options.Temperature,
            TopP = options.TopP,
            StopSequences = options.StopSequences is { Count: > 0 } s ? [.. s] : null,
            Tools = tools is { Count: > 0 } ? tools : null,
            ToolChoice = options.ToolMode switch
            {
                Meai.NoneChatToolMode => ToolChoiceMode.None,
                Meai.RequiredChatToolMode => ToolChoiceMode.Required,
                _ => ToolChoiceMode.Auto,
            },
            Effort = options.Reasoning?.Effort is { } e ? EffortText(e) : null,
        };
    }

    private static Meai.ReasoningEffort? ParseEffort(string effort) => effort.Trim().ToLowerInvariant() switch
    {
        "none" => Meai.ReasoningEffort.None,
        "low" or "minimal" => Meai.ReasoningEffort.Low,
        "medium" => Meai.ReasoningEffort.Medium,
        "high" => Meai.ReasoningEffort.High,
        "xhigh" or "extra-high" or "extrahigh" or "max" => Meai.ReasoningEffort.ExtraHigh,
        _ => null,
    };

    private static string EffortText(Meai.ReasoningEffort effort) => effort switch
    {
        Meai.ReasoningEffort.None => "none",
        Meai.ReasoningEffort.Low => "low",
        Meai.ReasoningEffort.Medium => "medium",
        Meai.ReasoningEffort.High => "high",
        _ => "xhigh",
    };

    // ------------------------------------------------------------------ responses

    /// <summary>Converts our response; the original is kept as <c>RawRepresentation</c>.</summary>
    public static Meai.ChatResponse ToMeai(this ChatResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return new Meai.ChatResponse(response.Message.ToMeai())
        {
            FinishReason = ToMeai(response.FinishReason, response.RawFinishReason),
            ModelId = response.Model,
            Usage = new Meai.UsageDetails
            {
                InputTokenCount = response.Usage.InputTokens,
                OutputTokenCount = response.Usage.OutputTokens,
                TotalTokenCount = response.Usage.TotalTokens,
            },
            RawRepresentation = response,
        };
    }

    /// <summary>
    /// Converts an MEAI response. The last assistant message supplies text and tool calls (earlier messages may hold calls
    /// that a function-invoking middleware already executed).
    /// </summary>
    public static ChatResponse ToCenet(this Meai.ChatResponse response, string fallbackModel = "")
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.RawRepresentation is ChatResponse original) return original;
        var assistant = response.Messages.LastOrDefault(m => m.Role == Meai.ChatRole.Assistant);
        ChatMessage message = assistant is null
            ? ChatMessage.Assistant(response.Text)
            : assistant.ToCenet().FirstOrDefault(m => m.Role == ChatRole.Assistant) ?? ChatMessage.Assistant(assistant.Text);
        var usage = response.Usage is { } u ? new ChatUsage((int)(u.InputTokenCount ?? 0), (int)(u.OutputTokenCount ?? 0)) : default;
        var finish = response.FinishReason is { } f ? ToCenet(f) : message.ToolCalls.Count > 0 ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop;
        return new ChatResponse(message, finish, usage, response.ModelId ?? fallbackModel) { RawFinishReason = response.FinishReason?.Value };
    }

    /// <summary>Maps a finish reason (refusals are reported as <c>refusal</c>, which MEAI has no constant for).</summary>
    public static Meai.ChatFinishReason ToMeai(this ChatFinishReason reason, string? raw = null) => reason switch
    {
        ChatFinishReason.Stop => Meai.ChatFinishReason.Stop,
        ChatFinishReason.Length => Meai.ChatFinishReason.Length,
        ChatFinishReason.ToolCalls => Meai.ChatFinishReason.ToolCalls,
        ChatFinishReason.ContentFilter => Meai.ChatFinishReason.ContentFilter,
        ChatFinishReason.Refusal => new Meai.ChatFinishReason("refusal"),
        _ => new Meai.ChatFinishReason(string.IsNullOrEmpty(raw) ? "other" : raw),
    };

    /// <summary>Maps a finish reason.</summary>
    public static ChatFinishReason ToCenet(this Meai.ChatFinishReason reason) =>
        reason == Meai.ChatFinishReason.Stop ? ChatFinishReason.Stop
        : reason == Meai.ChatFinishReason.Length ? ChatFinishReason.Length
        : reason == Meai.ChatFinishReason.ToolCalls ? ChatFinishReason.ToolCalls
        : reason == Meai.ChatFinishReason.ContentFilter ? ChatFinishReason.ContentFilter
        : string.Equals(reason.Value, "refusal", StringComparison.OrdinalIgnoreCase) ? ChatFinishReason.Refusal
        : ChatFinishReason.Other;

    // ------------------------------------------------------------------ JSON helpers

    /// <summary>Splits a JSON object into a dictionary of detached <see cref="JsonElement"/> values (non-objects give an empty dictionary).</summary>
    public static Dictionary<string, object?> ToDictionary(JsonElement arguments)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (arguments.ValueKind == JsonValueKind.Object)
            foreach (var p in arguments.EnumerateObject()) d[p.Name] = p.Value.Clone();
        return d;
    }

    /// <summary>
    /// Builds a JSON object from argument values: <see cref="JsonElement"/>s are copied, strings holding a JSON object or array
    /// are parsed (Semantic Kernel passes some arguments as text), and other values are serialised with
    /// <see cref="Meai.AIJsonUtilities.DefaultOptions"/>.
    /// </summary>
    public static JsonElement ToElement(IEnumerable<KeyValuePair<string, object?>>? arguments)
    {
        return CivilEngineering.AI.Chat.JsonText.Build(w =>
        {
            w.WriteStartObject();
            if (arguments is not null)
                foreach (var (k, v) in arguments)
                {
                    w.WritePropertyName(k);
                    WriteValue(w, v);
                }
            w.WriteEndObject();
        });
    }

    private static void WriteValue(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null: w.WriteNullValue(); break;
            case JsonElement e: e.WriteTo(w); break;
            case System.Text.Json.Nodes.JsonNode n: n.WriteTo(w); break;
            case string s:
                var t = s.TrimStart();
                if (t.Length > 0 && (t[0] == '{' || t[0] == '['))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(s);
                        doc.RootElement.WriteTo(w);
                        break;
                    }
                    catch (JsonException) { }
                }
                w.WriteStringValue(s);
                break;
            case bool b: w.WriteBooleanValue(b); break;
            case double d: w.WriteNumberValue(d); break;
            case float f: w.WriteNumberValue(f); break;
            case int i: w.WriteNumberValue(i); break;
            case long l: w.WriteNumberValue(l); break;
            case decimal m: w.WriteNumberValue(m); break;
            default:
                JsonSerializer.SerializeToElement(v, v.GetType(), Meai.AIJsonUtilities.DefaultOptions).WriteTo(w);
                break;
        }
    }

    /// <summary>Text form of a function result: strings as they are, JSON as raw text, other objects serialised to JSON.</summary>
    public static string ResultText(object? result) => result switch
    {
        null => "",
        string s => s,
        JsonElement e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.GetRawText(),
        System.Text.Json.Nodes.JsonNode n => n.ToJsonString(),
        _ => JsonSerializer.Serialize(result, result.GetType(), Meai.AIJsonUtilities.DefaultOptions),
    };
}
