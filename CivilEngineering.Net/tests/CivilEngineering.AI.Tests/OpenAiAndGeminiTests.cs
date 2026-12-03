using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;
using CivilEngineering.AI.Tools;

namespace CivilEngineering.AI.Tests;

public class OpenAiAndGeminiTests
{
    private static ToolDefinition AreaTool() => new("steel_area", "Required steel area",
        JsonSchema.Object().Number("moment_knm", "Design moment").Number("depth_mm", "Effective depth").Build());

    [Fact]
    public async Task OpenAi_request_shape_and_tool_call_parsing()
    {
        var handler = new FakeHttpHandler().RespondJson("""
        {"id":"chatcmpl-1","model":"gpt-4o-mini","choices":[{"index":0,"finish_reason":"tool_calls",
          "message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_a","type":"function",
            "function":{"name":"steel_area","arguments":"{\"moment_knm\":120,\"depth_mm\":450}"}}]}}],
         "usage":{"prompt_tokens":80,"completion_tokens":20}}
        """);
        using var client = new OpenAiCompatibleClient(OpenAiCompatibleOptions.OpenAI("sk-test"), handler.CreateClient());
        var response = await client.CompleteAsync(
            [ChatMessage.System("sys"), ChatMessage.User("As for M=120?")],
            new ChatOptions { Tools = [AreaTool()], MaxTokens = 500, Temperature = 0 });

        var req = handler.Requests[0];
        Assert.Equal("https://api.openai.com/v1/chat/completions", req.Uri.ToString());
        Assert.Equal("Bearer sk-test", req.Headers["Authorization"]);
        var body = req.Json;
        Assert.Equal("system", body.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal(500, body.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal(0, body.GetProperty("temperature").GetDouble());
        var fn = body.GetProperty("tools")[0].GetProperty("function");
        Assert.Equal("steel_area", fn.GetProperty("name").GetString());
        Assert.Equal("object", fn.GetProperty("parameters").GetProperty("type").GetString());
        Assert.Equal("auto", body.GetProperty("tool_choice").GetString());

        Assert.Equal(ChatFinishReason.ToolCalls, response.FinishReason);
        var call = Assert.Single(response.ToolCalls);
        Assert.Equal("call_a", call.Id);
        Assert.Equal(450, call.Arguments.GetProperty("depth_mm").GetDouble());
        Assert.Equal(100, response.Usage.TotalTokens);
    }

    [Fact]
    public async Task OpenAi_tool_round_trip_serialises_assistant_tool_calls_and_tool_messages()
    {
        var handler = new FakeHttpHandler().RespondJson("""{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"As = 720 mm2"}}]}""");
        using var client = new OpenAiCompatibleClient(OpenAiCompatibleOptions.Ollama("qwen3"), handler.CreateClient());
        var call = ToolCall.FromJsonText("call_a", "steel_area", """{"moment_knm":120}""");
        var response = await client.CompleteAsync([
            ChatMessage.User("q"),
            ChatMessage.Assistant(null, [call]),
            ChatMessage.ToolResult("call_a", "steel_area", "720"),
        ]);
        Assert.Equal("http://localhost:11434/v1/chat/completions", handler.Requests[0].Uri.ToString());
        Assert.False(handler.Requests[0].Headers.ContainsKey("Authorization"));
        var msgs = handler.Requests[0].Json.GetProperty("messages");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, msgs[1].GetProperty("content").ValueKind);
        Assert.Equal("""{"moment_knm":120}""", msgs[1].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("arguments").GetString());
        Assert.Equal("tool", msgs[2].GetProperty("role").GetString());
        Assert.Equal("call_a", msgs[2].GetProperty("tool_call_id").GetString());
        Assert.Equal("As = 720 mm2", response.Text);
        Assert.Equal("ollama", client.Provider);
    }

    [Fact]
    public async Task Azure_uses_deployment_url_and_api_key_header()
    {
        var handler = new FakeHttpHandler().RespondJson("""{"choices":[{"finish_reason":"stop","message":{"content":"hi"}}]}""");
        using var client = new OpenAiCompatibleClient(OpenAiCompatibleOptions.Azure("https://myres.openai.azure.com/", "az-key", "gpt4o-prod"), handler.CreateClient());
        await client.CompleteAsync([ChatMessage.User("x")]);
        var req = handler.Requests[0];
        Assert.Equal("https://myres.openai.azure.com/openai/deployments/gpt4o-prod/chat/completions?api-version=2024-10-21", req.Uri.ToString());
        Assert.Equal("az-key", req.Headers["api-key"]);
        Assert.False(req.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task OpenAi_streaming_accumulates_text_and_tool_call_fragments()
    {
        const string sse = """
        data: {"model":"gpt-4o-mini","choices":[{"index":0,"delta":{"role":"assistant","content":"Hi"}}]}

        data: {"choices":[{"index":0,"delta":{"content":" there"}}]}

        data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call_x","type":"function","function":{"name":"steel_area","arguments":"{\"moment"}}]}}]}

        data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"_knm\":5}"}}]}}]}

        data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

        data: {"choices":[],"usage":{"prompt_tokens":11,"completion_tokens":7}}

        data: [DONE]

        """;
        var handler = new FakeHttpHandler().RespondSse(sse);
        using var client = new OpenAiCompatibleClient(OpenAiCompatibleOptions.OpenAI("k"), handler.CreateClient());
        var text = new List<string>();
        var response = await client.StreamAsync([ChatMessage.User("x")]).CollectAsync(text.Add);
        Assert.True(handler.Requests[0].Json.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.Equal("Hi there", string.Concat(text));
        Assert.Equal(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.Equal(5, response.ToolCalls[0].Arguments.GetProperty("moment_knm").GetInt32());
        Assert.Equal(new ChatUsage(11, 7), response.Usage);
    }

    [Fact]
    public void Invalid_tool_arguments_are_flagged()
    {
        var call = ToolCall.FromJsonText("1", "t", "{\"a\": ");
        Assert.False(call.ArgumentsValid);
        Assert.Equal("{\"a\": ", call.Arguments.GetString());
    }

    [Fact]
    public async Task Gemini_request_uses_function_declarations_and_parses_function_calls()
    {
        var handler = new FakeHttpHandler().RespondJson("""
        {"candidates":[{"content":{"role":"model","parts":[
            {"text":"Calling tool."},
            {"functionCall":{"name":"steel_area","args":{"moment_knm":90,"depth_mm":400}},"thoughtSignature":"TS1"}]},
          "finishReason":"STOP"}],
         "usageMetadata":{"promptTokenCount":30,"candidatesTokenCount":12},"modelVersion":"gemini-2.5-flash"}
        """);
        using var client = new GeminiClient(new GeminiOptions("g-key"), handler.CreateClient());
        var response = await client.CompleteAsync(
            [ChatMessage.System("Be precise."), ChatMessage.User("As?")],
            new ChatOptions { Tools = [AreaTool()], MaxTokens = 256 });

        var req = handler.Requests[0];
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent", req.Uri.ToString());
        Assert.Equal("g-key", req.Headers["x-goog-api-key"]);
        var body = req.Json;
        Assert.Equal("Be precise.", body.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal("user", body.GetProperty("contents")[0].GetProperty("role").GetString());
        var decl = body.GetProperty("tools")[0].GetProperty("functionDeclarations")[0];
        Assert.Equal("steel_area", decl.GetProperty("name").GetString());
        Assert.False(decl.GetProperty("parameters").TryGetProperty("additionalProperties", out _));
        Assert.Equal("AUTO", body.GetProperty("toolConfig").GetProperty("functionCallingConfig").GetProperty("mode").GetString());
        Assert.Equal(256, body.GetProperty("generationConfig").GetProperty("maxOutputTokens").GetInt32());

        Assert.Equal(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.Equal("Calling tool.", response.Text);
        var call = Assert.Single(response.ToolCalls);
        Assert.Equal(90, call.Arguments.GetProperty("moment_knm").GetInt32());
        Assert.Equal(new ChatUsage(30, 12), response.Usage);

        // Second turn replays the model parts verbatim (thought signature) and sends functionResponse.
        handler.RespondJson("""{"candidates":[{"content":{"role":"model","parts":[{"text":"As = 650 mm2"}]},"finishReason":"STOP"}]}""");
        var final = await client.CompleteAsync([
            ChatMessage.User("As?"), response.Message, ChatMessage.ToolResult(call.Id, call.Name, "650"),
        ]);
        var contents = handler.Requests[1].Json.GetProperty("contents");
        Assert.Equal("model", contents[1].GetProperty("role").GetString());
        Assert.Equal("TS1", contents[1].GetProperty("parts")[1].GetProperty("thoughtSignature").GetString());
        var fr = contents[2].GetProperty("parts")[0].GetProperty("functionResponse");
        Assert.Equal("steel_area", fr.GetProperty("name").GetString());
        Assert.Equal("650", fr.GetProperty("response").GetProperty("result").GetString());
        Assert.Equal("As = 650 mm2", final.Text);
    }

    [Fact]
    public async Task Gemini_streaming_and_safety_block()
    {
        const string sse = """
        data: {"candidates":[{"content":{"role":"model","parts":[{"text":"Bridge "}]}}]}

        data: {"candidates":[{"content":{"role":"model","parts":[{"text":"deck."}]},"finishReason":"MAX_TOKENS"}],"usageMetadata":{"promptTokenCount":3,"candidatesTokenCount":2}}

        """;
        var handler = new FakeHttpHandler().RespondSse(sse);
        using var client = new GeminiClient(new GeminiOptions("k") { Model = "gemini-2.5-pro" }, handler.CreateClient());
        var response = await client.StreamAsync([ChatMessage.User("x")]).CollectAsync();
        Assert.Contains("gemini-2.5-pro:streamGenerateContent?alt=sse", handler.Requests[0].Uri.ToString());
        Assert.Equal("Bridge deck.", response.Text);
        Assert.Equal(ChatFinishReason.Length, response.FinishReason);
        Assert.Equal(ChatFinishReason.ContentFilter, GeminiClient.MapFinishReason("SAFETY"));
    }
}
