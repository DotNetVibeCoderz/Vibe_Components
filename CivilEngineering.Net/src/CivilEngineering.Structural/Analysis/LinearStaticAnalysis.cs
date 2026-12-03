using CivilEngineering.Rust.Native;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Analysis;

/// <summary>Results of a linear static analysis: one <see cref="StaticResult"/> per load case and per combination.</summary>
public sealed class AnalysisResults
{
    internal AnalysisResults(StructuralModel model, IReadOnlyDictionary<string, StaticResult> cases, IReadOnlyDictionary<string, StaticResult> combos,
        IReadOnlyList<string> autoRestrained, string solver, int equations, long profile)
    {
        Model = model; LoadCases = cases; Combinations = combos; AutoRestrainedDofs = autoRestrained;
        Solver = solver; EquationCount = equations; FactorProfile = profile;
    }

    /// <summary>The analysed model.</summary>
    public StructuralModel Model { get; }

    /// <summary>Results per load case.</summary>
    public IReadOnlyDictionary<string, StaticResult> LoadCases { get; }

    /// <summary>Results per combination.</summary>
    public IReadOnlyDictionary<string, StaticResult> Combinations { get; }

    /// <summary>DOFs restrained automatically because nothing gave them stiffness ("node:DOF").</summary>
    public IReadOnlyList<string> AutoRestrainedDofs { get; }

    /// <summary>Solver description, e.g. "native (cenet_native 0.1.0)" or "managed".</summary>
    public string Solver { get; }

    /// <summary>Number of equations (free DOFs).</summary>
    public int EquationCount { get; }

    /// <summary>Stored entries of the skyline Cholesky factor after RCM reordering.</summary>
    public long FactorProfile { get; }

    /// <summary>Case or combination result by name.</summary>
    public StaticResult this[string name] =>
        LoadCases.TryGetValue(name, out var r) ? r
        : Combinations.TryGetValue(name, out var c) ? c
        : throw new KeyNotFoundException($"No load case or combination named '{name}'.");

    /// <summary>All results: cases first, then combinations.</summary>
    public IEnumerable<StaticResult> All => LoadCases.Values.Concat(Combinations.Values);

    /// <summary>
    /// Envelope over the named results; by default all strength combinations (or all load cases when the
    /// model has no combinations).
    /// </summary>
    public ResultEnvelope Envelope(IEnumerable<string>? names = null)
    {
        IEnumerable<StaticResult> set = names is null
            ? (Combinations.Count > 0
                ? Combinations.Values.Where(r => Model.Combinations.First(c => c.Name == r.Name).Kind == CombinationKind.Strength)
                : LoadCases.Values)
            : names.Select(n => this[n]);
        return new ResultEnvelope(set.ToList());
    }
}

/// <summary>First-order linear elastic static analysis of a <see cref="StructuralModel"/>.</summary>
public static class LinearStaticAnalysis
{
    /// <summary>
    /// Assembles the sparse stiffness matrix, factorises it once (reverse Cuthill–McKee + skyline Cholesky,
    /// Rust when available) and solves every load case; combinations are superposed from the case results.
    /// </summary>
    /// <exception cref="StructuralInstabilityException">The structure is a mechanism; the message names the node and DOF.</exception>
    public static AnalysisResults Run(StructuralModel model, AnalysisOptions? options = null)
    {
        options ??= AnalysisOptions.Default;
        var cm = CompiledModel.Compile(model, options);
        using var sys = StiffnessSystem.Build(cm, options);
        var cases = model.LoadCases;
        var vectors = cases.Select(cm.BuildLoadCase).ToList();
        var u = sys.Solve(vectors);
        var caseResults = new Dictionary<string, StaticResult>(StringComparer.Ordinal);
        for (int i = 0; i < cases.Count; i++) caseResults[cases[i].Name] = sys.Recover(cases[i].Name, vectors[i], u[i]);
        var comboResults = new Dictionary<string, StaticResult>(StringComparer.Ordinal);
        foreach (var combo in model.Combinations)
            comboResults[combo.Name] = StaticResult.Combine(combo.Name, combo.Factors.Select(kv => (caseResults[kv.Key], kv.Value)));
        string solver = sys.Factor.IsNative ? $"native ({NativeKernels.NativeVersion})" : "managed";
        return new AnalysisResults(model, caseResults, comboResults, sys.AutoRestrainedDescriptions(), solver, sys.EquationCount, sys.Factor.ProfileSize);
    }

    /// <summary>Runs a linear static analysis (shorthand for <see cref="Run"/>).</summary>
    public static AnalysisResults Analyze(this StructuralModel model, AnalysisOptions? options = null) => Run(model, options);
}

/// <summary>Maximum/minimum envelope over several static results.</summary>
public sealed class ResultEnvelope
{
    private readonly IReadOnlyList<StaticResult> _results;

    internal ResultEnvelope(IReadOnlyList<StaticResult> results)
    {
        if (results.Count == 0) throw new ArgumentException("An envelope needs at least one result.");
        _results = results;
        var cm = results[0].Compiled;
        int n = cm.DofCount;
        MaxDisplacement = new double[n]; MinDisplacement = new double[n];
        Array.Fill(MaxDisplacement, double.NegativeInfinity); Array.Fill(MinDisplacement, double.PositiveInfinity);
        foreach (var r in results)
        {
            var u = r.DisplacementVector();
            for (int i = 0; i < n; i++)
            {
                MaxDisplacement[i] = Math.Max(MaxDisplacement[i], u[i]);
                MinDisplacement[i] = Math.Min(MinDisplacement[i], u[i]);
            }
        }
    }

    /// <summary>Names of the enveloped results.</summary>
    public IEnumerable<string> Names => _results.Select(r => r.Name);

    /// <summary>Maximum of each displacement DOF (6 per node).</summary>
    public double[] MaxDisplacement { get; }

    /// <summary>Minimum of each displacement DOF (6 per node).</summary>
    public double[] MinDisplacement { get; }

    /// <summary>Max/min reaction components at a node, with the governing result names.</summary>
    public IReadOnlyList<(Dof Dof, double Max, string MaxBy, double Min, string MinBy)> Reaction(string node)
    {
        var list = new List<(Dof, double, string, double, string)>();
        for (int d = 0; d < 6; d++)
        {
            double max = double.NegativeInfinity, min = double.PositiveInfinity;
            string maxBy = "", minBy = "";
            foreach (var r in _results)
            {
                var re = r.Reaction(node);
                double v = d < 3 ? re.Force[d] : re.Moment[d - 3];
                if (v > max) { max = v; maxBy = r.Name; }
                if (v < min) { min = v; minBy = r.Name; }
            }
            list.Add(((Dof)d, max, maxBy, min, minBy));
        }
        return list;
    }

    /// <summary>Envelope of the internal forces of a member at equally spaced stations.</summary>
    public MemberEnvelope Member(string member, int stations = 21)
    {
        var diagrams = _results.Select(r => r.Diagram(member, stations, includeLoadPoints: false)).ToList();
        int n = diagrams[0].X.Length;
        var max = new double[6][]; var min = new double[6][];
        for (int c = 0; c < 6; c++)
        {
            max[c] = new double[n]; min[c] = new double[n];
            Array.Fill(max[c], double.NegativeInfinity); Array.Fill(min[c], double.PositiveInfinity);
            foreach (var d in diagrams)
            {
                var v = d.Values((ForceComponent)c);
                for (int i = 0; i < n; i++) { max[c][i] = Math.Max(max[c][i], v[i]); min[c][i] = Math.Min(min[c][i], v[i]); }
            }
        }
        return new MemberEnvelope(member, diagrams[0].X, max, min);
    }
}

/// <summary>Envelope diagram of one member.</summary>
public sealed record MemberEnvelope(string Member, double[] X, double[][] MaxValues, double[][] MinValues)
{
    /// <summary>Maximum values of a component along the member.</summary>
    public double[] Max(ForceComponent c) => MaxValues[(int)c];

    /// <summary>Minimum values of a component along the member.</summary>
    public double[] Min(ForceComponent c) => MinValues[(int)c];

    /// <summary>Largest absolute value of a component.</summary>
    public double MaxAbs(ForceComponent c) => Math.Max(Max(c).Max(), -Min(c).Min());
}
