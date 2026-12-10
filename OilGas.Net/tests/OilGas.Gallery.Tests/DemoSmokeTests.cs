using OilGas.Gallery.Shared;
using OilGas.Visualization;

namespace OilGas.Gallery.Tests;

/// <summary>Every Gallery use case must run with its default inputs and render without errors.</summary>
public class DemoSmokeTests
{
    public static TheoryData<string> Tags()
    {
        var d = new TheoryData<string>();
        foreach (var demo in Catalog.Demos) d.Add(demo.Tag);
        return d;
    }

    [Theory]
    [MemberData(nameof(Tags))]
    public void Demo_runs_with_defaults_and_renders(string tag)
    {
        var demo = Catalog.Find(tag)!;
        var result = demo.Run(demo.Defaults());
        Assert.True(result.Readouts.Count + result.Charts.Count + result.Tables.Count > 0, "demo produced no output");
        var svg = new SvgRenderer(ChartTheme.Hmi);
        foreach (var c in result.Charts) Assert.StartsWith("<svg", svg.Render(c));
        foreach (var h in result.Heatmaps) Assert.StartsWith("<svg", svg.Render(h));
        foreach (var l in result.Logs) Assert.StartsWith("<svg", svg.Render(l));
        if (result.Scene is { } s) Assert.Contains("\"objects\"", s.ToJson());
        Assert.False(string.IsNullOrWhiteSpace(demo.Code));
        foreach (var r in result.Readouts) Assert.False(r.Text.Contains("NaN"), $"{r.Label} is NaN");
        foreach (var r in result.Readouts.Where(r => r.Unit.StartsWith('%') && double.IsFinite(r.Value)))
            Assert.InRange(r.Value, -200, 200);
    }

    [Fact]
    public void Tags_are_unique() => Assert.Equal(Catalog.Demos.Count, Catalog.Demos.Select(d => d.Tag).Distinct().Count());
}

public class LiveFieldTests
{
    [Fact]
    public async Task Live_field_runs_and_reacts_to_faults()
    {
        await using var live = new LiveField();
        Assert.True(await live.StepAsync(TimeSpan.FromMinutes(20)));
        live.Inject(OilGas.DigitalTwin.DemoScenario.EspDegradation, 1);
        for (int i = 0; i < 30; i++) await live.StepAsync(TimeSpan.FromMinutes(2));
        var f = live.Frame(TimeSpan.FromMinutes(60));
        Assert.NotEmpty(f.Kpis);
        Assert.Equal(4, f.Wells.Count);
        Assert.Contains(f.Trends, c => c.Series.Count > 0);
        Assert.Contains("EspDegradation", f.ActiveFaults);
        foreach (var k in f.Kpis.Where(k => k.Unit == "%")) Assert.InRange(k.Value, -200, 200);
    }
}
