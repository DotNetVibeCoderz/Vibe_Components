using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Offline;
using CivilEngineering.Agents.Tools;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Tools;
using CivilEngineering.Core;

namespace CivilEngineering.Cli.Mcp;

/// <summary>
/// Model Context Protocol server over stdio: JSON-RPC 2.0 messages, one per line. Supports <c>initialize</c>,
/// <c>notifications/initialized</c>, <c>ping</c>, <c>tools/list</c> and <c>tools/call</c>. Nothing but protocol messages is written to the output.
/// </summary>
internal sealed class McpServer(ToolRegistry tools)
{
    /// <summary>Newest supported protocol version, offered when the client asks for an unknown one.</summary>
    public const string LatestProtocol = "2025-11-25";

    // These versions are identical for the features used here.
    private static readonly string[] Protocols = [LatestProtocol, "2025-06-18", "2025-03-26", "2024-11-05"];

    private const int ParseError = -32700, InvalidRequest = -32600, MethodNotFound = -32601, InvalidParams = -32602, InternalError = -32603;

    public int ToolCount => tools.Count;

    /// <summary>Serves requests until the input ends.</summary>
    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        while (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (await HandleLineAsync(line, cancellationToken).ConfigureAwait(false) is not { } response) continue;
            await output.WriteAsync((ToolJson.Write(response) + "\n").AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<JsonNode?> HandleLineAsync(string line, CancellationToken ct)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(line); }
        catch (JsonException ex) { return Error(null, ParseError, "Parse error: " + ex.Message); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array) return await HandleAsync(root, ct).ConfigureAwait(false);

            // Protocol version 2025-03-26 allows JSON-RPC batches.
            if (root.GetArrayLength() == 0) return Error(null, InvalidRequest, "Empty batch.");
            var responses = new JsonArray();
            foreach (var message in root.EnumerateArray())
                if (await HandleAsync(message, ct).ConfigureAwait(false) is { } r) responses.Add((JsonNode)r);
            return responses.Count > 0 ? responses : null;
        }
    }

    private async Task<JsonObject?> HandleAsync(JsonElement message, CancellationToken ct)
    {
        if (message.ValueKind != JsonValueKind.Object) return Error(null, InvalidRequest, "A message must be a JSON object.");
        JsonNode? id = null;
        bool hasId = message.TryGetProperty("id", out var idElement);
        if (hasId)
        {
            if (idElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return Error(null, InvalidRequest, "\"id\" must be a string or a number.");
            id = JsonNode.Parse(idElement.GetRawText());
        }
        if (!message.TryGetProperty("method", out var m) || m.ValueKind != JsonValueKind.String)
            return hasId && (message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _)) ? null // a response: this server sends no requests
                : Error(id, InvalidRequest, "\"method\" is missing.");
        if (!hasId) return null; // notifications need no action and must not be answered
        if (!message.TryGetProperty("jsonrpc", out var version) || version.ValueKind != JsonValueKind.String || version.GetString() != "2.0")
            return Error(id, InvalidRequest, "\"jsonrpc\" must be \"2.0\".");

        bool hasParams = message.TryGetProperty("params", out var parameters);
        if (hasParams && parameters.ValueKind != JsonValueKind.Object) return Error(id, InvalidParams, "\"params\" must be an object.");
        try
        {
            switch (m.GetString())
            {
                case "initialize": return Success(id, Initialize(parameters));
                case "ping": return Success(id, []);
                case "tools/list": return Success(id, new JsonObject { ["tools"] = ToolJson.Array(tools, Describe) });
                case "tools/call":
                    string? name = parameters.GetString("name");
                    if (name is null) return Error(id, InvalidParams, "\"params.name\" is missing.");
                    if (!tools.TryGet(name, out var tool)) return Error(id, InvalidParams, $"Unknown tool: {name}");
                    string arguments = parameters.TryGetProperty("arguments", out var a) && a.ValueKind != JsonValueKind.Null ? a.GetRawText() : "{}";
                    var r = await tool.InvokeAsync(ToolCall.FromJsonText("mcp", name, arguments), ct).ConfigureAwait(false);
                    return Success(id, new JsonObject
                    {
                        ["content"] = new JsonArray((JsonNode)new JsonObject { ["type"] = "text", ["text"] = r.Result }),
                        ["isError"] = r.IsError,
                    });
                default: return Error(id, MethodNotFound, $"Method not found: {m.GetString()}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) // one bad request must not end the session
        {
            return Error(id, InternalError, $"Internal error: {ex.Message}");
        }
    }

    private static JsonObject Initialize(JsonElement parameters)
    {
        string? requested = parameters.GetString("protocolVersion");
        return new JsonObject
        {
            ["protocolVersion"] = Protocols.Contains(requested) ? requested : LatestProtocol,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = "cenet", ["title"] = FrameworkInfo.Name, ["version"] = FrameworkInfo.Version },
            ["instructions"] = "Civil engineering calculations: structures (SNI 1726/1729/2847), IFC building models, hydrology, solar and OTTV, transport, and cost estimates. "
                + "Use \"sample\" as a file path to try a tool with built-in data. Cost rates are illustrative, not official prices. Results support a qualified engineer and do not replace their review.",
        };
    }

    private static JsonObject Describe(Tool t)
    {
        string title = ToolResultFormatter.Label(t.Name);
        return new JsonObject
        {
            ["name"] = t.Name, ["title"] = title, ["description"] = t.Description, ["inputSchema"] = JsonNode.Parse(t.Definition.ParametersSchema.GetRawText()),
            ["annotations"] = new JsonObject { ["title"] = title, ["readOnlyHint"] = true, ["idempotentHint"] = true, ["openWorldHint"] = false },
        };
    }

    private static JsonObject Success(JsonNode? id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
