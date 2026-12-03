using System.Text.Json;
using CivilEngineering.Cli;

namespace CivilEngineering.Cli.Tests;

internal sealed record CliResult(int Code, string Out, string Err)
{
    public JsonElement Json
    {
        get
        {
            using var doc = JsonDocument.Parse(Out);
            return doc.RootElement.Clone();
        }
    }
}

/// <summary>Runs commands in-process with captured output and a temporary folder.</summary>
public abstract class CliTestBase : IDisposable
{
    protected string Dir { get; } = Directory.CreateTempSubdirectory("cenet-cli-").FullName;

    protected string P(string name) => Path.Combine(Dir, name);

    internal static async Task<CliResult> Run(CliEnvironment environment, params string[] args)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        int code = await CliApp.RunAsync(args, output, error, environment);
        return new CliResult(code, output.ToString(), error.ToString());
    }

    internal static Task<CliResult> Run(params string[] args) => Run(new CliEnvironment(), args);

    internal static async Task<CliResult> Ok(params string[] args)
    {
        var r = await Run(args);
        Assert.True(r.Code == 0, $"exit {r.Code}\n{r.Out}\n{r.Err}");
        return r;
    }

    internal static async Task<string> Fails(int code, params string[] args)
    {
        var r = await Run(args);
        Assert.Equal(code, r.Code);
        Assert.StartsWith("Error: ", r.Err);
        return r.Err;
    }

    public void Dispose()
    {
        Directory.Delete(Dir, true);
        GC.SuppressFinalize(this);
    }
}
