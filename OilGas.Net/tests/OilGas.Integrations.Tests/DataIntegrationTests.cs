using Gravicode.Science.GraviFrame;
using OilGas.AI.Llm;
using OilGas.Core.Data;
using OilGas.Geology;
using OilGas.Integrations.Gdal;
using OilGas.Integrations.HuggingFace;
using OilGas.Integrations.Science;
using OilGas.Production;
using OilGas.Thermo;
using OilGas.WellLog;
using Xunit;

namespace OilGas.Integrations.Tests;

/// <summary>A fact that is skipped when the GDAL native libraries cannot be loaded.</summary>
public sealed class GdalFactAttribute : FactAttribute
{
    public GdalFactAttribute()
    {
        if (!GdalRasterIO.IsAvailable) Skip = "GDAL natives unavailable: " + GdalRasterIO.UnavailableReason;
    }
}

public class GdalRasterTests
{
    [GdalFact]
    public void GeoTiff_RoundTrip_Preserves_Grid_Georeference_And_NoData()
    {
        var grid = new SurfaceGrid(4, 3, 500_000, 9_890_000, 25, 50, name: "seabed");
        for (int j = 0; j < grid.Ny; j++)
            for (int i = 0; i < grid.Nx; i++) grid[i, j] = -(60 + i + 10 * j);
        grid[3, 2] = double.NaN;
        var path = Path.Combine(Path.GetTempPath(), $"oilgas-gdal-{Guid.NewGuid():N}.tif");
        try
        {
            GdalRasterIO.WriteGeoTiff(grid, path, epsg: 32750);
            var r = GdalRasterIO.ReadRaster(path);
            Assert.Equal(32750, r.Epsg);
            Assert.Equal(grid.Spec, r.Grid.Spec);
            for (int k = 0; k < grid.Values.Length; k++)
                if (double.IsNaN(grid.Values[k])) Assert.True(double.IsNaN(r.Grid.Values[k]));
                else Assert.Equal(grid.Values[k], r.Grid.Values[k], 9);

            // Elevation -> depth via Scale, and straight to a Scene3D surface.
            var depth = GdalRasterIO.ReadSurface(path, new RasterReadOptions { Scale = -1 });
            Assert.Equal(60, depth[0, 0], 9);
            var surface = GdalRasterIO.ReadSceneSurface(path);
            Assert.Equal(4, surface.Nx);
            Assert.Equal(0, surface.X0);
            Assert.DoesNotContain(surface.Heights, double.IsNaN);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void Availability_Is_Reported_Consistently()
    {
        if (GdalRasterIO.IsAvailable) Assert.Null(GdalRasterIO.UnavailableReason);
        else Assert.Throws<GdalUnavailableException>(GdalRasterIO.EnsureAvailable);
        var scene = GdalRasterIO.ToSceneSurface(new SurfaceGrid(2, 2, 0, 0, 10, 10, [1, 2, double.NaN, 4]), heightScale: -1);
        Assert.Equal(-4, scene.Heights[2]);
    }
}

public class ScienceFramesTests
{
    [Fact]
    public void TimeSeries_RoundTrip_And_Wide_Frame()
    {
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var a = new TimeSeries("whp", "psi");
        var b = new TimeSeries("oil_rate", "bopd");
        for (int i = 0; i < 5; i++) { a.Add(t0.AddHours(i), 1500 - i); if (i % 2 == 0) b.Add(t0.AddHours(i), 800 + i); }

        var df = ScienceFrames.ToDataFrame(a);
        Assert.Equal(5, df.RowCount);
        var back = ScienceFrames.ToTimeSeries(df, "whp");
        Assert.Equal(a.Values.ToArray(), back.Values.ToArray());
        Assert.Equal(a.Ticks.ToArray(), back.Ticks.ToArray());

        var wide = ScienceFrames.ToDataFrame([a, b]);
        Assert.Equal(3, wide.ColumnCount);
        Assert.True(double.IsNaN(wide.Numeric("oil_rate")[1]));
        var list = ScienceFrames.ToTimeSeriesList(wide);
        Assert.Equal(3, list.Single(s => s.Name == "oil_rate").Count);

        Assert.Equal(4.0 / 24, NumBridge.ElapsedDays(a).At(4), 9);
        Assert.Equal(1498, NumBridge.ToNdArray(a).At(2));
    }

    [Fact]
    public void Pvt_Petrophysics_And_Forecast_RoundTrip()
    {
        var fluid = new BlackOilFluid(35, 0.75, 600, 200);
        var pvt = fluid.Table(500, 4000, 10);
        var pdf = ScienceFrames.ToDataFrame(pvt);
        Assert.Equal(17, pdf.ColumnCount);
        Assert.Equal(pvt, ScienceFrames.ToPvtRows(pdf));
        var m = NumBridge.ToMatrix(pvt);
        Assert.Equal(pvt[3].OilFvfRbStb, m[3, 3], 12);

        var petro = PetrophysicalWorkflow.Run(SyntheticLogs.CreateDemoWell());
        var fdf = ScienceFrames.ToDataFrame(petro);
        Assert.Equal(petro.Depth.Length, fdf.RowCount);
        var csv = Path.Combine(Path.GetTempPath(), $"oilgas-petro-{Guid.NewGuid():N}.csv");
        try
        {
            fdf.WriteCsv(csv);
            var curves = ScienceFrames.ToPetrophysicalCurves(DataFrame.ReadCsv(csv));
            Assert.Equal(petro.Sw[100], curves.Sw[100], 6);
            Assert.Equal(petro.Lithology, curves.Lithology);
            Assert.Equal(petro.NetPay, curves.NetPay);
        }
        finally { File.Delete(csv); }

        var model = ArpsDecline.Hyperbolic(1000, 0.002, 0.8);
        var forecast = ProductionForecast.Generate(model, 24, uptimeFraction: 0.95);
        Assert.Equal(forecast, ScienceFrames.ToForecast(ScienceFrames.ToDataFrame(forecast)));

        var curve = ScienceFrames.DeclineCurve(model, Enumerable.Range(0, 60).Select(i => i * 10.0).ToArray(), new DateTime(2026, 1, 1));
        Assert.Equal(4, curve.ColumnCount);
        var fit = ScienceFrames.FitArps(curve);
        Assert.Equal(1000, fit.Model.Qi, 0);
        Assert.Equal(0.8, fit.Model.B, 1);
    }
}

public class DocsRagTests
{
    private const string Markdown = """
        # Reservoir
        Volumetrics and material balance.
        ## Simulation
        The IMPES black-oil simulator BlackOilSimulator reports OilInPlaceStb; capture it before Run to get OOIP.
        ## Aquifers
        Carter-Tracy and Fetkovich aquifer influx models.
        # SCADA
        Modbus and MQTT drivers feed the ScadaScanner and the alarm engine (ISA-18.2).
        """;

    [Fact]
    public void Chunks_By_Heading_And_Ranks_Relevant_Passage()
    {
        var chunks = DocumentIndex.Chunk("Reservoir.md", Markdown);
        Assert.Contains(chunks, c => c.Heading == "Reservoir › Simulation");

        var index = new DocumentIndex(new HashingEmbedder(512));
        Assert.Equal(chunks.Count, index.AddMarkdown("Reservoir.md", Markdown));
        var hits = index.Search("how do I get OOIP from the black-oil simulator", 2);
        Assert.Equal("Reservoir › Simulation", hits[0].Chunk.Heading);
        Assert.Equal("SCADA", index.Search("modbus alarm engine", 1)[0].Chunk.Heading);
    }

    [Fact]
    public void Tool_Is_Registered_And_Returns_Json()
    {
        var registry = new ToolRegistry();
        var index = new DocumentIndex(new FakeEmbedder());
        index.AddMarkdown("x.md", Markdown);
        EngineeringDocsTool.Register(registry, index);
        Assert.True(registry.TryGet(EngineeringDocsTool.ToolName, out _));

        var json = registry.Invoke("search_engineering_docs", """{"query":"aquifer influx","top_k":1}""");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var results = doc.RootElement.GetProperty("results");
        Assert.Equal(1, results.GetArrayLength());
        Assert.Equal("x.md", results[0].GetProperty("source").GetString());
        Assert.Contains("error", registry.Invoke("search_engineering_docs", "{}"));
    }

    [Fact]
    public void Indexes_The_Real_OilGas_Docs_When_Present()
    {
        var dir = EngineeringDocsTool.FindDocsDirectory();
        if (dir is null) return; // packaged test run without the repository docs
        var registry = new ToolRegistry();
        var index = EngineeringDocsTool.RegisterDocs(registry, dir);
        Assert.True(index.Count > 20);
        var hit = index.Search("Modbus address syntax word order", 3);
        Assert.Contains(hit, h => h.Chunk.Source.Contains("SCADA", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Tiny fake embedder (letter histogram) - stands in for a transformer model offline.</summary>
    private sealed class FakeEmbedder : ITextEmbedder
    {
        public string Name => "fake";

        public float[] Embed(string text)
        {
            var v = new float[26];
            foreach (var ch in text.ToLowerInvariant()) if (ch is >= 'a' and <= 'z') v[ch - 'a']++;
            return v;
        }
    }
}
