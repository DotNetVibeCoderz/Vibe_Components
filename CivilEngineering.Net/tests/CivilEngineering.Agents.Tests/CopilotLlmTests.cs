using System.Runtime.CompilerServices;
using System.Text.Json;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.Agents.Tests;

/// <summary>Plays back scripted responses and records every request.</summary>
internal sealed class ScriptedLlm(params ChatResponse[] script) : ILlmClient
{
    private int _next;
    public List<(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)> Requests { get; } = [];
    public string Provider => "fake";
    public string Model => "fake-model";

    public Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Requests.Add(([.. messages], options));
        return Task.FromResult(script[_next++]);
    }

    public async IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new ChatStreamUpdate(null, await CompleteAsync(messages, options, cancellationToken));
    }

    public static ChatResponse Say(string text, ChatFinishReason reason = ChatFinishReason.Stop) => new(ChatMessage.Assistant(text), reason, new ChatUsage(10, 5), "fake-model");

    public static ChatResponse Call(string tool, string json) =>
        new(ChatMessage.Assistant(null, [ToolCall.FromJsonText("call-" + tool, tool, json)]), ChatFinishReason.ToolCalls, new ChatUsage(10, 5), "fake-model");
}

public class CopilotLlmTests
{
    [Fact]
    public async Task Model_routes_calls_a_tool_and_answers()
    {
        var llm = new ScriptedLlm(
            ScriptedLlm.Call("route_to_agent", """{"agent":"hydrology"}"""),
            ScriptedLlm.Call("hydrology_rational", """{"runoff_coefficient":0.7,"area_ha":12,"intensity_mm_h":100}"""),
            ScriptedLlm.Say("The design discharge is 2.34 m³/s."));
        var a = await new EngineeringCopilot(llm).AskAsync("Design discharge for my drain?");

        Assert.Equal("hydrology", a.Agent);
        Assert.Equal(CopilotRouting.Model, a.Routing);
        Assert.True(a.UsedLlm);
        Assert.True(a.Succeeded);
        Assert.Equal("The design discharge is 2.34 m³/s.", a.Text);
        Assert.Equal(45, a.Usage.TotalTokens);
        Assert.Contains("2.3352", Assert.Single(a.ToolInvocations).Result);

        Assert.Equal(["route_to_agent"], llm.Requests[0].Options!.Tools!.Select(t => t.Name));
        Assert.Equal(ToolChoiceMode.Required, llm.Requests[0].Options!.ToolChoice);
        Assert.All(llm.Requests[1].Options!.Tools!, t => Assert.StartsWith("hydrology_", t.Name));
        Assert.Equal(ToolChoiceMode.Auto, llm.Requests[1].Options!.ToolChoice);
        var result = llm.Requests[2].Messages[^1];
        Assert.Equal(ChatRole.Tool, result.Role);
        Assert.Contains("2.3352", result.Text);
    }

    [Fact]
    public async Task Agent_recovers_from_an_invalid_tool_call()
    {
        var llm = new ScriptedLlm(
            ScriptedLlm.Call("bim_query", """{"query":"IfcWall["}"""),
            ScriptedLlm.Call("bim_query", """{"query":"IfcWall"}"""),
            ScriptedLlm.Say("30 walls."));
        var r = await new BimAgent().RunAsync(llm, "How many walls?");
        var calls = r.ToolInvocations.ToList();
        Assert.True(calls[0].IsError);
        Assert.Equal(30, JsonDocument.Parse(calls[1].Result).RootElement.GetProperty("count").GetInt32());
        Assert.True(llm.Requests[1].Messages[^1].IsError);
        Assert.Equal("30 walls.", r.FinalText);
    }

    [Theory]
    [InlineData("Clash detection on the office model", "bim", CopilotRouting.Keywords)]
    [InlineData("Tell me a story", "general", CopilotRouting.None)]
    public async Task Text_instead_of_a_routing_call_falls_back(string question, string agent, CopilotRouting routing)
    {
        var llm = new ScriptedLlm(ScriptedLlm.Say("I think BIM."), ScriptedLlm.Say("Done."));
        var a = await new EngineeringCopilot(llm).AskAsync(question);
        Assert.Equal((agent, routing), (a.Agent!, a.Routing));
        Assert.Equal("Done.", a.Text);
    }

    [Fact]
    public async Task Refusals_and_step_limits_are_reported()
    {
        var refusal = await new EngineeringCopilot(new ScriptedLlm(ScriptedLlm.Call("route_to_agent", """{"agent":"general"}"""), ScriptedLlm.Say("", ChatFinishReason.Refusal))).AskAsync("x");
        Assert.False(refusal.Succeeded);
        Assert.Contains("declined", refusal.Text);

        var loop = await new EngineeringCopilot(new ScriptedLlm(ScriptedLlm.Call("route_to_agent", """{"agent":"cost"}"""), ScriptedLlm.Call("cost_unit_rates", "{}"))) { MaxSteps = 1 }.AskAsync("x");
        Assert.False(loop.Succeeded);
        Assert.Contains("Stopped after 1 steps", loop.Text);
    }
}
