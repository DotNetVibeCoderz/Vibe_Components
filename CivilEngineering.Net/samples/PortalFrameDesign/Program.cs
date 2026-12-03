// PortalFrameDesign: model -> SNI 1727 combinations -> P-Delta -> modal -> SNI 1726 seismic -> SNI 1729 steel checks -> report.
// Docs: docs/en/structural.md
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Design;
using CivilEngineering.Structural.Design.Concrete;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Reporting;
using CivilEngineering.Structural.Seismic;
using CivilEngineering.Structural.Serialization;
using CivilEngineering.Structural.Visualization;
using CivilEngineering.Visualization.Charts;

string output = Path.Combine(AppContext.BaseDirectory, "output");
Directory.CreateDirectory(output);

// 1. Two-storey, two-bay steel frame in the global X-Z plane (units: m, N, Pa; Z is up).
var model = new StructuralModel("Two-storey steel frame");
model.AddMaterial(Material.SteelGrade("BJ 41"));
SectionProperties column = model.AddSection(SteelShapes.Get("H 300x300"));
SectionProperties beam = model.AddSection(SteelShapes.Get("WF 400x200"));

double[] gridX = [0, 6, 12];
double[] levels = [0, 4, 7.5];
for (int level = 0; level < levels.Length; level++)
{
    for (int grid = 0; grid < gridX.Length; grid++)
    {
        // Upper nodes are free in the plane and held out of plane (Uy, Rx, Rz).
        Restraint restraint = level == 0 ? Restraint.Fixed : Restraint.Parse("010101");
        model.AddNode($"N{level}{grid}", gridX[grid], 0, levels[level], restraint);
    }
}

for (int level = 1; level < levels.Length; level++)
{
    for (int grid = 0; grid < gridX.Length; grid++)
        model.AddMember($"C{level}{grid}", $"N{level - 1}{grid}", $"N{level}{grid}", "BJ 41", column.Name);
    for (int bay = 0; bay < gridX.Length - 1; bay++)
        model.AddMember($"B{level}{bay}", $"N{level}{bay}", $"N{level}{bay + 1}", "BJ 41", beam.Name);
}

// 2. Loads. Gravity is negative along global Z.
model.AddLoadCase("D", LoadType.Dead, selfWeight: 1);
model.AddLoadCase("L", LoadType.Live);
foreach (Member b in model.Members.Where(m => m.Name.StartsWith('B')))
{
    model.AddUniformLoad("D", b.Name, -22e3);
    model.AddUniformLoad("L", b.Name, -12e3);
}

// 3. Seismic weight, periods and the SNI 1726:2019 equivalent lateral force.
var mass = new ModalOptions(Modes: 2, IncludeSelfMass: false,
    MassFromLoadCases: new Dictionary<string, double> { ["D"] = 1.0, ["L"] = 0.25 });
ModalResult modal = ModalAnalysis.Run(model, mass);
Console.WriteLine($"T1 = {modal.Modes[0].Period:F3} s, effective mass ratio X = {modal.Modes[0].EffectiveMassRatios.X:P1}");

var spectrum = new Sni1726Spectrum(ss: 0.85, s1: 0.40, SiteClass.SD);
SeismicDesignParameters system = SeismicDesignParameters.SpecialSteelMomentFrame(RiskCategory.II);
Console.WriteLine($"SDS = {spectrum.Sds:F3} g, SD1 = {spectrum.Sd1:F3} g, category {spectrum.DesignCategory(RiskCategory.II)}");

IReadOnlyList<Storey> storeys = EquivalentLateralForce.StoreysFromModel(model, mass);
ElfResult elf = EquivalentLateralForce.Compute(spectrum, system, storeys, modal.Modes[0].Period);
EquivalentLateralForce.ApplyToModel(model, elf, "EX", Vec3.UnitX, mass);
Console.WriteLine($"Cs = {elf.Cs:F4}, V = {elf.BaseShear / 1e3:F1} kN on W = {elf.TotalWeight / 1e3:F1} kN");

// 4. SNI 1727:2020 combinations and the linear static analysis.
model.AddCodeCombinations(new CombinationOptions(Sds: spectrum.Sds));
AnalysisResults results = model.Analyze();
Console.WriteLine($"{results.Combinations.Count} combinations, {results.EquationCount} equations, solver: {results.Solver}");
foreach (StaticResult r in results.Combinations.Values)
    if (!r.Equilibrium.IsBalanced) throw new InvalidOperationException($"{r.Name} is not in equilibrium");

// 5. Storey drift (SNI 1726:2019 7.12) and P-Delta.
foreach (StoreyDrift d in StoreyDriftCheck.Check(results["EX"], 0, system))
    Console.WriteLine($"Drift {d.Level}: {d.Drift * 1000:F1} mm / {d.Allowable * 1000:F1} mm -> {(d.Passes ? "OK" : "NG")}");

string governingCombination = results.Combinations.Keys.First(n => n.Contains("EX"));
PDeltaResult pDelta = PDeltaAnalysis.Run(model, governingCombination);
Console.WriteLine($"P-Delta on '{governingCombination}': amplification {pDelta.AmplificationFactor:F4} in {pDelta.Iterations} iterations");

// 6. Response spectrum analysis, scaled to the ELF base shear.
ResponseSpectrumResult rsa = ResponseSpectrumAnalysis.Run(modal, spectrum, system).ScaleTo(elf.BaseShear);
Console.WriteLine($"RSA base shear = {rsa.BaseShear / 1e3:F1} kN (scale {rsa.ScaleFactor:F3})");

// 7. Steel design of every member, SNI 1729:2020 / AISC 360-16.
IReadOnlyList<MemberDesignResult> design = SteelFrameDesign.CheckAll(results, new SteelFrameDesignOptions(UnbracedLengthFactor: 0.5));
Console.WriteLine("\nMember  Section        Ratio  Governing check");
foreach (MemberDesignResult m in design.OrderByDescending(m => m.Ratio).Take(5))
    Console.WriteLine($"{m.Member,-7} {m.Section,-14} {m.Ratio,5:F2}  {m.Result.Governing.Title} ({m.Combination})");

// 8. A reinforced-concrete beam and column by SNI 2847:2019.
var rcBeam = new RectangularBeam(Width: 0.30, Height: 0.50, EffectiveDepth: 0.44, Fc: 25e6, Fy: 420e6,
    TensionSteel: 4 * RectangularBeam.BarArea(0.019));
DesignCheck flexure = ConcreteBeamDesign.CheckFlexure(rcBeam, mu: 160e3);
Console.WriteLine($"\n{flexure.Summary}");
StirrupDesign stirrups = ConcreteBeamDesign.DesignStirrups(rcBeam, vu: 150e3, av: 2 * RectangularBeam.BarArea(0.010), fyt: 280e6);
Console.WriteLine($"Stirrups D10-{Math.Floor(stirrups.Spacing * 1000 / 25) * 25:F0}");

RectangularColumn rcColumn = RectangularColumn.Symmetric(0.40, 0.40, 30e6, 420e6,
    barDiameter: 0.019, barsPerFace: 3, intermediateLayers: 1, coverToCentre: 0.06);
InteractionDiagram interaction = ColumnInteraction.Compute(rcColumn);
Console.WriteLine(interaction.Check(pu: 1200e3, mu: 120e3).Summary);

// 9. Ground motion: elastic response of a 1-DOF oscillator.
GroundMotion motion = GroundMotionGenerator.Synthetic(pga: 0.3 * 9.80665, seed: 7);
SdofResponse response = Newmark.Sdof(mass: 1000, stiffness: 1000 * Math.Pow(2 * Math.PI / 0.5, 2), dampingRatio: 0.05, motion);
Console.WriteLine($"SDOF T = 0.5 s: peak displacement {response.PeakDisplacement * 1000:F1} mm");

// 10. Deliverables: JSON model, Markdown report, SVG chart and OBJ mesh.
StructuralModelJson.Save(model, Path.Combine(output, "frame.json"));
File.WriteAllText(Path.Combine(output, "report.md"), new CalculationReport("Two-storey steel frame")
    .AddModel(model)
    .AddStaticResults(results, [governingCombination])
    .AddModal(modal)
    .AddSeismic(spectrum, system, elf)
    .AddSteelDesign(design)
    .ToMarkdown());
File.WriteAllText(Path.Combine(output, "frame.obj"), StructuralMeshes.MergedMembers(model).ToObj("frame"));
Console.WriteLine($"\nFiles written to {output}");
