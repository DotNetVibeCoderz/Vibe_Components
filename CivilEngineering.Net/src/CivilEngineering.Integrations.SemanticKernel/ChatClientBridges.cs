using System.Runtime.CompilerServices;
using CivilEngineering.AI.Chat;
using Meai = Microsoft.Extensions.AI;

namespace CivilEngineering.Integrations.SemanticKernel;

/// <summary>
/// Makes any Microsoft.Extensions.AI <see cref="Meai.IChatClient"/> (OpenAI, Azure AI Inference, Ollama, ONNX, a
/// middleware pipeline, ...) usable as an <see cref="ILlmClient"/>, so it can drive <c>AgentLoop</c>, the engineering
/// agents and the RAG pipeline. Tool calls are returned to the caller (our agent loop executes them); do not wrap
/// the inner client in a function-invoking middleware unless you want it to execute tools itself.
/// </summary>
public sealed class ChatClientLlmClient : ILlmClient
{
    private readonly Meai.IChatClient _client;

    /// <summary>Wraps a chat client.</summary>
    /// <param name="client">The MEAI client.</param>
    /// <param name="model">Default model id (falls back to the client's metadata, then "default").</param>
    /// <param name="provider">Provider key (falls back to the client's metadata, then "meai").</param>
    public ChatClientLlmClient(Meai.IChatClient client, string? model = null, string? provider = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        var metadata = client.GetService(typeof(Meai.ChatClientMetadata)) as Meai.ChatClientMetadata;
        Model = model ?? metadata?.DefaultModelId ?? "default";
        Provider = provider ?? metadata?.ProviderName ?? "meai";
    }

    /// <summary>The wrapped client.</summary>
    public Meai.IChatClient InnerClient => _client;

    /// <inheritdoc />
    public string Provider { get; }

    /// <inheritdoc />
    public string Model { get; }

    /// <inheritdoc />
    public async Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var response = await _client.GetResponseAsync(messages.Select(m => m.ToMeai()), Options(options), cancellationToken).ConfigureAwait(false);
        return response.ToCenet(options?.Model ?? Model);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var updates = new List<Meai.ChatResponseUpdate>();
        await foreach (var u in _client.GetStreamingResponseAsync(messages.Select(m => m.ToMeai()), Options(options), cancellationToken).ConfigureAwait(false))
        {
            updates.Add(u);
            var text = u.Text;
            if (!string.IsNullOrEmpty(text)) yield return new ChatStreamUpdate(text);
        }
        yield return new ChatStreamUpdate(null, Meai.ChatResponseExtensions.ToChatResponse(updates).ToCenet(options?.Model ?? Model));
    }

    private Meai.ChatOptions Options(ChatOptions? options)
    {
        var o = (options ?? new ChatOptions()).ToMeai();
        o.ModelId ??= Model == "default" ? null : Model;
        return o;
    }
}

/// <summary>
/// Exposes an <see cref="ILlmClient"/> (Claude, OpenAI-compatible, Azure OpenAI, Gemini, Ollama clients from
/// CivilEngineering.AI) as a Microsoft.Extensions.AI <see cref="Meai.IChatClient"/>, so it works inside MEAI pipelines
/// (<c>ChatClientBuilder</c>, <c>UseFunctionInvocation</c>, logging, caching) and inside Semantic Kernel via
/// <c>AsChatCompletionService()</c>. Tools arrive as MEAI function declarations and are passed to the provider as tool
/// definitions; executing them is left to the MEAI/SK function-invocation layer.
/// </summary>
public sealed class LlmChatClient : Meai.IChatClient
{
    private readonly ILlmClient _client;
    private readonly Meai.ChatClientMetadata _metadata;

    /// <summary>Wraps an LLM client.</summary>
    public LlmChatClient(ILlmClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _metadata = new Meai.ChatClientMetadata(client.Provider, defaultModelId: client.Model);
    }

    /// <summary>The wrapped client.</summary>
    public ILlmClient InnerClient => _client;

    /// <inheritdoc />
    public async Task<Meai.ChatResponse> GetResponseAsync(IEnumerable<Meai.ChatMessage> messages, Meai.ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var response = await _client.CompleteAsync(Prepare(messages, options), options.ToCenet(), cancellationToken).ConfigureAwait(false);
        return response.ToMeai();
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<Meai.ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<Meai.ChatMessage> messages, Meai.ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        string responseId = Guid.NewGuid().ToString("N");
        bool sawText = false;
        await foreach (var u in _client.StreamAsync(Prepare(messages, options), options.ToCenet(), cancellationToken).ConfigureAwait(false))
        {
            if (!string.IsNullOrEmpty(u.TextDelta))
            {
                sawText = true;
                yield return new Meai.ChatResponseUpdate(Meai.ChatRole.Assistant, u.TextDelta) { ResponseId = responseId, MessageId = responseId };
            }
            if (u.Completed is { } done)
            {
                var contents = new List<Meai.AIContent>();
                if (!sawText && !string.IsNullOrEmpty(done.Text)) contents.Add(new Meai.TextContent(done.Text));
                foreach (var call in done.ToolCalls)
                    contents.Add(new Meai.FunctionCallContent(call.Id, call.Name, MeaiConversions.ToDictionary(call.Arguments)));
                contents.Add(new Meai.UsageContent(new Meai.UsageDetails
                {
                    InputTokenCount = done.Usage.InputTokens,
                    OutputTokenCount = done.Usage.OutputTokens,
                    TotalTokenCount = done.Usage.TotalTokens,
                }));
                yield return new Meai.ChatResponseUpdate(Meai.ChatRole.Assistant, contents)
                {
                    ResponseId = responseId,
                    MessageId = responseId,
                    FinishReason = done.FinishReason.ToMeai(done.RawFinishReason),
                    ModelId = done.Model,
                    RawRepresentation = done,
                };
            }
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is not null) return null;
        if (serviceType == typeof(Meai.ChatClientMetadata)) return _metadata;
        if (serviceType.IsInstanceOfType(_client)) return _client;
        return serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <inheritdoc />
    public void Dispose() => (_client as IDisposable)?.Dispose();

    private static List<ChatMessage> Prepare(IEnumerable<Meai.ChatMessage> messages, Meai.ChatOptions? options)
    {
        var list = messages.ToCenet();
        if (!string.IsNullOrWhiteSpace(options?.Instructions)) list.Insert(0, ChatMessage.System(options.Instructions));
        return list;
    }
}

/// <summary>Convenience conversions between <see cref="ILlmClient"/>, MEAI and Semantic Kernel.</summary>
public static class LlmClientBridgeExtensions
{
    /// <summary>Exposes our client as an MEAI chat client.</summary>
    public static Meai.IChatClient AsChatClient(this ILlmClient client) => new LlmChatClient(client);

    /// <summary>Exposes an MEAI chat client as one of our LLM clients (for <c>AgentLoop</c> and the engineering agents).</summary>
    public static ILlmClient AsLlmClient(this Meai.IChatClient client, string? model = null, string? provider = null) =>
        client as ILlmClient ?? (client is LlmChatClient bridge ? bridge.InnerClient : new ChatClientLlmClient(client, model, provider));

    /// <summary>
    /// Registers an <see cref="ILlmClient"/> as the kernel's <see cref="Meai.IChatClient"/>, wrapped with Semantic Kernel's
    /// function invocation (<c>UseKernelFunctionInvocation</c>) so prompts with <c>FunctionChoiceBehavior.Auto()</c> call kernel
    /// plugins automatically, auto-function-invocation filters included.
    /// </summary>
    public static Microsoft.SemanticKernel.IKernelBuilder AddCenetChatClient(this Microsoft.SemanticKernel.IKernelBuilder builder, ILlmClient client)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(client);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(builder.Services, sp =>
            Microsoft.SemanticKernel.KernelFunctionInvokingChatClientBuilderExtensions
                .UseKernelFunctionInvocation(new Meai.ChatClientBuilder(new LlmChatClient(client)))
                .Build(sp));
        return builder;
    }
}
