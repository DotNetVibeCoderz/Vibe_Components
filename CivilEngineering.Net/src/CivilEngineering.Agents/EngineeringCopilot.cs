using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Offline;
using CivilEngineering.Agents.Tools;
using CivilEngineering.AI.Agents;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Tools;

namespace CivilEngineering.Agents;

/// <summary>How an agent was chosen.</summary>
public enum CopilotRouting
{
    /// <summary>The question was not understood, so no agent was chosen.</summary>
    None,
    /// <summary>English or Indonesian keywords.</summary>
    Keywords,
    /// <summary>The language model called the routing tool.</summary>
    Model,
}

/// <summary>An answer of the <see cref="EngineeringCopilot"/>.</summary>
/// <param name="Question">The question.</param>
/// <param name="Text">Answer in Markdown.</param>
/// <param name="Agent">Key of the agent that answered, or null when none was chosen.</param>
/// <param name="Routing">How the agent was chosen.</param>
/// <param name="ToolInvocations">Tools that ran, in order.</param>
/// <param name="UsedLlm">True when a language model wrote the answer.</param>
/// <param name="Usage">Token usage, including routing.</param>
public sealed record CopilotAnswer(string Question, string Text, string? Agent, CopilotRouting Routing, IReadOnlyList<ToolInvocation> ToolInvocations, bool UsedLlm, ChatUsage Usage)
{
    /// <summary>False when the question was not understood, inputs were missing, or a tool failed in offline mode.</summary>
    public bool Succeeded { get; init; } = true;
}

/// <summary>
/// Routes engineering questions to the right agent. With a language model, the model picks the agent and the agent calls its
/// tools. Without one, the copilot is deterministic: it matches English and Indonesian keywords, reads numbers and units from
/// the question, runs the best tool and formats the result, stating every assumed input.
/// </summary>
/// <example>
/// <code>
/// var copilot = new EngineeringCopilot();   // offline, no API key
/// var answer = await copilot.AskAsync("Hitung debit rencana metode rasional dengan C = 0,7, intensitas 100 mm/jam dan luas 12 ha");
/// Console.WriteLine(answer.Text);
/// </code>
/// </example>
public sealed class EngineeringCopilot
{
    private const string RouteTool = "route_to_agent";
    private readonly ILlmClient? _client;

    /// <summary>Creates a copilot.</summary>
    /// <param name="client">Chat client, or null for offline mode.</param>
    /// <param name="agents">Agents to route to; null uses <see cref="EngineeringAgents.CreateAll"/>.</param>
    public EngineeringCopilot(ILlmClient? client = null, IReadOnlyList<EngineeringAgent>? agents = null)
    {
        _client = client;
        Agents = agents ?? EngineeringAgents.CreateAll();
        if (Agents.Count == 0) throw new ArgumentException("At least one agent is required.", nameof(agents));
    }

    /// <summary>Available agents.</summary>
    public IReadOnlyList<EngineeringAgent> Agents { get; }

    /// <summary>True when no language model is used.</summary>
    public bool IsOffline => _client is null;

    /// <summary>Maximum model calls per answer (routing excluded).</summary>
    public int MaxSteps { get; init; } = 8;

    /// <summary>Options for model requests.</summary>
    public ChatOptions? ChatOptions { get; init; }

    /// <summary>Picks an agent by keywords; null when nothing in the question is recognised.</summary>
    public EngineeringAgent? RouteByKeywords(string question) => Best(new QuestionText(question))?.Agent;

    /// <summary>Answers a question.</summary>
    /// <exception cref="LlmException">The language model request failed.</exception>
    public async Task<CopilotAnswer> AskAsync(string question, Action<AgentStep>? onStep = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        if (_client is null) return await AnswerOfflineAsync(question, cancellationToken).ConfigureAwait(false);

        var (agent, routing, usage) = await RouteByModelAsync(_client, question, cancellationToken).ConfigureAwait(false);
        var r = await agent.RunAsync(_client, question, null, MaxSteps, ChatOptions, onStep, cancellationToken).ConfigureAwait(false);
        string text = r.FinalText;
        if (r.ReachedMaxSteps) text = Append(text, $"Stopped after {MaxSteps} steps without a final answer.");
        else if (r.FinishReason is ChatFinishReason.Refusal or ChatFinishReason.ContentFilter) text = Append(text, "The model declined to answer this question.");
        else if (r.FinishReason == ChatFinishReason.Length) text = Append(text, "The answer was cut off at the output token limit.");
        return new CopilotAnswer(question, text, agent.Name, routing, [.. r.ToolInvocations], true, usage + r.Usage)
        {
            Succeeded = !r.ReachedMaxSteps && r.FinishReason is not (ChatFinishReason.Refusal or ChatFinishReason.ContentFilter) && text.Length > 0,
        };
    }

    private static string Append(string text, string note) => text.Length == 0 ? note : $"{text}\n\n{note}";

    private async Task<(EngineeringAgent Agent, CopilotRouting Routing, ChatUsage Usage)> RouteByModelAsync(ILlmClient client, string question, CancellationToken ct)
    {
        var definition = new ToolDefinition(RouteTool, "Hands the question to the specialised engineering agent that should answer it.",
            JsonSchema.Object().String("agent", "Agent to use: " + string.Join(" ", Agents.Select(a => $"{a.Name}: {a.Description}")), enumValues: [.. Agents.Select(a => a.Name)]).Build());
        var options = (ChatOptions ?? new ChatOptions()) with { Tools = [definition], ToolChoice = ToolChoiceMode.Required };
        ChatMessage[] messages =
        [
            ChatMessage.System($"You route civil-engineering questions (English or Indonesian) to agents. Call {RouteTool} exactly once with the best agent. Do not answer the question."),
            ChatMessage.User(question),
        ];
        var response = await client.CompleteAsync(messages, options, ct).ConfigureAwait(false);
        var call = response.ToolCalls.FirstOrDefault(c => c is { Name: RouteTool, ArgumentsValid: true });
        var agent = call is null ? null : Agents.FirstOrDefault(a => a.Name.Equals(call.Arguments.GetString("agent"), StringComparison.OrdinalIgnoreCase));
        if (agent is not null) return (agent, CopilotRouting.Model, response.Usage);
        // Models may answer in text even when a tool call is required: fall back to keywords, then to the general agent.
        if (RouteByKeywords(question) is { } byWords) return (byWords, CopilotRouting.Keywords, response.Usage);
        return (Agents.FirstOrDefault(a => a.Name == "general") ?? Agents[0], CopilotRouting.None, response.Usage);
    }

    private (EngineeringAgent Agent, OfflineIntent Intent)? Best(QuestionText q)
    {
        (EngineeringAgent, OfflineIntent)? best = null;
        int top = OfflineIntent.Threshold - 1;
        foreach (var agent in Agents)
            foreach (var intent in agent.Intents)
                if (intent.Score(q) is var score && score > top) (top, best) = (score, (agent, intent));
        return best;
    }

    private async Task<CopilotAnswer> AnswerOfflineAsync(string question, CancellationToken ct)
    {
        var q = new QuestionText(question);
        bool id = q.IsIndonesian;
        if (Best(q) is not { } match)
            return new CopilotAnswer(question, Help(id), null, CopilotRouting.None, [], false, default) { Succeeded = false };

        var (agent, intent) = match;
        var args = new OfflineArguments(q);
        intent.Read(args);
        if (args.Missing.Count > 0)
        {
            var need = new StringBuilder(id ? $"Pertanyaan ini cocok untuk alat `{intent.Tool}`, tetapi masih kurang:\n" : $"This question fits the tool `{intent.Tool}`, but it still needs:\n");
            foreach (string m in args.Missing) need.Append("- ").Append(m).Append('\n');
            need.Append(id ? $"\nContoh: \"{intent.ExampleIndonesian}\"" : $"\nExample: \"{intent.ExampleEnglish}\"");
            return new CopilotAnswer(question, need.ToString(), agent.Name, CopilotRouting.Keywords, [], false, default) { Succeeded = false };
        }

        var tool = agent.Tools.First(t => t.Name == intent.Tool);
        var invocation = await tool.InvokeAsync(ToolCall.FromJsonText("offline-1", tool.Name, ToolJson.Write(args.Json)), ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        if (invocation.IsError)
        {
            sb.Append(id ? "Perhitungan gagal. " : "The calculation failed. ").Append(invocation.Result);
        }
        else
        {
            sb.Append(intent.Headline(JsonNode.Parse(invocation.Result)!.AsObject(), id)).Append("\n\n");
            if (args.Assumptions.Count > 0)
            {
                sb.Append(id ? "**Asumsi** (sebutkan nilainya dalam pertanyaan untuk mengubahnya):\n" : "**Assumptions** (state a value in the question to change it):\n");
                foreach (string s in args.Assumptions) sb.Append("- ").Append(s).Append('\n');
                sb.Append('\n');
            }
            sb.Append(id ? "**Rincian**\n" : "**Details**\n").Append(ToolResultFormatter.ToMarkdown(invocation.Result, id));
        }
        return new CopilotAnswer(question, sb.ToString(), agent.Name, CopilotRouting.Keywords, [invocation], false, default) { Succeeded = !invocation.IsError };
    }

    private string Help(bool id)
    {
        var sb = new StringBuilder(id
            ? "Maaf, mode offline tidak mengenali pertanyaan ini. Contoh pertanyaan yang bisa dijawab tanpa model bahasa:\n"
            : "Offline mode does not recognise this question. Questions it can answer without a language model:\n");
        foreach (var agent in Agents)
        {
            sb.Append("\n**").Append(agent.Title).Append("**\n");
            foreach (var i in agent.Intents) sb.Append("- ").Append(id ? i.ExampleIndonesian : i.ExampleEnglish).Append('\n');
        }
        return sb.ToString().TrimEnd();
    }
}
