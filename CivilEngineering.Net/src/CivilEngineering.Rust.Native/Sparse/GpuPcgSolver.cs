using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native.Interop;

namespace CivilEngineering.Rust.Native.Sparse;

/// <summary>Convergence record of a GPU solve.</summary>
/// <param name="RefinementSteps">Double-precision refinement steps (each one runs a GPU PCG solve), summed over right-hand sides.</param>
/// <param name="PcgIterations">Single-precision PCG iterations on the GPU, summed over right-hand sides.</param>
/// <param name="RelativeResidual">Largest final ‖b − A·x‖₂ / ‖b‖₂ over the right-hand sides, computed in double precision.</param>
public readonly record struct GpuSolveStatistics(int RefinementSteps, int PcgIterations, double RelativeResidual);

/// <summary>
/// Sparse symmetric positive-definite solver on the GPU: Jacobi-preconditioned conjugate gradient
/// in single precision (CSR sparse matrix–vector product and vector kernels in WGSL), wrapped in a
/// double-precision iterative-refinement loop on the CPU. The residual b − A·x is recomputed in
/// f64 after every GPU solve, so the result reaches <see cref="GpuKernels.SolverTolerance"/>
/// (default 1e-10 relative residual) like an f64 solver.
/// </summary>
/// <remarks>
/// The matrix is uploaded once by <see cref="Create(int, ReadOnlySpan{int}, ReadOnlySpan{int}, ReadOnlySpan{double})"/>.
/// Input is CSR with the full matrix or its lower triangle (entries above the diagonal are ignored),
/// as for <see cref="SparseSpdFactor"/>. Iterative solvers cannot detect a singular stiffness
/// matrix reliably; <see cref="SparseSpdFactor"/> with <see cref="SolverBackend.Gpu"/> therefore
/// falls back to the direct solver whenever refinement stalls. Instances are thread-safe; solves
/// are serialised on the device.
/// </remarks>
public sealed class GpuPcgSolver : IDisposable
{
    private nint _handle;

    private GpuPcgSolver(int n, nint handle)
    {
        Size = n;
        _handle = handle;
    }

    /// <summary>Order n of the matrix.</summary>
    public int Size { get; }

    /// <summary>Uploads a CSR matrix. Throws <see cref="NativeKernelException"/> when no GPU is available or the matrix does not fit.</summary>
    public static unsafe GpuPcgSolver Create(int n, ReadOnlySpan<int> rowPointers, ReadOnlySpan<int> columnIndices, ReadOnlySpan<double> values)
    {
        ManagedSkyline.Validate(n, rowPointers, columnIndices, values);
        if (n == 0) throw new ArgumentException("Matrix is empty.", nameof(n));
        GpuKernels.EnsureAvailable();
        nint handle = 0;
        int status;
        fixed (int* rp = rowPointers)
        fixed (int* ci = columnIndices)
        fixed (double* v = values)
            status = NativeMethods.GpuSpdCreate(n, rp, ci, v, &handle);
        if (status != NativeMethods.StatusOk) throw GpuKernels.Error(status, "Uploading the matrix");
        return new GpuPcgSolver(n, handle);
    }

    /// <summary>Uploads a Core <see cref="SparseMatrix"/>.</summary>
    public static GpuPcgSolver Create(SparseMatrix matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        if (matrix.Rows != matrix.Columns) throw new ArgumentException("Matrix must be square.", nameof(matrix));
        return Create(matrix.Rows, matrix.RowPointers, matrix.ColumnIndices, matrix.Values);
    }

    /// <summary>
    /// Solves for <paramref name="count"/> column-major right-hand sides. Returns false (with the best
    /// iterate in <paramref name="x"/>) when the refinement stalls above <paramref name="relativeTolerance"/>.
    /// </summary>
    /// <param name="b">Right-hand sides (count × n).</param>
    /// <param name="x">Solutions (count × n).</param>
    /// <param name="statistics">Convergence record.</param>
    /// <param name="count">Number of right-hand sides.</param>
    /// <param name="relativeTolerance">Target ‖b − A·x‖₂ / ‖b‖₂; null = <see cref="GpuKernels.SolverTolerance"/>.</param>
    /// <param name="maxRefinementSteps">Refinement limit per right-hand side; null = <see cref="GpuKernels.MaxRefinementSteps"/>.</param>
    /// <exception cref="NativeKernelException">The device reported an error.</exception>
    public unsafe bool TrySolve(ReadOnlySpan<double> b, Span<double> x, out GpuSolveStatistics statistics, int count = 1,
        double? relativeTolerance = null, int? maxRefinementSteps = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        long len = (long)Size * count;
        if (b.Length < len || x.Length < len) throw new ArgumentException($"Buffers must hold {count} vectors of length {Size}.");
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        double tol = relativeTolerance ?? GpuKernels.SolverTolerance;
        int steps = maxRefinementSteps ?? GpuKernels.MaxRefinementSteps;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tol, nameof(relativeTolerance));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(steps, nameof(maxRefinementSteps));
        statistics = default;
        if (count == 0) return true;
        var stats = new GpuSolveStatsNative();
        int status;
        double[]? copy = b.Overlaps(x) ? b[..(int)len].ToArray() : null;
        ReadOnlySpan<double> rhs = copy ?? b;
        fixed (double* pb = rhs)
        fixed (double* px = x)
            status = NativeMethods.GpuSpdSolve(_handle, pb, px, count, tol, steps, &stats);
        statistics = new GpuSolveStatistics(stats.OuterIterations, stats.InnerIterations, stats.RelativeResidual);
        if (status == NativeMethods.StatusOk) return true;
        if (status == NativeMethods.StatusNotConverged) return false;
        throw GpuKernels.Error(status, "Conjugate gradient solve");
    }

    /// <summary>Solves A·x = b; throws <see cref="NativeKernelException"/> when it does not converge.</summary>
    public double[] Solve(ReadOnlySpan<double> b)
    {
        var x = new double[Size];
        if (!TrySolve(b, x, out var s))
            throw new NativeKernelException($"GPU conjugate gradient stalled at relative residual {s.RelativeResidual:E2}.", NativeMethods.StatusNotConverged);
        return x;
    }

    /// <summary>Releases the GPU buffers.</summary>
    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _handle, 0);
        if (h != 0) NativeMethods.GpuSpdFree(h);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the GPU buffers if <see cref="Dispose"/> was not called.</summary>
    ~GpuPcgSolver()
    {
        var h = Interlocked.Exchange(ref _handle, 0);
        if (h != 0) NativeMethods.GpuSpdFree(h);
    }
}
