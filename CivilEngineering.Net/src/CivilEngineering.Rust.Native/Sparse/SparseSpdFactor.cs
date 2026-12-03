using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native.Interop;

namespace CivilEngineering.Rust.Native.Sparse;

/// <summary>
/// Reusable Cholesky factor of a sparse symmetric positive-definite matrix (reverse Cuthill–McKee
/// ordering + skyline/profile Cholesky). Factor once, then solve any number of right-hand sides:
/// the pattern used by multi-load-case static analysis, P-Delta iteration, subspace iteration and
/// implicit time integration. Instances are thread-safe for concurrent <see cref="Solve(ReadOnlySpan{double}, Span{double})"/> calls.
/// </summary>
/// <remarks>
/// Input is CSR with either the full symmetric matrix or only its lower triangle: entries above the
/// diagonal are ignored. A matrix that is not positive definite raises
/// <see cref="SingularMatrixException"/> whose <see cref="SingularMatrixException.PivotIndex"/> is the
/// failing equation in the caller's numbering (for a stiffness matrix: an unrestrained DOF).
/// <para>
/// With <see cref="SolverBackend.Gpu"/>, or with <see cref="SolverBackend.Auto"/> for systems of at
/// least <see cref="GpuKernels.AutoMinimumEquations"/> equations when a GPU is available, no factor is
/// computed: the matrix is uploaded to the GPU and every solve runs <see cref="GpuPcgSolver"/>
/// (single-precision PCG with double-precision refinement to <see cref="GpuKernels.SolverTolerance"/>).
/// If the GPU cannot take the matrix or a solve stalls, the direct factor is computed on the CPU and
/// used instead, so results always meet the tolerance; a singular matrix is then reported by
/// <see cref="SingularMatrixException"/> from the solve rather than from <c>Factor</c>.
/// </para>
/// </remarks>
public sealed class SparseSpdFactor : IDisposable
{
    private readonly ManagedSkyline? _managed;
    private nint _native;
    private readonly GpuPcgSolver? _gpu;
    private readonly (int[] RowPointers, int[] ColumnIndices, double[] Values, bool Reorder)? _matrix;
    private SparseSpdFactor? _fallback;
    private readonly Lock _fallbackLock = new();

    private SparseSpdFactor(int n, ManagedSkyline? managed, nint native)
    {
        Size = n;
        _managed = managed;
        _native = native;
    }

    private SparseSpdFactor(int n, GpuPcgSolver gpu, int[] rowPointers, int[] columnIndices, double[] values, bool reorder)
    {
        Size = n;
        _gpu = gpu;
        _matrix = (rowPointers, columnIndices, values, reorder);
    }

    /// <summary>True when solves run on the GPU (<see cref="SolverBackend.Gpu"/>) rather than with a Cholesky factor.</summary>
    public bool IsGpu => _gpu is not null;

    /// <summary>Convergence record of the most recent GPU solve (null for direct factors or before the first solve).</summary>
    public GpuSolveStatistics? LastGpuStatistics { get; private set; }

    /// <summary>True when the GPU path gave up and solves now use the CPU direct factor.</summary>
    public bool UsedCpuFallback => _fallback is not null;

    /// <summary>Order n of the factored matrix.</summary>
    public int Size { get; }

    /// <summary>True when the factor lives in the Rust library.</summary>
    public bool IsNative => _managed is null;

    /// <summary>Number of stored factor entries (envelope plus diagonal), a measure of fill. For a GPU solver: the stored matrix entries.</summary>
    public long ProfileSize
    {
        get
        {
            if (_managed is not null) return _managed.Profile;
            if (_matrix is { } m) return _fallback?.ProfileSize ?? m.Values.Length;
            ThrowIfDisposed();
            return NativeMethods.SpdProfile(_native);
        }
    }

    /// <summary>Factorises a CSR matrix (<paramref name="rowPointers"/> has n + 1 entries).</summary>
    /// <param name="n">Matrix order.</param>
    /// <param name="rowPointers">CSR row pointers.</param>
    /// <param name="columnIndices">CSR column indices.</param>
    /// <param name="values">CSR values.</param>
    /// <param name="backend">Implementation to use.</param>
    /// <param name="reorder">Apply reverse Cuthill–McKee when it shrinks the envelope (recommended).</param>
    public static unsafe SparseSpdFactor Factor(int n, ReadOnlySpan<int> rowPointers, ReadOnlySpan<int> columnIndices, ReadOnlySpan<double> values,
        SolverBackend backend = SolverBackend.Auto, bool reorder = true)
    {
        ManagedSkyline.Validate(n, rowPointers, columnIndices, values);
        var resolved = NativeKernels.Resolve(backend);
        if (n > 0 && (resolved == SolverBackend.Gpu || (resolved == SolverBackend.Auto && GpuKernels.AutoUsesGpu(n))) && GpuKernels.IsAvailable)
        {
            try
            {
                var gpu = GpuPcgSolver.Create(n, rowPointers, columnIndices, values);
                return new SparseSpdFactor(n, gpu, rowPointers.ToArray(), columnIndices.ToArray(), values.ToArray(), reorder);
            }
            catch (NativeKernelException)
            {
                // Too large for the adapter or not positive on the diagonal: the direct solver decides.
            }
            catch (ArgumentException)
            {
            }
        }
        if (!NativeKernels.UseNative(backend))
            return new SparseSpdFactor(n, ManagedSkyline.Factor(n, rowPointers, columnIndices, values, reorder), 0);

        nint handle = 0;
        int pivot = -1;
        int status;
        fixed (int* rp = rowPointers)
        fixed (int* ci = columnIndices)
        fixed (double* v = values)
        {
            status = NativeMethods.SpdFactor(n, rp, ci, v, reorder ? 1 : 0, &handle, &pivot);
        }
        if (status == NativeMethods.StatusNotPositiveDefinite)
            throw new SingularMatrixException(pivot, $"Matrix is not positive definite at equation {pivot} (possible mechanism or missing support).");
        NativeKernels.ThrowOnStatus(status, "Sparse Cholesky factorisation");
        return new SparseSpdFactor(n, null, handle);
    }

    /// <summary>Factorises a <see cref="SparseMatrix"/> from CivilEngineering.Core.</summary>
    public static SparseSpdFactor Factor(SparseMatrix matrix, SolverBackend backend = SolverBackend.Auto, bool reorder = true)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        if (matrix.Rows != matrix.Columns) throw new ArgumentException("Matrix must be square.", nameof(matrix));
        return Factor(matrix.Rows, matrix.RowPointers, matrix.ColumnIndices, matrix.Values, backend, reorder);
    }

    /// <summary>The fill-reducing permutation (<c>perm[new] = old</c>).</summary>
    public unsafe int[] GetPermutation()
    {
        if (_managed is not null) return _managed.Permutation;
        if (_gpu is not null) return _fallback?.GetPermutation() ?? [.. Enumerable.Range(0, Size)];
        ThrowIfDisposed();
        var p = new int[Size];
        fixed (int* pp = p) NativeKernels.ThrowOnStatus(NativeMethods.SpdPermutation(_native, pp), "Reading the permutation");
        return p;
    }

    /// <summary>Solves A·x = b.</summary>
    public void Solve(ReadOnlySpan<double> b, Span<double> x) => SolveMany(b, x, 1);

    /// <summary>Solves A·x = b and returns x.</summary>
    public double[] Solve(ReadOnlySpan<double> b)
    {
        var x = new double[Size];
        SolveMany(b, x, 1);
        return x;
    }

    /// <summary>
    /// Solves for <paramref name="count"/> right-hand sides stored column-major (vector k occupies
    /// <c>[k·n, (k+1)·n)</c>). The native path solves the columns in parallel.
    /// </summary>
    public unsafe void SolveMany(ReadOnlySpan<double> b, Span<double> x, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        long len = (long)Size * count;
        if (b.Length < len || x.Length < len) throw new ArgumentException($"Buffers must hold {count} vectors of length {Size}.");
        if (_gpu is not null)
        {
            SolveGpu(b[..(int)len], x[..(int)len], count);
            return;
        }
        if (_managed is not null)
        {
            if (count >= 4 && Size >= 2000)
            {
                var bArr = b[..(int)len].ToArray();
                var xArr = new double[len];
                Parallel.For(0, count, k => _managed.Solve(bArr.AsSpan(k * Size, Size), xArr.AsSpan(k * Size, Size)));
                xArr.CopyTo(x);
            }
            else
            {
                for (int k = 0; k < count; k++) _managed.Solve(b.Slice(k * Size, Size), x.Slice(k * Size, Size));
            }
            return;
        }
        ThrowIfDisposed();
        if (Size == 0 || count == 0) return;
        if (b.Overlaps(x))
        {
            var copy = b[..(int)len].ToArray();
            fixed (double* pb = copy)
            fixed (double* px = x)
                NativeKernels.ThrowOnStatus(NativeMethods.SpdSolve(_native, pb, px, count), "Sparse triangular solve");
            return;
        }
        fixed (double* pb = b)
        fixed (double* px = x)
            NativeKernels.ThrowOnStatus(NativeMethods.SpdSolve(_native, pb, px, count), "Sparse triangular solve");
    }

    private void SolveGpu(ReadOnlySpan<double> b, Span<double> x, int count)
    {
        if (count == 0 || Size == 0) return;
        if (_fallback is null)
        {
            try
            {
                bool ok = _gpu!.TrySolve(b, x, out var stats, count);
                LastGpuStatistics = stats;
                if (ok) return;
            }
            catch (NativeKernelException)
            {
                // Device error: continue on the CPU.
            }
        }
        Fallback().SolveMany(b, x, count);
    }

    private SparseSpdFactor Fallback()
    {
        lock (_fallbackLock)
        {
            if (_fallback is not null) return _fallback;
            var (rp, ci, v, reorder) = _matrix!.Value;
            _fallback = Factor(Size, rp, ci, v, NativeKernels.IsAvailable ? SolverBackend.Native : SolverBackend.Managed, reorder);
            return _fallback;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_managed is null && _gpu is null && _native == 0, this);

    /// <summary>Releases the native factor or the GPU buffers (no-op for the managed backend).</summary>
    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _native, 0);
        if (h != 0) NativeMethods.SpdFree(h);
        _gpu?.Dispose();
        _fallback?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the native factor if <see cref="Dispose"/> was not called.</summary>
    ~SparseSpdFactor()
    {
        var h = Interlocked.Exchange(ref _native, 0);
        if (h != 0) NativeMethods.SpdFree(h);
    }
}

/// <summary>One-shot helpers over <see cref="SparseSpdFactor"/>.</summary>
public static class SparseSolvers
{
    /// <summary>Solves the sparse SPD system A·x = b (CSR input, full or lower triangle).</summary>
    public static double[] SolveSpd(int n, ReadOnlySpan<int> rowPointers, ReadOnlySpan<int> columnIndices, ReadOnlySpan<double> values,
        ReadOnlySpan<double> b, SolverBackend backend = SolverBackend.Auto)
    {
        using var f = SparseSpdFactor.Factor(n, rowPointers, columnIndices, values, backend);
        return f.Solve(b);
    }

    /// <summary>Solves the sparse SPD system A·x = b for a Core <see cref="SparseMatrix"/>.</summary>
    public static double[] SolveSpd(SparseMatrix a, ReadOnlySpan<double> b, SolverBackend backend = SolverBackend.Auto)
    {
        using var f = SparseSpdFactor.Factor(a, backend);
        return f.Solve(b);
    }

    /// <summary>Reverse Cuthill–McKee permutation (<c>perm[new] = old</c>) of a symmetric sparsity pattern.</summary>
    public static int[] ReverseCuthillMcKee(int n, ReadOnlySpan<int> rowPointers, ReadOnlySpan<int> columnIndices)
    {
        ManagedSkyline.Validate(n, rowPointers, columnIndices, new double[rowPointers.Length > n ? rowPointers[n] : 0]);
        return ManagedSkyline.ReverseCuthillMcKee(n, rowPointers, columnIndices);
    }
}
