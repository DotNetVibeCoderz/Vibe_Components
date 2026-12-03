using System.Runtime.CompilerServices;

namespace CivilEngineering.Core.Mathematics;

/// <summary>Row-major dense matrix of doubles backed by one contiguous array.</summary>
public sealed class DenseMatrix
{
    private readonly double[] _data;

    public int Rows { get; }
    public int Columns { get; }

    public DenseMatrix(int rows, int columns)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rows);
        ArgumentOutOfRangeException.ThrowIfNegative(columns);
        Rows = rows;
        Columns = columns;
        _data = new double[rows * columns];
    }

    public DenseMatrix(int rows, int columns, double[] rowMajorData)
    {
        if (rowMajorData.Length != rows * columns) throw new ArgumentException("Data length does not match dimensions.", nameof(rowMajorData));
        Rows = rows;
        Columns = columns;
        _data = rowMajorData;
    }

    public static DenseMatrix Identity(int n)
    {
        var m = new DenseMatrix(n, n);
        for (int i = 0; i < n; i++) m[i, i] = 1;
        return m;
    }

    public static DenseMatrix FromRows(double[,] values)
    {
        int r = values.GetLength(0), c = values.GetLength(1);
        var m = new DenseMatrix(r, c);
        for (int i = 0; i < r; i++)
            for (int j = 0; j < c; j++)
                m[i, j] = values[i, j];
        return m;
    }

    public double this[int row, int col]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _data[row * Columns + col];
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _data[row * Columns + col] = value;
    }

    /// <summary>Raw row-major storage (no copy). Used by the native bridge.</summary>
    public Span<double> AsSpan() => _data;

    public Span<double> Row(int row) => _data.AsSpan(row * Columns, Columns);

    public DenseMatrix Clone() => new(Rows, Columns, (double[])_data.Clone());

    public DenseMatrix Transpose()
    {
        var t = new DenseMatrix(Columns, Rows);
        for (int i = 0; i < Rows; i++)
            for (int j = 0; j < Columns; j++)
                t[j, i] = this[i, j];
        return t;
    }

    public static DenseMatrix operator *(DenseMatrix a, DenseMatrix b)
    {
        if (a.Columns != b.Rows) throw new ArgumentException("Inner dimensions do not match.");
        var c = new DenseMatrix(a.Rows, b.Columns);
        // i-k-j ordering keeps the inner loop contiguous for both b and c.
        for (int i = 0; i < a.Rows; i++)
        {
            var cRow = c.Row(i);
            for (int k = 0; k < a.Columns; k++)
            {
                double aik = a[i, k];
                if (aik == 0) continue;
                var bRow = b.Row(k);
                for (int j = 0; j < bRow.Length; j++) cRow[j] += aik * bRow[j];
            }
        }
        return c;
    }

    public double[] Multiply(ReadOnlySpan<double> x)
    {
        if (x.Length != Columns) throw new ArgumentException("Vector length does not match column count.", nameof(x));
        var y = new double[Rows];
        for (int i = 0; i < Rows; i++)
        {
            var row = Row(i);
            double s = 0;
            for (int j = 0; j < row.Length; j++) s += row[j] * x[j];
            y[i] = s;
        }
        return y;
    }

    /// <summary>Computes <c>Tᵀ · this · T</c>, the usual element-stiffness rotation.</summary>
    public DenseMatrix TransformCongruent(DenseMatrix t) => t.Transpose() * this * t;
}
