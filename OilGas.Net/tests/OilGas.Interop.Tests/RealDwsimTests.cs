using OilGas.Interop.Formats.Dwsim;
using OilGas.Process;
using Xunit;
using Xunit.Abstractions;

namespace OilGas.Interop.Tests;

/// <summary>
/// Real DWSIM sample flowsheets (github.com/DanWBR/dwsim, GPL-3.0) — see Fixtures/real/SOURCES.md. They are GPL-3 and OilGas.Net is
/// MIT, so they are not committed: each test downloads its file on demand (pinned commit), caches it in %TEMP%/oilgas-real-files and
/// skips when offline or with OILGAS_OFFLINE=1. DWSIM saves its solved stream states, so every imported flowsheet is solved by
/// OilGas.Process and compared with DWSIM's own results.
/// </summary>
[Trait("Category", "Network")]
public class RealDwsimTests(ITestOutputHelper output)
{
    private const string Commit = "1abf72d1b6b41d3e9a8cc770d3cc4e8fc76e5766";

    private static readonly Dictionary<string, string> Sources = new()
    {
        ["ThreePhaseSeparator.dwxmz"] = "PlatformFiles/Common/samples/Three%20Phase%20Separator.dwxmz",
        ["NaturalGasProcessingUnit.dwxmz"] = "PlatformFiles/Common/samples/Natural%20Gas%20Processing%20Unit.dwxmz",
        ["Cooling_Benzene_Heating_Methane.dwxmz"] = "PlatformFiles/Common/tests/Cooling_Benzene_Heating_Methane.dwxmz",
    };

    private Task<string?> Real(string file) =>
        RealFileCache.TryGetAsync("dwsim-" + Commit[..8], file, $"https://raw.githubusercontent.com/DanWBR/dwsim/{Commit}/{Sources[file]}", output);

    private void Compare(DwsimDocument doc, DwsimImportResult r)
    {
        foreach (var s in doc.Streams)
        {
            var ms = r.StreamsById[s.Id];
            output.WriteLine($"{ms.Name,-24} T {ms.TemperatureK,7:F2} K (DWSIM {s.TemperatureK,7:F2})  P {ms.PressureKPa,8:F1} kPa (DWSIM {s.PressurePa / 1000,8:F1})  " +
                             $"F {ms.TotalMolarFlow,8:G5} kmol/h (DWSIM {s.MolarFlowMolPerS * 3.6,8:G5})");
        }
        foreach (var w in r.Warnings) output.WriteLine("note: " + w);
    }

    private static void Near(double expected, double actual, double relTol) =>
        Assert.True(Math.Abs(actual - expected) <= relTol * Math.Abs(expected) + 1e-9, $"expected {expected}, got {actual}");

    [Fact]
    public async Task ThreePhaseSeparator_RealFile_ImportsAndMatchesDwsimSplit()
    {
        if (await Real("ThreePhaseSeparator.dwxmz") is not { } path) return;
        var doc = DwsimXml.Load(path);
        Assert.Equal("8.2.0.0", doc.BuildVersion);
        Assert.Equal(["Methane", "Water", "N-decane"], doc.Compounds);
        Assert.Equal("124-18-5", doc.CompoundCas["N-decane"]);
        Assert.Equal(["Peng-Robinson (PR)"], doc.PropertyPackages);
        var feed = doc.Streams.Single(s => s.Tag == "feed");
        Assert.Equal(300, feed.TemperatureK!.Value, 9);           // read from the data-bearing Properties element
        Assert.Equal(101_325, feed.PressurePa!.Value, 9);
        Assert.Equal(32, feed.MassFlowKgPerS!.Value, 9);
        var sep = Assert.Single(doc.UnitOperations);
        Assert.Equal(DwsimUnitKind.Separator, sep.Kind);
        Assert.Equal("separator", sep.Tag);                       // tag from GraphicObjects, not ComponentDescription
        Assert.Equal(["gas", "oil", "water"], sep.OutletIds.Select(i => doc.Streams.Single(s => s.Id == i).Tag));

        var r = DwsimConverter.Import(doc);
        Assert.Empty(r.UnmappedCompounds);
        Assert.IsType<ThreePhaseSeparator>(Assert.Single(r.Flowsheet.Units));
        Assert.True(r.Flowsheet.Solve().Converged);
        Compare(doc, r);
        foreach (var tag in new[] { "gas", "oil", "water" })
        {
            var s = doc.Streams.Single(x => x.Tag == tag);
            Near(s.MolarFlowMolPerS!.Value * 3.6, r.Flowsheet.Stream(tag).TotalMolarFlow, 0.02); // within 2 % of DWSIM (PR vs OilGas thermo)
        }
    }

    [Fact]
    public async Task NaturalGasProcessingUnit_RealFile_PortugueseNamesMapByCas_SupportedUnitsMatchDwsim()
    {
        if (await Real("NaturalGasProcessingUnit.dwxmz") is not { } path) return;
        var doc = DwsimXml.Load(path);
        Assert.Equal("Natural Gas Processing Unit", doc.Title);
        Assert.Contains("Metano", doc.Compounds);
        Assert.Equal(3, doc.Warnings.Count(w => w.Contains("DistillationColumn")));
        Assert.Equal(10, doc.UnitOperations.Count);

        var r = DwsimConverter.Import(doc);
        Assert.Empty(r.UnmappedCompounds);                        // Metano, Agua, DioxidoDeCarbono ... mapped through CAS numbers
        Assert.Equal(10, r.Components.Count);
        Assert.Equal(10, r.Flowsheet.Units.Count);
        Assert.IsType<Expander>(r.Flowsheet.Unit("TURB-000"));
        Assert.Equal(0.75, ((Expander)r.Flowsheet.Unit("TURB-000")).Efficiency, 9);
        Assert.Equal(-1999, ((Heater)r.Flowsheet.Unit("RESF-000")).SpecifiedDutyKW!.Value, 6);   // HeatRemoved 1999 kW
        var res = r.Flowsheet.Solve();
        Assert.True(res.Converged);
        Compare(doc, r);

        // column products are fed from DWSIM's solved values; every supported unit downstream is compared with DWSIM
        foreach (var s in doc.Streams)
        {
            var ms = r.StreamsById[s.Id];
            Near(s.PressurePa!.Value / 1000, ms.PressureKPa, 1e-6);
            Near(s.MolarFlowMolPerS!.Value * 3.6, ms.TotalMolarFlow, 0.20);   // separator split within 20 % (liquid: 88 vs 76 kmol/h)
        }
        foreach (var tag in new[] { "MAT-005", "MAT-006", "MAT-013", "MAT-017", "MAT-022", "INDUSTRIAL METHANE", "INDUSTRIAL ETHANE", "C5+ (NATURAL GASOLINE)" })
        {
            var s = doc.Streams.Single(x => x.Tag == tag);
            Assert.InRange(r.Flowsheet.Stream(tag).TemperatureK - s.TemperatureK!.Value, -5, 5);
        }
        Near(doc.Streams.Single(x => x.Tag == "MAT-006").MolarFlowMolPerS!.Value * 3.6, r.Flowsheet.Stream("MAT-006").TotalMolarFlow, 0.01);
    }

    [Fact]
    public async Task CoolingBenzeneHeatingMethane_RealFile_RecycleAndExchangerModesImport()
    {
        if (await Real("Cooling_Benzene_Heating_Methane.dwxmz") is not { } path) return;
        var doc = DwsimXml.Load(path);
        Assert.StartsWith("5.2", doc.BuildVersion);
        Assert.Contains(doc.UnitOperations, u => u.Kind == DwsimUnitKind.Recycle);
        var r = DwsimConverter.Import(doc);
        Assert.Equal(6, r.Flowsheet.Units.Count);
        Assert.IsType<DwsimConverter.DwsimRecycle>(r.Flowsheet.Unit("Recycle"));
        // DWSIM CalcTempHotOut = cold outlet specified; CalcTempColdOut = hot outlet specified
        var hx2 = (HeatExchanger)r.Flowsheet.Unit("Heat ex 2");
        Assert.Equal((ExchangerSpec.ColdOutletTemperature, 533.15), (hx2.Spec, hx2.SpecValue));
        var hx1 = (HeatExchanger)r.Flowsheet.Unit("Heat ex 1");
        Assert.Equal((ExchangerSpec.HotOutletTemperature, 573.15), (hx1.Spec, hx1.SpecValue));
        Assert.Contains(r.Warnings, w => w.Contains("OutletVaporFraction"));
        var res = r.Flowsheet.Solve();
        Assert.True(res.Converged);
        Compare(doc, r);
        Assert.Equal(533.15, r.Flowsheet.Stream("Methane out").TemperatureK, 6);
        Assert.Equal(573.15, r.Flowsheet.Stream("Benzene out").TemperatureK, 6);
        var (inKg, outKg) = r.Flowsheet.MassBalance();
        Assert.Equal(inKg, outKg, 6);
        // Known mismatch (documented): the water loop runs 0.5 K below its saturation temperature at 6 MPa. DWSIM (Raoult's law)
        // keeps it liquid; the OilGas vapour-pressure correlation puts it on the vapour side, so the separator liquid differs.
    }

    [Fact]
    public async Task RealImport_ExportsAndReimports()
    {
        if (await Real("NaturalGasProcessingUnit.dwxmz") is not { } file) return;
        var r = DwsimConverter.ImportFile(file);
        r.Flowsheet.Solve();
        var dir = Directory.CreateTempSubdirectory("oilgas-dwsim-real-");
        try
        {
            string path = Path.Combine(dir.FullName, "ngpu.dwxmz");
            var exported = DwsimConverter.ExportFile(r.Flowsheet, path);
            Assert.Equal("74-82-8", exported.CompoundCas["Methane"]);
            var back = DwsimConverter.ImportFile(path);
            Assert.Empty(back.UnmappedCompounds);
            Assert.Equal(r.Flowsheet.Units.Select(u => (u.Name, u.GetType())), back.Flowsheet.Units.Select(u => (u.Name, u.GetType())));
            Assert.True(back.Flowsheet.Solve().Converged);
            Assert.Equal(r.Flowsheet.Stream("INDUSTRIAL METHANE").TemperatureK, back.Flowsheet.Stream("INDUSTRIAL METHANE").TemperatureK, 6);
        }
        finally { dir.Delete(true); }
    }
}
