using OilGas.Numerics;

namespace OilGas.Pipeline;

/// <summary>Fluid type handled by <see cref="PipelineNetwork"/>.</summary>
public enum NetworkFluid
{
    /// <summary>Incompressible liquid: flows in m³/h, Darcy–Weisbach with elevation.</summary>
    Liquid,
    /// <summary>Gas: flows in std m³/d, General flow equation (P² driving force), elevation ignored.</summary>
    Gas,
}

/// <summary>Network solution.</summary>
/// <param name="Converged">True if the nodal balance converged.</param>
/// <param name="Iterations">Newton iterations.</param>
/// <param name="NodeNames">Node names.</param>
/// <param name="NodePressuresKPa">Node pressures, kPa.</param>
/// <param name="PipeNames">Pipe names.</param>
/// <param name="PipeFlows">Pipe flows (from → to positive): m³/h for liquid, std m³/d for gas.</param>
/// <param name="NodeInjections">Net injection at each node (supply positive; equals −demand at free nodes).</param>
/// <param name="MaxImbalance">Largest nodal flow residual.</param>
public sealed record NetworkSolution(bool Converged, int Iterations, IReadOnlyList<string> NodeNames, double[] NodePressuresKPa,
    IReadOnlyList<string> PipeNames, double[] PipeFlows, double[] NodeInjections, double MaxImbalance);

/// <summary>
/// Steady-state pipeline network solved by the Newton–Raphson nodal method (Osiadacz, <i>Simulation and Analysis of Gas Networks</i>):
/// unknown pressures at free nodes, Kirchhoff flow balance residuals, analytic Jacobian, friction factors lagged per iteration.
/// At least one node must have a fixed pressure (supply/source). Demands are withdrawals (positive) at free nodes.
/// </summary>
public sealed class PipelineNetwork
{
    private readonly List<(string Name, double Elev, double? P, double Demand)> _nodes = [];
    private readonly List<(string Name, int From, int To, double LKm, double DMm, double EpsMm)> _pipes = [];

    /// <summary>Create a network.</summary>
    public PipelineNetwork(NetworkFluid fluid) => Fluid = fluid;

    /// <summary>Fluid type.</summary>
    public NetworkFluid Fluid { get; }
    /// <summary>Liquid density, kg/m³.</summary>
    public double LiquidDensity { get; set; } = 850;
    /// <summary>Liquid viscosity, cP.</summary>
    public double LiquidViscosityCP { get; set; } = 5;
    /// <summary>Gas properties.</summary>
    public GasProperties Gas { get; set; } = new();
    /// <summary>Gas flowing temperature, K.</summary>
    public double GasTemperatureK { get; set; } = 288.15;
    /// <summary>Number of nodes.</summary>
    public int NodeCount => _nodes.Count;
    /// <summary>Number of pipes.</summary>
    public int PipeCount => _pipes.Count;

    /// <summary>Add a node. Give <paramref name="fixedPressureKPa"/> for supply nodes; <paramref name="demand"/> is withdrawal (m³/h or std m³/d).</summary>
    public int AddNode(string name, double elevationM = 0, double? fixedPressureKPa = null, double demand = 0)
    {
        _nodes.Add((name, elevationM, fixedPressureKPa, demand));
        return _nodes.Count - 1;
    }

    /// <summary>Add a pipe between two nodes.</summary>
    public int AddPipe(string name, int fromNode, int toNode, double lengthKm, double innerDiameterMm, double roughnessMm = 0.045)
    {
        _pipes.Add((name, fromNode, toNode, lengthKm, innerDiameterMm, roughnessMm));
        return _pipes.Count - 1;
    }

    /// <summary>Solve the network.</summary>
    public NetworkSolution Solve(double tolerance = 1e-7, int maxIterations = 100)
    {
        int nn = _nodes.Count, np = _pipes.Count;
        var p = new double[nn];
        var idx = new int[nn]; int nf = 0;
        double pRef = 0; int nFix = 0;
        for (int i = 0; i < nn; i++) if (_nodes[i].P is double pf) { pRef += pf; nFix++; }
        if (nFix == 0) throw new InvalidOperationException("At least one fixed-pressure node is required.");
        pRef /= nFix;
        for (int i = 0; i < nn; i++)
        {
            if (_nodes[i].P is double pf) { p[i] = pf; idx[i] = -1; }
            else { p[i] = pRef * 0.95; idx[i] = nf++; }
        }
        var fr = new double[np];
        for (int k = 0; k < np; k++) fr[k] = 0.02;
        var q = new double[np]; var dq = new double[np * 2];
        double maxRes = double.MaxValue; int it;
        bool converged = false;
        for (it = 1; it <= maxIterations; it++)
        {
            for (int k = 0; k < np; k++) PipeFlow(k, p, fr[k], out q[k], out dq[2 * k], out dq[2 * k + 1]);
            var res = new double[nf];
            for (int i = 0; i < nn; i++) if (idx[i] >= 0) res[idx[i]] = -_nodes[i].Demand;
            var jac = new Matrix(System.Math.Max(nf, 1), System.Math.Max(nf, 1));
            for (int k = 0; k < np; k++)
            {
                var (_, a, b, _, _, _) = _pipes[k];
                // flow q leaves a, enters b
                if (idx[a] >= 0) { res[idx[a]] -= q[k]; jac[idx[a], idx[a]] -= dq[2 * k]; if (idx[b] >= 0) jac[idx[a], idx[b]] -= dq[2 * k + 1]; }
                if (idx[b] >= 0) { res[idx[b]] += q[k]; jac[idx[b], idx[b]] += dq[2 * k + 1]; if (idx[a] >= 0) jac[idx[b], idx[a]] += dq[2 * k]; }
            }
            maxRes = 0;
            foreach (var r in res) maxRes = System.Math.Max(maxRes, System.Math.Abs(r));
            // update friction factors from current flows
            double fChange = 0;
            for (int k = 0; k < np; k++) { double fn = Friction(k, q[k]); fChange = System.Math.Max(fChange, System.Math.Abs(fn - fr[k]) / fr[k]); fr[k] = fn; }
            double scale = 0;
            foreach (var nd in _nodes) scale = System.Math.Max(scale, System.Math.Abs(nd.Demand));
            if (maxRes < tolerance * System.Math.Max(scale, 1) && fChange < 1e-6) { converged = true; break; }
            if (nf == 0) { converged = true; break; }
            for (int i = 0; i < nf; i++) res[i] = -res[i];
            var delta = Solvers.Solve(jac, res);
            double lambda = 1;
            for (int i = 0; i < nn; i++)
                if (idx[i] >= 0 && p[i] + delta[idx[i]] <= 0) lambda = System.Math.Min(lambda, 0.5 * p[i] / -delta[idx[i]]);
            for (int i = 0; i < nn; i++) if (idx[i] >= 0) p[i] += lambda * delta[idx[i]];
        }
        for (int k = 0; k < np; k++) PipeFlow(k, p, fr[k], out q[k], out _, out _);
        var inj = new double[nn];
        for (int k = 0; k < np; k++) { inj[_pipes[k].From] += q[k]; inj[_pipes[k].To] -= q[k]; }
        var names = new string[nn]; for (int i = 0; i < nn; i++) names[i] = _nodes[i].Name;
        var pn = new string[np]; for (int k = 0; k < np; k++) pn[k] = _pipes[k].Name;
        return new NetworkSolution(converged, System.Math.Min(it, maxIterations), names, p, pn, q, inj, maxRes);
    }

    private double Friction(int k, double flow)
    {
        var (_, _, _, _, dMm, eps) = _pipes[k];
        double d = dMm / 1000;
        if (Fluid == NetworkFluid.Liquid)
        {
            double v = System.Math.Abs(flow) / 3600 / (System.Math.PI * d * d / 4);
            double re = Pipeline.Friction.Reynolds(LiquidDensity, v, d, LiquidViscosityCP * 1e-3);
            return re < 1 ? 0.02 : Pipeline.Friction.Darcy(re, eps / dMm);
        }
        double reg = GasFlowEquations.ReynoldsSi(flow, Gas.SpecificGravity, Gas.ViscosityPaS, dMm);
        return reg < 1 ? 0.02 : Pipeline.Friction.Darcy(reg, eps / dMm);
    }

    // q = c·Δ/√(|Δ| + δ): smooth version of c·sign(Δ)·√|Δ| (regularised near zero flow).
    private void PipeFlow(int k, double[] p, double f, out double q, out double dqdpFrom, out double dqdpTo)
    {
        var (_, a, b, lKm, dMm, _) = _pipes[k];
        double d = dMm / 1000;
        double delta, c, dDa, dDb, reg;
        if (Fluid == NetworkFluid.Liquid)
        {
            const double g = 9.80665;
            delta = (p[a] - p[b]) * 1000 + LiquidDensity * g * (_nodes[a].Elev - _nodes[b].Elev); // Pa
            double area = System.Math.PI * d * d / 4;
            c = area * System.Math.Sqrt(2 * d / (f * lKm * 1000 * LiquidDensity)) * 3600; // m³/h per √Pa
            dDa = 1000; dDb = -1000; reg = 1.0;
        }
        else
        {
            double pavg = GasCorrelations.AveragePressure(System.Math.Max(p[a], 1), System.Math.Max(p[b], 1));
            double z = Gas.Z(pavg, GasTemperatureK);
            delta = p[a] * p[a] - p[b] * p[b];
            c = 1.1494e-3 * (288.15 / 101.325) * System.Math.Pow(dMm, 2.5) / System.Math.Sqrt(Gas.SpecificGravity * GasTemperatureK * lKm * z * f);
            dDa = 2 * p[a]; dDb = -2 * p[b]; reg = 1.0;
        }
        double s = System.Math.Abs(delta) + reg;
        double sq = System.Math.Sqrt(s);
        q = c * delta / sq;
        double dqdD = c * (System.Math.Abs(delta) + 2 * reg) / (2 * s * sq);
        dqdpFrom = dqdD * dDa; dqdpTo = dqdD * dDb;
    }
}
