using System.Text.Json;
using CivilEngineering.Agents;
using CivilEngineering.Agents.Tools;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Tools;
using Microsoft.SemanticKernel;
using Meai = Microsoft.Extensions.AI;

namespace CivilEngineering.Integrations.SemanticKernel;

/// <summary>
/// An MEAI <see cref="Meai.AIFunction"/> backed by a CivilEngineering.AI <see cref="Tool"/>. The JSON Schema is the tool's own
/// (no reflection), arguments are validated by the tool, and failures come back as the tool's error text so the model can
/// correct its call. Set <see cref="ThrowOnError"/> to surface failures as exceptions instead.
/// </summary>
public sealed class ToolAIFunction : Meai.AIFunction
{
    /// <summary>Wraps a tool.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="name">Exposed name (default: the tool name with characters outside <c>[A-Za-z0-9_]</c> replaced by '_', as Semantic Kernel requires).</param>
    public ToolAIFunction(Tool tool, string? name = null)
    {
        Tool = tool ?? throw new ArgumentNullException(nameof(tool));
        Name = name ?? ToolExports.SanitizeName(tool.Name);
    }

    /// <summary>The wrapped tool.</summary>
    public Tool Tool { get; }

    /// <summary>When true, a failed tool call throws <see cref="InvalidOperationException"/> instead of returning the error text.</summary>
    public bool ThrowOnError { get; init; }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override string Description => Tool.Description;

    /// <inheritdoc />
    public override JsonElement JsonSchema => Tool.Definition.ParametersSchema;

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(Meai.AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var args = MeaiConversions.ToElement(arguments);
        var call = new ToolCall("call_" + Guid.NewGuid().ToString("N")[..12], Tool.Name, args);
        var result = await Tool.InvokeAsync(call, cancellationToken).ConfigureAwait(false);
        if (result.IsError && ThrowOnError) throw new InvalidOperationException(result.Result);
        return result.Result;
    }
}

/// <summary>
/// Exports CivilEngineering.Net tools to Microsoft.Extensions.AI and Semantic Kernel, and imports MEAI functions as tools.
/// </summary>
public static class ToolExports
{
    /// <summary>Default plugin name for the engineering tools.</summary>
    public const string DefaultPluginName = "CivilEngineering";

    /// <summary>Wraps a tool as an MEAI function (usable with <c>ChatOptions.Tools</c> and <c>UseFunctionInvocation</c>).</summary>
    public static Meai.AIFunction AsAIFunction(this Tool tool) => new ToolAIFunction(tool);

    /// <summary>Wraps all tools as MEAI functions.</summary>
    public static IList<Meai.AITool> AsAITools(this IEnumerable<Tool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return [.. tools.Select(t => (Meai.AITool)new ToolAIFunction(t))];
    }

    /// <summary>Wraps a tool as a Semantic Kernel function.</summary>
    public static KernelFunction AsKernelFunction(this Tool tool) => new ToolAIFunction(tool).AsKernelFunction();

    /// <summary>Wraps tools as a Semantic Kernel plugin.</summary>
    /// <param name="tools">The tools (e.g. <c>agent.Tools</c> or <c>EngineeringAgents.CreateToolRegistry()</c>).</param>
    /// <param name="pluginName">Plugin name (letters, digits and '_').</param>
    /// <param name="description">Optional plugin description.</param>
    public static KernelPlugin AsKernelPlugin(this IEnumerable<Tool> tools, string pluginName = DefaultPluginName, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return KernelPluginFactory.CreateFromFunctions(SanitizeName(pluginName), description, tools.Select(AsKernelFunction));
    }

    /// <summary>
    /// Creates one Semantic Kernel plugin per engineering agent (structural, bim, hydrology, environment, transport, cost,
    /// general), named after the agent, with all of its tools.
    /// </summary>
    public static IReadOnlyList<KernelPlugin> CreateEngineeringPlugins(EngineeringToolContext? context = null, TimeProvider? clock = null) =>
        [.. EngineeringAgents.CreateAll(context, clock).Select(a => a.Tools.AsKernelPlugin(a.Name, a.Description))];

    /// <summary>Adds every engineering tool to the kernel as one plugin per agent and returns the kernel.</summary>
    public static Kernel AddEngineeringPlugins(this Kernel kernel, EngineeringToolContext? context = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        foreach (var p in CreateEngineeringPlugins(context, clock)) kernel.Plugins.Add(p);
        return kernel;
    }

    /// <summary>
    /// Imports an MEAI function (for example one created with <c>AIFunctionFactory.Create</c> or a Semantic Kernel
    /// function via <c>AsAIFunction()</c>) as a <see cref="Tool"/> for <c>AgentLoop</c>. The result is returned as text
    /// (strings as they are, other values as JSON).
    /// </summary>
    public static Tool AsTool(this Meai.AIFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var schema = function.JsonSchema.ValueKind == JsonValueKind.Object ? function.JsonSchema : JsonText.Parse("""{"type":"object","properties":{}}""");
        return Tool.Create(SanitizeToolName(function.Name), string.IsNullOrWhiteSpace(function.Description) ? function.Name : function.Description, schema,
            async (args, ct) =>
            {
                var result = await function.InvokeAsync(new Meai.AIFunctionArguments(MeaiConversions.ToDictionary(args)), ct).ConfigureAwait(false);
                return MeaiConversions.ResultText(result);
            });
    }

    /// <summary>Replaces characters outside <c>[A-Za-z0-9_]</c> with '_' (Semantic Kernel function and plugin names).</summary>
    public static string SanitizeName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return string.Create(name.Length, name, static (span, n) =>
        {
            for (int i = 0; i < n.Length; i++) span[i] = char.IsAsciiLetterOrDigit(n[i]) || n[i] == '_' ? n[i] : '_';
        });
    }

    private static string SanitizeToolName(string name)
    {
        var s = string.Create(name.Length, name, static (span, n) =>
        {
            for (int i = 0; i < n.Length; i++) span[i] = char.IsAsciiLetterOrDigit(n[i]) || n[i] is '_' or '-' ? n[i] : '_';
        });
        return s.Length > 64 ? s[..64] : s;
    }
}
