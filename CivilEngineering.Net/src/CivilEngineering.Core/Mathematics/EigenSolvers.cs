namespace CivilEngineering.Core.Mathematics;

/// <summary>Eigenvalue solvers for modal (free-vibration) analysis.</summary>
public static class EigenSolvers
{
    /// <summary>
    /// Cyclic Jacobi rotation for a real symmetric matrix. Returns eigenvalues in ascending order
    /// with matching eigenvectors as columns. Exact and robust; O(n³) per sweep, suited to n ≲ 500.
    /// </summary>
    public static (double[] Values, DenseMatrix Vectors) SymmetricJacobi(DenseMatrix a, int maxSweeps = 100)
    {
        int n = a.Rows;
        if (a.Columns != n) throw new ArgumentException("Matrix must be square.", nameof(a));
        var m = a.Clone();
        var v = DenseMatrix.Identity(n);

        for (int sweep = 0; sweep < maxSweeps; sweep++)
        {
            double off = 0;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                    off += m[i, j] * m[i, j];
            if (off < 1e-22) break;

            for (int p = 0; p < n - 1; p++)
            {
                for (int q = p + 1; q < n; q++)
                {
                    double apq = m[p, q];
                    if (Math.Abs(apq) < 1e-300) continue;
                    double theta = (m[q, q] - m[p, p]) / (2 * apq);
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0) t = 1;
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;

                    for (int k = 0; k < n; k++)
                    {
                        double mkp = m[k, p], mkq = m[k, q];
                        m[k, p] = c * mkp - s * mkq;
                        m[k, q] = s * mkp + c * mkq;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double mpk = m[p, k], mqk = m[q, k];
                        m[p, k] = c * mpk - s * mqk;
                        m[q, k] = s * mpk + c * mqk;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
            }
        }

        var values = new double[n];
        for (int i = 0; i < n; i++) values[i] = m[i, i];
        var order = Enumerable.Range(0, n).OrderBy(i => values[i]).ToArray();
        var sortedValues = new double[n];
        var sortedVectors = new DenseMatrix(n, n);
        for (int c = 0; c < n; c++)
        {
            sortedValues[c] = values[order[c]];
            for (int r = 0; r < n; r++) sortedVectors[r, c] = v[r, order[c]];
        }
        return (sortedValues, sortedVectors);
    }

    /// <summary>
    /// Generalised symmetric problem K·φ = λ·M·φ with M positive definite (lumped or consistent mass).
    /// Reduced to standard form through the Cholesky factor of M. Eigenvectors are M-normalised.
    /// </summary>
    public static (double[] Values, DenseMatrix Vectors) GeneralizedSymmetric(DenseMatrix k, DenseMatrix m)
    {
        int n = k.Rows;
        var l = CholeskyLower(m);
        var lInv = InvertLowerTriangular(l);
        var a = lInv * k * lInv.Transpose();
        // Symmetrise to remove round-off asymmetry before Jacobi.
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                double avg = 0.5 * (a[i, j] + a[j, i]);
                a[i, j] = avg; a[j, i] = avg;
            }
        var (values, y) = SymmetricJacobi(a);
        var phi = lInv.Transpose() * y;
        return (values, phi);
    }

    private static DenseMatrix CholeskyLower(DenseMatrix a)
    {
        int n = a.Rows;
        var l = new DenseMatrix(n, n);
        for (int j = 0; j < n; j++)
        {
            double sum = a[j, j];
            for (int k = 0; k < j; k++) sum -= l[j, k] * l[j, k];
            if (sum <= 0) throw new SingularMatrixException(j, "Mass matrix is not positive definite (a free DOF has no mass).");
            l[j, j] = Math.Sqrt(sum);
            for (int i = j + 1; i < n; i++)
            {
                double s = a[i, j];
                for (int k = 0; k < j; k++) s -= l[i, k] * l[j, k];
                l[i, j] = s / l[j, j];
            }
        }
        return l;
    }

    private static DenseMatrix InvertLowerTriangular(DenseMatrix l)
    {
        int n = l.Rows;
        var inv = new DenseMatrix(n, n);
        for (int i = 0; i < n; i++)
        {
            inv[i, i] = 1 / l[i, i];
            for (int j = 0; j < i; j++)
            {
                double s = 0;
                for (int k = j; k < i; k++) s -= l[i, k] * inv[k, j];
                inv[i, j] = s / l[i, i];
            }
        }
        return inv;
    }
}
