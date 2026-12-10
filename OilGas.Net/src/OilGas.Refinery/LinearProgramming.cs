namespace OilGas.Refinery;

/// <summary>Constraint sense.</summary>
public enum ConstraintType
{
    /// <summary>a·x ≤ b.</summary>
    LessOrEqual,
    /// <summary>a·x = b.</summary>
    Equal,
    /// <summary>a·x ≥ b.</summary>
    GreaterOrEqual,
}

/// <summary>LP solution status.</summary>
public enum LpStatus
{
    /// <summary>Optimal solution found.</summary>
    Optimal,
    /// <summary>No feasible point.</summary>
    Infeasible,
    /// <summary>Objective unbounded.</summary>
    Unbounded,
    /// <summary>Iteration limit reached.</summary>
    IterationLimit,
}

/// <summary>LP solution.</summary>
/// <param name="Status">Solver status.</param>
/// <param name="ObjectiveValue">Objective at the solution (in the user's max/min sense).</param>
/// <param name="X">Decision variables.</param>
/// <param name="ShadowPrices">Marginal objective change per unit increase of each constraint RHS.</param>
/// <param name="Slacks">b − a·x for each constraint (≥ 0 for ≤ rows when feasible).</param>
/// <param name="Iterations">Simplex pivots performed (both phases).</param>
public sealed record LpSolution(LpStatus Status, double ObjectiveValue, double[] X, double[] ShadowPrices, double[] Slacks, int Iterations);

/// <summary>
/// Linear program max/min cᵀx subject to rows aᵢ·x {≤,=,≥} bᵢ and x ≥ 0, solved by a dense two-phase tableau simplex
/// (Dantzig pricing, switching to Bland's anti-cycling rule after degenerate stalls). Suitable for small/medium planning models.
/// </summary>
public sealed class LinearProgram
{
    private readonly List<(double[] A, ConstraintType Type, double B, string Name)> _rows = [];

    /// <summary>Create an LP with <paramref name="variables"/> non-negative variables.</summary>
    public LinearProgram(int variables, bool maximize = true)
    {
        Variables = variables; Maximize = maximize;
        Objective = new double[variables];
    }

    /// <summary>Number of decision variables.</summary>
    public int Variables { get; }
    /// <summary>True to maximise, false to minimise.</summary>
    public bool Maximize { get; }
    /// <summary>Objective coefficients (mutable).</summary>
    public double[] Objective { get; }
    /// <summary>Number of constraints.</summary>
    public int Constraints => _rows.Count;
    /// <summary>Constraint names in order.</summary>
    public IEnumerable<string> ConstraintNames { get { foreach (var r in _rows) yield return r.Name; } }

    /// <summary>Add a constraint row; returns its index.</summary>
    public int AddConstraint(double[] coefficients, ConstraintType type, double rhs, string? name = null)
    {
        if (coefficients.Length != Variables) throw new ArgumentException("Coefficient count must equal the number of variables.");
        _rows.Add(((double[])coefficients.Clone(), type, rhs, name ?? $"c{_rows.Count}"));
        return _rows.Count - 1;
    }

    /// <summary>Add an upper bound x_j ≤ ub as a constraint row.</summary>
    public int AddUpperBound(int variable, double upperBound, string? name = null)
    {
        var a = new double[Variables]; a[variable] = 1;
        return AddConstraint(a, ConstraintType.LessOrEqual, upperBound, name ?? $"ub{variable}");
    }

    /// <summary>Solve with the two-phase simplex method.</summary>
    public LpSolution Solve(int maxIterations = 50_000)
    {
        const double eps = 1e-9;
        int m = _rows.Count, n = Variables;
        // column layout: [0,n) decision, then one slack/surplus per inequality row, then one artificial per ≥/= row
        var flipped = new bool[m];
        var types = new ConstraintType[m];
        int nSlack = 0, nArt = 0;
        for (int i = 0; i < m; i++)
        {
            var (_, t, b, _) = _rows[i];
            flipped[i] = b < 0;
            types[i] = flipped[i] ? t switch { ConstraintType.LessOrEqual => ConstraintType.GreaterOrEqual, ConstraintType.GreaterOrEqual => ConstraintType.LessOrEqual, _ => t } : t;
            if (types[i] != ConstraintType.Equal) nSlack++;
            if (types[i] != ConstraintType.LessOrEqual) nArt++;
        }
        int cols = n + nSlack + nArt, w = cols + 1;
        var T = new double[(m + 1) * w];
        var basis = new int[m];
        var marker = new int[m];          // column whose reduced cost gives the row dual
        var isArt = new bool[cols];
        int sc = n, ac = n + nSlack;
        for (int i = 0; i < m; i++)
        {
            var (a, _, b, _) = _rows[i];
            double sgn = flipped[i] ? -1 : 1;
            for (int j = 0; j < n; j++) T[i * w + j] = sgn * a[j];
            T[i * w + cols] = sgn * b;
            switch (types[i])
            {
                case ConstraintType.LessOrEqual:
                    T[i * w + sc] = 1; basis[i] = sc; marker[i] = sc; sc++; break;
                case ConstraintType.GreaterOrEqual:
                    T[i * w + sc] = -1; sc++;
                    T[i * w + ac] = 1; basis[i] = ac; marker[i] = ac; isArt[ac] = true; ac++; break;
                default:
                    T[i * w + ac] = 1; basis[i] = ac; marker[i] = ac; isArt[ac] = true; ac++; break;
            }
        }
        int iters = 0;
        int obj = m * w;
        // Phase 1: minimise sum of artificials
        if (nArt > 0)
        {
            Array.Clear(T, obj, w);
            for (int j = 0; j < cols; j++) if (isArt[j]) T[obj + j] = 1;
            for (int i = 0; i < m; i++)
                if (isArt[basis[i]])
                    for (int j = 0; j <= cols; j++) T[obj + j] -= T[i * w + j];
            var st = Iterate(T, basis, m, cols, w, null, ref iters, maxIterations);
            if (st == LpStatus.IterationLimit) return Fail(st, n, m, iters);
            if (-T[obj + cols] > 1e-7 * (1 + MaxAbsRhs(T, m, w, cols))) return Fail(LpStatus.Infeasible, n, m, iters);
            // drive remaining (zero-level) artificials out of the basis
            for (int i = 0; i < m; i++)
            {
                if (!isArt[basis[i]]) continue;
                for (int j = 0; j < cols; j++)
                    if (!isArt[j] && System.Math.Abs(T[i * w + j]) > eps) { Pivot(T, basis, m, w, cols, i, j); break; }
            }
        }
        // Phase 2: original objective (minimisation form)
        var c = new double[cols];
        for (int j = 0; j < n; j++) c[j] = Maximize ? -Objective[j] : Objective[j];
        Array.Clear(T, obj, w);
        for (int j = 0; j < cols; j++) T[obj + j] = c[j];
        for (int i = 0; i < m; i++)
        {
            double cb = c[basis[i]];
            if (cb == 0) continue;
            for (int j = 0; j <= cols; j++) T[obj + j] -= cb * T[i * w + j];
        }
        var st2 = Iterate(T, basis, m, cols, w, isArt, ref iters, maxIterations);
        if (st2 != LpStatus.Optimal) return Fail(st2, n, m, iters);

        var x = new double[n];
        for (int i = 0; i < m; i++) if (basis[i] < n) x[basis[i]] = T[i * w + cols];
        double z = 0;
        for (int j = 0; j < n; j++) z += Objective[j] * x[j];
        var duals = new double[m]; var slacks = new double[m];
        for (int i = 0; i < m; i++)
        {
            double yMin = -T[obj + marker[i]];        // dual of the (possibly flipped) row in min form
            double y = flipped[i] ? -yMin : yMin;
            duals[i] = Maximize ? -y : y;
            var (a, _, b, _) = _rows[i];
            double ax = 0;
            for (int j = 0; j < n; j++) ax += a[j] * x[j];
            slacks[i] = b - ax;
        }
        return new LpSolution(LpStatus.Optimal, z, x, duals, slacks, iters);
    }

    private static double MaxAbsRhs(double[] t, int m, int w, int cols)
    {
        double mx = 0;
        for (int i = 0; i < m; i++) mx = System.Math.Max(mx, System.Math.Abs(t[i * w + cols]));
        return mx;
    }

    private LpSolution Fail(LpStatus s, int n, int m, int it) => new(s, double.NaN, new double[n], new double[m], new double[m], it);

    private static LpStatus Iterate(double[] t, int[] basis, int m, int cols, int w, bool[]? forbidden, ref int iters, int maxIter)
    {
        const double eps = 1e-9;
        int obj = m * w;
        int stall = 0; double lastObj = double.NaN;
        while (true)
        {
            if (iters >= maxIter) return LpStatus.IterationLimit;
            bool bland = stall > 50;
            int enter = -1; double best = -eps;
            for (int j = 0; j < cols; j++)
            {
                if (forbidden is not null && forbidden[j]) continue;
                double d = t[obj + j];
                if (d < best) { best = d; enter = j; if (bland) break; }
            }
            if (enter < 0) return LpStatus.Optimal;
            int leave = -1; double ratio = double.PositiveInfinity;
            for (int i = 0; i < m; i++)
            {
                double a = t[i * w + enter];
                if (a <= eps) continue;
                double r = t[i * w + cols] / a;
                if (r < ratio - 1e-12 || (System.Math.Abs(r - ratio) <= 1e-12 && leave >= 0 && basis[i] < basis[leave]))
                { ratio = r; leave = i; }
            }
            if (leave < 0) return LpStatus.Unbounded;
            Pivot(t, basis, m, w, cols, leave, enter);
            iters++;
            double o = t[obj + cols];
            if (o == lastObj) stall++; else { stall = 0; lastObj = o; }
        }
    }

    private static void Pivot(double[] t, int[] basis, int m, int w, int cols, int row, int col)
    {
        int r0 = row * w;
        double p = t[r0 + col];
        for (int j = 0; j <= cols; j++) t[r0 + j] /= p;
        for (int i = 0; i <= m; i++)
        {
            if (i == row) continue;
            int ri = i * w;
            double f = t[ri + col];
            if (f == 0) continue;
            for (int j = 0; j <= cols; j++) t[ri + j] -= f * t[r0 + j];
        }
        basis[row] = col;
    }
}
