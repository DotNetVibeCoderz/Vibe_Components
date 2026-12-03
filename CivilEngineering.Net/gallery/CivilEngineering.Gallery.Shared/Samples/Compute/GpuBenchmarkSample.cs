using System.Diagnostics;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Wind;
using CivilEngineering.Rust.Native;
using CivilEngineering.Rust.Native.Sparse;

namespace CivilEngineering.Gallery.Shared.Samples.Compute;

public sealed class GpuBenchmarkSample : Sample
{
    public override string Id => "gpu-benchmark";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "Race the CPU against the GPU | Adu CPU melawan GPU";
    public override LocalizedText Summary =>
        "Time a sparse stiffness solve and a wind simulation on the managed code, the Rust direct solver and the GPU. | " +
        "Ukur waktu penyelesaian kekakuan sparse dan simulasi angin dengan kode managed, solver langsung Rust, dan GPU.";
    public override LocalizedText About => new(
        "The plate systems are five-point stiffness grids with n = m² equations. *Managed* and *Rust direct* factor the matrix with skyline Cholesky; *GPU PCG* runs a single-precision Jacobi-preconditioned conjugate gradient on the GPU inside a double-precision refinement loop, so every column reaches a relative residual of 1e-10. The wind rows step the same D2Q9 lattice-Boltzmann scheme on the CPU (double precision, parallel) and on the GPU (single precision).\n\nTimings depend on the machine and include the GPU upload. Without a GPU the GPU columns show the CPU fallback.",
        "Sistem pelat berupa grid kekakuan lima titik dengan n = m² persamaan. *Managed* dan *Rust langsung* memfaktorkan matriks dengan Cholesky skyline; *GPU PCG* menjalankan gradien konjugat berprakondisi Jacobi presisi tunggal di GPU di dalam loop penghalusan presisi ganda, sehingga setiap kolom mencapai residu relatif 1e-10. Baris angin menjalankan skema lattice-Boltzmann D2Q9 yang sama di CPU (presisi ganda, paralel) dan di GPU (presisi tunggal).\n\nWaktu bergantung pada mesin dan termasuk unggahan ke GPU. Tanpa GPU, kolom GPU menampilkan fallback CPU.");
    public override IReadOnlyList<string> Tags => ["GPU", "wgpu", "PCG", "LBM", "benchmark"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("grid", "Largest plate grid m | Grid pelat terbesar m", 200, 60, 400, 20),
        new NumberParameter("steps", "Wind time steps | Langkah waktu angin", 300, 50, 2000, 50),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        int largest = (int)p.Number("grid"), steps = (int)p.Number("steps");
        int[] grids = [.. new[] { largest / 4, largest / 2, largest }.Where(m => m >= 10).Distinct()];

        // One-time GPU set-up (device, shader compilation) is timed separately from the races.
        double setup = Time(() =>
        {
            var (n0, rp0, ci0, v0) = Plate(8);
            using (var f = SparseSpdFactor.Factor(n0, rp0, ci0, v0, SolverBackend.Gpu)) f.Solve(new double[n0]);
            using (var l = new LatticeBoltzmann2D(8, 8, null, new LbmSettings { Backend = LbmBackend.Gpu })) l.Step(1);
            SparseSolvers.SolveSpd(n0, rp0, ci0, v0, new double[n0]);
        });

        var rows = new List<LocalizedText[]>();
        var speedups = new List<double>();
        foreach (int m in grids)
        {
            var (n, rp, ci, v) = Plate(m);
            var b = Enumerable.Range(0, n).Select(i => Math.Sin(0.01 * i) + 1).ToArray();
            double managed = m <= 120 ? Time(() => SparseSolvers.SolveSpd(n, rp, ci, v, b, SolverBackend.Managed)) : double.NaN;
            double direct = Time(() => SparseSolvers.SolveSpd(n, rp, ci, v, b, SolverBackend.Auto));
            GpuSolveStatistics? stats = null;
            double gpu = Time(() =>
            {
                using var f = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Gpu);
                f.Solve(b);
                stats = f.LastGpuStatistics;
            });
            speedups.Add(direct / gpu);
            rows.Add([$"{m}² = {n:N0}", Ms(managed), Ms(direct), Ms(gpu), $"{direct / gpu:F2}×",
                stats is { } s ? $"{s.RelativeResidual:E1} ({s.PcgIterations} it)" : "CPU"]);
        }

        var windRows = new List<LocalizedText[]>();
        foreach (var (nx, ny) in new[] { (200, 100), (400, 200) })
        {
            var solid = new bool[nx * ny];
            for (int y = ny / 3; y < 2 * ny / 3; y++)
                for (int x = nx / 4; x < nx / 4 + ny / 6; x++) solid[y * nx + x] = true;
            var s = new LbmSettings(InletVelocity: 0.06);
            double cpu = Time(() => { using var l = new LatticeBoltzmann2D(nx, ny, solid, s); l.Step(steps); });
            double gpuTime = Time(() => { using var l = new LatticeBoltzmann2D(nx, ny, solid, s with { Backend = LbmBackend.Gpu }); l.Step(steps); });
            double mlups = (double)nx * ny * steps / 1e6;
            windRows.Add([$"{nx} × {ny}", Ms(cpu), Ms(gpuTime), $"{cpu / gpuTime:F2}×", $"{mlups / (gpuTime / 1000):F0}"]);
        }

        return new SampleResult()
            .Metrics(
                new("GPU | GPU", GpuKernels.Adapter?.Name ?? "none | tidak ada", null, GpuKernels.IsAvailable ? Status.Good : Status.Warning,
                    GpuKernels.UnavailableReason ?? GpuKernels.Adapter!.Api.ToString()),
                new("Rust library | Pustaka Rust", NativeKernels.IsAvailable ? "loaded | dimuat" : "managed only | managed saja"),
                new("GPU / direct, largest | GPU / langsung, terbesar", speedups[^1], 2, "×"),
                new("One-time set-up | Persiapan sekali", setup, 0, "ms", Status.None, "Device and shader compilation | Perangkat dan kompilasi shader"))
            .Table("Sparse SPD solve | Penyelesaian SPD sparse",
                ["Equations | Persamaan", "Managed (ms)", "Rust direct | Rust langsung (ms)", "GPU PCG (ms)", "Speed-up | Percepatan", "Residual | Residu"], rows,
                "Managed is skipped above m = 120. | Managed dilewati di atas m = 120.")
            .Table("Lattice Boltzmann | Lattice Boltzmann",
                ["Lattice | Kisi", "CPU (ms)", "GPU (ms)", "Speed-up | Percepatan", "GPU MLUPS"], windRows,
                $"{steps} steps; MLUPS = million lattice updates per second. | {steps} langkah; MLUPS = juta pembaruan sel per detik.");
    }

    // Five-point plate stiffness on an m × m grid (Dirichlet edges), n = m².
    private static (int N, int[] Rp, int[] Ci, double[] V) Plate(int m)
    {
        var b = new SparseMatrixBuilder(m * m, m * m);
        for (int r = 0; r < m; r++)
            for (int c = 0; c < m; c++)
            {
                int k = r * m + c;
                b.Add(k, k, 4.0);
                if (r > 0) b.Add(k, k - m, -1);
                if (r < m - 1) b.Add(k, k + m, -1);
                if (c > 0) b.Add(k, k - 1, -1);
                if (c < m - 1) b.Add(k, k + 1, -1);
            }
        var a = b.Build();
        return (a.Rows, a.RowPointers, a.ColumnIndices, a.Values);
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static string Ms(double ms) => double.IsNaN(ms) ? "–" : ms.ToString("N0");
}
