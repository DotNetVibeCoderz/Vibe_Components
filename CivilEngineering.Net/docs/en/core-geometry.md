# Core and Geometry

English | [Bahasa Indonesia](../id/core-geometry.md)

`CivilEngineering.Core` holds the mathematics and the unit system. `CivilEngineering.Geometry` adds 2D and 3D geometry on top. Every other module uses them.

```bash
dotnet add package CivilEngineering.Geometry   # includes Core
```

The code blocks on this page form one program. See also [samples/QuickStart](../../samples/QuickStart/Program.cs).

## Units

```csharp
using CivilEngineering.Core.Units;

Quantity force = Quantity.Of(120, "kN");
Quantity arm = Quantity.Of(2.5, "m");
Quantity moment = force * arm;
Console.WriteLine(moment.In("tf*m"));                          // 30.59
Console.WriteLine(UnitConverter.AreCompatible("MPa", "m"));    // False
```

- A unit expression combines symbols with `*`, `/` and powers: `kN/m^2`, `kgf/cm2`, `m3/s`. `Unit.KnownSymbols` lists the base symbols.
- `Quantity` stores the SI value and the dimension. Addition and comparison check the dimension.
- `UnitSystem.SI`, `UnitSystem.MKS` and `UnitSystem.Imperial` hold the display unit of each common engineering quantity.

## Vectors and matrices

```csharp
using CivilEngineering.Core.Mathematics;

var a = new Vec3(3, 0, 0);
var b = new Vec3(0, 4, 0);
Console.WriteLine(Vec3.Cross(a, b));          // (0, 0, 12)
Console.WriteLine((b - a).Length);            // 5

Mat4 place = Mat4.Translation(new Vec3(10, 0, 0)) * Mat4.RotationZ(Math.PI / 2);
Console.WriteLine(place.TransformPoint(a));   // rotated first, then moved
```

`Mat4` uses column vectors, so the rightmost transform applies first.

## Linear algebra

```csharp
DenseMatrix dense = DenseMatrix.FromRows(new double[,] { { 4, 1 }, { 1, 3 } });
double[] x = LinearSolvers.SolveCholesky(dense, [1.0, 2.0]);

var builder = new SparseMatrixBuilder(2, 2);
builder.Add(0, 0, 4); builder.Add(1, 1, 3);
builder.Add(0, 1, 1); builder.Add(1, 0, 1);       // duplicates are summed
var (solution, iterations) = LinearSolvers.SolveConjugateGradient(builder.Build(), [1.0, 2.0]);
Console.WriteLine($"{x[0]:F4} = {solution[0]:F4} ({iterations} iterations)");

var (eigenvalues, _) = EigenSolvers.SymmetricJacobi(dense);
Console.WriteLine(string.Join(", ", eigenvalues.Select(v => v.ToString("F3"))));
```

## Polygons and meshes

```csharp
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;

var slab = new Polygon2(
    [new Vec2(0, 0), new Vec2(8, 0), new Vec2(8, 6), new Vec2(0, 6)],
    holes: [[new Vec2(3, 2), new Vec2(5, 2), new Vec2(5, 4), new Vec2(3, 4)]]);
Console.WriteLine($"{slab.Area} m2, Ix = {slab.SecondMomentsOfArea().Ix:F2} m4");

Mesh solid = MeshBuilder.Extrude(slab, height: 0.15);
Console.WriteLine($"{solid.Volume:F3} m3");
File.WriteAllText("slab.obj", solid.ToObj("slab"));
File.WriteAllBytes("slab.stl", solid.ToStlBinary());
```

Boolean operations (`MeshBoolean`) work on closed solids. They use BSP trees with a tolerance, by default 10 µm, and return closed, outward-oriented meshes:

```csharp
Mesh wall = MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(5, 0.2, 3));
Mesh door = MeshBuilder.Box(new Vec3(1, -0.1, 0), new Vec3(0.9, 0.4, 2.1));
Mesh sleeve = MeshBuilder.Cylinder(0.05, 1).Transform(Mat4.Translation(new Vec3(3.5, 0.1, -0.5)));
Mesh cut = wall.Subtract(door).Subtract(MeshBuilder.Box(new Vec3(3, -1, 2), new Vec3(1, 2, 2)));
Console.WriteLine($"Net wall {cut.Volume:F3} m3, closed: {cut.IsClosed}");
Console.WriteLine($"Union {wall.Union(sleeve).Volume:F3} m3, intersection {wall.Intersect(sleeve).Volume:F4} m3");
```

Faces that lie in the same plane, such as an opening flush with both faces of a wall, are handled through the tolerance. Afterwards vertices are welded and T-junctions repaired, so `IsClosed` holds on the result. Operands whose bounding boxes do not overlap skip the tree entirely.

## Curves

```csharp
using CivilEngineering.Geometry.Curves;

var curve = new NurbsCurve(3, [new Vec3(0, 0, 0), new Vec3(5, 8, 0), new Vec3(12, 8, 0), new Vec3(20, 0, 0)]);
Console.WriteLine($"Length {curve.Length():F3} m");

Polyline3 line = curve.ToPolyline(segments: 32);
Console.WriteLine(line.PointAtDistance(5));
Console.WriteLine(line.ClosestPoint(new Vec3(10, 0, 0)).Chainage);
```

`LineCurve`, `ArcCurve`, `BezierCurve` and `NurbsCurve` implement `ICurve3`, with the parameter t from 0 to 1.

## Triangulation and spatial search

```csharp
using CivilEngineering.Geometry.Spatial;
using CivilEngineering.Geometry.Triangulation;

Vec2[] survey = [new(0, 0), new(100, 0), new(100, 80), new(0, 80), new(45, 35)];
double[] levels = [10.0, 12.0, 14.0, 11.0, 15.5];

DelaunayTriangulation tin = DelaunayTriangulation.Build(survey);
double? level = tin.Interpolate(new Vec2(60, 40), levels);     // null outside the hull
Mesh surface = Mesh.FromTriangulation(tin, levels);
Console.WriteLine($"Level {level:F2} m, surface {surface.SurfaceArea:F0} m2");

// Thiessen polygons, for example to weight rain gauges.
var cells = Voronoi.Cells(survey, new BoundingBox2(new Vec2(0, 0), new Vec2(100, 80)));
Console.WriteLine(string.Join(", ", cells.Select(c => c?.Area.ToString("F0"))));

var tree = new KdTree3(survey.Select((p, i) => p.ToVec3(levels[i])).ToList());
Console.WriteLine(tree.Nearest(new Vec3(90, 70, 13)));
```

## Main types

| Type | Use |
|---|---|
| `Quantity`, `Unit`, `UnitConverter`, `UnitSystem` | Dimension-checked values and conversions |
| `Vec2`, `Vec3`, `Mat4`, `Angle` | Double-precision geometry values |
| `DenseMatrix`, `SparseMatrix`, `LinearSolvers`, `EigenSolvers` | Numerical linear algebra |
| `Polygon2`, `Polyline3`, `BoundingBox2`, `BoundingBox3`, `Plane`, `Ray3` | Primitives |
| `Mesh`, `MeshBuilder`, `MeshBoolean` | Triangle meshes, primitive solids, CSG (union, subtract, intersect), OBJ and STL |
| `DelaunayTriangulation`, `Voronoi`, `ConvexHull`, `EarClipping` | Triangulation and subdivision |
| `KdTree3`, `BoundingVolumeHierarchy<T>` | Nearest-neighbour and overlap queries |

## Limitations

- There are no NURBS surfaces. `MeshBoolean` needs closed, consistently oriented inputs. Open or self-intersecting meshes give undefined results. Its cost grows with the number of faces cut, so subtract openings per element rather than across a whole model.
- `Polygon2` expects simple rings. Self-intersecting rings are not repaired.
- Ear clipping is O(n²). It suits footprints and slabs, not outlines with many thousands of vertices.
- `LinearSolvers.SolveConjugateGradient` needs a symmetric positive-definite matrix. For repeated solves with the same matrix use `SparseSpdFactor` from [Native kernels](native.md).
