namespace OilGas.Numerics;

/// <summary>Dense row-major matrix backed by a single contiguous array.</summary>
public sealed class Matrix
{
    private readonly double[] _data;

    public Matrix(int rows, int cols)
    {
        Rows = rows;
        Cols = cols;
        _data = new double[rows * cols];
    }

    public Matrix(double[,] values) : this(values.GetLength(0), values.GetLength(1))
    {
        for (int i = 0; i < Rows; i++)
            for (int j = 0; j < Cols; j++)
                this[i, j] = values[i, j];
    }

    public int Rows { get; }
    public int Cols { get; }
    public Span<double> Data => _data;

    public double this[int r, int c]
    {
        get => _data[r * Cols + c];
        set => _data[r * Cols + c] = value;
    }

    public Span<double> Row(int r) => _data.AsSpan(r * Cols, Cols);

    public static Matrix Identity(int n)
    {
        var m = new Matrix(n, n);
        for (int i = 0; i < n; i++) m[i, i] = 1;
        return m;
    }

    public Matrix Clone()
    {
        var m = new Matrix(Rows, Cols);
        _data.CopyTo(m._data, 0);
        return m;
    }

    public Matrix Transpose()
    {
        var t = new Matrix(Cols, Rows);
        for (int i = 0; i < Rows; i++)
            for (int j = 0; j < Cols; j++)
                t[j, i] = this[i, j];
        return t;
    }

    public static Matrix operator *(Matrix a, Matrix b)
    {
        if (a.Cols != b.Rows) throw new ArgumentException("Inner dimensions must agree.");
        var c = new Matrix(a.Rows, b.Cols);
        for (int i = 0; i < a.Rows; i++)
        {
            var ci = c.Row(i);
            for (int k = 0; k < a.Cols; k++)
            {
                double aik = a[i, k];
                if (aik == 0) continue;
                var bk = b.Row(k);
                for (int j = 0; j < ci.Length; j++) ci[j] += aik * bk[j];
            }
        }
        return c;
    }

    public static Matrix operator +(Matrix a, Matrix b)
    {
        var c = a.Clone();
        for (int i = 0; i < c._data.Length; i++) c._data[i] += b._data[i];
        return c;
    }

    public static Matrix operator -(Matrix a, Matrix b)
    {
        var c = a.Clone();
        for (int i = 0; i < c._data.Length; i++) c._data[i] -= b._data[i];
        return c;
    }

    public double[] Multiply(ReadOnlySpan<double> x)
    {
        var y = new double[Rows];
        for (int i = 0; i < Rows; i++)
        {
            var r = Row(i);
            double s = 0;
            for (int j = 0; j < Cols; j++) s += r[j] * x[j];
            y[i] = s;
        }
        return y;
    }

    public Matrix Inverse()
    {
        if (Rows != Cols) throw new InvalidOperationException("Matrix must be square.");
        var lu = LU.Decompose(this);
        var inv = new Matrix(Rows, Cols);
        var e = new double[Rows];
        for (int j = 0; j < Cols; j++)
        {
            Array.Clear(e);
            e[j] = 1;
            var col = lu.Solve(e);
            for (int i = 0; i < Rows; i++) inv[i, j] = col[i];
        }
        return inv;
    }
}

/// <summary>LU decomposition with partial pivoting.</summary>
public sealed class LU
{
    private readonly Matrix _lu;
    private readonly int[] _perm;

    private LU(Matrix lu, int[] perm, int sign)
    {
        _lu = lu;
        _perm = perm;
        Sign = sign;
    }

    public int Sign { get; }

    public static LU Decompose(Matrix a)
    {
        int n = a.Rows;
        var lu = a.Clone();
        var perm = new int[n];
        for (int i = 0; i < n; i++) perm[i] = i;
        int sign = 1;
        for (int k = 0; k < n; k++)
        {
            int p = k;
            double max = System.Math.Abs(lu[k, k]);
            for (int i = k + 1; i < n; i++)
            {
                double v = System.Math.Abs(lu[i, k]);
                if (v > max) { max = v; p = i; }
            }
            if (max < 1e-300) throw new InvalidOperationException("Matrix is singular.");
            if (p != k)
            {
                var rp = lu.Row(p); var rk = lu.Row(k);
                for (int j = 0; j < n; j++) (rp[j], rk[j]) = (rk[j], rp[j]);
                (perm[p], perm[k]) = (perm[k], perm[p]);
                sign = -sign;
            }
            double pivot = lu[k, k];
            for (int i = k + 1; i < n; i++)
            {
                double f = lu[i, k] /= pivot;
                if (f == 0) continue;
                var ri = lu.Row(i); var rk = lu.Row(k);
                for (int j = k + 1; j < n; j++) ri[j] -= f * rk[j];
            }
        }
        return new LU(lu, perm, sign);
    }

    public double Determinant()
    {
        double d = Sign;
        for (int i = 0; i < _lu.Rows; i++) d *= _lu[i, i];
        return d;
    }

    public double[] Solve(ReadOnlySpan<double> b)
    {
        int n = _lu.Rows;
        var x = new double[n];
        for (int i = 0; i < n; i++) x[i] = b[_perm[i]];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < i; j++) x[i] -= _lu[i, j] * x[j];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = i + 1; j < n; j++) x[i] -= _lu[i, j] * x[j];
            x[i] /= _lu[i, i];
        }
        return x;
    }
}

/// <summary>Linear solvers.</summary>
public static class Solvers
{
    /// <summary>Solve A x = b with LU decomposition.</summary>
    public static double[] Solve(Matrix a, ReadOnlySpan<double> b) => LU.Decompose(a).Solve(b);

    /// <summary>
    /// Thomas algorithm for tridiagonal systems: a = sub-diagonal (a[0] unused), b = diagonal,
    /// c = super-diagonal (c[n-1] unused), d = right-hand side. O(n), allocation-free when <paramref name="x"/> is supplied.
    /// </summary>
    public static void Tridiagonal(ReadOnlySpan<double> a, ReadOnlySpan<double> b, ReadOnlySpan<double> c, ReadOnlySpan<double> d, Span<double> x)
    {
        int n = b.Length;
        Span<double> cp = n <= 1024 ? stackalloc double[n] : new double[n];
        Span<double> dp = n <= 1024 ? stackalloc double[n] : new double[n];
        cp[0] = c[0] / b[0];
        dp[0] = d[0] / b[0];
        for (int i = 1; i < n; i++)
        {
            double m = b[i] - a[i] * cp[i - 1];
            cp[i] = i < n - 1 ? c[i] / m : 0;
            dp[i] = (d[i] - a[i] * dp[i - 1]) / m;
        }
        x[n - 1] = dp[n - 1];
        for (int i = n - 2; i >= 0; i--) x[i] = dp[i] - cp[i] * x[i + 1];
    }

    /// <summary>Linear least squares via normal equations: minimize |A x - b|.</summary>
    public static double[] LeastSquares(Matrix a, ReadOnlySpan<double> b)
    {
        var at = a.Transpose();
        var ata = at * a;
        var atb = at.Multiply(b);
        return Solve(ata, atb);
    }

    /// <summary>Conjugate gradient for symmetric positive definite systems given as a matrix-vector operator.</summary>
    public static int ConjugateGradient(Action<ReadOnlySpan<double>, Span<double>> applyA, ReadOnlySpan<double> b, Span<double> x, double tol = 1e-10, int maxIter = 10_000)
    {
        int n = b.Length;
        var r = new double[n]; var p = new double[n]; var ap = new double[n];
        applyA(x, ap);
        for (int i = 0; i < n; i++) { r[i] = b[i] - ap[i]; p[i] = r[i]; }
        double rr = Dot(r, r);
        double bnorm = System.Math.Sqrt(Dot(b, b)) + 1e-300;
        for (int it = 0; it < maxIter; it++)
        {
            if (System.Math.Sqrt(rr) / bnorm < tol) return it;
            applyA(p, ap);
            double alpha = rr / Dot(p, ap);
            for (int i = 0; i < n; i++) { x[i] += alpha * p[i]; r[i] -= alpha * ap[i]; }
            double rrNew = Dot(r, r);
            double beta = rrNew / rr;
            for (int i = 0; i < n; i++) p[i] = r[i] + beta * p[i];
            rr = rrNew;
        }
        return maxIter;
    }

    public static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b) => System.Numerics.Tensors.TensorPrimitives.Dot(a, b);
}
