using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using CivilEngineering.GIS.Features;
using CivilEngineering.Visualization.Gltf;
using Xunit.Abstractions;

namespace CivilEngineering.Gallery.Shared.Tests;

public class SampleTests(ITestOutputHelper output)
{
    public static TheoryData<string> Ids => [.. SampleCatalog.All.Select(s => s.Id)];

    private static Sample Get(string id) => SampleCatalog.Find(id)!;

    [Theory]
    [MemberData(nameof(Ids))]
    public void Runs_with_default_parameters(string id)
    {
        var sample = Get(id);
        var clock = Stopwatch.StartNew();
        var result = sample.Run(SampleArguments.Defaults(sample));
        clock.Stop();
        output.WriteLine($"{id}: {clock.ElapsedMilliseconds} ms; {string.Join(", ", result.Blocks.Select(Describe))}");

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{id} took {clock.Elapsed.TotalSeconds:0.0} s.");
        Assert.NotEmpty(result.Blocks);
        foreach (var block in result.Blocks) Check(block);
    }

    /// <summary>Every parameter at each end of its range, one at a time, so that no slider position crashes a sample.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public void Runs_at_the_limits_of_every_parameter(string id)
    {
        var sample = Get(id);
        foreach (var p in sample.Parameters)
        {
            IEnumerable<string> values = p switch
            {
                NumberParameter n => [n.Min.ToString("R", System.Globalization.CultureInfo.InvariantCulture), n.Max.ToString("R", System.Globalization.CultureInfo.InvariantCulture)],
                ChoiceParameter c => c.Options.Select(o => o.Value).Where(v => v != c.Default),
                TextParameter t => [.. t.Suggestions, "?? nonsense [", "x"],
                _ => [],
            };
            foreach (string value in values)
            {
                Assert.True(SampleArguments.TryCreate(sample, new Dictionary<string, string> { [p.Name] = value }, out var args, out _), $"{id}: {p.Name} = {value} was rejected.");
                try
                {
                    var result = sample.Run(args);
                    Assert.NotEmpty(result.Blocks);
                    foreach (var block in result.Blocks) Check(block);
                }
                catch (Exception e)
                {
                    Assert.Fail($"{id} with {p.Name} = {value}: {e}");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Text_exists_in_both_languages(string id)
    {
        var s = Get(id);
        foreach (var text in new[] { s.Title, s.Summary, s.About })
        {
            Assert.False(string.IsNullOrWhiteSpace(text.En));
            Assert.False(string.IsNullOrWhiteSpace(text.Id));
            Assert.True(text.IsBilingual, $"{id}: '{text.En}' is not translated.");
        }
        Assert.NotEmpty(s.Tags);
        Assert.Equal(s.Parameters.Count, s.Parameters.Select(p => p.Name).Distinct().Count());
        foreach (var p in s.Parameters) Assert.True(p.TryNormalize(p.DefaultText, out _, out _), $"{id}: default of {p.Name} is invalid.");
    }

    /// <summary>The Code tab shows the Run method of the file that was compiled.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public void Displayed_code_is_the_source_of_Run(string id)
    {
        var s = Get(id);
        Assert.Contains("public override SampleResult Run(SampleArguments p)", s.Code);
        Assert.Contains("return", s.Code);
        Assert.StartsWith("using", s.Code);
        Assert.DoesNotContain("LocalizedText About", s.Code);
        Assert.Equal(s.Code.Count(c => c == '{'), s.Code.Count(c => c == '}'));

        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "CivilEngineering.Net.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        string path = Path.Combine(root, s.SourcePath);
        Assert.True(File.Exists(path), path);
        string file = File.ReadAllText(path).ReplaceLineEndings("\n");
        foreach (string line in s.Code.Split('\n').Where(l => l.Trim().Length > 0)) Assert.Contains(line.Trim(), file);
    }

    [Fact]
    public void Results_are_deterministic()
    {
        foreach (string id in new[] { "traffic-simulation", "bridge-twin", "terrain-relief" })
        {
            var s = Get(id);
            string Metrics() => string.Join(";", s.Run(SampleArguments.Defaults(s)).Blocks.OfType<MetricsBlock>().SelectMany(b => b.Metrics).Select(m => m.Value.En));
            Assert.Equal(Metrics(), Metrics());
        }
    }

    private static string Describe(ResultBlock b) => b switch
    {
        Model3DBlock m => $"Model3D {m.Glb.Length / 1024} KB",
        ImageBlock i => $"Image {i.Width}×{i.Height} {i.Png.Length / 1024} KB",
        AnimationBlock a => $"Animation {a.Frames.Count} frames",
        SvgBlock s => $"Svg {s.Svg.Length / 1024} KB",
        _ => b.GetType().Name.Replace("Block", ""),
    };

    private static void Check(ResultBlock block)
    {
        switch (block)
        {
            case MetricsBlock m:
                Assert.NotEmpty(m.Metrics);
                Assert.All(m.Metrics, x => { Assert.NotEmpty(x.Label.En); Assert.NotEmpty(x.Value.En); });
                break;
            case TableBlock t:
                Assert.All(t.Rows, r => Assert.Equal(t.Headers.Count, r.Count));
                break;
            case LineChartBlock c:
                Assert.NotEmpty(c.Series);
                Assert.All(c.Series, s => { Assert.Equal(s.X.Length, s.Y.Length); Assert.All(s.X, x => Assert.True(double.IsFinite(x))); Assert.All(s.Y, y => Assert.False(double.IsInfinity(y))); });
                Assert.Contains(c.Series, s => s.Y.Any(double.IsFinite));
                break;
            case BarChartBlock b:
                Assert.NotEmpty(b.Categories);
                Assert.All(b.Series, s => { Assert.Equal(b.Categories.Count, s.Values.Length); Assert.All(s.Values, v => Assert.True(double.IsFinite(v))); });
                break;
            case SvgBlock s:
                Assert.Equal("svg", XDocument.Parse(s.Svg).Root!.Name.LocalName);
                break;
            case ImageBlock i:
                Assert.Equal("PNG", Encoding.ASCII.GetString(i.Png, 1, 3));
                break;
            case Model3DBlock m:
                Assert.NotEmpty(GltfReader.Read(m.Glb).WorldMeshes());
                break;
            case GeoJsonBlock g:
                Assert.NotEmpty(GeoJson.Read(g.GeoJson));
                break;
            case MarkdownBlock m:
                Assert.NotEmpty(m.Markdown.En);
                break;
            case AnimationBlock a:
                Assert.True(a.Frames.Count > 1);
                Assert.All(a.Frames, f => Assert.True(f.Shapes.Count > 0 || f.Png is not null));
                break;
            case FileBlock f:
                Assert.NotEmpty(f.Content);
                Assert.NotEmpty(f.FileName);
                break;
            default:
                Assert.Fail($"Unknown block {block.GetType().Name}");
                break;
        }
    }
}
