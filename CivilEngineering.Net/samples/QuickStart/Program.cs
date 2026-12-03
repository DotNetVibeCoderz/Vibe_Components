// QuickStart: units, vectors, geometry and a first structural analysis.
// Docs: docs/en/getting-started.md, docs/en/core-geometry.md
using CivilEngineering.Core;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Core.Units;
using CivilEngineering.Geometry.Curves;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Spatial;
using CivilEngineering.Geometry.Triangulation;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

Console.WriteLine($"{FrameworkInfo.Name} {FrameworkInfo.Version}");
Console.WriteLine(FrameworkInfo.CreditEnglish);

// --- Units -----------------------------------------------------------------
Console.WriteLine("\n[1] Units");
Console.WriteLine($"25 MPa        = {UnitConverter.Convert(25, "MPa", "kgf/cm2"):F1} kgf/cm2");

Quantity force = Quantity.Of(120, "kN");
Quantity arm = Quantity.Of(2.5, "m");
Quantity moment = force * arm;
Console.WriteLine($"120 kN x 2.5 m = {moment.ToString("kN*m")}");

try
{
    _ = force + arm;
}
catch (UnitException ex)
{
    Console.WriteLine($"kN + m        -> {ex.Message}");
}

UnitSystem mks = UnitSystem.MKS;
Console.WriteLine($"In {mks.Name}: {moment.ToString(mks.Moment)}");

// --- Linear algebra ----------------------------------------------------------
Console.WriteLine("\n[2] Linear algebra");
var a = DenseMatrix.FromRows(new double[,] { { 4, 1 }, { 1, 3 } });
double[] x = LinearSolvers.SolveCholesky(a, [1.0, 2.0]);
Console.WriteLine($"Cholesky: x = [{x[0]:F4}, {x[1]:F4}]");

var builder = new SparseMatrixBuilder(3, 3);
for (int i = 0; i < 3; i++) builder.Add(i, i, 2);
builder.Add(0, 1, -1); builder.Add(1, 0, -1);
builder.Add(1, 2, -1); builder.Add(2, 1, -1);
SparseMatrix k = builder.Build();
var (u, iterations) = LinearSolvers.SolveConjugateGradient(k, [1.0, 0.0, 1.0]);
Console.WriteLine($"CG: u = [{string.Join(", ", u.Select(v => v.ToString("F3")))}] in {iterations} iterations");

// --- Geometry ------------------------------------------------------------------
Console.WriteLine("\n[3] Geometry");
var slab = new Polygon2(
    [new Vec2(0, 0), new Vec2(8, 0), new Vec2(8, 6), new Vec2(0, 6)],
    [[new Vec2(3, 2), new Vec2(5, 2), new Vec2(5, 4), new Vec2(3, 4)]]);
Console.WriteLine($"Slab with opening: area {slab.Area:F2} m2, centroid {slab.Centroid}");
Mesh solid = MeshBuilder.Extrude(slab, height: 0.15);
Console.WriteLine($"Extruded 150 mm: volume {solid.Volume:F3} m3, surface {solid.SurfaceArea:F2} m2, {solid.TriangleCount} triangles");

var curve = new NurbsCurve(3, [new Vec3(0, 0, 0), new Vec3(5, 8, 0), new Vec3(12, 8, 0), new Vec3(20, 0, 0)]);
Console.WriteLine($"Cubic curve length: {curve.Length():F3} m, midpoint {curve.PointAt(0.5)}");

Vec2[] survey = [new(0, 0), new(100, 0), new(100, 80), new(0, 80), new(45, 35)];
double[] levels = [10.0, 12.0, 14.0, 11.0, 15.5];
DelaunayTriangulation tin = DelaunayTriangulation.Build(survey);
Console.WriteLine($"TIN: {tin.Triangles.Count} triangles, level at (60, 40) = {tin.Interpolate(new Vec2(60, 40), levels):F2} m");

var tree = new KdTree3(survey.Select((p, i) => p.ToVec3(levels[i])).ToList());
var (index, distance) = tree.Nearest(new Vec3(90, 70, 13));
Console.WriteLine($"Nearest survey point: #{index} at {distance:F2} m");

// --- First structural analysis -------------------------------------------------
Console.WriteLine("\n[4] Simply supported beam, 6 m, 20 kN/m");
Frame2D beam = ContinuousBeam.Create([6.0], Material.SteelGrade("BJ 41"), SteelShapes.Get("WF 300x150"));
beam.AddLoadCase("L", LoadType.Live);
beam.AddUniformLoadAllSpans("L", -20e3);
AnalysisResults results = beam.Analyze();
string member = beam.Model.Members[0].Name;
MemberDiagram diagram = results["L"].Diagram(member);
Console.WriteLine($"Mmax = {diagram.MaxAbs(ForceComponent.Mz) / 1e3:F2} kN*m (wL2/8 = {20 * 36 / 8.0:F2})");
Console.WriteLine($"Deflection = {Math.Abs(diagram.MaxDeflection().Value) * 1000:F2} mm");
