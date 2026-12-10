namespace OilGas.Process;

/// <summary>Base class for steady-state unit operations. Units read their inlet streams and write their outlet streams.</summary>
public abstract class UnitOperation
{
    private readonly List<MaterialStream> _inlets = [];
    private readonly List<MaterialStream> _outlets = [];

    /// <summary>Create a named unit.</summary>
    protected UnitOperation(string name) => Name = name;

    /// <summary>Unit tag.</summary>
    public string Name { get; }
    /// <summary>Inlet ports.</summary>
    public IReadOnlyList<MaterialStream> Inlets => _inlets;
    /// <summary>Outlet ports.</summary>
    public IReadOnlyList<MaterialStream> Outlets => _outlets;
    /// <summary>Heat duty added to the process (positive = heating), kW.</summary>
    public double DutyKW { get; protected set; }
    /// <summary>Shaft power (positive = consumed, negative = produced), kW.</summary>
    public double PowerKW { get; protected set; }

    /// <summary>Connect an inlet stream.</summary>
    protected void AddInlet(MaterialStream s) => _inlets.Add(s);
    /// <summary>Connect an outlet stream.</summary>
    protected void AddOutlet(MaterialStream s) => _outlets.Add(s);

    /// <summary>Compute outlet streams from inlet streams.</summary>
    public abstract void Calculate();

    /// <summary>Key results of the last calculation as name/value pairs (for reports and UIs).</summary>
    public virtual IReadOnlyList<KeyValuePair<string, double>> Report() =>
        [new("Duty [kW]", DutyKW), new("Power [kW]", PowerKW)];

    /// <summary>Sum of inlet component flows into <paramref name="total"/>; returns total enthalpy flow (kJ/h).</summary>
    protected double SumInlets(Span<double> total)
    {
        total.Clear();
        double h = 0;
        foreach (var s in _inlets)
        {
            var f = s.MolarFlows;
            for (int i = 0; i < total.Length; i++) total[i] += f[i];
            h += s.TotalMolarFlow * s.MolarEnthalpy;
        }
        return h;
    }

    /// <inheritdoc />
    public override string ToString() => $"{GetType().Name} {Name}";
}

/// <summary>Tear-stream convergence method.</summary>
public enum TearMethod
{
    /// <summary>Direct (successive) substitution.</summary>
    SuccessiveSubstitution,
    /// <summary>Bounded Wegstein acceleration (q ∈ [−5, 0]).</summary>
    Wegstein,
}

/// <summary>Outcome of a flowsheet solve.</summary>
/// <param name="Converged">True when the tear-stream error fell below tolerance.</param>
/// <param name="Iterations">Number of recycle iterations performed.</param>
/// <param name="FinalError">Final maximum relative tear-stream error.</param>
/// <param name="CalculationOrder">Unit names in sequential calculation order.</param>
/// <param name="TearStreams">Names of the streams torn to break recycles.</param>
/// <param name="ErrorHistory">Error per iteration.</param>
public sealed record FlowsheetResult(bool Converged, int Iterations, double FinalError,
    IReadOnlyList<string> CalculationOrder, IReadOnlyList<string> TearStreams, IReadOnlyList<double> ErrorHistory);

/// <summary>
/// Sequential-modular steady-state flowsheet. Units are ordered by a depth-first topological sort of the
/// unit→stream→unit graph; streams on back edges become tear streams, converged by successive substitution
/// or Wegstein acceleration (Wegstein, 1958; Westerberg et al., <i>Process Flowsheeting</i>, 1979).
/// </summary>
public sealed class Flowsheet
{
    private readonly List<UnitOperation> _units = [];
    private readonly List<MaterialStream> _streams = [];

    /// <summary>Create an empty flowsheet.</summary>
    public Flowsheet(string name = "Flowsheet") => Name = name;

    /// <summary>Flowsheet name.</summary>
    public string Name { get; }
    /// <summary>Units in insertion order.</summary>
    public IReadOnlyList<UnitOperation> Units => _units;
    /// <summary>All streams referenced by units (plus any added explicitly).</summary>
    public IReadOnlyList<MaterialStream> Streams => _streams;
    /// <summary>Recycle convergence method (default Wegstein).</summary>
    public TearMethod TearMethod { get; set; } = TearMethod.Wegstein;
    /// <summary>Relative convergence tolerance on tear variables.</summary>
    public double Tolerance { get; set; } = 1e-6;
    /// <summary>Maximum recycle iterations.</summary>
    public int MaxIterations { get; set; } = 200;

    /// <summary>Add a unit and register its streams.</summary>
    public T Add<T>(T unit) where T : UnitOperation
    {
        _units.Add(unit);
        foreach (var s in unit.Inlets) AddStream(s);
        foreach (var s in unit.Outlets) AddStream(s);
        return unit;
    }

    /// <summary>Register a stream (idempotent).</summary>
    public MaterialStream AddStream(MaterialStream s)
    {
        if (!_streams.Contains(s)) _streams.Add(s);
        return s;
    }

    /// <summary>Look up a stream by name.</summary>
    public MaterialStream Stream(string name)
    {
        foreach (var s in _streams) if (s.Name == name) return s;
        throw new KeyNotFoundException($"Stream '{name}' not found.");
    }

    /// <summary>Look up a unit by name.</summary>
    public UnitOperation Unit(string name)
    {
        foreach (var u in _units) if (u.Name == name) return u;
        throw new KeyNotFoundException($"Unit '{name}' not found.");
    }

    /// <summary>Determine the calculation order and tear streams (no calculation performed).</summary>
    public (IReadOnlyList<UnitOperation> Order, IReadOnlyList<MaterialStream> Tears) Analyze()
    {
        int n = _units.Count;
        var producer = new Dictionary<MaterialStream, int>(ReferenceEqualityComparer.Instance);
        for (int u = 0; u < n; u++) foreach (var s in _units[u].Outlets) producer[s] = u;
        // adjacency u -> v via streams
        var adj = new List<(int To, MaterialStream S)>[n];
        for (int u = 0; u < n; u++) adj[u] = [];
        for (int v = 0; v < n; v++)
            foreach (var s in _units[v].Inlets)
                if (producer.TryGetValue(s, out int u)) adj[u].Add((v, s));

        var state = new int[n];
        var post = new List<int>(n);
        var tears = new List<MaterialStream>();
        void Dfs(int u)
        {
            state[u] = 1;
            foreach (var (v, s) in adj[u])
            {
                if (state[v] == 1) { if (!tears.Contains(s)) tears.Add(s); }
                else if (state[v] == 0) Dfs(v);
            }
            state[u] = 2;
            post.Add(u);
        }
        // Start from units fed only by external streams, then any remaining (pure cycles).
        for (int u = 0; u < n; u++)
        {
            bool external = true;
            foreach (var s in _units[u].Inlets) if (producer.ContainsKey(s)) { external = false; break; }
            if (external && state[u] == 0) Dfs(u);
        }
        for (int u = 0; u < n; u++) if (state[u] == 0) Dfs(u);
        var order = new List<UnitOperation>(n);
        for (int i = post.Count - 1; i >= 0; i--) order.Add(_units[post[i]]);
        return (order, tears);
    }

    /// <summary>Solve the flowsheet: sequential calculation with recycle (tear-stream) convergence.</summary>
    public FlowsheetResult Solve()
    {
        var (order, tears) = Analyze();
        var orderNames = new List<string>(order.Count);
        foreach (var u in order) orderNames.Add(u.Name);
        var tearNames = new List<string>(tears.Count);
        foreach (var t in tears) tearNames.Add(t.Name);
        var history = new List<double>();

        if (tears.Count == 0)
        {
            foreach (var u in order) u.Calculate();
            return new FlowsheetResult(true, 1, 0, orderNames, tearNames, history);
        }

        int nc = tears[0].Components.Count;
        int nv = tears.Count * (nc + 2);
        var x = new double[nv]; var g = new double[nv];
        var xPrev = new double[nv]; var gPrev = new double[nv];
        Pack(tears, x, nc);
        double err = double.MaxValue;
        int it;
        for (it = 1; it <= MaxIterations; it++)
        {
            Unpack(tears, x, nc);
            foreach (var u in order) u.Calculate();
            Pack(tears, g, nc);
            err = 0;
            for (int i = 0; i < nv; i++)
            {
                double scale = System.Math.Max(System.Math.Abs(x[i]), 1e-2);
                err = System.Math.Max(err, System.Math.Abs(g[i] - x[i]) / scale);
            }
            history.Add(err);
            if (err < Tolerance) break;

            for (int i = 0; i < nv; i++)
            {
                double xn = g[i];
                if (TearMethod == TearMethod.Wegstein && it >= 3)
                {
                    double dx = x[i] - xPrev[i];
                    if (System.Math.Abs(dx) > 1e-12)
                    {
                        double s = (g[i] - gPrev[i]) / dx;
                        double q = s / (s - 1);
                        if (!double.IsFinite(q)) q = 0;
                        q = System.Math.Clamp(q, -5, 0);
                        xn = q * x[i] + (1 - q) * g[i];
                    }
                }
                xPrev[i] = x[i]; gPrev[i] = g[i];
                x[i] = xn;
            }
            // keep flows non-negative
            for (int t = 0; t < tears.Count; t++)
                for (int c = 0; c < nc; c++) { int k = t * (nc + 2) + c; if (x[k] < 0) x[k] = 0; }
        }
        // On exit every stream holds the values of the last sequential pass (consistent with the converged tears).
        return new FlowsheetResult(err < Tolerance, System.Math.Min(it, MaxIterations), err, orderNames, tearNames, history);
    }

    private static void Pack(IReadOnlyList<MaterialStream> tears, double[] v, int nc)
    {
        for (int t = 0; t < tears.Count; t++)
        {
            int o = t * (nc + 2);
            tears[t].MolarFlows.CopyTo(v.AsSpan(o, nc));
            v[o + nc] = tears[t].TemperatureK;
            v[o + nc + 1] = tears[t].PressureKPa;
        }
    }

    private static void Unpack(IReadOnlyList<MaterialStream> tears, double[] v, int nc)
    {
        for (int t = 0; t < tears.Count; t++)
        {
            int o = t * (nc + 2);
            tears[t].SetFlows(v.AsSpan(o, nc));
            tears[t].TemperatureK = v[o + nc];
            tears[t].PressureKPa = v[o + nc + 1];
            tears[t].FlashPT();
        }
    }

    /// <summary>Overall mass balance: (total feed mass, total product mass) in kg/h over boundary streams.</summary>
    public (double InKgPerH, double OutKgPerH) MassBalance()
    {
        var consumed = new HashSet<MaterialStream>(ReferenceEqualityComparer.Instance);
        var produced = new HashSet<MaterialStream>(ReferenceEqualityComparer.Instance);
        foreach (var u in _units) { foreach (var s in u.Inlets) consumed.Add(s); foreach (var s in u.Outlets) produced.Add(s); }
        double mi = 0, mo = 0;
        foreach (var s in _streams)
        {
            if (consumed.Contains(s) && !produced.Contains(s)) mi += s.MassFlowKgPerH;
            if (produced.Contains(s) && !consumed.Contains(s)) mo += s.MassFlowKgPerH;
        }
        return (mi, mo);
    }

    /// <summary>Snapshots of all streams.</summary>
    public IReadOnlyList<StreamSnapshot> StreamTable()
    {
        var list = new List<StreamSnapshot>(_streams.Count);
        foreach (var s in _streams) list.Add(s.Snapshot());
        return list;
    }
}
