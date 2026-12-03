namespace CivilEngineering.Core.Mathematics;

/// <summary>Direct and iterative solvers for the linear systems that FEM, hydraulics and GIS produce.</summary>
public static class LinearSolvers
{
    /// <summary>
    /// Solves a symmetric positive-definite system with an in-place Cholesky factorisation (A = L·Lᵀ).
    /// Throws <see cref="SingularMatrixException"/> when A is not positive definite, which in structural
    /// analysis almost always means the structure is a mechanism (insufficient supports or releases).
    /// </summary>
    public static double[] SolveCholesky(DenseMatrix a, ReadOnlySpan<double> b)
    {
        int n = a.Rows;
        if (a.Columns != n || b.Length != n) throw new ArgumentException("Matrix must be square and match the right-hand side.");
        var l = a.Clone();
        for (int j = 0; j < n; j++)
        {
            double sum = l[j, j];
            for (int k = 0; k < j; k++) sum -= l[j, k] * l[j, k];
            if (sum <= 1e-12 * Math.Max(1.0, Math.Abs(a[j, j])))
                throw new SingularMatrixException(j, "Matrix is not positive definite (possible mechanism or missing support).");
            double ljj = Math.Sqrt(sum);
            l[j, j] = ljj;
            for (int i = j + 1; i < n; i++)
            {
                double s = l[i, j];
                for (int k = 0; k < j; k++) s -= l[i, k] * l[j, k];
                l[i, j] = s / ljj;
            }
        }

        var y = new double[n];
        for (int i = 0; i < n; i++)
        {
            double s = b[i];
            for (int k = 0; k < i; k++) s -= l[i, k] * y[k];
            y[i] = s / l[i, i];
        }
        var x = new double[n];
        for (int i = n - 1; i >= 0; i--)
        {
            double s = y[i];
            for (int k = i + 1; k < n; k++) s -= l[k, i] * x[k];
            x[i] = s / l[i, i];
        }
        return x;
    }

    /// <summary>Solves a general square system with LU decomposition and partial pivoting.</summary>
    public static double[] SolveLu(DenseMatrix a, ReadOnlySpan<double> b)
    {
        int n = a.Rows;
        if (a.Columns != n || b.Length != n) throw new ArgumentException("Matrix must be square and match the right-hand side.");
        var lu = a.Clone();
        var x = b.ToArray();
        var perm = new int[n];
        for (int i = 0; i < n; i++) perm[i] = i;

        for (int k = 0; k < n; k++)
        {
            int pivot = k;
            double max = Math.Abs(lu[k, k]);
            for (int i = k + 1; i < n; i++)
            {
                double v = Math.Abs(lu[i, k]);
                if (v > max) { max = v; pivot = i; }
            }
            if (max < 1e-300) throw new SingularMatrixException(k, "Matrix is singular.");
            if (pivot != k)
            {
                SwapRows(lu, k, pivot);
                (x[k], x[pivot]) = (x[pivot], x[k]);
                (perm[k], perm[pivot]) = (perm[pivot], perm[k]);
            }
            for (int i = k + 1; i < n; i++)
            {
                double f = lu[i, k] / lu[k, k];
                lu[i, k] = f;
                if (f == 0) continue;
                for (int j = k + 1; j < n; j++) lu[i, j] -= f * lu[k, j];
                x[i] -= f * x[k];
            }
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double s = x[i];
            for (int j = i + 1; j < n; j++) s -= lu[i, j] * x[j];
            x[i] = s / lu[i, i];
        }
        return x;
    }

    private static void SwapRows(DenseMatrix m, int r1, int r2)
    {
        var a = m.Row(r1);
        var b = m.Row(r2);
        for (int j = 0; j < a.Length; j++) (a[j], b[j]) = (b[j], a[j]);
    }

    /// <summary>
    /// Jacobi-preconditioned conjugate gradient for large sparse SPD systems.
    /// Returns the solution and the iteration count; throws if it does not converge.
    /// </summary>
    public static (double[] X, int Iterations) SolveConjugateGradient(
        SparseMatrix a, ReadOnlySpan<double> b, double relativeTolerance = 1e-10, int maxIterations = 0)
    {
        int n = a.Rows;
        if (maxIterations <= 0) maxIterations = Math.Max(100, 10 * n);
        var x = new double[n];
        var r = b.ToArray();
        var diag = a.Diagonal();
        var z = new double[n];
        for (int i = 0; i < n; i++) z[i] = diag[i] != 0 ? r[i] / diag[i] : r[i];
        var p = (double[])z.Clone();
        var ap = new double[n];
        double rz = Dot(r, z);
        double bNorm = Math.Sqrt(Dot(r, r));
        if (bNorm == 0) return (x, 0);

        for (int it = 1; it <= maxIterations; it++)
        {
            a.Multiply(p, ap);
            double alpha = rz / Dot(p, ap);
            for (int i = 0; i < n; i++)
            {
                x[i] += alpha * p[i];
                r[i] -= alpha * ap[i];
            }
            if (Math.Sqrt(Dot(r, r)) <= relativeTolerance * bNorm) return (x, it);
            for (int i = 0; i < n; i++) z[i] = diag[i] != 0 ? r[i] / diag[i] : r[i];
            double rzNew = Dot(r, z);
            double beta = rzNew / rz;
            rz = rzNew;
            for (int i = 0; i < n; i++) p[i] = z[i] + beta * p[i];
        }
        throw new InvalidOperationException($"Conjugate gradient did not converge in {maxIterations} iterations.");
    }

    public static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }
}

public sealed class SingularMatrixException(int pivotIndex, string message) : InvalidOperationException(message)
{
    /// <summary>Equation (degree of freedom) index where factorisation failed.</summary>
    public int PivotIndex { get; } = pivotIndex;
}
