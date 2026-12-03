using System.Globalization;
using CivilEngineering.AI.Agents;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;
using CivilEngineering.AI.Tools;

namespace CivilEngineering.AI.Tests;

public class ToolsAndAgentTests
{
    private static Tool MomentTool() => Tool.Create(
        "beam_moment",
        "Maximum bending moment (kN*m) of a simply supported beam under a uniform load: M = w L^2 / 8.",
        JsonSchema.Object().Number("span_m", "Span in metres", minimum: 0).Number("load_kn_per_m", "Uniform load in kN/m"),
        args =>
        {
            var l = args.GetRequiredDouble("span_m");
            var w = args.GetRequiredDouble("load_kn_per_m");
            return (w * l * l / 8).ToString("0.###", CultureInfo.InvariantCulture);
        });

    [Fact]
    public void Schema_builder_emits_expected_json()
    {
        var schema = JsonSchema.Object("Beam input")
            .Number("span_m", "Span", minimum: 0, maximum: 100)
            .String("material", enumValues: ["steel", "concrete"], required: false)
            .Integer("count")
            .Boolean("continuous", required: false)
            .Array("loads", "number", minItems: 1)
            .Object("section", JsonSchema.Object().Number("b_mm").Number("h_mm"))
            .Build();
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.Equal("Beam input", schema.GetProperty("description").GetString());
        var props = schema.GetProperty("properties");
        Assert.Equal(100, props.GetProperty("span_m").GetProperty("maximum").GetDouble());
        Assert.Equal("concrete", props.GetProperty("material").GetProperty("enum")[1].GetString());
        Assert.Equal("number", props.GetProperty("loads").GetProperty("items").GetProperty("type").GetString());
        Assert.Equal("object", props.GetProperty("section").GetProperty("type").GetString());
        var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(["span_m", "count", "loads", "section"], required);
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Throws<ArgumentException>(() => JsonSchema.Object().Number("a").Number("a"));
    }

    [Fact]
    public async Task Registry_invokes_tools_and_reports_errors()
    {
        var registry = new ToolRegistry([MomentTool()]);
        Assert.Throws<ArgumentException>(() => registry.Add(MomentTool()));
        Assert.Throws<ArgumentException>(() => Tool.Create("bad name", "d", JsonSchema.Empty(), (_, _) => ValueTask.FromResult("")));

        var ok = await registry.InvokeAsync(ToolCall.FromJsonText("1", "beam_moment", """{"span_m":6,"load_kn_per_m":10}"""));
        Assert.False(ok.IsError);
        Assert.Equal("45", ok.Result);

        var missing = await registry.InvokeAsync(ToolCall.FromJsonText("2", "beam_moment", """{"span_m":6}"""));
        Assert.True(missing.IsError);
        Assert.Contains("load_kn_per_m", missing.Result);

        var unknown = await registry.InvokeAsync(ToolCall.FromJsonText("3", "nope", "{}"));
        Assert.True(unknown.IsError);
        Assert.Contains("beam_moment", unknown.Result);

        var badJson = await registry.InvokeAsync(ToolCall.FromJsonText("4", "beam_moment", "{oops"));
        Assert.True(badJson.IsError);
    }

    [Fact]
    public async Task Agent_loop_executes_tools_and_returns_final_answer_with_trace()
    {
        var handler = new FakeHttpHandler()
            .RespondJson("""
            {"content":[{"type":"tool_use","id":"t1","name":"beam_moment","input":{"span_m":6,"load_kn_per_m":10}},
                        {"type":"tool_use","id":"t2","name":"beam_moment","input":{"span_m":8,"load_kn_per_m":10}}],
             "stop_reason":"tool_use","usage":{"input_tokens":100,"output_tokens":30}}
            """)
            .RespondJson("""
            {"content":[{"type":"text","text":"6 m: 45 kN*m; 8 m: 80 kN*m."}],"stop_reason":"end_turn","usage":{"input_tokens":180,"output_tokens":15}}
            """);
        using var client = new AnthropicClient(new AnthropicOptions("k"), handler.CreateClient());
        var steps = 0;
        var result = await AgentLoop.RunAsync(client,
            [ChatMessage.System("Engineer."), ChatMessage.User("Compare 6 m and 8 m spans at 10 kN/m.")],
            new ToolRegistry([MomentTool()]), maxSteps: 4, onStep: _ => steps++);

        Assert.Equal("6 m: 45 kN*m; 8 m: 80 kN*m.", result.FinalText);
        Assert.Equal(2, result.Steps.Count);
        Assert.Equal(2, steps);
        Assert.False(result.ReachedMaxSteps);
        Assert.Equal(new ChatUsage(280, 45), result.Usage);
        var invocations = result.ToolInvocations.ToList();
        Assert.Equal(["45", "80"], invocations.Select(i => i.Result).ToArray());

        // The second request carries both tool results in one user message.
        var msgs = handler.Requests[1].Json.GetProperty("messages");
        var resultsMsg = msgs[msgs.GetArrayLength() - 1];
        Assert.Equal(2, resultsMsg.GetProperty("content").GetArrayLength());
        Assert.Equal("80", resultsMsg.GetProperty("content")[1].GetProperty("content").GetString());
        Assert.Equal(6, result.Messages.Count); // system, user, assistant, tool, tool, final assistant
    }

    [Fact]
    public async Task Agent_loop_stops_at_max_steps()
    {
        var handler = new FakeHttpHandler();
        for (var i = 0; i < 2; i++)
            handler.RespondJson("""{"choices":[{"finish_reason":"tool_calls","message":{"content":null,"tool_calls":[{"id":"c","type":"function","function":{"name":"beam_moment","arguments":"{\"span_m\":1,\"load_kn_per_m\":8}"}}]}}]}""");
        using var client = new OpenAiCompatibleClient(OpenAiCompatibleOptions.OpenAI("k"), handler.CreateClient());
        var result = await AgentLoop.RunAsync(client, "loop", [MomentTool()], maxSteps: 2);
        Assert.True(result.ReachedMaxSteps);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("1", result.ToolInvocations.First().Result);
    }

    [Fact]
    public void Factory_reads_environment_with_precedence_and_overrides()
    {
        static Func<string, string?> Env(params (string, string)[] vars)
        {
            var d = vars.ToDictionary(v => v.Item1, v => v.Item2);
            return k => d.TryGetValue(k, out var v) ? v : null;
        }

        Assert.Null(LlmClientFactory.SettingsFromEnvironment(Env()));
        Assert.False(LlmClientFactory.TryFromEnvironment(out _, getEnvironmentVariable: Env()));

        var s = LlmClientFactory.SettingsFromEnvironment(Env(("OPENAI_API_KEY", "o"), ("ANTHROPIC_API_KEY", "a")))!;
        Assert.Equal(LlmProvider.Anthropic, s.Provider);

        var c = LlmClientFactory.FromEnvironment(getEnvironmentVariable: Env(("ANTHROPIC_API_KEY", "a"), ("CENET_LLM_MODEL", AnthropicModels.Opus)));
        Assert.Equal("anthropic", c.Provider);
        Assert.Equal("claude-opus-5-5", c.Model);

        var az = LlmClientFactory.FromEnvironment(getEnvironmentVariable: Env(
            ("CENET_LLM_PROVIDER", "azure"), ("AZURE_OPENAI_ENDPOINT", "https://x.openai.azure.com"), ("AZURE_OPENAI_KEY", "k"), ("AZURE_OPENAI_DEPLOYMENT", "dep")));
        Assert.Equal("azure-openai", az.Provider);
        Assert.Equal("dep", az.Model);

        var ollama = LlmClientFactory.FromEnvironment(getEnvironmentVariable: Env(("OLLAMA_BASE_URL", "http://gpu:11434")));
        Assert.Equal("ollama", ollama.Provider);
        Assert.Equal("http://gpu:11434/v1/chat/completions", ((OpenAiCompatibleClient)ollama).Endpoint.ToString());

        var gem = LlmClientFactory.FromEnvironment(getEnvironmentVariable: Env(("GEMINI_API_KEY", "g")));
        Assert.Equal("gemini", gem.Provider);

        Assert.Throws<InvalidOperationException>(() => LlmClientFactory.FromEnvironment(getEnvironmentVariable: Env(("CENET_LLM_PROVIDER", "openai"))));
        Assert.Throws<InvalidOperationException>(() => LlmClientFactory.FromEnvironment(getEnvironmentVariable: Env(("CENET_LLM_PROVIDER", "foo"))));
    }

    [Fact]
    public async Task Sse_reader_handles_multiline_data_comments_and_missing_trailing_blank()
    {
        var text = ": keep-alive\nevent: a\ndata: line1\ndata: line2\n\ndata:{\"x\":1}";
        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
        var events = new List<SseReader.SseEvent>();
        await foreach (var e in SseReader.ReadAsync(ms)) events.Add(e);
        Assert.Equal(2, events.Count);
        Assert.Equal("a", events[0].Event);
        Assert.Equal("line1\nline2", events[0].Data);
        Assert.Equal("{\"x\":1}", events[1].Data);
    }

    [Fact]
    public async Task AskAsync_extension_sends_system_and_user()
    {
        var handler = new FakeHttpHandler().RespondJson("""{"content":[{"type":"text","text":"42"}],"stop_reason":"end_turn","usage":{}}""");
        using var client = new AnthropicClient(new AnthropicOptions("k") { Model = AnthropicModels.Haiku }, handler.CreateClient());
        Assert.Equal("42", await client.AskAsync("q", "sys"));
        Assert.Equal("claude-haiku-5-5", handler.Requests[0].Json.GetProperty("model").GetString());
    }
}
