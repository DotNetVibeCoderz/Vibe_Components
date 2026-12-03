// NativeKernels: check the Rust library, compare it with the managed fallback and run the three kernels.
// Docs: docs/en/native.md
using System.Diagnostics;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native;
using CivilEngineering.Rust.Native.PointClouds;
using CivilEngineering.Rust.Native.Sparse;
using CivilEngineering.Rust.Native.Terrain;

Console.WriteLine(NativeKernels.Description);
if (!NativeKernels.IsAvailable) Console.WriteLine($"Reason: {NativeKernels.UnavailableReason}");

// 1. Sparse SPD system: 2D Laplacian on a 120 x 120 grid.
const int n = 120;
var builder = new SparseMatrixBuilder(n * n, n * n);
for (int row = 0; row < n; row++)
{
    for (int col = 0; col < n; col++)
    {
        int i = row * n + col;
        builder.Add(i, i, 4);
        if (col > 0) builder.Add(i, i - 1, -1);
        if (col < n - 1) builder.Add(i, i + 1, -1);
        if (row > 0) builder.Add(i, i - n, -1);
        if (row < n - 1) builder.Add(i, i + n, -1);
    }
}
SparseMatrix a = builder.Build();
double[] b = Enumerable.Repeat(1.0, n * n).ToArray();

double[] Solve(SolverBackend backend)
{
    var watch = Stopwatch.StartNew();
    using SparseSpdFactor factor = SparseSpdFactor.Factor(a, backend);
    double[] x = factor.Solve(b);
    Console.WriteLine($"{(factor.IsNative ? "Rust   " : "Managed")}: {watch.ElapsedMilliseconds} ms, {factor.ProfileSize} stored entries");
    return x;
}

double[] managed = Solve(SolverBackend.Managed);
double[] automatic = Solve(SolverBackend.Auto);
Console.WriteLine($"Largest difference: {managed.Zip(automatic, (p, q) => Math.Abs(p - q)).Max():E1}");

// 2. Terrain kernel: slope, aspect and hillshade of a plane with slope 1:10 rising to the east.
double[] dem = Enumerable.Range(0, 50 * 50).Select(i => i % 50 * 1.0).ToArray();
TerrainDerivatives terrain = TerrainKernels.SlopeHillshade(dem, rows: 50, columns: 50, cellSizeX: 10, cellSizeY: 10);
Console.WriteLine($"Slope {terrain.SlopeAt(25, 25):F2} deg (atan 0.1 = 5.71), aspect {terrain.AspectDegrees[25 * 50 + 25]:F0} deg");

// 3. Point cloud kernel: voxel downsampling.
var random = new Random(1);
Vec3[] cloud = Enumerable.Range(0, 100_000).Select(_ => new Vec3(random.NextDouble() * 10, random.NextDouble() * 10, random.NextDouble())).ToArray();
Console.WriteLine($"Voxel grid: {cloud.Length} -> {PointCloudKernels.VoxelDownsample(cloud, 0.5).Length} points");
