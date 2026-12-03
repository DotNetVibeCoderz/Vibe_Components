// EngineeringRag: offline document questions, a tool the model can call, and an optional live LLM run.
// Docs: docs/en/ai-agents.md
using System.Globalization;
using CivilEngineering.AI.Agents;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;
using CivilEngineering.AI.Rag;
using CivilEngineering.AI.Tools;

// 1. Retrieval without any API key: BM25 plus an extractive answer with citations.
var rag = new RagPipeline();
rag.AddText("Project specification", """
    # Concrete
    Columns and beams use concrete with f'c 30 MPa. Slabs use f'c 25 MPa.
    The concrete cover of exterior columns is 40 mm.

    # Steel
    Structural steel is grade BJ 41 with a yield stress of 250 MPa.
    """, source: "spec.md");
RagAnswer answer = await rag.AskAsync("What is the concrete cover of exterior columns?");
Console.WriteLine(answer.ToMarkdown());
Console.WriteLine($"Used an LLM: {answer.UsedLlm}");

// 2. A tool is a name, a description, a JSON schema and a delegate.
Tool beamMoment = Tool.Create(
    "simple_beam_moment",
    "Maximum bending moment (kN.m) of a simply supported beam under a uniform load.",
    JsonSchema.Object()
        .Number("span_m", "Span in metres", minimum: 0)
        .Number("load_kn_per_m", "Uniform load in kN/m"),
    args =>
    {
        double span = args.GetRequiredDouble("span_m");
        double load = args.GetRequiredDouble("load_kn_per_m");
        return (load * span * span / 8).ToString("F2", CultureInfo.InvariantCulture) + " kN.m";
    });

ToolInvocation invocation = await beamMoment.InvokeAsync(
    ToolCall.FromJsonText("call-1", beamMoment.Name, """{"span_m": 6, "load_kn_per_m": 20}"""));
Console.WriteLine($"\nTool result: {invocation.Result}");

// 3. Live agent loop. Runs only with `--live` and a provider configured through environment variables.
if (!args.Contains("--live"))
{
    Console.WriteLine("Pass --live (with e.g. ANTHROPIC_API_KEY or CENET_LLM_PROVIDER=ollama set) to run the agent loop.");
    return;
}

if (LlmClientFactory.TryFromEnvironment(out ILlmClient? llm))
{
    AgentResult result = await AgentLoop.RunAsync(
        llm, "A 6 m simply supported beam carries 20 kN/m. What is the maximum moment?",
        [beamMoment], systemPrompt: "You are a structural engineer. Use the tools for every calculation.");
    Console.WriteLine($"{llm.Provider}/{llm.Model}: {result.FinalText} ({result.Usage.TotalTokens} tokens)");
}
else
{
    Console.WriteLine("No LLM provider is configured.");
}
