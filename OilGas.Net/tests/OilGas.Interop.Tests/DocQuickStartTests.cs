using OilGas.CFD;
using OilGas.Interop.Formats.Dwsim;
using OilGas.Interop.Formats.Eclipse;
using OilGas.Interop.Formats.OpenFoam;
using OilGas.Process;
using OilGas.Reservoir.Simulation;
using Xunit;

namespace OilGas.Interop.Tests;

/// <summary>Keeps the quick-starts in docs/en|id/modules/InteropFormats.md compiling and running.</summary>
public class DocQuickStartTests
{
    [Fact]
    public void QuickStarts_Run()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var outDir = Directory.CreateTempSubdirectory("oilgas-doc-");
        try
        {
            string deckPath = Path.Combine(fixtures, "spe1", "SPE1_WATEROIL.DATA");
            string dwsimPath = Path.Combine(fixtures, "gas_plant.dwxml");
            string root = outDir.FullName;

            // --- Eclipse / OPM Flow ---------------------------------------------------------
            EclipseDeck deck = EclipseDeckParser.Load(deckPath);              // INCLUDE files resolve next to the deck
            ReservoirSimulationCase sc = EclipseConverter.ToSimulationCase(deck);
            foreach (var w in sc.Warnings) Console.WriteLine("note: " + w);
            BlackOilSimulator sim = sc.CreateSimulator();
            var reports = sim.Run(sc.EndTimeDays);
            Console.WriteLine($"Cum oil {reports[^1].FieldCumulativeOilStb:N0} STB");
            EclipseDeckWriter.Save(Path.Combine(root, "CASE.DATA"), EclipseConverter.ToDeck(sc));  // run with: flow CASE.DATA

            // --- DWSIM ----------------------------------------------------------------------
            DwsimImportResult imp = DwsimConverter.ImportFile(dwsimPath);      // .dwxml or .dwxmz
            Console.WriteLine("Unmapped: " + string.Join(", ", imp.UnmappedCompounds));
            Flowsheet fs = imp.Flowsheet;
            FlowsheetResult res = fs.Solve();
            DwsimConverter.ExportFile(fs, Path.Combine(root, "plant_out.dwxmz"));

            // --- OpenFOAM -------------------------------------------------------------------
            var ns = NavierStokes2D.LidDrivenCavity(32, 100);
            OpenFoamCaseWriter.WriteLidDrivenCavity(Path.Combine(root, "cavity"), OpenFoamCaseWriter.CavityFromSolver(ns, lengthM: 0.1, lidVelocityMs: 1));

            double[] k = Enumerable.Repeat(150.0, 40 * 20).ToArray();
            var darcy = new DarcyFlow2D(40, 20, 400, 200, k) { LeftPressureKPa = 20_000, RightPressureKPa = 18_000 };
            OpenFoamCaseWriter.WriteDarcyLaplacian(Path.Combine(root, "darcy"), OpenFoamCaseWriter.DarcyFromModel(darcy, k, darcy.Solve()));

            Assert.True(res.Converged);
            Assert.True(File.Exists(Path.Combine(root, "CASE.DATA")));
            Assert.True(File.Exists(Path.Combine(root, "cavity", "system", "blockMeshDict")));
            Assert.True(File.Exists(Path.Combine(root, "darcy", "0", "T")));
        }
        finally { outDir.Delete(true); }
    }
}
