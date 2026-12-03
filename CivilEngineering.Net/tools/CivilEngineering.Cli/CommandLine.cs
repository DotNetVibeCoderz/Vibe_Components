using System.Globalization;

namespace CivilEngineering.Cli;

/// <summary>Process exit codes.</summary>
internal static class ExitCodes
{
    public const int Ok = 0;
    public const int Error = 1;
    public const int Usage = 2;
    public const int Cancelled = 130;
}

/// <summary>A mistake on the command line: exit code 2 and a pointer to --help.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>A command that failed for a reason the user can act on: exit code 1, no stack trace.</summary>
internal sealed class CliException(string message) : Exception(message);

/// <summary>English and Indonesian text.</summary>
internal readonly record struct Text(string En, string Id)
{
    public string In(bool indonesian) => indonesian ? Id : En;
    public static implicit operator Text((string En, string Id) t) => new(t.En, t.Id);
}

/// <summary>An option such as <c>--slope 0.002</c>, or a flag when <paramref name="Value"/> is null.</summary>
internal sealed record Option(string Name, string? Value, Text Help, bool Required = false, char? Short = null, bool Many = false, string[]? Choices = null, string? Default = null)
{
    public string Display => (Short is { } s ? $"-{s}, " : "") + $"--{Name}" + (Value is null ? "" : $" <{Value}>");
}

/// <summary>A positional argument.</summary>
internal sealed record Argument(string Name, Text Help, bool Required = true, bool Many = false)
{
    public string Display => (Required ? $"<{Name}>" : $"[{Name}]") + (Many ? "..." : "");
}

/// <summary>A node of the command tree.</summary>
internal sealed class Command(string name, Text help)
{
    public string Name { get; } = name;
    public Text Help { get; } = help;
    public List<Command> Subcommands { get; } = [];
    public Argument[] Arguments { get; init; } = [];
    public Option[] Options { get; init; } = [];
    public string[] Examples { get; init; } = [];
    public Func<CommandContext, Task<int>>? Run { get; init; }

    public Command Add(params Command[] commands)
    {
        Subcommands.AddRange(commands);
        return this;
    }
}

/// <summary>Parsed arguments of a command.</summary>
internal sealed class ParsedArguments
{
    private readonly Dictionary<string, List<string>> _options = new(StringComparer.Ordinal);
    private readonly Command _command;

    private ParsedArguments(Command command) => _command = command;

    public List<string> Positionals { get; } = [];

    public static readonly Option HelpOption = new("help", null, ("Show help", "Tampilkan bantuan"), Short: 'h');

    /// <summary>Parses the tokens after the command name. Returns null when help was requested.</summary>
    public static ParsedArguments? Parse(Command command, IReadOnlyList<string> tokens, bool id)
    {
        var p = new ParsedArguments(command);
        bool rest = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (rest || t.Length < 2 || t[0] != '-' || IsNumber(t)) { p.Positionals.Add(t); continue; }
            if (t == "--") { rest = true; continue; }
            if (t is "--help" or "-h") return null;

            string name = t, value = "";
            int eq = t.IndexOf('=');
            if (eq > 0) (name, value) = (t[..eq], t[(eq + 1)..]);
            var option = command.Options.FirstOrDefault(o => "--" + o.Name == name || (o.Short is { } s && name.Length == 2 && name[1] == s))
                ?? throw new UsageException(Unknown(id ? "Opsi tidak dikenal" : "Unknown option", name, command.Options.Select(o => "--" + o.Name), id));
            if (option.Value is null)
            {
                if (eq > 0) throw new UsageException(id ? $"Opsi --{option.Name} tidak menerima nilai." : $"Option --{option.Name} does not take a value.");
                value = "true";
            }
            else if (eq < 0)
            {
                if (i + 1 >= tokens.Count || (tokens[i + 1].StartsWith('-') && tokens[i + 1].Length > 1 && !IsNumber(tokens[i + 1])))
                    throw new UsageException(id ? $"Opsi --{option.Name} memerlukan nilai <{option.Value}>." : $"Option --{option.Name} needs a value <{option.Value}>.");
                value = tokens[++i];
            }
            if (option.Choices is { } choices)
                value = choices.FirstOrDefault(c => c.Equals(value, StringComparison.OrdinalIgnoreCase))
                    ?? throw new UsageException(id ? $"Opsi --{option.Name} harus salah satu dari: {string.Join(", ", choices)}." : $"Option --{option.Name} must be one of: {string.Join(", ", choices)}.");
            if (!p._options.TryGetValue(option.Name, out var list)) p._options[option.Name] = list = [];
            if (list.Count > 0 && !option.Many) throw new UsageException(id ? $"Opsi --{option.Name} diberikan lebih dari sekali." : $"Option --{option.Name} was given more than once.");
            list.Add(value);
        }

        foreach (var o in command.Options)
            if (o.Required && !p.Has(o.Name)) throw new UsageException(id ? $"Opsi wajib belum ada: --{o.Name} <{o.Value}>." : $"Missing required option --{o.Name} <{o.Value}>.");
        int required = command.Arguments.Count(a => a.Required);
        if (p.Positionals.Count < required) throw new UsageException(id ? $"Argumen wajib belum ada: {command.Arguments[p.Positionals.Count].Display}." : $"Missing argument {command.Arguments[p.Positionals.Count].Display}.");
        if (!command.Arguments.Any(a => a.Many) && p.Positionals.Count > command.Arguments.Length)
            throw new UsageException(id ? $"Argumen tidak dikenal: '{p.Positionals[command.Arguments.Length]}'." : $"Unexpected argument '{p.Positionals[command.Arguments.Length]}'.");
        return p;
    }

    public bool Has(string option) => _options.ContainsKey(option);

    public string? Get(string option) => _options.TryGetValue(option, out var l) ? l[0] : _command.Options.First(o => o.Name == option).Default;

    public IReadOnlyList<string> All(string option) => _options.TryGetValue(option, out var l) ? l : [];

    public string Argument(int index) => Positionals[index];

    public double Number(string option) => ParseNumber(Get(option)!, "--" + option);

    public double? NumberOrNull(string option) => Get(option) is { } s ? ParseNumber(s, "--" + option) : null;

    public int Integer(string option, int min, int max)
    {
        double v = Number(option);
        if (v != Math.Floor(v) || v < min || v > max) throw new UsageException($"--{option} must be a whole number from {min} to {max}.");
        return (int)v;
    }

    public double Positive(string option)
    {
        double v = Number(option);
        return v > 0 ? v : throw new UsageException($"--{option} must be greater than 0.");
    }

    public static double ParseNumber(string s, string what) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v
            : throw new UsageException($"{what}: '{s}' is not a number. Use a decimal point, e.g. 0.002.");

    public static double[] ParseList(string s, string what) =>
        [.. s.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Select(x => ParseNumber(x, what))];

    /// <summary>"Unknown X 'name'. Did you mean 'y'?"</summary>
    public static string Unknown(string what, string name, IEnumerable<string> candidates, bool id)
    {
        var best = candidates.Select(c => (Name: c, Distance: Distance(name.ToLowerInvariant(), c))).OrderBy(c => c.Distance).FirstOrDefault();
        return best.Name is not null && best.Distance <= Math.Max(2, name.Length / 3)
            ? $"{what} '{name}'. {(id ? "Mungkin maksud Anda" : "Did you mean")} '{best.Name}'?" : $"{what} '{name}'.";
    }

    private static bool IsNumber(string t) => t.Length > 1 && (char.IsAsciiDigit(t[1]) || (t[1] == '.' && t.Length > 2 && char.IsAsciiDigit(t[2])));

    private static int Distance(string a, string b)
    {
        var row = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
                (diagonal, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[b.Length];
    }
}

/// <summary>Everything a command needs while it runs.</summary>
internal sealed class CommandContext(ParsedArguments args, Terminal terminal, CliEnvironment environment, bool indonesian, CancellationToken cancellation)
{
    public ParsedArguments Args { get; } = args;
    public Terminal Term { get; } = terminal;
    public CliEnvironment Environment { get; } = environment;
    public bool Indonesian { get; } = indonesian;
    public CancellationToken Cancellation { get; } = cancellation;

    public string T(string english, string indonesian) => Indonesian ? indonesian : english;

    /// <summary>Creates the output folder if needed and returns the full path.</summary>
    public static string OutputPath(string path)
    {
        string full = Path.GetFullPath(path);
        if (Path.GetDirectoryName(full) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        return full;
    }

    /// <summary>Returns an existing input file.</summary>
    public string InputPath(string path) => File.Exists(path) ? Path.GetFullPath(path) : throw new CliException(T($"File not found: {path}", $"Berkas tidak ditemukan: {path}"));

    /// <summary>Writes a text file and reports it on stderr, so that stdout stays clean for --json.</summary>
    public void Save(string path, string content)
    {
        File.WriteAllText(OutputPath(path), content);
        Wrote(path);
    }

    public void Wrote(string path) => Term.Note(T($"Wrote {path}", $"Ditulis: {path}"));
}
