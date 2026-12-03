using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Tools;

/// <summary>
/// An executable tool: a <see cref="ToolDefinition"/> plus an explicit handler delegate (no reflection, AOT friendly).
/// The handler receives the model's argument object and returns the result text (often JSON) for the model.
/// </summary>
public sealed class Tool
{
    private Tool(ToolDefinition definition, Func<JsonElement, CancellationToken, ValueTask<string>> handler)
    {
        Definition = definition;
        Handler = handler;
    }

    /// <summary>Provider-neutral definition sent to the model.</summary>
    public ToolDefinition Definition { get; }

    /// <summary>Tool name.</summary>
    public string Name => Definition.Name;

    /// <summary>Tool description.</summary>
    public string Description => Definition.Description;

    /// <summary>The handler.</summary>
    public Func<JsonElement, CancellationToken, ValueTask<string>> Handler { get; }

    /// <summary>Creates an asynchronous tool.</summary>
    /// <param name="name">Tool name, <c>^[a-zA-Z0-9_-]{1,64}$</c> (the intersection all providers accept).</param>
    /// <param name="description">What the tool does, when to use it and what it returns.</param>
    /// <param name="parametersSchema">JSON Schema for the argument object, e.g. from <see cref="JsonSchema.Object"/>.</param>
    /// <param name="handler">The implementation.</param>
    public static Tool Create(string name, string description, JsonElement parametersSchema, Func<JsonElement, CancellationToken, ValueTask<string>> handler)
    {
        ValidateName(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(handler);
        if (parametersSchema.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("The parameters schema must be a JSON object.", nameof(parametersSchema));
        return new Tool(new ToolDefinition(name, description, parametersSchema), handler);
    }

    /// <summary>Creates a tool from a schema builder.</summary>
    public static Tool Create(string name, string description, ObjectSchemaBuilder parameters, Func<JsonElement, CancellationToken, ValueTask<string>> handler)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return Create(name, description, parameters.Build(), handler);
    }

    /// <summary>Creates a synchronous tool.</summary>
    public static Tool Create(string name, string description, ObjectSchemaBuilder parameters, Func<JsonElement, string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Create(name, description, parameters, (args, _) => ValueTask.FromResult(handler(args)));
    }

    /// <summary>Executes the tool, turning exceptions into an error result the model can read.</summary>
    public async Task<ToolInvocation> InvokeAsync(ToolCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        var sw = Stopwatch.StartNew();
        if (!call.ArgumentsValid)
            return new ToolInvocation(call, "Error: the tool arguments were not a valid JSON object. Re-issue the call with valid JSON.", true, sw.Elapsed);
        try
        {
            var result = await Handler(call.Arguments, cancellationToken).ConfigureAwait(false);
            return new ToolInvocation(call, result ?? string.Empty, false, sw.Elapsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ToolInvocation(call, $"Error: {ex.GetType().Name}: {ex.Message}", true, sw.Elapsed);
        }
    }

    /// <summary>Throws when <paramref name="name"/> is not a valid tool name.</summary>
    public static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 64) throw new ArgumentException("Tool names are limited to 64 characters.", nameof(name));
        foreach (var c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-'))
                throw new ArgumentException($"Tool name '{name}' may contain only ASCII letters, digits, '_' and '-'.", nameof(name));
        }
    }
}

/// <summary>Outcome of one tool execution.</summary>
/// <param name="Call">The call that was executed.</param>
/// <param name="Result">Result text sent back to the model.</param>
/// <param name="IsError">True when the tool failed or was unknown.</param>
/// <param name="Duration">Wall-clock execution time.</param>
public sealed record ToolInvocation(ToolCall Call, string Result, bool IsError, TimeSpan Duration);

/// <summary>An explicit registry of tools, keyed by name.</summary>
public sealed class ToolRegistry : IEnumerable<Tool>
{
    private readonly Dictionary<string, Tool> _tools = new(StringComparer.Ordinal);
    private readonly List<Tool> _ordered = [];

    /// <summary>Creates an empty registry.</summary>
    public ToolRegistry() { }

    /// <summary>Creates a registry holding <paramref name="tools"/>.</summary>
    public ToolRegistry(IEnumerable<Tool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        foreach (var t in tools) Add(t);
    }

    /// <summary>Number of tools.</summary>
    public int Count => _ordered.Count;

    /// <summary>Adds a tool; names must be unique.</summary>
    public ToolRegistry Add(Tool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (!_tools.TryAdd(tool.Name, tool)) throw new ArgumentException($"A tool named '{tool.Name}' is already registered.", nameof(tool));
        _ordered.Add(tool);
        return this;
    }

    /// <summary>Adds several tools.</summary>
    public ToolRegistry AddRange(IEnumerable<Tool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        foreach (var t in tools) Add(t);
        return this;
    }

    /// <summary>Looks a tool up by name.</summary>
    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Tool? tool) => _tools.TryGetValue(name, out tool);

    /// <summary>Definitions in registration order, ready for <see cref="ChatOptions.Tools"/>.</summary>
    public IReadOnlyList<ToolDefinition> Definitions
    {
        get
        {
            var defs = new ToolDefinition[_ordered.Count];
            for (var i = 0; i < defs.Length; i++) defs[i] = _ordered[i].Definition;
            return defs;
        }
    }

    /// <summary>Executes a call; unknown tools produce an error result rather than an exception.</summary>
    public Task<ToolInvocation> InvokeAsync(ToolCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (_tools.TryGetValue(call.Name, out var tool)) return tool.InvokeAsync(call, cancellationToken);
        return Task.FromResult(new ToolInvocation(call, $"Error: unknown tool '{call.Name}'. Available tools: {string.Join(", ", _tools.Keys)}.", true, TimeSpan.Zero));
    }

    /// <inheritdoc />
    public IEnumerator<Tool> GetEnumerator() => _ordered.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Typed accessors for tool argument objects.</summary>
public static class ToolArguments
{
    /// <summary>Required string argument.</summary>
    public static string GetRequiredString(this JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw Missing(name, "string");

    /// <summary>Optional string argument.</summary>
    public static string? GetString(this JsonElement args, string name, string? fallback = null) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : fallback;

    /// <summary>Required number (accepts numeric strings, which some models emit).</summary>
    public static double GetRequiredDouble(this JsonElement args, string name) =>
        TryGetDouble(args, name, out var d) ? d : throw Missing(name, "number");

    /// <summary>Optional number.</summary>
    public static double GetDouble(this JsonElement args, string name, double fallback) =>
        TryGetDouble(args, name, out var d) ? d : fallback;

    /// <summary>Optional integer.</summary>
    public static int GetInt32(this JsonElement args, string name, int fallback) =>
        TryGetDouble(args, name, out var d) ? (int)Math.Round(d) : fallback;

    /// <summary>Optional boolean.</summary>
    public static bool GetBoolean(this JsonElement args, string name, bool fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String when bool.TryParse(v.GetString(), out var b) => b,
                _ => fallback,
            }
            : fallback;

    /// <summary>Optional numeric array.</summary>
    public static double[] GetDoubleArray(this JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return [];
        var result = new double[v.GetArrayLength()];
        var i = 0;
        foreach (var item in v.EnumerateArray()) result[i++] = item.ValueKind == JsonValueKind.Number ? item.GetDouble() : double.NaN;
        return result;
    }

    private static bool TryGetDouble(JsonElement args, string name, out double value)
    {
        value = 0;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v)) return false;
        if (v.ValueKind == JsonValueKind.Number) { value = v.GetDouble(); return true; }
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static ArgumentException Missing(string name, string type) => new($"Missing or invalid required {type} argument '{name}'.");
}
