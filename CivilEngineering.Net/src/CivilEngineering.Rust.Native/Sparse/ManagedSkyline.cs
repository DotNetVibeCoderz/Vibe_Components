using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Rust.Native.Sparse;

/// <summary>
/// Managed twin of the Rust solver: reverse Cuthill–McKee ordering (George–Liu pseudo-peripheral
/// start nodes) followed by a row-oriented envelope (skyline) Cholesky factorisation. The algorithm,
/// tie-breaking and summation order mirror <c>native/cenet_native/src/sparse.rs</c>, so both back ends
/// choose the same permutation and agree to round-off.
/// </summary>
internal sealed class ManagedSkyline
{
    private readonly int _n;
    private readonly int[] _perm;   // perm[new] = old
    private readonly int[] _first;  // first stored column of each row (new numbering)
    private readonly long[] _start; // offset of L[i, first[i]]
    private readonly double[] _data;

    private ManagedSkyline(int n, int[] perm, int[] first, long[] start, double[] data)
    {
        _n = n; _perm = perm; _first = first; _start = start; _data = data;
    }

    public int Size => _n;
    public long Profile => _data.LongLength;
    public int[] Permutation => (int[])_perm.Clone();

    public static void Validate(int n, ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(n);
        if (rowPtr.Length != n + 1) throw new ArgumentException("Row pointer array must have n + 1 entries.", nameof(rowPtr));
        if (rowPtr[0] != 0) throw new ArgumentException("rowPointers[0] must be 0.", nameof(rowPtr));
        for (int i = 0; i < n; i++)
            if (rowPtr[i + 1] < rowPtr[i]) throw new ArgumentException("Row pointers must be non-decreasing.", nameof(rowPtr));
        int nnz = rowPtr[n];
        if (colIdx.Length < nnz || values.Length < nnz) throw new ArgumentException("Column index / value arrays are shorter than rowPointers[n].");
        for (int k = 0; k < nnz; k++)
            if ((uint)colIdx[k] >= (uint)n) throw new ArgumentException($"Column index {colIdx[k]} at position {k} is outside 0..{n - 1}.", nameof(colIdx));
    }

    public static ManagedSkyline Factor(int n, ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values, bool reorder)
    {
        Validate(n, rowPtr, colIdx, values);
        var identity = new int[n];
        for (int i = 0; i < n; i++) identity[i] = i;
        int[] perm = identity;
        int[] first = EnvelopeFirst(n, rowPtr, colIdx, identity);
        if (reorder && n > 2)
        {
            var p = ReverseCuthillMcKee(n, rowPtr, colIdx);
            var invP = new int[n];
            for (int k = 0; k < n; k++) invP[p[k]] = k;
            var f2 = EnvelopeFirst(n, rowPtr, colIdx, invP);
            if (EnvelopeSize(f2) < EnvelopeSize(first))
            {
                perm = p;
                first = f2;
            }
        }
        var inv = new int[n];
        for (int k = 0; k < n; k++) inv[perm[k]] = k;
        var start = new long[n + 1];
        for (int i = 0; i < n; i++) start[i + 1] = start[i] + (i - first[i]) + 1;
        var data = new double[start[n]];
        for (int r = 0; r < n; r++)
        {
            for (int k = rowPtr[r]; k < rowPtr[r + 1]; k++)
            {
                int c = colIdx[k];
                if (c > r) continue;
                int a = inv[r], b = inv[c];
                int i = Math.Max(a, b), j = Math.Min(a, b);
                data[start[i] + j - first[i]] += values[k];
            }
        }
        var f = new ManagedSkyline(n, perm, first, start, data);
        f.Factorise();
        return f;
    }

    private static long EnvelopeSize(int[] first)
    {
        long s = 0;
        for (int i = 0; i < first.Length; i++) s += i - first[i];
        return s;
    }

    private static int[] EnvelopeFirst(int n, ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, int[] inv)
    {
        var first = new int[n];
        for (int i = 0; i < n; i++) first[i] = i;
        for (int r = 0; r < n; r++)
        {
            for (int k = rowPtr[r]; k < rowPtr[r + 1]; k++)
            {
                int a = inv[r], b = inv[colIdx[k]];
                int i = Math.Max(a, b), j = Math.Min(a, b);
                if (j < first[i]) first[i] = j;
            }
        }
        return first;
    }

    private void Factorise()
    {
        var data = _data.AsSpan();
        for (int i = 0; i < _n; i++)
        {
            int fi = _first[i];
            long bi = _start[i] - fi;
            for (int j = fi; j < i; j++)
            {
                int fj = _first[j];
                long bj = _start[j] - fj;
                int k0 = Math.Max(fi, fj);
                int len = j - k0;
                double s = data[(int)(bi + j)] - Dot(data.Slice((int)(bi + k0), len), data.Slice((int)(bj + k0), len));
                data[(int)(bi + j)] = s / data[(int)(bj + j)];
            }
            double aii = data[(int)(bi + i)];
            var row = data.Slice((int)(bi + fi), i - fi);
            double d = aii - Dot(row, row);
            if (!(aii > 0) || !(d > 1e-12 * aii) || !double.IsFinite(d))
                throw new SingularMatrixException(_perm[i],
                    $"Matrix is not positive definite at equation {_perm[i]} (possible mechanism or missing support).");
            data[(int)(bi + i)] = Math.Sqrt(d);
        }
    }

    /// <summary>Sequential left-to-right dot product (same summation order as the Rust kernel).</summary>
    private static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        double s = 0;
        for (int k = 0; k < a.Length; k++) s += a[k] * b[k];
        return s;
    }

    public void Solve(ReadOnlySpan<double> b, Span<double> x)
    {
        int n = _n;
        var y = n <= 4096 ? stackalloc double[n] : new double[n];
        for (int i = 0; i < n; i++) y[i] = b[_perm[i]];
        var data = _data.AsSpan();
        for (int i = 0; i < n; i++)
        {
            int fi = _first[i];
            long bi = _start[i] - fi;
            double s = y[i] - Dot(data.Slice((int)(bi + fi), i - fi), y.Slice(fi, i - fi));
            y[i] = s / data[(int)(bi + i)];
        }
        for (int i = n - 1; i >= 0; i--)
        {
            int fi = _first[i];
            long bi = _start[i] - fi;
            double xi = y[i] / data[(int)(bi + i)];
            y[i] = xi;
            var row = data.Slice((int)(bi + fi), i - fi);
            for (int k = 0; k < row.Length; k++) y[fi + k] -= row[k] * xi;
        }
        for (int i = 0; i < n; i++) x[_perm[i]] = y[i];
    }

    /// <summary>Reverse Cuthill–McKee permutation (<c>perm[new] = old</c>).</summary>
    public static int[] ReverseCuthillMcKee(int n, ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx)
    {
        // Symmetric adjacency (CSR), diagonal removed, sorted, deduplicated.
        var count = new int[n + 1];
        for (int i = 0; i < n; i++)
            for (int k = rowPtr[i]; k < rowPtr[i + 1]; k++)
            {
                int j = colIdx[k];
                if (j != i) { count[i + 1]++; count[j + 1]++; }
            }
        for (int i = 0; i < n; i++) count[i + 1] += count[i];
        var fill = (int[])count.Clone();
        var adj = new int[count[n]];
        for (int i = 0; i < n; i++)
            for (int k = rowPtr[i]; k < rowPtr[i + 1]; k++)
            {
                int j = colIdx[k];
                if (j != i) { adj[fill[i]++] = j; adj[fill[j]++] = i; }
            }
        var ptr = new int[n + 1];
        int write = 0;
        for (int i = 0; i < n; i++)
        {
            int s = count[i], e = count[i + 1];
            Array.Sort(adj, s, e - s);
            ptr[i] = write;
            int last = -1;
            for (int k = s; k < e; k++)
            {
                int v = adj[k];
                if (v != last) { adj[write++] = v; last = v; }
            }
        }
        ptr[n] = write;

        int Degree(int v) => ptr[v + 1] - ptr[v];

        var numbered = new bool[n];
        var stamp = new int[n];
        Array.Fill(stamp, -1);
        int mark = 0;
        var queue = new List<int>(n);
        var order = new List<int>(n);
        var candidates = new List<int>();
        var lastLevel = new List<int>();

        int LevelStructure(int root, List<int> last)
        {
            queue.Clear();
            queue.Add(root);
            stamp[root] = mark;
            int levelStart = 0, levels = 0;
            while (levelStart < queue.Count)
            {
                int levelEnd = queue.Count;
                levels++;
                last.Clear();
                for (int q = levelStart; q < levelEnd; q++) last.Add(queue[q]);
                for (int q = levelStart; q < levelEnd; q++)
                {
                    int v = queue[q];
                    for (int k = ptr[v]; k < ptr[v + 1]; k++)
                    {
                        int w = adj[k];
                        if (!numbered[w] && stamp[w] != mark) { stamp[w] = mark; queue.Add(w); }
                    }
                }
                levelStart = levelEnd;
            }
            mark++;
            return levels;
        }

        var trial = new List<int>();
        for (int seed = 0; seed < n; seed++)
        {
            if (numbered[seed]) continue;
            int root = seed;
            int nlev = LevelStructure(root, lastLevel);
            while (true)
            {
                int best = lastLevel[0];
                foreach (int v in lastLevel)
                {
                    int dv = Degree(v), db = Degree(best);
                    if (dv < db || (dv == db && v < best)) best = v;
                }
                int nl = LevelStructure(best, trial);
                if (nl > nlev)
                {
                    root = best;
                    nlev = nl;
                    (lastLevel, trial) = (trial, lastLevel);
                }
                else break;
            }

            int head = order.Count;
            order.Add(root);
            numbered[root] = true;
            for (int qi = head; qi < order.Count; qi++)
            {
                int v = order[qi];
                candidates.Clear();
                for (int k = ptr[v]; k < ptr[v + 1]; k++)
                {
                    int w = adj[k];
                    if (!numbered[w]) { numbered[w] = true; candidates.Add(w); }
                }
                candidates.Sort((a, b) =>
                {
                    int c = Degree(a).CompareTo(Degree(b));
                    return c != 0 ? c : a.CompareTo(b);
                });
                order.AddRange(candidates);
            }
        }
        order.Reverse();
        return [.. order];
    }
}
