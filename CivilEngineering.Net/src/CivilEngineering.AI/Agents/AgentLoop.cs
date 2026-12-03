using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Tools;

namespace CivilEngineering.AI.Agents;

/// <summary>One model turn of an agent run and the tools it triggered.</summary>
/// <param name="Index">Zero-based step index.</param>
/// <param name="Response">The model response for this step.</param>
/// <param name="ToolInvocations">Tools executed after this response (empty on the final step).</param>
public sealed record AgentStep(int Index, ChatResponse Response, IReadOnlyList<ToolInvocation> ToolInvocations);

/// <summary>Result of <see cref="AgentLoop.RunAsync(ILlmClient, IEnumerable{ChatMessage}, ToolRegistry, int, ChatOptions?, Action{AgentStep}?, CancellationToken)"/>.</summary>
/// <param name="FinalText">The final assistant answer.</param>
/// <param name="Messages">Full transcript including the input messages, assistant turns and tool results.</param>
/// <param name="Steps">Trace of model turns and tool executions.</param>
/// <param name="Usage">Usage summed over all steps.</param>
/// <param name="FinishReason">Finish reason of the last model turn.</param>
/// <param name="ReachedMaxSteps">True when the loop stopped because the step budget ran out while the model still wanted tools.</param>
public sealed record AgentResult(
    string FinalText,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<AgentStep> Steps,
    ChatUsage Usage,
    ChatFinishReason FinishReason,
    bool ReachedMaxSteps)
{
    /// <summary>All tool invocations across all steps, in order.</summary>
    public IEnumerable<ToolInvocation> ToolInvocations => Steps.SelectMany(s => s.ToolInvocations);
}

/// <summary>
/// The manual tool-use loop: call the model, execute every requested tool (in parallel), feed all results back
/// in one turn, and repeat until the model answers without tool calls or the step budget runs out.
/// Works with any <see cref="ILlmClient"/>.
/// </summary>
public static class AgentLoop
{
    /// <summary>Runs the loop over an existing conversation.</summary>
    /// <param name="client">Chat client.</param>
    /// <param name="messages">Initial conversation (system + user messages, possibly prior turns).</param>
    /// <param name="tools">Tools the model may call.</param>
    /// <param name="maxSteps">Maximum number of model calls (at least 1).</param>
    /// <param name="options">Request options; <see cref="ChatOptions.Tools"/> is filled from <paramref name="tools"/>.</param>
    /// <param name="onStep">Optional callback after each step (progress UI, logging).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<AgentResult> RunAsync(
        ILlmClient client,
        IEnumerable<ChatMessage> messages,
        ToolRegistry tools,
        int maxSteps = 8,
        ChatOptions? options = null,
        Action<AgentStep>? onStep = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSteps, 1);

        var transcript = new List<ChatMessage>(messages);
        var steps = new List<AgentStep>();
        var requestOptions = (options ?? new ChatOptions()) with { Tools = tools.Count > 0 ? tools.Definitions : null };
        var usage = default(ChatUsage);

        for (var step = 0; step < maxSteps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await client.CompleteAsync(transcript, requestOptions, cancellationToken).ConfigureAwait(false);
            usage += response.Usage;
            transcript.Add(response.Message);

            var wantsTools = response.ToolCalls.Count > 0
                && response.FinishReason is not (ChatFinishReason.Refusal or ChatFinishReason.ContentFilter);
            if (!wantsTools)
            {
                var finalStep = new AgentStep(step, response, []);
                steps.Add(finalStep);
                onStep?.Invoke(finalStep);
                return new AgentResult(response.Text, transcript, steps, usage, response.FinishReason, false);
            }

            // Execute all calls concurrently and return every result (errors included) in order.
            var calls = response.ToolCalls;
            var tasks = new Task<ToolInvocation>[calls.Count];
            for (var i = 0; i < calls.Count; i++) tasks[i] = tools.InvokeAsync(calls[i], cancellationToken);
            var invocations = await Task.WhenAll(tasks).ConfigureAwait(false);
            foreach (var inv in invocations)
                transcript.Add(ChatMessage.ToolResult(inv.Call.Id, inv.Call.Name, inv.Result, inv.IsError));

            var agentStep = new AgentStep(step, response, invocations);
            steps.Add(agentStep);
            onStep?.Invoke(agentStep);
        }

        var last = steps[^1].Response;
        return new AgentResult(last.Text, transcript, steps, usage, last.FinishReason, true);
    }

    /// <summary>Runs the loop from a single user prompt with an optional system prompt.</summary>
    public static Task<AgentResult> RunAsync(
        ILlmClient client,
        string userPrompt,
        IEnumerable<Tool> tools,
        string? systemPrompt = null,
        int maxSteps = 8,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var messages = new List<ChatMessage>(2);
        if (!string.IsNullOrEmpty(systemPrompt)) messages.Add(ChatMessage.System(systemPrompt));
        messages.Add(ChatMessage.User(userPrompt));
        var registry = tools as ToolRegistry ?? new ToolRegistry(tools);
        return RunAsync(client, messages, registry, maxSteps, options, null, cancellationToken);
    }
}
