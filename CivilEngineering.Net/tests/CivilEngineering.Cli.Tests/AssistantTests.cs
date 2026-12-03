using System.Runtime.CompilerServices;
using System.Text.Json;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;

namespace CivilEngineering.Cli.Tests;

public class AssistantTests : CliTestBase
{
    private sealed class FakeLlm(Func<int, ChatResponse> reply) : ILlmClient
    {
        private int _n;
        public string Provider => "fake";
        public string Model => "fake-1";
        public Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(reply(_n++));
        public async IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatStreamUpdate(null, await CompleteAsync(messages, options, cancellationToken));
        }
    }

    private static ChatResponse Say(string text) => new(ChatMessage.Assistant(text), ChatFinishReason.Stop, new ChatUsage(10, 5), "fake-1");
    private static ChatResponse Call(string tool, string json) => new(ChatMessage.Assistant(null, [ToolCall.FromJsonText("c", tool, json)]), ChatFinishReason.ToolCalls, new ChatUsage(10, 5), "fake-1");

    [Fact]
    public async Task Ask_offline()
    {
        const string question = "Hitung debit rencana metode rasional dengan C = 0,7, intensitas 100 mm/jam dan luas 12 ha";
        var r = await Ok("ask", question);
        Assert.Contains("2.3352", r.Out);
        Assert.Contains("answering offline", r.Err);
        var j = (await Ok("ask", "--offline", "--json", question)).Json;
        Assert.Equal("hydrology", j.GetProperty("agent").GetString());
        Assert.Equal(2.3352, j.GetProperty("tools")[0].GetProperty("result").GetProperty("peak_discharge_m3_s").GetDouble());

        var unknown = await Run("ask", "--offline", "what", "is", "love");
        Assert.Equal(1, unknown.Code);
        Assert.Contains("Questions it can answer", unknown.Out);

        var styled = await Run(new CliEnvironment { OutputSupportsColour = true }, "ask", "--offline", "IDF curve for R24 = 120 mm");
        Assert.Contains("\u001b[1m", styled.Out);
        Assert.DoesNotContain("**", styled.Out);
        Assert.DoesNotContain("|---", styled.Out);
    }

    [Fact]
    public async Task Ask_with_a_model()
    {
        LlmClientSettings? seen = null;
        var env = new CliEnvironment
        {
            GetVariable = n => n == "ANTHROPIC_API_KEY" ? "test-key" : null,
            CreateClient = s =>
            {
                seen = s;
                return new FakeLlm(n => n switch { 0 => Call("route_to_agent", """{"agent":"general"}"""), 1 => Call("convert_units", """{"value":1,"from":"MPa","to":"kPa"}"""), _ => Say("It is 1000 kPa.") });
            },
        };
        var r = await Run(env, "ask", "--provider", "anthropic", "--model", "my-model", "--verbose", "MPa to kPa?");
        Assert.Equal(0, r.Code);
        Assert.Equal("It is 1000 kPa.\n", r.Out);
        Assert.Contains("convert_units", r.Err);
        Assert.Contains("30 + 15 tokens", r.Err);
        Assert.Equal((LlmProvider.Anthropic, "my-model", "test-key"), (seen!.Provider, seen.Model, seen.ApiKey));

        var failing = env with { CreateClient = _ => new FakeLlm(_ => throw new LlmException("fake", "overloaded", 529)) };
        var f = await Run(failing, "ask", "hello");
        Assert.Equal(1, f.Code);
        Assert.Contains("overloaded", f.Err);
        Assert.Contains("--offline", f.Err);

        var noKey = await Run("ask", "--provider", "openai", "hello");
        Assert.Equal(1, noKey.Code);
        Assert.Contains("API key", noKey.Err);
        Assert.Contains("cannot be combined", await Fails(2, "ask", "--offline", "--provider", "openai", "hello"));
        Assert.Contains("needs a provider", await Fails(1, "ask", "--model", "x", "hello"));
    }

    [Fact]
    public async Task Rag()
    {
        File.WriteAllText(P("spec.md"), "# Concrete specification\n\n## Cover\n\nConcrete cover for footings cast against soil shall be 75 mm.\n\n## Curing\n\nCure for seven days.\n");
        var r = await Ok("rag", "ask", "--docs", Dir, "concrete cover for footings");
        Assert.Contains("75 mm", r.Out);
        Assert.Contains("Concrete specification", r.Out);
        Assert.NotEqual(0, (await Ok("rag", "ask", "--docs", Dir, "--json", "concrete cover")).Json.GetProperty("sources").GetArrayLength());
        Assert.Contains("Folder not found", await Fails(1, "rag", "ask", "--docs", P("none"), "x"));
        Directory.CreateDirectory(P("empty"));
        Assert.Contains("No .md or .txt", await Fails(1, "rag", "ask", "--offline", "--docs", P("empty"), "x"));
    }

    private async Task<List<JsonElement>> Session(string[] args, params string[] lines)
    {
        var r = await Run(new CliEnvironment { Input = new StringReader(string.Join('\n', lines)) }, ["mcp", .. args]);
        Assert.Equal(0, r.Code);
        return [.. r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => { using var d = JsonDocument.Parse(l); return d.RootElement.Clone(); })];
    }

    [Fact]
    public async Task Mcp_session()
    {
        var r = await Session([],
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":"p","method":"ping"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"hydrology_rational","arguments":{"runoff_coefficient":0.7,"area_ha":12,"intensity_mm_h":100}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"hydrology_rational","arguments":{"area_ha":12}}}""",
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"cost_unit_rates"}}""");
        Assert.Equal(6, r.Count); // the notification is not answered
        Assert.All(r, m => Assert.Equal("2.0", m.GetProperty("jsonrpc").GetString()));

        var init = r[0].GetProperty("result");
        Assert.Equal("2025-06-18", init.GetProperty("protocolVersion").GetString());
        Assert.Equal("cenet", init.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.True(init.GetProperty("capabilities").TryGetProperty("tools", out _));
        Assert.Equal("p", r[1].GetProperty("id").GetString());
        Assert.Equal("{}", r[1].GetProperty("result").GetRawText());

        var tools = r[2].GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.Equal(23, tools.Count);
        Assert.All(tools, t => Assert.Equal("object", t.GetProperty("inputSchema").GetProperty("type").GetString()));
        Assert.Contains(tools, t => t.GetProperty("name").GetString() == "bim_clash");

        var ok = r[3].GetProperty("result");
        Assert.False(ok.GetProperty("isError").GetBoolean());
        Assert.Equal("text", ok.GetProperty("content")[0].GetProperty("type").GetString());
        Assert.Contains("2.3352", ok.GetProperty("content")[0].GetProperty("text").GetString());
        var bad = r[4].GetProperty("result");
        Assert.True(bad.GetProperty("isError").GetBoolean());
        Assert.Contains("runoff_coefficient", bad.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.False(r[5].GetProperty("result").GetProperty("isError").GetBoolean());
    }

    [Theory]
    [InlineData("not json", -32700)]
    [InlineData("42", -32600)]
    [InlineData("[]", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", -32600)]
    [InlineData("""{"id":1,"method":"ping"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"resources/list"}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call"}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"nope"}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"ping","params":3}""", -32602)]
    public async Task Mcp_errors_do_not_end_the_session(string line, int code)
    {
        var r = await Session([], line, """{"jsonrpc":"2.0","id":99,"method":"ping"}""");
        Assert.Equal(2, r.Count);
        Assert.Equal(code, r[0].GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(99, r[1].GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Mcp_negotiates_versions_batches_and_the_file_root()
    {
        var r = await Session(["--root", Dir],
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}""",
            """[{"jsonrpc":"2.0","id":2,"method":"ping"},{"jsonrpc":"2.0","method":"notifications/x"},{"jsonrpc":"2.0","id":3,"method":"ping"}]""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"bim_summary","arguments":{"ifc_path":"../secret.ifc"}}}""");
        Assert.Equal("2025-11-25", r[0].GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.Equal(2, r[1].GetArrayLength());
        Assert.Contains("outside the allowed folder", r[2].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }
}
