using System.Net;
using System.Text.Json;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;
using CivilEngineering.AI.Tools;

namespace CivilEngineering.AI.Tests;

public class AnthropicClientTests
{
    private const string ToolUseResponse = """
    {
      "id": "msg_01", "type": "message", "role": "assistant", "model": "claude-opus-5-5",
      "content": [
        {"type": "thinking", "thinking": "", "signature": "sig-abc"},
        {"type": "text", "text": "Let me compute the moment."},
        {"type": "tool_use", "id": "toolu_01", "name": "beam_moment", "input": {"span_m": 6, "load_kn_per_m": 10}}
      ],
      "stop_reason": "tool_use", "stop_details": null,
      "usage": {"input_tokens": 120, "output_tokens": 40}
    }
    """;

    private static ToolDefinition BeamTool() => new("beam_moment", "Max bending moment of a simply supported beam",
        JsonSchema.Object().Number("span_m", "Span").Number("load_kn_per_m", "UDL").Build());

    [Fact]
    public async Task Request_has_headers_system_tools_and_no_sampling_params()
    {
        var handler = new FakeHttpHandler().RespondJson(ToolUseResponse);
        using var client = new AnthropicClient(new AnthropicOptions("test-key") { WorkspaceId = "ws-test" }, handler.CreateClient());

        var response = await client.CompleteAsync(
            [ChatMessage.System("You are a structural engineer."), ChatMessage.User("Moment for 6 m span, 10 kN/m?")],
            new ChatOptions { Tools = [BeamTool()], Temperature = 0.2, Effort = "low" });

        var req = Assert.Single(handler.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", req.Uri.ToString());
        Assert.Equal("test-key", req.Headers["x-api-key"]);
        Assert.Equal("2026-10-21", req.Headers["anthropic-version"]);
        Assert.Equal("ws-test", req.Headers["anthropic-workspace-id"]);
        var body = req.Json;
        Assert.Equal("claude-opus-5-5", body.GetProperty("model").GetString());
        Assert.Equal(16000, body.GetProperty("max_tokens").GetInt32());
        Assert.Equal("You are a structural engineer.", body.GetProperty("system").GetString());
        Assert.False(body.TryGetProperty("temperature", out _));
        Assert.Equal("low", body.GetProperty("output_config").GetProperty("effort").GetString());
        var messages = body.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        var tool = body.GetProperty("tools")[0];
        Assert.Equal("beam_moment", tool.GetProperty("name").GetString());
        Assert.Equal("object", tool.GetProperty("input_schema").GetProperty("type").GetString());
        Assert.Equal("auto", body.GetProperty("tool_choice").GetProperty("type").GetString());

        Assert.Equal(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.Equal("Let me compute the moment.", response.Text);
        var call = Assert.Single(response.ToolCalls);
        Assert.Equal("toolu_01", call.Id);
        Assert.Equal(6, call.Arguments.GetProperty("span_m").GetDouble());
        Assert.Equal(new ChatUsage(120, 40), response.Usage);
        Assert.Equal("anthropic", response.Message.ProviderContent!.Provider);
    }

    [Fact]
    public async Task Older_api_version_still_sends_temperature()
    {
        var handler = new FakeHttpHandler().RespondJson("""{"content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","usage":{"input_tokens":1,"output_tokens":1}}""");
        using var client = new AnthropicClient(new AnthropicOptions("k") { ApiVersion = "2023-06-01" }, handler.CreateClient());
        await client.CompleteAsync([ChatMessage.User("hi")], new ChatOptions { Temperature = 0.3 });
        Assert.Equal(0.3, handler.Requests[0].Json.GetProperty("temperature").GetDouble());
    }

    [Fact]
    public async Task Assistant_content_with_thinking_is_replayed_verbatim_and_tool_results_grouped()
    {
        var handler = new FakeHttpHandler()
            .RespondJson(ToolUseResponse)
            .RespondJson("""{"content":[{"type":"text","text":"M = 45 kN·m"}],"stop_reason":"end_turn","usage":{"input_tokens":200,"output_tokens":10}}""");
        using var client = new AnthropicClient(new AnthropicOptions("k"), handler.CreateClient());
        var first = await client.CompleteAsync([ChatMessage.User("moment?")], new ChatOptions { Tools = [BeamTool()] });

        var history = new List<ChatMessage>
        {
            ChatMessage.User("moment?"),
            first.Message,
            ChatMessage.ToolResult("toolu_01", "beam_moment", "45 kN*m"),
            ChatMessage.ToolResult("toolu_02", "beam_moment", "boom", isError: true),
        };
        var second = await client.CompleteAsync(history, new ChatOptions { Tools = [BeamTool()] });

        Assert.Equal("M = 45 kN·m", second.Text);
        Assert.Equal(ChatFinishReason.Stop, second.FinishReason);
        var msgs = handler.Requests[1].Json.GetProperty("messages");
        Assert.Equal(3, msgs.GetArrayLength());
        var assistant = msgs[1].GetProperty("content");
        Assert.Equal("thinking", assistant[0].GetProperty("type").GetString());
        Assert.Equal("sig-abc", assistant[0].GetProperty("signature").GetString());
        Assert.Equal("tool_use", assistant[2].GetProperty("type").GetString());
        var results = msgs[2];
        Assert.Equal("user", results.GetProperty("role").GetString());
        var blocks = results.GetProperty("content");
        Assert.Equal(2, blocks.GetArrayLength());
        Assert.Equal("tool_result", blocks[0].GetProperty("type").GetString());
        Assert.Equal("toolu_01", blocks[0].GetProperty("tool_use_id").GetString());
        Assert.False(blocks[0].TryGetProperty("is_error", out _));
        Assert.True(blocks[1].GetProperty("is_error").GetBoolean());
    }

    [Fact]
    public async Task Refusal_and_max_tokens_are_mapped()
    {
        var handler = new FakeHttpHandler()
            .RespondJson("""{"content":[],"stop_reason":"refusal","stop_details":{"type":"refusal","category":"cyber","explanation":"x"},"usage":{"input_tokens":5,"output_tokens":0}}""")
            .RespondJson("""{"content":[{"type":"text","text":"partial"}],"stop_reason":"max_tokens","usage":{"input_tokens":5,"output_tokens":9}}""");
        using var client = new AnthropicClient(new AnthropicOptions("k"), handler.CreateClient());
        var refused = await client.CompleteAsync([ChatMessage.User("x")]);
        Assert.Equal(ChatFinishReason.Refusal, refused.FinishReason);
        Assert.Equal("cyber", refused.RefusalDetail);
        var truncated = await client.CompleteAsync([ChatMessage.User("x")]);
        Assert.Equal(ChatFinishReason.Length, truncated.FinishReason);
    }

    [Fact]
    public async Task Http_errors_become_LlmException_with_message()
    {
        var handler = new FakeHttpHandler().RespondJson("""{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", (HttpStatusCode)529);
        using var client = new AnthropicClient(new AnthropicOptions("k"), handler.CreateClient());
        var ex = await Assert.ThrowsAsync<LlmException>(() => client.CompleteAsync([ChatMessage.User("x")]));
        Assert.Equal(529, ex.StatusCode);
        Assert.True(ex.IsTransient);
        Assert.Contains("Overloaded", ex.Message);
    }

    [Fact]
    public async Task Streaming_reassembles_text_tool_use_and_thinking()
    {
        const string sse = """
        event: message_start
        data: {"type":"message_start","message":{"id":"msg_1","model":"claude-opus-5-5","usage":{"input_tokens":50,"output_tokens":1}}}

        event: content_block_start
        data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"SIG"}}

        event: content_block_stop
        data: {"type":"content_block_stop","index":0}

        event: content_block_start
        data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}

        event: ping
        data: {"type":"ping"}

        event: content_block_delta
        data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Checking "}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"the beam."}}

        event: content_block_start
        data: {"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_9","name":"beam_moment","input":{}}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"span_m\": 8,"}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":" \"load_kn_per_m\": 12}"}}

        event: message_delta
        data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":33}}

        event: message_stop
        data: {"type":"message_stop"}

        """;
        var handler = new FakeHttpHandler().RespondSse(sse);
        using var client = new AnthropicClient(new AnthropicOptions("k"), handler.CreateClient());
        var deltas = new List<string>();
        var response = await client.StreamAsync([ChatMessage.User("go")]).CollectAsync(deltas.Add);

        Assert.True(handler.Requests[0].Json.GetProperty("stream").GetBoolean());
        Assert.Equal(["Checking ", "the beam."], deltas);
        Assert.Equal("Checking the beam.", response.Text);
        Assert.Equal(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.Equal(new ChatUsage(50, 33), response.Usage);
        var call = Assert.Single(response.ToolCalls);
        Assert.Equal(12, call.Arguments.GetProperty("load_kn_per_m").GetDouble());
        var raw = response.Message.ProviderContent!.Content;
        Assert.Equal(3, raw.GetArrayLength());
        Assert.Equal("SIG", raw[0].GetProperty("signature").GetString());
        Assert.Equal(8, raw[2].GetProperty("input").GetProperty("span_m").GetInt32());
    }

    [Fact]
    public async Task Required_tool_choice_is_sent_as_auto_for_claude()
    {
        var handler = new FakeHttpHandler().RespondJson("""{"content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","usage":{}}""");
        using var client = new AnthropicClient(new AnthropicOptions("k"), handler.CreateClient());
        await client.CompleteAsync([ChatMessage.User("x")], new ChatOptions { Tools = [BeamTool()], ToolChoice = ToolChoiceMode.Required });
        Assert.Equal("auto", handler.Requests[0].Json.GetProperty("tool_choice").GetProperty("type").GetString());
    }

    [Fact]
    public void Missing_key_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => new AnthropicClient(new AnthropicOptions("")));
        Assert.Equal(JsonValueKind.Object, JsonText.EmptyObject().ValueKind);
    }
}
