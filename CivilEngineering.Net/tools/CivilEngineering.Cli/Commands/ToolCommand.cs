using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CivilEngineering.Agents;
using CivilEngineering.Agents.Tools;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Tools;

namespace CivilEngineering.Cli.Commands;

/// <summary>How an option value becomes a tool argument.</summary>
internal enum ValueKind { Number, Text, Flag, NumberList }

/// <summary>An option mapped to a tool argument.</summary>
internal sealed record ToolOption(string Json, ValueKind Kind, Option Option);

/// <summary>Commands that run one of the engineering tools, so the CLI, the agents and the MCP server share one implementation.</summary>
internal static partial class ToolCommand
{
    public static readonly Option JsonOption = new("json", null, ("Print JSON", "Cetak JSON"));

    private static readonly Lazy<ToolRegistry> Registry = new(() => EngineeringAgents.CreateToolRegistry());

    public static ToolOption Number(string json, string name, string value, Text help, bool required = false) => new(json, ValueKind.Number, new Option(name, value, help, required));
    public static ToolOption List(string json, string name, string value, Text help, bool required = false) => new(json, ValueKind.NumberList, new Option(name, value, help, required));
    public static ToolOption Choice(string json, string name, string value, Text help, string[] choices, bool required = false) => new(json, ValueKind.Text, new Option(name, value, help, required, Choices: choices));
    public static ToolOption Text(string json, string name, string value, Text help, bool required = false) => new(json, ValueKind.Text, new Option(name, value, help, required));

    /// <summary>Creates a command that runs a tool.</summary>
    /// <param name="name">Command name.</param>
    /// <param name="help">Help text, also used as the result title.</param>
    /// <param name="tool">Tool name.</param>
    /// <param name="options">Options mapped to tool arguments.</param>
    /// <param name="examples">Examples.</param>
    /// <param name="arguments">Positional arguments.</param>
    /// <param name="extra">Additional options handled by the callbacks.</param>
    /// <param name="prepare">Adds arguments that are not simple options.</param>
    /// <param name="after">Runs after a successful call, e.g. to write a chart.</param>
    public static Command Create(string name, Text help, string tool, ToolOption[] options, string[] examples, Argument[]? arguments = null, Option[]? extra = null,
        Action<CommandContext, JsonObject>? prepare = null, Action<CommandContext, JsonObject>? after = null) => new(name, help)
        {
            Arguments = arguments ?? [],
            Options = [.. options.Select(o => o.Option), .. extra ?? [], JsonOption],
            Examples = examples,
            Run = async c =>
            {
                var args = new JsonObject();
                foreach (var o in options)
                {
                    string n = o.Option.Name;
                    if (c.Args.Get(n) is not { } raw) continue;
                    args[o.Json] = o.Kind switch
                    {
                        ValueKind.Number => c.Args.Number(n),
                        ValueKind.Flag => true,
                        ValueKind.NumberList => ToolJson.Array(ParsedArguments.ParseList(raw, "--" + n), v => JsonValue.Create(v)),
                        _ => raw,
                    };
                }
                prepare?.Invoke(c, args);
                var result = await InvokeAsync(tool, args, options, c.Cancellation).ConfigureAwait(false);
                Print(c, help, result);
                after?.Invoke(c, result);
                return ExitCodes.Ok;
            },
        };

    /// <summary>Prints a result as JSON or as text, following --json.</summary>
    public static void Print(CommandContext c, Text title, JsonObject result)
    {
        if (c.Args.Has("json")) c.Term.Json(result);
        else c.Term.Result(title.In(c.Indonesian), result, c.Indonesian);
    }

    /// <summary>Runs a tool; a tool error becomes a <see cref="CliException"/> that names options instead of JSON arguments.</summary>
    public static async Task<JsonObject> InvokeAsync(string tool, JsonObject args, IEnumerable<ToolOption>? options = null, CancellationToken cancellation = default)
    {
        var r = await Registry.Value.InvokeAsync(ToolCall.FromJsonText("cli", tool, ToolJson.Write(args)), cancellation).ConfigureAwait(false);
        if (!r.IsError) return JsonNode.Parse(r.Result)!.AsObject();
        string message = Prefix().Replace(r.Result, "");
        foreach (var o in options ?? []) message = message.Replace($"'{o.Json}'", $"--{o.Option.Name}", StringComparison.Ordinal);
        throw new CliException(message);
    }

    [GeneratedRegex(@"^Error: (\w+: )?(Invalid arguments for \w+: )?")]
    private static partial Regex Prefix();
}
