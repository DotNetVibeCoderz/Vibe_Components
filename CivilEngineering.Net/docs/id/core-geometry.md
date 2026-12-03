# Core dan Geometry

[English](../en/core-geometry.md) | Bahasa Indonesia

`CivilEngineering.Core` memuat matematika dan sistem satuan. `CivilEngineering.Geometry` menambahkan geometri 2D dan 3D di atasnya. Semua modul lain memakai keduanya.

```bash
dotnet add package CivilEngineering.Geometry   # includes Core
```

Blok kode di halaman ini membentuk satu program. Lihat juga [samples/QuickStart](../../samples/QuickStart/Program.cs).

## Satuan

```csharp
using CivilEngineering.Core.Units;

Quantity force = Quantity.Of(120, "kN");
Quantity arm = Quantity.Of(2.5, "m");
Quantity moment = force * arm;
Console.WriteLine(moment.In("tf*m"));                          // 30.59
Console.WriteLine(UnitConverter.AreCompatible("MPa", "m"));    // False
```

- Ekspresi satuan menggabungkan simbol dengan `*`, `/`, dan pangkat: `kN/m^2`, `kgf/cm2`, `m3/s`. Simbol dasarnya ada di `Unit.KnownSymbols`.
- `Quantity` menyimpan nilai SI beserta dimensinya. Penjumlahan dan perbandingan memeriksa dimensi.
- `UnitSystem.SI`, `UnitSystem.MKS`, dan `UnitSystem.Imperial` memuat satuan tampilan untuk besaran teknik yang umum.

## Vektor dan matriks

```csharp
using CivilEngineering.Core.Mathematics;

var a = new Vec3(3, 0, 0);
var b = new Vec3(0, 4, 0);
Console.WriteLine(Vec3.Cross(a, b));          // (0, 0, 12)
Console.WriteLine((b - a).Length);            // 5

Mat4 place = Mat4.Translation(new Vec3(10, 0, 0)) * Mat4.RotationZ(Math.PI / 2);
Console.WriteLine(place.TransformPoint(a));   // rotated first, then moved
```

`Mat4` memakai vektor kolom, jadi transformasi paling kanan diterapkan lebih dulu.

## Aljabar linear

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

## Poligon dan mesh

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

Operasi boolean (`MeshBoolean`) bekerja pada benda pejal tertutup. Operasi ini memakai pohon BSP dengan toleransi, bawaannya 10 µm, dan menghasilkan mesh tertutup yang menghadap ke luar:

```csharp
Mesh wall = MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(5, 0.2, 3));
Mesh door = MeshBuilder.Box(new Vec3(1, -0.1, 0), new Vec3(0.9, 0.4, 2.1));
Mesh sleeve = MeshBuilder.Cylinder(0.05, 1).Transform(Mat4.Translation(new Vec3(3.5, 0.1, -0.5)));
Mesh cut = wall.Subtract(door).Subtract(MeshBuilder.Box(new Vec3(3, -1, 2), new Vec3(1, 2, 2)));
Console.WriteLine($"Net wall {cut.Volume:F3} m3, closed: {cut.IsClosed}");
Console.WriteLine($"Union {wall.Union(sleeve).Volume:F3} m3, intersection {wall.Intersect(sleeve).Volume:F4} m3");
```

Bidang yang berimpit, misalnya bukaan yang rata dengan kedua muka dinding, ditangani lewat toleransi. Setelah itu titik-titik dilas dan sambungan-T diperbaiki, sehingga hasilnya memenuhi `IsClosed`. Operand yang kotak pembatasnya tidak bertumpuk tidak perlu melewati pohon sama sekali.

## Kurva

```csharp
using CivilEngineering.Geometry.Curves;

var curve = new NurbsCurve(3, [new Vec3(0, 0, 0), new Vec3(5, 8, 0), new Vec3(12, 8, 0), new Vec3(20, 0, 0)]);
Console.WriteLine($"Length {curve.Length():F3} m");

Polyline3 line = curve.ToPolyline(segments: 32);
Console.WriteLine(line.PointAtDistance(5));
Console.WriteLine(line.ClosestPoint(new Vec3(10, 0, 0)).Chainage);
```

`LineCurve`, `ArcCurve`, `BezierCurve`, dan `NurbsCurve` mengimplementasikan `ICurve3`, dengan parameter t dari 0 sampai 1.

## Triangulasi dan pencarian spasial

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

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `Quantity`, `Unit`, `UnitConverter`, `UnitSystem` | Nilai dengan pemeriksaan dimensi dan konversi |
| `Vec2`, `Vec3`, `Mat4`, `Angle` | Nilai geometri berpresisi ganda |
| `DenseMatrix`, `SparseMatrix`, `LinearSolvers`, `EigenSolvers` | Aljabar linear numerik |
| `Polygon2`, `Polyline3`, `BoundingBox2`, `BoundingBox3`, `Plane`, `Ray3` | Primitif |
| `Mesh`, `MeshBuilder`, `MeshBoolean` | Mesh segitiga, benda pejal dasar, CSG (gabung, kurang, iris), OBJ dan STL |
| `DelaunayTriangulation`, `Voronoi`, `ConvexHull`, `EarClipping` | Triangulasi dan pembagian bidang |
| `KdTree3`, `BoundingVolumeHierarchy<T>` | Pencarian tetangga terdekat dan tumpang tindih |

## Batasan

- Belum ada permukaan NURBS. `MeshBoolean` memerlukan masukan tertutup dengan orientasi konsisten. Mesh terbuka atau yang memotong dirinya sendiri memberi hasil yang tidak terdefinisi. Biayanya bertambah dengan jumlah muka yang terpotong, jadi kurangkan bukaan per elemen, bukan sekaligus untuk seluruh model.
- `Polygon2` mengharapkan ring sederhana. Ring yang memotong dirinya sendiri tidak diperbaiki.
- Ear clipping berkompleksitas O(n²). Cocok untuk tapak bangunan dan pelat, bukan untuk batas dengan ribuan titik.
- `LinearSolvers.SolveConjugateGradient` memerlukan matriks simetris definit positif. Untuk penyelesaian berulang dengan matriks yang sama, gunakan `SparseSpdFactor` dari [Kernel native](native.md).
