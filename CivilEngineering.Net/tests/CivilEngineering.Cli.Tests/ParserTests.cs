using CivilEngineering.Cli.Commands;
using CivilEngineering.Core;

namespace CivilEngineering.Cli.Tests;

public class ParserTests : CliTestBase
{
    [Fact]
    public async Task Version_and_about()
    {
        Assert.Equal($"cenet {FrameworkInfo.Version}\n", (await Ok("--version")).Out);
        var about = (await Ok("about")).Out;
        Assert.Contains(FrameworkInfo.CreditEnglish, about);
        Assert.Contains(FrameworkInfo.CreditIndonesian, about);
        foreach (string m in new[] { "Core", "Geometry", "GIS", "BIM", "CAD", "Structural", "Hydrology", "Environment", "Transport", "DigitalTwin", "Visualization", "AI", "Agents", "Rust.Native" })
            Assert.Contains("CivilEngineering." + m, about);
    }

    [Fact]
    public async Task Every_command_has_help_in_both_languages()
    {
        var pending = new Queue<(string[] Path, Command Command)>([([], CommandTree.Create())]);
        int count = 0;
        while (pending.Count > 0)
        {
            var (path, command) = pending.Dequeue();
            count++;
            var en = await Ok([.. path, "--help"]);
            var id = await Ok([.. path, "--help", "--lang", "id"]);
            Assert.Contains(command.Help.En, en.Out);
            Assert.Contains(command.Help.Id, id.Out);
            Assert.Contains("Usage:", en.Out);
            Assert.Contains("Penggunaan:", id.Out);
            foreach (var o in command.Options) Assert.Contains("--" + o.Name, en.Out);
            Assert.Equal(command.Options.Length, command.Options.Select(o => o.Name).Distinct().Count());
            Assert.True(command.Run is null == command.Subcommands.Count > 0, command.Name);
            foreach (var s in command.Subcommands) pending.Enqueue(([.. path, s.Name], s));
        }
        Assert.True(count > 40, $"{count} commands");
        Assert.Equal((await Ok("ifc", "info", "--help")).Out, (await Ok("help", "ifc", "info")).Out);
    }

    [Fact]
    public async Task Mistakes_are_explained()
    {
        Assert.Contains("Did you mean 'struct'?", await Fails(2, "strukt"));
        Assert.Contains("Run 'cenet ifc --help'", await Fails(2, "ifc", "nope"));
        Assert.Contains("Did you mean '--slope'?", await Fails(2, "hydro", "size", "--q", "1", "--slop", "0.1"));
        Assert.Contains("Missing required option --slope", await Fails(2, "hydro", "size", "--q", "1"));
        Assert.Contains("--q needs a value", await Fails(2, "hydro", "size", "--q"));
        Assert.Contains("'abc' is not a number", await Fails(2, "hydro", "size", "--q", "abc", "--slope", "1"));
        Assert.Contains("more than once", await Fails(2, "hydro", "size", "--q", "1", "--q", "2", "--slope", "1"));
        Assert.Contains("must be one of: rectangular", await Fails(2, "hydro", "size", "--q", "1", "--slope", "1", "--shape", "oval"));
        Assert.Contains("does not take a value", await Fails(2, "ifc", "info", "sample", "--json=yes"));
        Assert.Contains("Missing argument <file>", await Fails(2, "ifc", "info"));
        Assert.Contains("Unexpected argument 'b'", await Fails(2, "ifc", "info", "a", "b"));
        Assert.Contains("--lang must be en or id", await Fails(2, "about", "--lang", "fr"));
        Assert.Contains("File not found", await Fails(1, "ifc", "info", "missing.ifc"));
        Assert.Contains("File not found", await Fails(1, "struct", "analyze", "missing.json"));

        var id = await Run("ifc", "info", "--lang=id");
        Assert.Equal(2, id.Code);
        Assert.StartsWith("Kesalahan: Argumen wajib", id.Err);
        var env = await Run(new CliEnvironment { GetVariable = n => n == "CENET_LANG" ? "id" : null }, "nope");
        Assert.StartsWith("Kesalahan:", env.Err);
    }

    [Fact]
    public async Task Tool_errors_name_the_options()
    {
        Assert.Contains("--area must be greater than 0", await Fails(1, "hydro", "rational", "--c", "0.5", "--i", "10", "--area", "0"));
        Assert.Contains("either --depth or --q", await Fails(1, "hydro", "manning", "--width", "1", "--slope", "0.01"));
    }

    [Fact]
    public async Task Colours_only_in_a_terminal_and_without_no_color()
    {
        Assert.DoesNotContain('\u001b', (await Ok("about")).Out);
        Assert.Contains("\u001b[", (await Run(new CliEnvironment { OutputSupportsColour = true }, "about")).Out);
        Assert.DoesNotContain('\u001b', (await Run(new CliEnvironment { OutputSupportsColour = true, GetVariable = n => n == "NO_COLOR" ? "1" : null }, "about")).Out);
        Assert.DoesNotContain('\u001b', (await Run(new CliEnvironment { OutputSupportsColour = true }, "about", "--no-color")).Out);
    }
}
