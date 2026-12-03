namespace CivilEngineering.Core.Mathematics;

/// <summary>
/// Compressed sparse row (CSR) matrix. Build it with <see cref="SparseMatrixBuilder"/>, which sums
/// duplicate entries, the natural fit for FEM assembly.
/// </summary>
public sealed class SparseMatrix
{
    public int Rows { get; }
    public int Columns { get; }
    public int[] RowPointers { get; }
    public int[] ColumnIndices { get; }
    public double[] Values { get; }
    public int NonZeroCount => Values.Length;

    internal SparseMatrix(int rows, int columns, int[] rowPointers, int[] columnIndices, double[] values)
    {
        Rows = rows;
        Columns = columns;
        RowPointers = rowPointers;
        ColumnIndices = columnIndices;
        Values = values;
    }

    public double this[int row, int col]
    {
        get
        {
            int lo = RowPointers[row], hi = RowPointers[row + 1] - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >>> 1;
                int c = ColumnIndices[mid];
                if (c == col) return Values[mid];
                if (c < col) lo = mid + 1; else hi = mid - 1;
            }
            return 0;
        }
    }

    public void Multiply(ReadOnlySpan<double> x, Span<double> y)
    {
        for (int i = 0; i < Rows; i++)
        {
            double s = 0;
            for (int k = RowPointers[i]; k < RowPointers[i + 1]; k++) s += Values[k] * x[ColumnIndices[k]];
            y[i] = s;
        }
    }

    public double[] Multiply(ReadOnlySpan<double> x)
    {
        var y = new double[Rows];
        Multiply(x, y);
        return y;
    }

    public double[] Diagonal()
    {
        var d = new double[Math.Min(Rows, Columns)];
        for (int i = 0; i < d.Length; i++) d[i] = this[i, i];
        return d;
    }

    public DenseMatrix ToDense()
    {
        var m = new DenseMatrix(Rows, Columns);
        for (int i = 0; i < Rows; i++)
            for (int k = RowPointers[i]; k < RowPointers[i + 1]; k++)
                m[i, ColumnIndices[k]] = Values[k];
        return m;
    }
}

/// <summary>Accumulates (row, col, value) triplets; duplicates are summed when <see cref="Build"/> runs.</summary>
public sealed class SparseMatrixBuilder(int rows, int columns)
{
    private readonly List<(int Row, int Col, double Value)> _entries = [];

    public int Rows { get; } = rows;
    public int Columns { get; } = columns;

    public void Add(int row, int col, double value)
    {
        if ((uint)row >= (uint)Rows || (uint)col >= (uint)Columns)
            throw new ArgumentOutOfRangeException(nameof(row), $"Entry ({row},{col}) is outside a {Rows}x{Columns} matrix.");
        if (value != 0) _entries.Add((row, col, value));
    }

    public SparseMatrix Build()
    {
        _entries.Sort(static (a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Col.CompareTo(b.Col));
        var rowPtr = new int[Rows + 1];
        var cols = new List<int>(_entries.Count);
        var vals = new List<double>(_entries.Count);
        int prevRow = -1, prevCol = -1;
        foreach (var (r, c, v) in _entries)
        {
            if (r == prevRow && c == prevCol)
            {
                vals[^1] += v;
                continue;
            }
            cols.Add(c);
            vals.Add(v);
            rowPtr[r + 1]++;
            prevRow = r;
            prevCol = c;
        }
        for (int i = 0; i < Rows; i++) rowPtr[i + 1] += rowPtr[i];
        return new SparseMatrix(Rows, Columns, rowPtr, [.. cols], [.. vals]);
    }
}
