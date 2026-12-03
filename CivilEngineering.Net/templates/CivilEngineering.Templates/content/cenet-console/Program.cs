using CivilEngineering.Core;
using CivilEngineering.Core.Units;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Design;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

Console.WriteLine($"{FrameworkInfo.Name} {FrameworkInfo.Version} - {FrameworkInfo.CreditEnglish}");

// Input in any unit; the library calculates in SI (m, N, Pa).
double span = Quantity.Of(6000, "mm").SiValue;
double dead = Quantity.Of(800, "kgf/m").SiValue;
double live = Quantity.Of(12, "kN/m").SiValue;

// A simply supported steel beam.
Material steel = Material.SteelGrade("BJ 41");
SectionProperties section = SteelShapes.Get("WF 350x175");
Frame2D beam = ContinuousBeam.Create([span], steel, section);
beam.AddLoadCase("D", LoadType.Dead, selfWeight: 1);
beam.AddLoadCase("L", LoadType.Live);
beam.AddUniformLoadAllSpans("D", -dead);
beam.AddUniformLoadAllSpans("L", -live);
beam.Model.AddCodeCombinations(); // SNI 1727:2020 / ASCE 7-16 LRFD

AnalysisResults results = beam.Analyze();
string member = beam.Model.Members[0].Name;

Console.WriteLine();
Console.WriteLine($"{"Combination",-16}{"Mmax (kN.m)",14}{"Vmax (kN)",14}");
foreach (StaticResult result in results.Combinations.Values)
{
    MemberDiagram diagram = result.Diagram(member);
    Console.WriteLine($"{result.Name,-16}{diagram.MaxAbs(ForceComponent.Mz) / 1e3,14:F2}{diagram.MaxAbs(ForceComponent.Vy) / 1e3,14:F2}");
}

double mu = results.Combinations.Values.Max(r => r.Diagram(member).MaxAbs(ForceComponent.Mz));
DesignCheck flexure = SteelDesign.Flexure(section, steel, mu, lb: span / 3);
double deflection = Math.Abs(results["L"].Diagram(member).MaxDeflection().Value);

Console.WriteLine();
Console.WriteLine($"{section.Name}: {flexure.Summary}");
Console.WriteLine($"Live load deflection {deflection * 1000:F1} mm, limit L/360 = {span / 360 * 1000:F1} mm");
