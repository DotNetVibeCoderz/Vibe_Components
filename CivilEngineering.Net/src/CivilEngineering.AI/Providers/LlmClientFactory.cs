using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Providers;

/// <summary>Supported LLM providers.</summary>
public enum LlmProvider
{
    /// <summary>Anthropic Claude (Messages API).</summary>
    Anthropic,
    /// <summary>OpenAI platform (Chat Completions).</summary>
    OpenAI,
    /// <summary>Azure OpenAI deployment.</summary>
    AzureOpenAI,
    /// <summary>Google Gemini (generateContent).</summary>
    Gemini,
    /// <summary>Local Ollama (OpenAI-compatible endpoint).</summary>
    Ollama,
    /// <summary>Any OpenAI-compatible endpoint.</summary>
    OpenAICompatible,
}

/// <summary>Explicit provider-neutral settings for <see cref="LlmClientFactory.Create(LlmClientSettings, HttpClient?)"/>.</summary>
/// <param name="Provider">Which provider to use.</param>
public sealed record LlmClientSettings(LlmProvider Provider)
{
    /// <summary>API key (not needed for Ollama).</summary>
    public string? ApiKey { get; init; }

    /// <summary>Model id (Azure: deployment name). Null selects the provider default.</summary>
    public string? Model { get; init; }

    /// <summary>Base URL / endpoint override.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>Azure OpenAI API version.</summary>
    public string? AzureApiVersion { get; init; }

    /// <summary>Anthropic workspace id, for API keys that are not scoped to one workspace.</summary>
    public string? AnthropicWorkspaceId { get; init; }
}

/// <summary>
/// Creates <see cref="ILlmClient"/> instances from explicit settings or environment variables.
/// </summary>
/// <remarks>
/// Environment variables read by <see cref="FromEnvironment"/>:
/// <list type="bullet">
/// <item><c>CENET_LLM_PROVIDER</c>: anthropic|claude, openai, azure|azure-openai, gemini|google, ollama, openai-compatible. When unset, the first configured provider wins in the order Anthropic, Azure OpenAI, OpenAI, Gemini, Ollama.</item>
/// <item><c>CENET_LLM_MODEL</c>: model id override (Azure: overrides the deployment).</item>
/// <item><c>ANTHROPIC_API_KEY</c>, <c>ANTHROPIC_BASE_URL</c>, <c>ANTHROPIC_WORKSPACE_ID</c> (only for keys not scoped to a workspace).</item>
/// <item><c>OPENAI_API_KEY</c>, <c>OPENAI_BASE_URL</c>, <c>OPENAI_MODEL</c>.</item>
/// <item><c>AZURE_OPENAI_ENDPOINT</c>, <c>AZURE_OPENAI_KEY</c> (or <c>AZURE_OPENAI_API_KEY</c>), <c>AZURE_OPENAI_DEPLOYMENT</c>, <c>AZURE_OPENAI_API_VERSION</c>.</item>
/// <item><c>GEMINI_API_KEY</c> (or <c>GOOGLE_API_KEY</c>).</item>
/// <item><c>OLLAMA_BASE_URL</c> (default http://localhost:11434), <c>OLLAMA_MODEL</c>.</item>
/// </list>
/// </remarks>
public static class LlmClientFactory
{
    /// <summary>Creates a client from explicit settings.</summary>
    public static ILlmClient Create(LlmClientSettings settings, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string Require(string? v, string what) =>
            string.IsNullOrWhiteSpace(v) ? throw new InvalidOperationException($"{settings.Provider}: {what} is required.") : v;

        return settings.Provider switch
        {
            LlmProvider.Anthropic => new AnthropicClient(new AnthropicOptions(Require(settings.ApiKey, "an API key"))
            {
                Model = settings.Model ?? AnthropicModels.Opus,
                BaseUrl = settings.BaseUrl ?? "https://api.anthropic.com",
                WorkspaceId = settings.AnthropicWorkspaceId,
            }, httpClient),
            LlmProvider.OpenAI => new OpenAiCompatibleClient(OpenAiCompatibleOptions.OpenAI(
                Require(settings.ApiKey, "an API key"), settings.Model ?? "gpt-4o-mini", settings.BaseUrl ?? "https://api.openai.com/v1"), httpClient),
            LlmProvider.AzureOpenAI => new OpenAiCompatibleClient(OpenAiCompatibleOptions.Azure(
                Require(settings.BaseUrl, "an endpoint (BaseUrl)"), Require(settings.ApiKey, "an API key"),
                Require(settings.Model, "a deployment (Model)"), settings.AzureApiVersion ?? "2024-10-21"), httpClient),
            LlmProvider.Gemini => new GeminiClient(new GeminiOptions(Require(settings.ApiKey, "an API key"))
            {
                Model = settings.Model ?? "gemini-2.5-flash",
                BaseUrl = settings.BaseUrl ?? "https://generativelanguage.googleapis.com/v1beta",
            }, httpClient),
            LlmProvider.Ollama => new OpenAiCompatibleClient(OpenAiCompatibleOptions.Ollama(settings.Model ?? "llama3.1", settings.BaseUrl ?? "http://localhost:11434"), httpClient),
            LlmProvider.OpenAICompatible => new OpenAiCompatibleClient(OpenAiCompatibleOptions.Compatible(
                Require(settings.BaseUrl, "a base URL"), Require(settings.Model, "a model"), settings.ApiKey), httpClient),
            _ => throw new ArgumentOutOfRangeException(nameof(settings)),
        };
    }

    /// <summary>Resolves settings from environment variables (see remarks on <see cref="LlmClientFactory"/>), or null when nothing is configured.</summary>
    /// <param name="getEnvironmentVariable">Lookup override for tests; defaults to <see cref="Environment.GetEnvironmentVariable(string)"/>.</param>
    public static LlmClientSettings? SettingsFromEnvironment(Func<string, string?>? getEnvironmentVariable = null)
    {
        var env = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? Get(string name) => env(name) is { Length: > 0 } v ? v.Trim() : null;

        var model = Get("CENET_LLM_MODEL");
        var provider = Get("CENET_LLM_PROVIDER")?.ToLowerInvariant();
        provider ??= Get("ANTHROPIC_API_KEY") is not null ? "anthropic"
            : Get("AZURE_OPENAI_ENDPOINT") is not null && (Get("AZURE_OPENAI_KEY") ?? Get("AZURE_OPENAI_API_KEY")) is not null ? "azure"
            : Get("OPENAI_API_KEY") is not null ? "openai"
            : (Get("GEMINI_API_KEY") ?? Get("GOOGLE_API_KEY")) is not null ? "gemini"
            : Get("OLLAMA_BASE_URL") is not null ? "ollama"
            : null;

        return provider switch
        {
            null => null,
            "anthropic" or "claude" => new LlmClientSettings(LlmProvider.Anthropic)
            {
                ApiKey = Get("ANTHROPIC_API_KEY"), Model = model, BaseUrl = Get("ANTHROPIC_BASE_URL"),
                AnthropicWorkspaceId = Get("ANTHROPIC_WORKSPACE_ID"),
            },
            "azure" or "azure-openai" or "azureopenai" => new LlmClientSettings(LlmProvider.AzureOpenAI)
            {
                ApiKey = Get("AZURE_OPENAI_KEY") ?? Get("AZURE_OPENAI_API_KEY"),
                BaseUrl = Get("AZURE_OPENAI_ENDPOINT"),
                Model = model ?? Get("AZURE_OPENAI_DEPLOYMENT"),
                AzureApiVersion = Get("AZURE_OPENAI_API_VERSION"),
            },
            "openai" => new LlmClientSettings(LlmProvider.OpenAI)
            {
                ApiKey = Get("OPENAI_API_KEY"), BaseUrl = Get("OPENAI_BASE_URL"), Model = model ?? Get("OPENAI_MODEL"),
            },
            "openai-compatible" or "compatible" => new LlmClientSettings(LlmProvider.OpenAICompatible)
            {
                ApiKey = Get("OPENAI_API_KEY"), BaseUrl = Get("OPENAI_BASE_URL"), Model = model ?? Get("OPENAI_MODEL"),
            },
            "gemini" or "google" => new LlmClientSettings(LlmProvider.Gemini)
            {
                ApiKey = Get("GEMINI_API_KEY") ?? Get("GOOGLE_API_KEY"), Model = model,
            },
            "ollama" => new LlmClientSettings(LlmProvider.Ollama)
            {
                BaseUrl = Get("OLLAMA_BASE_URL"), Model = model ?? Get("OLLAMA_MODEL"),
            },
            _ => throw new InvalidOperationException($"Unknown CENET_LLM_PROVIDER '{provider}'."),
        };
    }

    /// <summary>Creates a client from environment variables; throws when no provider is configured.</summary>
    public static ILlmClient FromEnvironment(HttpClient? httpClient = null, Func<string, string?>? getEnvironmentVariable = null) =>
        TryFromEnvironment(out var client, httpClient, getEnvironmentVariable)
            ? client
            : throw new InvalidOperationException("No LLM provider configured. Set CENET_LLM_PROVIDER or one of ANTHROPIC_API_KEY, OPENAI_API_KEY, AZURE_OPENAI_ENDPOINT+AZURE_OPENAI_KEY, GEMINI_API_KEY, OLLAMA_BASE_URL.");

    /// <summary>Creates a client from environment variables; returns false when none is configured.</summary>
    public static bool TryFromEnvironment([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ILlmClient? client, HttpClient? httpClient = null, Func<string, string?>? getEnvironmentVariable = null)
    {
        var settings = SettingsFromEnvironment(getEnvironmentVariable);
        if (settings is null)
        {
            client = null;
            return false;
        }
        client = Create(settings, httpClient);
        return true;
    }
}
