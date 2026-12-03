# Structural

English | [Bahasa Indonesia](../id/structural.md)

`CivilEngineering.Structural` analyses 3D frames and trusses and checks steel and concrete members against Indonesian and international codes.

```bash
dotnet add package CivilEngineering.Structural
```

The code blocks on this page form one program. [samples/PortalFrameDesign](../../samples/PortalFrameDesign/Program.cs) is a longer version.

## Conventions

- Units are m, N, Pa and kg. Global Z points up, so gravity loads are negative in `GlobalZ`.
- Local x runs from node I to node J. A horizontal beam has local y pointing up, so gravity bends it about local z.
- `Iz` is the major (strong) axis. It equals Ix in AISC notation.
- In diagrams, tension N is positive and a sagging moment `Mz` is positive.

## Standards

| Standard | Coverage |
|---|---|
| SNI 1727:2020 / ASCE 7-16 | Strength load combinations, §2.3.1 and §2.3.6 |
| SNI 1726:2019 | Design spectrum §6.2–6.4, design category §6.5, equivalent lateral force §7.8, response spectrum analysis §7.9.1, storey drift §7.12.1 |
| SNI 2847:2019 / ACI 318-19 | Beam flexure §22.3, minimum steel §9.6.1.2, one-way shear §22.5, stirrup spacing §9.7.6.2.2, column P–M §22.4 |
| SNI 1729:2020 / AISC 360-16 | Tension D2, compression E3, E4 and E7, flexure F2, F3 and F6, shear G2.1, combined forces H1-1 (LRFD) |
| EN 1993-1-1:2005 | Flexural buckling §6.3.1 |
| EN 1998-1:2004 | Pushover target displacement, Annex B (N2 method) |
| FEMA 356 / ASCE 41-17 | Plastic hinge backbone and acceptance criteria, FEMA 356 Table 5-6 |

## Build and analyse a frame

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

var model = new StructuralModel("Portal frame");
model.AddMaterial(Material.SteelGrade("BJ 41"));
model.AddSection(SteelShapes.Get("H 300x300"));
model.AddSection(SteelShapes.Get("WF 400x200"));

model.AddNode("A", 0, 0, 0, Restraint.Fixed);
model.AddNode("B", 0, 0, 4, Restraint.Parse("010101"));    // in-plane frame: Uy, Rx, Rz held
model.AddNode("C", 6, 0, 4, Restraint.Parse("010101"));
model.AddNode("D", 6, 0, 0, Restraint.Fixed);
model.AddMember("C1", "A", "B", "BJ 41", "H 300x300");
model.AddMember("C2", "D", "C", "BJ 41", "H 300x300");
model.AddMember("B1", "B", "C", "BJ 41", "WF 400x200");

model.AddLoadCase("D", LoadType.Dead, selfWeight: 1);
model.AddLoadCase("L", LoadType.Live);
model.AddUniformLoad("D", "B1", -20e3);
model.AddUniformLoad("L", "B1", -15e3);

AnalysisResults results = model.Analyze();
NodeReaction reaction = results["D"].Reaction("A");
MemberDiagram beam = results["L"].Diagram("B1");
Console.WriteLine($"Vertical reaction {reaction.Force.Z / 1e3:F1} kN, Mz max {beam.Extremes(ForceComponent.Mz).Max / 1e3:F1} kN.m");
Console.WriteLine($"Balanced: {results["D"].Equilibrium.IsBalanced}, solver: {results.Solver}");
```

`Frame2D` and `ContinuousBeam` are shorter builders for plane problems. [Getting started](getting-started.md) uses them. Restraint masks list Ux, Uy, Uz, Rx, Ry, Rz, with 1 for fixed.

## Earthquake loads

```csharp
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Seismic;

// Seismic weight: 100 % dead load and 25 % live load.
var mass = new ModalOptions(Modes: 1, IncludeSelfMass: false,
    MassFromLoadCases: new Dictionary<string, double> { ["D"] = 1.0, ["L"] = 0.25 });
ModalResult modal = ModalAnalysis.Run(model, mass);

var spectrum = new Sni1726Spectrum(ss: 0.85, s1: 0.40, SiteClass.SD);
var system = SeismicDesignParameters.SpecialSteelMomentFrame(RiskCategory.II);

ElfResult elf = EquivalentLateralForce.Compute(
    spectrum, system, EquivalentLateralForce.StoreysFromModel(model, mass), modal.Modes[0].Period);
EquivalentLateralForce.ApplyToModel(model, elf, "EX", Vec3.UnitX, mass);
Console.WriteLine($"T = {modal.Modes[0].Period:F3} s, Cs = {elf.Cs:F4}, V = {elf.BaseShear / 1e3:F1} kN");

ResponseSpectrumResult rsa = ResponseSpectrumAnalysis.Run(modal, spectrum, system).ScaleTo(elf.BaseShear);
Console.WriteLine($"RSA base shear {rsa.BaseShear / 1e3:F1} kN");
```

Ss and S1 are read from the hazard map for the site. The library does not contain the map.

## Combinations, drift and P-Delta

```csharp
model.AddCodeCombinations(new CombinationOptions(Sds: spectrum.Sds));
results = model.Analyze();
Console.WriteLine(string.Join("\n", results.Combinations.Keys));

foreach (StoreyDrift d in StoreyDriftCheck.Check(results["EX"], axis: 0, system))
    Console.WriteLine($"{d.Level}: {d.Drift * 1e3:F1} mm of {d.Allowable * 1e3:F1} mm");

string seismic = results.Combinations.Keys.First(name => name.Contains("EX"));
PDeltaResult secondOrder = PDeltaAnalysis.Run(model, seismic);
Console.WriteLine($"Second-order amplification {secondOrder.AmplificationFactor:F3}");
```

## Steel design

```csharp
using CivilEngineering.Structural.Design;
using CivilEngineering.Structural.Design.Steel;

var options = new SteelFrameDesignOptions(UnbracedLengthFactor: 0.5);
IReadOnlyList<MemberDesignResult> design = SteelFrameDesign.CheckAll(results, options);
foreach (MemberDesignResult m in design)
    Console.WriteLine($"{m.Member}: {m.Ratio:F2} {m.Result.Governing.Title}, {m.Combination}");

foreach (CalculationStep step in design[0].Result.Governing.Steps)
    Console.WriteLine($"  {step.Symbol} = {step.Value:G4} {step.Unit}  {step.Clause}");
```

Every `DesignCheck` carries its demand, capacity, clause, calculation steps and any failed detailing condition.

## Concrete design

```csharp
using CivilEngineering.Structural.Design.Concrete;

var section = new RectangularBeam(Width: 0.30, Height: 0.50, EffectiveDepth: 0.44, Fc: 25e6, Fy: 420e6,
    TensionSteel: 4 * RectangularBeam.BarArea(0.019));
Console.WriteLine(ConcreteBeamDesign.CheckFlexure(section, mu: 160e3).Summary);

StirrupDesign stirrups = ConcreteBeamDesign.DesignStirrups(section, vu: 150e3, av: 2 * RectangularBeam.BarArea(0.010), fyt: 280e6);
Console.WriteLine($"Maximum stirrup spacing {stirrups.Spacing * 1e3:F0} mm");

RectangularColumn column = RectangularColumn.Symmetric(0.40, 0.40, fc: 30e6, fy: 420e6,
    barDiameter: 0.019, barsPerFace: 3, intermediateLayers: 1, coverToCentre: 0.06);
Console.WriteLine(ColumnInteraction.Compute(column).Check(pu: 1200e3, mu: 120e3).Summary);
```

## Time history

```csharp
GroundMotion motion = GroundMotionGenerator.Synthetic(pga: 0.3 * 9.80665, seed: 7);
TimeHistoryResult history = TimeHistoryAnalysis.Run(model, motion, new TimeHistoryOptions(Axis: 0, Mass: mass));
Console.WriteLine($"Peak roof displacement {history.PeakDisplacement("B") * 1e3:F1} mm, base shear {history.PeakBaseShear / 1e3:F0} kN");
```

No recorded ground motions are shipped. Create a `GroundMotion` from your own samples in m/s².

## Shear deformation

Frame members are Euler–Bernoulli beams by default. Set `ShearDeformation` to use Timoshenko beams with the section shear areas `Avy` and `Avz`. This matters for deep beams, coupling beams and short columns.

```csharp
AnalysisResults timoshenko = model.Analyze(new AnalysisOptions { ShearDeformation = true });
Console.WriteLine($"Eaves drift with shear deformation {timoshenko["EX"].Displacement("B").Translation.X * 1e3:F2} mm");
```

The stiffness terms use Φ = 12EI/(G·Av·L²) (Przemieniecki 1968, §5.6). Fixed-end forces of span loads stay those of the Euler–Bernoulli beam, which is exact for uniform loads.

## Rigid floor diaphragms

A rigid diaphragm makes a group of nodes move as one rigid body in the horizontal plane (Ux, Uy and Rz). The constraint is applied exactly, by elimination: each diaphragm gets a master point with three DOFs. In modal and time-history analysis the master point sits at the centre of mass, so the floor mass becomes M = Σm and I = Σm·r².

```csharp
var block = new StructuralModel("Four columns");
block.AddMaterial(Material.Concrete("fc 30", 30e6));
block.AddSection(SectionProperties.Rectangle("K400", 0.4, 0.4));
foreach (var (name, x, y) in new[] { ("1", 0.0, 0.0), ("2", 6.0, 0.0), ("3", 6.0, 5.0), ("4", 0.0, 5.0) })
{
    block.AddNode("F" + name, x, y, 0, Restraint.Fixed);
    block.AddNode("T" + name, x, y, 3.5);
    block.AddMember("K" + name, "F" + name, "T" + name, "fc 30", "K400");
    block.AddNodalMass("T" + name, 20_000);
}
block.AddDiaphragmsByElevation();                // or AddRigidDiaphragm("Roof", ["T1", "T2", "T3", "T4"])
ModalResult floor = ModalAnalysis.Run(block, new ModalOptions(Modes: 3));
Console.WriteLine(string.Join(", ", floor.Modes.Select(m => $"T{m.Number} = {m.Period:F3} s")));
```

`EquivalentLateralForce.ApplyToModel` and `ResponseSpectrumAnalysis` work unchanged on models with diaphragms. Nodes in a diaphragm must not be restrained in Ux, Uy or Rz.

## Plates and walls (shells)

`ShellElement` is a flat four-node shell with six DOFs per node:

- The membrane uses incompatible modes (QM6) plus a drilling rotation.
- The plate uses the Mindlin–Reissner MITC4 formulation (Bathe and Dvorkin 1985), so thin plates do not lock in shear.

`ShellMesher` builds regular meshes for rectangular slabs and walls. Loads are uniform pressures and self-weight.

```csharp
using CivilEngineering.Structural.Builders;

var slabModel = new StructuralModel("Slab");
slabModel.AddMaterial(Material.Elastic("C30", 25.7e9, 0.2, 2400));
ShellMesh plate = ShellMesher.RectangularPlate(slabModel, "S", 6, 6, 12, 12, "C30", thickness: 0.15);
foreach (string node in plate.BoundaryNodes()) slabModel.SetRestraint(node, Restraint.Fixed);
slabModel.AddLoadCase("Q", LoadType.Live);
slabModel.AddLoadCase("SW", LoadType.Dead, selfWeight: 1);
foreach (string s in plate.AllShells) slabModel.AddShellPressure("Q", s, -8e3, LoadDirection.GlobalZ);

StaticResult slab = slabModel.Analyze()["Q"];
ShellStressResultants centre = slab.ShellNodalAverages()[plate.CenterNode];
Console.WriteLine($"w = {slab.Displacement(plate.CenterNode).Translation.Z * 1e3:F2} mm, Mx = {centre.Mx / 1e3:F2} kN.m/m");
ShellForces corner = slab.ShellForces(plate.Shells[0, 0]);
Console.WriteLine($"Corner element: Mxy = {corner.Center.Mxy / 1e3:F2} kN.m/m, Qx = {corner.Center.Qx / 1e3:F2} kN/m");
```

Results are given in the shell's local axes. They are membrane forces Nx, Ny, Nxy (N/m), moments Mx, My, Mxy (N·m/m, positive when the −z face is in tension) and shears Qx, Qy (N/m). The tests check the shell against these references:

- Navier's solution for a simply supported plate and Timoshenko and Woinowsky-Krieger Table 35 for a clamped plate (w = 0.00406 and 0.00126·qa⁴/D)
- a Timoshenko cantilever for a shear wall

At a clamped edge, read the edge moment from the support reactions. Within an element the curvature is constant across the element, so the extrapolated element moments lag there.

## Pushover

`PushoverAnalysis` is a nonlinear static analysis with lumped plastic hinges at member ends. It runs event to event: each step ends at the next hinge yielding or crossing a limit.

- `HingeBackbone` follows FEMA 356 and ASCE 41. It is rigid up to My, then hardens linearly to Mc at plastic rotation a, with IO, LS and CP acceptance rotations.
- `N2Method` applies EN 1998-1 Annex B to the capacity curve and returns the performance point.

```csharp
using CivilEngineering.Structural.Nonlinear;

double mp = SteelShapes.Get("H 300x300").Zz * 250e6;
foreach (string c in new[] { "C1", "C2", "B1" }) model.AddHinge(c, HingeBackbone.ElasticPerfectlyPlastic(mp));
model.AddLoadCase("PUSH", LoadType.Earthquake);
model.AddNodalLoad("PUSH", "B", fx: 1e3);
model.AddNodalMass("B", 10_000);

PushoverResult push = PushoverAnalysis.Run(model, new PushoverOptions("PUSH", "B", Dof.Ux, TargetDisplacement: 0.16, GravityCase: "D"));
foreach (PushoverStep step in push.Steps)
    Console.WriteLine($"{step.ControlDisplacement * 1e3,7:F1} mm {step.BaseShear / 1e3,8:F1} kN  {step.Event}");
N2Result performance = N2Method.Evaluate(push, spectrum);
Console.WriteLine($"Target displacement {performance.TargetDisplacement * 1e3:F0} mm, T* = {performance.Period:F2} s");
```

The tests check the analysis against plastic collapse loads. A fixed portal fails at H = 4Mp/h in sway and at H·h + V·L/2 = 6Mp in a combined mechanism. A fixed-ended beam fails at P = 8Mp/L. The N2 values are checked by hand calculation.

## Save, load and report

```csharp
using CivilEngineering.Structural.Reporting;
using CivilEngineering.Structural.Serialization;

StructuralModelJson.Save(model, "portal.json");
StructuralModel loaded = StructuralModelJson.Load("portal.json");
File.WriteAllText("report.md", new CalculationReport("Portal frame")
    .AddModel(loaded)
    .AddStaticResults(results, [seismic])
    .AddModal(modal)
    .AddSeismic(spectrum, system, elf)
    .AddSteelDesign(design, details: true)
    .ToMarkdown());
```

## Main types

| Type | Use |
|---|---|
| `StructuralModel`, `Frame2D`, `ContinuousBeam` | Model building |
| `Material`, `SectionProperties`, `SteelShapes` | Steel grades, concrete, sections, WF and H catalogue |
| `AnalysisResults`, `StaticResult`, `MemberDiagram`, `ResultEnvelope` | Results |
| `PDeltaAnalysis`, `ModalAnalysis`, `TimeHistoryAnalysis`, `Newmark` | Second-order and dynamic analysis |
| `Sni1726Spectrum`, `EquivalentLateralForce`, `ResponseSpectrumAnalysis`, `StoreyDriftCheck` | Earthquake |
| `SteelDesign`, `SteelFrameDesign`, `Eurocode3` | Steel |
| `ConcreteBeamDesign`, `ColumnInteraction` | Concrete |
| `StructuralMeshes` | Solid members, deformed shapes and diagrams for viewers |
| `ShellElement`, `ShellMesher`, `ShellForces`, `ShellStressResultants` | Plates and walls |
| `RigidDiaphragm` | Rigid floors |
| `PlasticHinge`, `HingeBackbone`, `PushoverAnalysis`, `N2Method` | Pushover and performance point |

## Limitations

- Elements are frames, trusses and flat four-node shells. There are no solid elements. Warped quadrilaterals are analysed on their mean plane. P-Delta ignores the geometric stiffness of shells.
- Materials are linear elastic, apart from the lumped moment hinges of the pushover analysis. The hinges have no axial–moment interaction and the pushover has no P-Delta. Fibre sections, cables and tension-only bars are not modelled.
- With `ShearDeformation`, concentrated span loads use Euler–Bernoulli fixed-end forces, and member diagrams interpolate the deflection with the bending curve.
- `SteelFrameDesign` treats a member as one unbraced segment, scaled by `UnbracedLengthFactor`. Effective length factors are input values, with a default of 1.0.
- For I-shapes with a noncompact or slender web, the F4 and F5 clauses are not implemented. The check reports a failure instead of an unconservative result.
- Connections, foundations, torsion and slender concrete columns (moment magnification) are not designed.
- Eurocode 3 covers flexural buckling only.
- The mass matrix is lumped.
