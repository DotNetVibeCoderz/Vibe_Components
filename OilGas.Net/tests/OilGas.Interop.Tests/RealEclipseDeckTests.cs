using OilGas.Interop.Formats.Eclipse;
using OilGas.Reservoir.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace OilGas.Interop.Tests;

/// <summary>Real OPM test decks and reference results (github.com/OPM/opm-tests, ODbL 1.0) — see Fixtures/real/SOURCES.md.</summary>
public class RealEclipseDeckTests(ITestOutputHelper output)
{
    private static string Opm(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Fixtures", "real", "opm", .. parts]);

    private static EclipseDeck Load(string rel) => EclipseDeckParser.Load(Opm(rel.Split('/')));

    public static TheoryData<string> AllDecks =>
    [
        "spe1/SPE1CASE1.DATA", "spe1/SPE1CASE2.DATA", "spe1/SPE1CASE2_2P.DATA", "spe1/SPE1CASE1_WATER.DATA",
        "spe1/SPE1CASE2_GASWATER.DATA", "spe3/SPE3CASE1.DATA", "spe9/SPE9.DATA",
    ];

    /// <summary>Every real deck parses; the keyword report (used for the docs table) is written to the test output.</summary>
    [Theory]
    [MemberData(nameof(AllDecks))]
    public void RealDeck_ParsesAndClassifiesEveryKeyword(string rel)
    {
        var d = Load(rel);
        Assert.True(d.Nx > 0 && d.Ny > 0 && d.Nz > 0);
        Assert.NotEmpty(d.ReportTimesDays);
        Assert.NotEmpty(d.Wells);
        Assert.All(d.Arrays.Where(kv => kv.Key is "PORO" or "PERMX"), kv => Assert.Equal(d.CellCount, kv.Value.Length));
        output.WriteLine($"{rel}: {d.Nx}x{d.Ny}x{d.Nz} {d.Units}");
        foreach (var s in new[] { EclipseKeywordSupport.Interpreted, EclipseKeywordSupport.Ignored, EclipseKeywordSupport.Unsupported })
            output.WriteLine($"  {s}: {string.Join(' ', d.KeywordsWith(s))}");
        foreach (var w in d.Warnings) output.WriteLine("  warning: " + w);
        // every keyword met is classified, and each unsupported one is explained in a warning
        Assert.All(d.KeywordsWith(EclipseKeywordSupport.Unsupported), k => Assert.Contains(d.Warnings, w => w.Contains(k)));
    }

    [Fact]
    public void Spe1Case1_LiveOilTablesAreRead()
    {
        var d = Load("spe1/SPE1CASE1.DATA");
        Assert.True(d.HasOil && d.HasWater && d.HasGas && d.HasDisGas);
        var pvto = Assert.Single(d.PvtoTables);
        Assert.Equal(9, pvto.Count);
        Assert.Equal(1.27, pvto[7].Rs, 9);
        Assert.Equal([4014.7, 9014.7], pvto[7].Rows.Select(r => r.Pressure));
        Assert.Single(d.PvdgTables);
        Assert.Single(d.SgofTables);
        Assert.Equal(1.27, Assert.Single(d.RsvdTables)[0].Value, 9);
        Assert.Equal(EclipseKeywordSupport.Unsupported, d.KeywordUsage["DRSDT"]);
        Assert.Equal(EclipseKeywordSupport.Interpreted, d.KeywordUsage["PVTO"]);

        // the live oil is reduced to a dead oil at the initial Rs; the gas injector is dropped
        var c = EclipseConverter.ToSimulationCase(d);
        Assert.Contains(c.Warnings, w => w.Contains("PVTO (live oil) approximated as dead oil") && w.Contains("4014.7"));
        Assert.Contains(c.Warnings, w => w.Contains("injects GAS"));
        Assert.Equal(1.695, c.Pvt.OilFvf(4014.7), 6);
        Assert.Equal("PROD", Assert.Single(c.Wells).Name);
    }

    [Fact]
    public void Spe9_WildcardControlsAndScheduleChangesAreApplied()
    {
        var d = Load("spe9/SPE9.DATA");
        Assert.Equal((24, 25, 15), (d.Nx, d.Ny, d.Nz));
        Assert.Equal(EclipseKeywordSupport.Interpreted, d.KeywordUsage["COPY"]);
        Assert.Equal(EclipseKeywordSupport.Interpreted, d.KeywordUsage["MULTIPLY"]);
        Assert.All(d.GetArray("PERMY")!, v => Assert.False(double.IsNaN(v)));   // COPY PERMX PERMY
        Assert.Contains(d.ProductionControls, p => p.Well == "PRODU*");

        var c = EclipseConverter.ToSimulationCase(d);
        Assert.Equal(26, c.Wells.Count);                                     // 'PRODU*' matches all 25 producers
        Assert.Contains(c.Warnings, w => w.Contains("TOPS is not flat"));
        // rate cut to 100 STB/d at day 300 and back to 1500 at day 360 for every producer
        Assert.Equal(50, c.ControlEvents.Count);
        Assert.All(c.ControlEvents.Where(e => e.TimeDays == 300), e => Assert.Equal(100, e.Target, 9));
        Assert.All(c.ControlEvents.Where(e => e.TimeDays == 360), e => Assert.Equal(1500, e.Target, 9));

        // short run through the first rate change
        var shortCase = c with { ReportTimesDays = [10, 300, 320] };
        var reports = shortCase.RunSchedule(shortCase.CreateSimulator(new SimulationOptions(MaxDtDays: 10)));
        Assert.Equal([10, 300, 320], reports.Select(r => r.TimeDays));
        Assert.InRange(reports[0].FieldOilRateStbPerDay, 0.9 * 25 * 1500, 25 * 1500 * 1.01);
        Assert.InRange(reports[2].FieldOilRateStbPerDay, 0.9 * 25 * 100, 25 * 100 * 1.01);
    }

    [Theory]
    [InlineData("spe1/SPE1CASE1_WATER.DATA")]
    [InlineData("spe1/SPE1CASE2_GASWATER.DATA")]
    public void DecksWithoutOil_AreRejectedByTheConverter(string rel)
    {
        var ex = Assert.Throws<EclipseParseException>(() => EclipseConverter.ToSimulationCase(Load(rel)));
        Assert.Contains("no OIL phase", ex.Message);
    }

    [Fact]
    public void ReferenceSummaries_AreReadFromOpmAndEclipseFiles()
    {
        var flow = EclipseSummary.Load(Opm("spe1", "reference", "flow", "SPE1CASE2_2P.SMSPEC"));
        var ecl = EclipseSummary.Load(Opm("spe1", "reference", "eclipse", "SPE1CASE2_2P.SMSPEC"));
        Assert.Equal(123, flow.StepCount);
        Assert.Equal(124, ecl.StepCount);
        Assert.Equal(3650, flow.TimeDays[^1], 3);
        Assert.Equal(20000, flow.At("FOPR", 31), 1);
        Assert.Equal(1000, flow.At("WBHP", 1826, "PROD"), 1);
        // OPM Flow and ECLIPSE agree with each other (sanity check of the reader)
        foreach (double t in new[] { 365.0, 730, 1095, 1826, 3652 })
            Assert.Equal(ecl.At("FOPR", t), flow.At("FOPR", t), ecl.At("FOPR", t) * 0.01 + 0.5);
    }

    /// <summary>
    /// SPE1CASE2_2P is an oil-water dead-oil deck: inside the converter's scope. It is run in the BlackOilSimulator and compared with
    /// the OPM Flow reference: same 20 000 STB/d plateau, plateau end within a few months, then a decline of the same shape.
    /// </summary>
    [Fact]
    public void Spe1Case2TwoPhase_MatchesOpmFlowReferenceTrend()
    {
        var d = Load("spe1/SPE1CASE2_2P.DATA");
        Assert.Empty(d.KeywordsWith(EclipseKeywordSupport.Unsupported));
        var c = EclipseConverter.ToSimulationCase(d);
        Assert.Equal(["Producer PROD: ORAT target applied as a liquid-rate target."], c.Warnings);
        var reports = c.RunSchedule(c.CreateSimulator());
        Assert.Equal(120, reports.Count);
        var flow = EclipseSummary.Load(Opm("spe1", "reference", "flow", "SPE1CASE2_2P.SMSPEC"));

        double Ours(double t) => reports.MinBy(r => Math.Abs(r.TimeDays - t))!.FieldOilRateStbPerDay;
        foreach (var r in reports.Where((_, i) => i % 12 == 11))
            output.WriteLine($"t={r.TimeDays,6:F0}  FOPR ours {r.FieldOilRateStbPerDay,8:F0}  OPM {flow.At("FOPR", r.TimeDays),8:F0}   " +
                             $"FOPT ours {r.FieldCumulativeOilStb / 1e6,6:F2} MMSTB  OPM {flow.At("WOPT", r.TimeDays, "PROD") / 1e6,6:F2}");

        // plateau
        foreach (double t in new[] { 59.0, 181, 365 })
        {
            Assert.InRange(Ours(t), 19_800, 20_001);
            Assert.Equal(20_000, flow.At("FOPR", t), 1);
        }
        // both are in decline after two years and agree on the decline within 25 % (rates) over years 3 to 10
        foreach (double t in new[] { 1096.0, 1461, 1826, 2557, 3652 })
            Assert.InRange(Ours(t) / flow.At("FOPR", t), 0.75, 1.35);
        // cumulative oil after 10 years within 2 % (21.54 vs 21.60 MMSTB when this was written)
        double fopt = flow.At("WOPT", 3650, "PROD");
        Assert.InRange(reports[^1].FieldCumulativeOilStb / fopt, 0.98, 1.02);
        // the producer sits on its 1000 psia BHP limit at the end in both
        Assert.Equal(1000, flow.At("WBHP", 3652, "PROD"), 1);
        Assert.Equal(1000, reports[^1].Wells.Single(w => w.Name == "PROD").BhpPsi, 1);
    }

    [Fact]
    public void Spe1Case2TwoPhase_RoundTripsThroughTheWriter()
    {
        var c = EclipseConverter.ToSimulationCase(Load("spe1/SPE1CASE2_2P.DATA"));
        var text = EclipseDeckWriter.WriteToString(EclipseConverter.ToDeck(c));
        var back = EclipseConverter.ToSimulationCase(EclipseDeckParser.Parse(text));
        Assert.Equal(c.Wells, back.Wells);
        Assert.Equal(c.EffectiveReportTimes, back.EffectiveReportTimes);
        Assert.Equal(c.Pvt.Bo, back.Pvt.Bo);
        Assert.Equal(c.Rock.Kx, back.Rock.Kx);
    }

    /// <summary>
    /// OPM model2 (13×22×11 corner-point grid, 10 SATNUM tables, 2 EQUIL regions with RSVD, COPY, VFPPROD, WCONHIST/WCONINJH history
    /// schedule, METRIC units). Too large to commit (≈4 MB with its VFP include), so it is downloaded on demand into %TEMP%/oilgas-real-files
    /// and skipped when offline or with OILGAS_OFFLINE=1.
    /// </summary>
    [Fact]
    [Trait("Category", "Network")]
    public async Task OpmModel2_DownloadedOnDemand_ParsesAndConverts()
    {
        const string sha = "7935a44d6c2816179b7b2ff4b7f56f7f6faa638c";
        string[] files =
        [
            "0_BASE_MODEL2.DATA", "include/mod2a_13x22x11.grdecl", "include/fluxmun.grdecl", "include/poro.grdecl", "include/permx.grdecl",
            "include/ntg.grdecl", "include/permz.grdecl", "include/norne_pvt.inc", "include/rock.inc", "include/relperm_ow.inc",
            "include/relperm_go.inc", "include/eqlnum.grdecl", "include/fipnum.grdecl", "include/satnum.grdecl", "include/summary.inc",
            "include/D-1.Ecl", "include/hist_schedule.sch",
        ];
        if (await RealFileCache.TryGetAsync("opm-model2-" + sha[..8],
                files.Select(f => (f, $"https://raw.githubusercontent.com/OPM/opm-tests/{sha}/model2/{f}")), output) is not { } root) return;

        var d = EclipseDeckParser.Load(Path.Combine(root, "0_BASE_MODEL2.DATA"));
        Assert.Equal((13, 22, 11), (d.Nx, d.Ny, d.Nz));
        Assert.Equal(EclipseUnitSystem.Metric, d.Units);
        Assert.Equal(2, d.EquilRegions.Count);
        Assert.Equal(2, d.RsvdTables.Count);
        Assert.Equal(10, d.SwofTables.Count);
        Assert.Equal(d.GetArray("PERMX"), d.GetArray("PERMY"));          // COPY PERMX PERMY
        Assert.Contains(5, d.SkippedVfpTables);
        Assert.Contains(d.ProductionControls, p => p.IsHistory);
        Assert.Contains(d.InjectionControls, p => p.IsHistory);
        Assert.Equal(EclipseKeywordSupport.Unsupported, d.KeywordUsage["VFPPROD"]);
        output.WriteLine("Unsupported: " + string.Join(' ', d.KeywordsWith(EclipseKeywordSupport.Unsupported)));
        var c = EclipseConverter.ToSimulationCase(d);
        Assert.Contains(c.Warnings, w => w.Contains("Corner-point geometry"));
        Assert.Contains(c.Warnings, w => w.Contains("SATNUM defines several regions"));
        Assert.Contains(c.Warnings, w => w.Contains("Injector INJ1 injects GAS"));   // INJ1 is declared by a shut WCONHIST, then WCONINJH GAS
        foreach (var w in c.Warnings) output.WriteLine("note: " + w);
    }
}
