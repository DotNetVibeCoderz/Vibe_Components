using System.Text.Json;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;
using CivilEngineering.Cli.Commands;
using CivilEngineering.Core;

namespace CivilEngineering.Cli;

/// <summary>What the CLI takes from its surroundings. Tests replace these members.</summary>
internal sealed record CliEnvironment
{
    /// <summary>Standard input (used by <c>cenet mcp</c>).</summary>
    public TextReader Input { get; init; } = TextReader.Null;

    /// <summary>Environment variable lookup.</summary>
    public Func<string, string?> GetVariable { get; init; } = _ => null;

    /// <summary>True when stdout is a terminal that understands ANSI sequences.</summary>
    public bool OutputSupportsColour { get; init; }

    /// <summary>True when stderr is a terminal that understands ANSI sequences.</summary>
    public bool ErrorSupportsColour { get; init; }

    /// <summary>Creates the language-model client.</summary>
    public Func<LlmClientSettings, ILlmClient> CreateClient { get; init; } = s => LlmClientFactory.Create(s);
}

/// <summary>The <c>cenet</c> command-line application.</summary>
public static class CliApp
{
    /// <summary>Runs a command line with no environment variables, no colours and no input.</summary>
    /// <param name="args">Arguments after the program name.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="error">Standard error.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>0 on success, 1 on failure, 2 for a command-line mistake, 130 when cancelled.</returns>
    public static Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default) =>
        RunAsync(args, output, error, new CliEnvironment(), cancellationToken);

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CliEnvironment environment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        var tokens = args.ToList();
        bool plain = environment.GetVariable("NO_COLOR") is { Length: > 0 } | TakeFlag(tokens, "--no-color");
        var term = new Terminal(output, error, environment.OutputSupportsColour && !plain, environment.ErrorSupportsColour && !plain);
        bool id = environment.GetVariable("CENET_LANG")?.StartsWith("id", StringComparison.OrdinalIgnoreCase) == true;
        var path = new List<Command> { CommandTree.Create() };
        try
        {
            id = TakeLanguage(tokens) ?? id;
            bool help = false;
            while (tokens.Count > 0 && path[^1].Subcommands.Count > 0)
            {
                string t = tokens[0];
                if (t is "--help" or "-h") { help = true; break; }
                if (t == "help") { help = true; tokens.RemoveAt(0); continue; } // "cenet help ifc info"
                if (path.Count == 1 && t is "--version" or "-v" or "-V") { output.WriteLine($"cenet {FrameworkInfo.Version}"); return ExitCodes.Ok; }
                var next = path[^1].Subcommands.FirstOrDefault(c => c.Name.Equals(t, StringComparison.OrdinalIgnoreCase))
                    ?? throw new UsageException(ParsedArguments.Unknown(id ? "Perintah tidak dikenal" : "Unknown command", t, path[^1].Subcommands.Select(c => c.Name), id));
                path.Add(next);
                tokens.RemoveAt(0);
            }
            var command = path[^1];
            if (help || command.Run is null || ParsedArguments.Parse(command, tokens, id) is not { } parsed)
            {
                HelpWriter.Write(term, path, id);
                return ExitCodes.Ok;
            }
            return await command.Run(new CommandContext(parsed, term, environment, id, cancellationToken)).ConfigureAwait(false);
        }
        catch (UsageException ex)
        {
            term.Error(id ? "Kesalahan:" : "Error:", ex.Message);
            string name = string.Join(' ', path.Select(c => c.Name));
            error.WriteLine(id ? $"Jalankan '{name} --help' untuk bantuan." : $"Run '{name} --help' for usage.");
            return ExitCodes.Usage;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine(id ? "Dibatalkan." : "Cancelled.");
            return ExitCodes.Cancelled;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            term.Error(id ? "Kesalahan:" : "Error:", ex.Message);
            if (environment.GetVariable("CENET_DEBUG") is { Length: > 0 }) error.WriteLine(ex);
            return ExitCodes.Error;
        }
    }

    // Bad input files and impossible requests are reported in one line; anything else is a bug and keeps its stack trace.
    private static bool IsExpected(Exception ex) => ex is CliException or ArgumentException or FormatException or InvalidOperationException or NotSupportedException
        or IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or LlmException or HttpRequestException or TaskCanceledException or Core.Units.UnitException
        or Structural.Analysis.StructuralInstabilityException or InvalidDataException;

    private static bool TakeFlag(List<string> tokens, string name)
    {
        int i = Index(tokens, name);
        if (i < 0) return false;
        tokens.RemoveAt(i);
        return true;
    }

    private static bool? TakeLanguage(List<string> tokens)
    {
        int i = Index(tokens, "--lang");
        string value;
        if (i >= 0)
        {
            if (i + 1 >= tokens.Count) throw new UsageException("Option --lang needs a value: en or id.");
            value = tokens[i + 1];
            tokens.RemoveRange(i, 2);
        }
        else
        {
            i = tokens.FindIndex(t => t.StartsWith("--lang=", StringComparison.Ordinal));
            if (i < 0 || (tokens.IndexOf("--") is >= 0 and var end && end < i)) return null;
            value = tokens[i][7..];
            tokens.RemoveAt(i);
        }
        return value.ToLowerInvariant() switch { "en" => false, "id" => true, _ => throw new UsageException($"Option --lang must be en or id, not '{value}'.") };
    }

    // Global options are recognised anywhere before "--".
    private static int Index(List<string> tokens, string name)
    {
        int end = tokens.IndexOf("--"), i = tokens.IndexOf(name);
        return end >= 0 && i > end ? -1 : i;
    }
}

/// <summary>Prints help for any level of the command tree.</summary>
internal static class HelpWriter
{
    private static readonly Option[] Global =
    [
        ParsedArguments.HelpOption,
        new("lang", "en|id", ("Language of help and messages (or CENET_LANG)", "Bahasa bantuan dan pesan (atau CENET_LANG)")),
        new("no-color", null, ("Disable colours (or NO_COLOR)", "Nonaktifkan warna (atau NO_COLOR)")),
    ];

    public static void Write(Terminal term, IReadOnlyList<Command> path, bool id)
    {
        var command = path[^1];
        string name = string.Join(' ', path.Select(c => c.Name));
        if (path.Count == 1) term.Header($"{FrameworkInfo.Name} {FrameworkInfo.Version}");
        term.Line(command.Help.In(id));
        term.Line();
        term.Line(term.Bold(id ? "Penggunaan:" : "Usage:"));
        if (command.Run is null) term.Line($"  {name} {(id ? "<perintah> [opsi]" : "<command> [options]")}");
        else term.Line($"  {name}{string.Concat(command.Arguments.Select(a => " " + a.Display))}{(command.Options.Length > 0 ? (id ? " [opsi]" : " [options]") : "")}");

        Section(term, id ? "Perintah:" : "Commands:", command.Subcommands.Select(c => (c.Name, c.Help.In(id))));
        Section(term, id ? "Argumen:" : "Arguments:", command.Arguments.Select(a => (a.Display, a.Help.In(id))));
        Section(term, id ? "Opsi:" : "Options:", command.Options.Select(o => (o.Display, Describe(o, id))));
        Section(term, id ? "Opsi umum:" : "Global options:", (path.Count == 1 ? Global.Append(new Option("version", null, ("Show the version", "Tampilkan versi"), Short: 'v')) : Global).Select(o => (o.Display, o.Help.In(id))));
        if (command.Examples.Length > 0)
        {
            term.Line();
            term.Line(term.Bold(id ? "Contoh:" : "Examples:"));
            foreach (string e in command.Examples) term.Line("  " + e);
        }
        if (command.Subcommands.Count > 0)
        {
            term.Line();
            term.Line(id ? $"Jalankan '{name} <perintah> --help' untuk rincian." : $"Run '{name} <command> --help' for details.");
        }
        if (path.Count == 1) term.Line(term.Dim(id ? FrameworkInfo.CreditIndonesian : FrameworkInfo.CreditEnglish));
    }

    private static string Describe(Option o, bool id)
    {
        string s = o.Help.In(id);
        if (o.Choices is { } c) s += $" [{string.Join(", ", c)}]";
        if (o.Required) s += id ? " (wajib)" : " (required)";
        else if (o.Default is { } d) s += id ? $" (bawaan {d})" : $" (default {d})";
        if (o.Many) s += id ? " (dapat diulang)" : " (repeatable)";
        return s;
    }

    private static void Section(Terminal term, string title, IEnumerable<(string Name, string Help)> rows)
    {
        var list = rows.ToList();
        if (list.Count == 0) return;
        int width = list.Max(r => r.Name.Length);
        term.Line();
        term.Line(term.Bold(title));
        foreach (var (name, help) in list) term.Line($"  {term.Accent(name.PadRight(width))}  {help}");
    }
}
