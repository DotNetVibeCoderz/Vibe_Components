using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Design.Concrete;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Reporting;
using CivilEngineering.Structural.Seismic;
using CivilEngineering.Structural.Serialization;
using CivilEngineering.Structural.Visualization;

namespace CivilEngineering.Structural.Tests;

public class SerializationReportTests
{
    /// <summary>Portal frame in the documented JSON format (same structure used by the CLI's `analyze model.json`).</summary>
    public const string PortalJson = """
    {
      // SI units: m, N, Pa, kg
      "name": "Steel portal",
      "materials": [ { "name": "BJ41", "type": "steel", "grade": "BJ 41" } ],
      "sections": [
        { "name": "Col", "catalog": "H 300x300" },
        { "name": "Beam", "catalog": "WF 400x200" }
      ],
      "nodes": [
        { "name": "A", "x": 0, "y": 0, "z": 0, "restraint": "fixed" },
        { "name": "B", "x": 0, "y": 0, "z": 4, "restraint": "010101" },
        { "name": "C", "x": 6, "y": 0, "z": 4, "restraint": "010101" },
        { "name": "D", "x": 6, "y": 0, "z": 0, "restraint": "fixed" }
      ],
      "members": [
        { "name": "C1", "i": "A", "j": "B", "material": "BJ41", "section": "Col" },
        { "name": "B1", "i": "B", "j": "C", "material": "BJ41", "section": "Beam" },
        { "name": "C2", "i": "D", "j": "C", "material": "BJ41", "section": "Col" }
      ],
      "loadCases": [
        { "name": "D", "type": "dead", "selfWeight": 1 },
        { "name": "L", "type": "live" },
        { "name": "EX", "type": "earthquake" }
      ],
      "nodalLoads": [ { "case": "EX", "node": "B", "fx": 40000 } ],
      "memberLoads": [
        { "case": "D", "member": "B1", "kind": "uniform", "w": -15000 },
        { "case": "L", "member": "B1", "kind": "point", "value": -30000, "position": 0.5, "relative": true }
      ],
      "combinations": [ { "name": "SLS", "factors": { "D": 1.0, "L": 1.0 }, "kind": "service" } ],
      "autoCombinations": { "code": "SNI1727", "sds": 0.6 },
    }
    """;

    [Fact]
    public void JsonModelLoadsAnalysesAndRoundTrips()
    {
        var model = StructuralModelJson.Deserialize(PortalJson);
        Assert.Equal(4, model.Nodes.Count);
        Assert.Contains(model.Combinations, c => c.Name == "1.2D + 1.6L");
        var res = model.Analyze();
        Assert.True(res["1.2D + 1.6L"].Equilibrium.IsBalanced);

        var json = StructuralModelJson.Serialize(model);
        var again = StructuralModelJson.Deserialize(json);
        var res2 = again.Analyze();
        foreach (var name in new[] { "D", "L", "EX", "SLS" })
            Assert.Equal(res[name].Displacement("C").Translation.X, res2[name].Displacement("C").Translation.X, 15);

        var resultsJson = StructuralModelJson.SerializeResults(res, diagramStations: 5);
        Assert.Contains("\"maxDisplacement\"", resultsJson);
        Assert.Contains("\"diagram\"", resultsJson);
    }

    [Fact]
    public void JsonErrorsAreDescriptive()
    {
        var ex = Assert.Throws<FormatException>(() => StructuralModelJson.Deserialize("""{ "nodes": [ { "name": "A", "restraint": "glued" } ] }"""));
        Assert.Contains("glued", ex.Message);
        var ex2 = Assert.Throws<FormatException>(() => StructuralModelJson.Deserialize(
            """{ "materials": [ { "name": "S", "type": "steel" } ], "nodes": [ { "name": "A" }, { "name": "B", "x": 1 } ], "members": [ { "name": "M", "i": "A", "j": "B", "material": "S", "section": "Nope" } ] }"""));
        Assert.Contains("Nope", ex2.Message);
    }

    [Fact]
    public void ReportContainsAllSections()
    {
        var model = StructuralModelJson.Deserialize(PortalJson);
        var res = model.Analyze();
        var modal = ModalAnalysis.Run(model, new ModalOptions(Modes: 3));
        var sp = new Sni1726Spectrum(0.8, 0.35, SiteClass.SD);
        var pars = SeismicDesignParameters.SpecialSteelMomentFrame();
        var elf = EquivalentLateralForce.Compute(sp, pars, EquivalentLateralForce.StoreysFromModel(model), modal.Modes[0].Period);
        var design = SteelFrameDesign.CheckAll(res);
        var beam = new RectangularBeam(0.3, 0.55, 0.5, 28e6, 420e6, 1500e-6);
        var md = new CalculationReport("Portal frame calculation")
            .AddModel(model)
            .AddStaticResults(res, ["1.2D + 1.6L"])
            .AddModal(modal)
            .AddSeismic(sp, pars, elf, StoreyDriftCheck.Check(res["EX"], 0, pars))
            .AddSteelDesign(design, details: true)
            .AddCheck("Beam B-1", ConcreteBeamDesign.CheckFlexure(beam, 150e3))
            .ToMarkdown();
        Assert.Contains("# Portal frame calculation", md);
        Assert.Contains("Gravicode Studios", md);
        Assert.Contains("SNI 1726:2019", md);
        Assert.Contains("AISC 360-16", md);
        Assert.Contains("| C1 |", md);
        Assert.Contains("Ratio", md);
    }

    [Fact]
    public void MeshesAndDiagramsForViewers()
    {
        var model = StructuralModelJson.Deserialize(PortalJson);
        var meshes = StructuralMeshes.Members(model);
        Assert.Equal(3, meshes.Count);
        // Extruded column volume = A·L.
        var col = model.Sections["Col"];
        Assert.Equal(col.A * 4, Math.Abs(meshes[0].Volume), col.A * 4 * 0.05);
        var res = model.Analyze();
        var shape = StructuralMeshes.DeformedShape(res["EX"], 100);
        Assert.Equal(3, shape.Count);
        var outline = StructuralMeshes.DiagramOutline(res["D"].Diagram("B1"), ForceComponent.Mz, 1e-5);
        Assert.True(outline.Length > 3);
        var modal = ModalAnalysis.Run(model, new ModalOptions(Modes: 2));
        Assert.Equal(4, StructuralMeshes.ModeShape(modal, 0, 0.5).Length);
    }
}
