using OilGas.Interop.Formats.Dwsim;
using OilGas.Process;
using Xunit;

namespace OilGas.Interop.Tests;

public class DwsimTests
{
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "gas_plant.dwxml");

    [Fact]
    public void Reader_ParsesStreamsUnitsAndConnections()
    {
        var doc = DwsimXml.Load(FixturePath);
        Assert.Equal("8.8.0.0", doc.BuildVersion);
        Assert.Equal(6, doc.Compounds.Count);
        Assert.Equal(11, doc.Streams.Count);
        Assert.Equal(7, doc.UnitOperations.Count);
        Assert.Contains(doc.Warnings, w => w.Contains("PIPE-100"));

        var feed = doc.Streams.Single(s => s.Tag == "Well A");
        Assert.Equal(330, feed.TemperatureK);
        Assert.Equal(6.0e6, feed.PressurePa);
        Assert.Equal(100, feed.MolarFlowMolPerS);
        Assert.Equal(0.70, feed.MoleFractions["Methane"]);

        var mixer = doc.UnitOperations.Single(u => u.Kind == DwsimUnitKind.Mixer);
        Assert.Equal(["MAT-01", "MAT-02"], mixer.InletIds);
        var heater = doc.UnitOperations.Single(u => u.Kind == DwsimUnitKind.Heater);
        Assert.Equal(["MAT-03"], heater.InletIds); // energy connector skipped
        // pump has no connectors on its own graphic: recovered from the stream side
        var pump = doc.UnitOperations.Single(u => u.Kind == DwsimUnitKind.Pump);
        Assert.Equal(["MAT-07"], pump.InletIds);
        Assert.Equal(["MAT-11"], pump.OutletIds);
        Assert.Equal("0.9;0.1;0", doc.UnitOperations.Single(u => u.Kind == DwsimUnitKind.Splitter).Properties["Ratios"]);
    }

    [Fact]
    public void Import_BuildsSolvableFlowsheet()
    {
        var r = DwsimConverter.ImportFile(FixturePath);
        Assert.Equal(["Argon"], r.UnmappedCompounds);
        Assert.Equal(5, r.Components.Count);
        Assert.Contains(r.Warnings, w => w.Contains("Argon"));
        var fs = r.Flowsheet;
        Assert.Equal(7, fs.Units.Count);
        Assert.Equal(11, fs.Streams.Count);

        var a = fs.Stream("Well A");
        Assert.Equal(6000, a.PressureKPa, 9);
        Assert.Equal(100 * 3.6 * 0.97, a.TotalMolarFlow, 9); // argon dropped
        var b = fs.Stream("Well B");
        Assert.Equal(1.5 * 3600, b.MassFlowKgPerH, 6);     // no unmapped mass in stream B

        Assert.IsType<Compressor>(fs.Unit("K-100"));
        Assert.Equal(0.78, ((Compressor)fs.Unit("K-100")).Efficiency, 9);
        Assert.Equal(0.70, ((Pump)fs.Unit("P-100")).Efficiency, 9);
        Assert.Equal(3000, ((Valve)fs.Unit("VLV-100")).OutletPressureKPa, 9);
        var heater = (Heater)fs.Unit("E-100");
        Assert.Equal(350, heater.OutletTemperatureK); Assert.Equal(50, heater.PressureDropKPa, 9);

        var result = fs.Solve();
        Assert.True(result.Converged);
        var (inKg, outKg) = fs.MassBalance();
        Assert.Equal(inKg, outKg, 6);
        Assert.Equal(8000, fs.Stream("HP Gas").PressureKPa, 6);
        Assert.Equal(0.1 * fs.Stream("HP Gas").TotalMolarFlow, fs.Stream("Fuel Gas").TotalMolarFlow, 6);
        Assert.True(fs.Unit("K-100").PowerKW > 0);
    }

    [Fact]
    public void Export_RoundTripsThroughXmlAndZip()
    {
        var fs = DwsimConverter.ImportFile(FixturePath).Flowsheet;
        fs.Solve();
        var dir = Directory.CreateTempSubdirectory("oilgas-dwsim-");
        try
        {
            foreach (var ext in new[] { ".dwxml", ".dwxmz" })
            {
                string path = Path.Combine(dir.FullName, "plant" + ext);
                var exported = DwsimConverter.ExportFile(fs, path);
                Assert.Empty(exported.Warnings);
                var back = DwsimConverter.ImportFile(path);
                Assert.Empty(back.UnmappedCompounds);
                Assert.Equal(fs.Units.Select(u => (u.Name, u.GetType())), back.Flowsheet.Units.Select(u => (u.Name, u.GetType())));
                foreach (var s in fs.Streams)
                {
                    var t = back.Flowsheet.Stream(s.Name);
                    Assert.Equal(s.TemperatureK, t.TemperatureK, 6);
                    Assert.Equal(s.PressureKPa, t.PressureKPa, 6);
                    Assert.Equal(s.TotalMolarFlow, t.TotalMolarFlow, 6);
                }
                var r2 = back.Flowsheet.Solve();
                Assert.True(r2.Converged);
                Assert.Equal(fs.Stream("Export Gas").TotalMolarFlow, back.Flowsheet.Stream("Export Gas").TotalMolarFlow, 6);
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void CompoundMapping_HandlesDwsimSpellings()
    {
        Assert.Same(ComponentLibrary.NButane, DwsimConverter.MapCompound("N-butane"));
        Assert.Same(ComponentLibrary.CarbonDioxide, DwsimConverter.MapCompound("Carbon dioxide"));
        Assert.Same(ComponentLibrary.HydrogenSulfide, DwsimConverter.MapCompound("Hydrogen Sulfide"));
        Assert.Null(DwsimConverter.MapCompound("Argon"));
        Assert.Equal("Isobutane", DwsimConverter.DwsimName(ComponentLibrary.IsoButane));
    }

    [Fact]
    public void NonDwsimXml_IsRejected() =>
        Assert.Throws<InvalidDataException>(() => DwsimXml.ParseText("<Foo/>"));
}
