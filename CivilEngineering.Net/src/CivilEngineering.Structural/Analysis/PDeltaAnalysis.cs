using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Analysis;

/// <summary>Options of the P-Delta iteration.</summary>
/// <param name="Tolerance">Convergence when ‖Δu‖ / ‖u‖ falls below this value.</param>
/// <param name="MaxIterations">Iteration limit.</param>
public sealed record PDeltaOptions(double Tolerance = 1e-8, int MaxIterations = 50);

/// <summary>Result of a P-Delta analysis.</summary>
/// <param name="Result">Second-order result (displacements, end forces and diagrams include P-Δ and P-δ effects).</param>
/// <param name="FirstOrder">First-order (linear) result of the same loads.</param>
/// <param name="Iterations">Iterations performed.</param>
/// <param name="Converged">True when the tolerance was met.</param>
public sealed record PDeltaResult(StaticResult Result, StaticResult FirstOrder, int Iterations, bool Converged)
{
    /// <summary>Ratio of the largest second-order to first-order nodal displacement (≈ B2 amplifier, AISC 360-16 App. 8).</summary>
    public double AmplificationFactor
    {
        get
        {
            double a = Result.MaxDisplacement().Value, b = FirstOrder.MaxDisplacement().Value;
            return b > 0 ? a / b : 1;
        }
    }
}

/// <summary>
/// Second-order elastic analysis by geometric-stiffness iteration: K = Kₑ + K_g(N), where the axial forces N
/// come from the previous iterate (McGuire, Gallagher &amp; Ziemian, Matrix Structural Analysis, ch. 9;
/// the direct-analysis requirement of AISC 360-16 C2 / SNI 1729:2020 C2). Each iteration reuses the
/// sparse factorisation machinery; loss of positive definiteness is reported as elastic buckling.
/// Note that a second-order analysis is not superposable, so it runs per combination.
/// </summary>
public static class PDeltaAnalysis
{
    /// <summary>Runs P-Delta for a combination of the model (by name).</summary>
    public static PDeltaResult Run(StructuralModel model, string combinationOrCase, PDeltaOptions? options = null, AnalysisOptions? analysis = null)
    {
        var combo = model.Combinations.FirstOrDefault(c => c.Name == combinationOrCase);
        if (combo is null)
        {
            if (model.FindLoadCase(combinationOrCase) is null)
                throw new KeyNotFoundException($"No combination or load case named '{combinationOrCase}'.");
            combo = LoadCombination.Create(combinationOrCase, (combinationOrCase, 1.0));
        }
        return Run(model, combo, options, analysis);
    }

    /// <summary>Runs P-Delta for an arbitrary combination.</summary>
    public static PDeltaResult Run(StructuralModel model, LoadCombination combination, PDeltaOptions? options = null, AnalysisOptions? analysis = null)
    {
        options ??= new PDeltaOptions();
        analysis ??= AnalysisOptions.Default;
        var cm = CompiledModel.Compile(model, analysis);
        var lv = new LoadVector(cm.NodeCount, cm.Members.Length);
        foreach (var (name, f) in combination.Factors)
        {
            var lc = model.FindLoadCase(name) ?? throw new KeyNotFoundException($"Load case '{name}' does not exist.");
            lv.AddScaled(cm.BuildLoadCase(lc), f);
        }

        StaticResult firstOrder;
        double[] u;
        using (var sys = StiffnessSystem.Build(cm, analysis))
        {
            u = sys.Solve([lv])[0];
            firstOrder = sys.Recover(combination.Name, lv, u);
        }
        var current = firstOrder;
        int it = 0;
        bool converged = false;
        while (it < options.MaxIterations)
        {
            it++;
            var axial = AxialForces(current, cm);
            using var sys = StiffnessSystem.Build(cm, analysis, axial);
            var uNew = sys.Solve([lv])[0];
            double du = 0, un = 0;
            for (int i = 0; i < u.Length; i++) { du += (uNew[i] - u[i]) * (uNew[i] - u[i]); un += uNew[i] * uNew[i]; }
            u = uNew;
            current = sys.Recover(combination.Name, lv, u);
            if (un == 0 || Math.Sqrt(du / un) < options.Tolerance) { converged = true; break; }
        }
        return new PDeltaResult(current, firstOrder, it, converged);
    }

    private static double[] AxialForces(StaticResult r, CompiledModel cm)
    {
        var n = new double[cm.Members.Length];
        var ef = r.RawEndForces;
        for (int m = 0; m < n.Length; m++) n[m] = 0.5 * (ef[m * 12 + 6] - ef[m * 12]);
        return n;
    }
}
