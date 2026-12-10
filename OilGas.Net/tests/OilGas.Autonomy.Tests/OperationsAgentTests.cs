using System.Net;
using System.Text;
using System.Text.Json;
using OilGas.AI.Llm;
using OilGas.Autonomy.Agents;
using OilGas.DigitalTwin;

namespace OilGas.Autonomy.Tests;

public class OperationsAgentTests
{
    /// <summary>Scripted OpenAI-compatible endpoint: no network.</summary>
    private sealed class FakeLlm : HttpMessageHandler
    {
        private readonly Queue<string> _responses = new();
        public List<string> Requests { get; } = [];

        public FakeLlm ToolCall(string name, string argsJson)
        {
            var args = JsonSerializer.Serialize(argsJson);
            _responses.Enqueue($$$"""{"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_{{{_responses.Count}}}","type":"function","function":{"name":"{{{name}}}","arguments":{{{args}}}}}]},"finish_reason":"tool_calls"}]}""");
            return this;
        }

        public FakeLlm Answer(string text)
        {
            _responses.Enqueue($$$"""{"choices":[{"message":{"role":"assistant","content":{{{JsonSerializer.Serialize(text)}}}},"finish_reason":"stop"}]}""");
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(ct));
            var body = _responses.Count > 0 ? _responses.Dequeue() : """{"choices":[{"message":{"role":"assistant","content":"done"},"finish_reason":"stop"}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static async Task<(DemoOilfield Field, OperationsAgent Agent, FakeLlm Llm)> Create(AutonomyMode mode, Action<FakeLlm> script)
    {
        var field = DemoOilfield.Create(new DemoOilfieldOptions { RandomUpsets = false });
        await field.StepAsync(TimeSpan.FromSeconds(1));
        var llm = new FakeLlm();
        script(llm);
        var client = new OpenAiChatClient(new LlmOptions { BaseUrl = "http://fake.local/v1", ApiKey = "test" }, new HttpClient(llm));
        return (field, new OperationsAgent(field, client, mode: mode), llm);
    }

    private const string Raise = """{"tag":"WELL-01.CHOKE_SP","value":52,"reason":"more oil"}""";

    private static double ChokeSp(DemoOilfield f) => f.Driver.GetValue("WELL-01.CHOKE_SP");

    [Fact]
    public async Task Advisory_NeverApplies()
    {
        var (field, agent, llm) = await Create(AutonomyMode.Advisory, l => l.ToolCall("get_kpis", "{}").ToolCall("apply_setpoint", Raise).Answer("Recommend opening WELL-01 choke."));
        await using var _ = field;
        double before = ChokeSp(field);
        var answer = await agent.AskAsync("Optimise WELL-01");
        Assert.Equal("Recommend opening WELL-01 choke.", answer);
        Assert.Equal(before, ChokeSp(field));
        var rec = agent.DecisionLog.Single(d => d.Tool == "apply_setpoint");
        Assert.False(rec.Applied);
        Assert.Contains("advisory", rec.Result);
        Assert.Contains(agent.DecisionLog, d => d.Tool == "get_kpis" && d.Result.Contains("Oil rate"));
        Assert.Contains("\"apply_setpoint\"", llm.Requests[0]); // tools offered to the model
        Assert.Contains("\"create_work_order\"", llm.Requests[0]);
    }

    [Fact]
    public async Task Supervised_RequiresApproval()
    {
        var (field, agent, _) = await Create(AutonomyMode.SupervisedAutonomous, l => l.ToolCall("apply_setpoint", Raise).Answer("a").ToolCall("apply_setpoint", Raise).Answer("b").ToolCall("apply_setpoint", Raise).Answer("c"));
        await using var _f = field;
        double before = ChokeSp(field);

        await agent.AskAsync("no approver configured");
        Assert.Equal(before, ChokeSp(field));
        Assert.Contains("awaiting approval", agent.DecisionLog[^1].Result);

        agent.ApprovalCallback = _ => false;
        await agent.AskAsync("denied");
        Assert.Equal(before, ChokeSp(field));
        Assert.Contains("denied", agent.DecisionLog[^1].Result);

        ApprovalRequest? seen = null;
        agent.ApprovalCallback = r => { seen = r; return true; };
        await agent.AskAsync("approved");
        Assert.NotNull(seen);
        Assert.Equal(52, ChokeSp(field), 6);
        Assert.True(agent.DecisionLog[^1].Applied);
    }

    [Fact]
    public async Task Autonomous_AppliesWithinEnvelope_ClampsAndRejects()
    {
        var (field, agent, _) = await Create(AutonomyMode.Autonomous, l => l
            .ToolCall("apply_setpoint", """{"tag":"WELL-01.CHOKE_SP","value":150,"reason":"max"}""")
            .ToolCall("apply_setpoint", """{"tag":"COMP-01.RUN","value":0,"reason":"test"}""")
            .ToolCall("create_work_order", """{"asset_id":"ESP-01","title":"Check ESP","priority":"High"}""")
            .Answer("ok"));
        await using var _f = field;
        double before = ChokeSp(field);
        await agent.AskAsync("go");
        Assert.Equal(before + 10, ChokeSp(field), 6); // clamped to the rate limit, not 150
        var applies = agent.DecisionLog.Where(d => d.Tool == "apply_setpoint").ToList();
        Assert.True(applies[0].Applied);
        Assert.Contains("Clamped", applies[0].Result);
        Assert.False(applies[1].Applied); // no constraint for the compressor run command (fail-safe)
        Assert.Contains("Rejected", applies[1].Result);
        Assert.Contains(field.WorkOrders.All, w => w.AssetId == "ESP-01" && w.Source == "OPS-AGENT");

        // manual override blocks the agent even in autonomous mode
        agent.Guard.Envelope.SetManualOverride("WELL-01");
        var res = agent.InvokeTool("apply_setpoint", """{"tag":"WELL-01.CHOKE_SP","value":40,"reason":"x"}""");
        Assert.Contains("manual override", res);
        Assert.Equal(before + 10, ChokeSp(field), 6);
    }

    [Fact]
    public async Task ProposeAndStatusTools_NeverWrite()
    {
        var (field, agent, _) = await Create(AutonomyMode.Autonomous, _ => { });
        await using var _f = field;
        double before = ChokeSp(field);
        var p = agent.InvokeTool("propose_setpoint", Raise);
        Assert.Contains("\"applied\":false", p);
        Assert.Equal(before, ChokeSp(field));
        Assert.Contains("ESP.AMPS", agent.InvokeTool("get_well_status", """{"well":"WELL-02"}"""));
        Assert.Contains("alarms", agent.InvokeTool("list_alarms", """{"min_priority":"High"}"""));
    }
}
