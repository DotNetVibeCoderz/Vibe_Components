namespace CivilEngineering.Transport.Network;

/// <summary>Origin–destination demand.</summary>
/// <param name="Origin">Origin node.</param>
/// <param name="Destination">Destination node.</param>
/// <param name="Flow">Demand in veh/h.</param>
public readonly record struct OdDemand(int Origin, int Destination, double Flow);

/// <summary>Assignment result.</summary>
/// <param name="LinkFlows">Flow per link in veh/h.</param>
/// <param name="LinkTimes">Travel time per link in s at the assigned flows.</param>
/// <param name="Iterations">Iterations performed.</param>
/// <param name="RelativeGap">Final relative gap (Σx·t − Σy·t)/Σx·t (0 for all-or-nothing).</param>
/// <param name="GapHistory">Relative gap per iteration (convergence chart).</param>
public sealed record AssignmentResult(double[] LinkFlows, double[] LinkTimes, int Iterations, double RelativeGap, IReadOnlyList<double> GapHistory)
{
    /// <summary>Total system travel time Σ xₐ tₐ in vehicle-hours per hour.</summary>
    public double TotalTravelTime { get { double s = 0; for (int i = 0; i < LinkFlows.Length; i++) s += LinkFlows[i] * LinkTimes[i]; return s / 3600; } }
}

/// <summary>
/// Static traffic assignment: all-or-nothing, and user equilibrium by the Frank–Wolfe algorithm
/// (LeBlanc, Morlok &amp; Pierskalla 1975) minimising the Beckmann objective with BPR link costs.
/// </summary>
public static class TrafficAssignment
{
    /// <summary>All-or-nothing loading on shortest paths for <paramref name="linkCosts"/> (default: free-flow times).</summary>
    public static AssignmentResult AllOrNothing(RoadNetwork network, IReadOnlyList<OdDemand> demand, double[]? linkCosts = null)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(demand);
        var cost = linkCosts ?? network.FreeFlowTimes();
        var flows = Load(network, demand, cost);
        return new AssignmentResult(flows, Times(network, flows), 1, 0, []);
    }

    /// <summary>
    /// Frank–Wolfe user equilibrium. Stops when the relative gap falls below <paramref name="gapTolerance"/>
    /// or after <paramref name="maxIterations"/>; the step size comes from a bisection line search.
    /// </summary>
    public static AssignmentResult FrankWolfe(RoadNetwork network, IReadOnlyList<OdDemand> demand, int maxIterations = 500, double gapTolerance = 1e-5)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(demand);
        if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations));
        var links = network.Links;
        int m = links.Count;
        var x = Load(network, demand, network.FreeFlowTimes());
        var history = new List<double>();
        double gap = double.PositiveInfinity;
        int it = 0;
        var t = Times(network, x);
        while (it < maxIterations)
        {
            it++;
            var y = Load(network, demand, t);
            double tx = 0, ty = 0;
            for (int a = 0; a < m; a++) { tx += x[a] * t[a]; ty += y[a] * t[a]; }
            gap = tx > 0 ? (tx - ty) / tx : 0;
            history.Add(gap);
            if (gap < gapTolerance) break;

            // Line search: root of Σ (y − x)·t(x + λ(y − x)) on [0, 1].
            double lo = 0, hi = 1;
            double Deriv(double l)
            {
                double s = 0;
                for (int a = 0; a < m; a++) { double d = y[a] - x[a]; if (d != 0) s += d * links[a].TravelTime(x[a] + l * d); }
                return s;
            }
            double lam;
            if (Deriv(1) <= 0) lam = 1;
            else
            {
                for (int k = 0; k < 60; k++) { double mid = 0.5 * (lo + hi); if (Deriv(mid) > 0) hi = mid; else lo = mid; }
                lam = 0.5 * (lo + hi);
            }
            for (int a = 0; a < m; a++) x[a] += lam * (y[a] - x[a]);
            t = Times(network, x);
        }
        return new AssignmentResult(x, t, it, gap, history);
    }

    /// <summary>Beckmann objective Σ ∫₀^{xₐ} tₐ(w) dw (veh·s/h) of a flow vector.</summary>
    public static double BeckmannObjective(RoadNetwork network, double[] flows)
    {
        ArgumentNullException.ThrowIfNull(network);
        double s = 0;
        for (int a = 0; a < flows.Length; a++) s += network.Links[a].TravelTimeIntegral(flows[a]);
        return s;
    }

    private static double[] Times(RoadNetwork network, double[] flows)
    {
        var t = new double[flows.Length];
        for (int a = 0; a < t.Length; a++) t[a] = network.Links[a].TravelTime(flows[a]);
        return t;
    }

    private static double[] Load(RoadNetwork network, IReadOnlyList<OdDemand> demand, double[] cost)
    {
        var flows = new double[network.Links.Count];
        var byOrigin = new Dictionary<int, List<OdDemand>>();
        foreach (var d in demand)
        {
            if (d.Flow < 0) throw new ArgumentException("Demand must be non-negative.", nameof(demand));
            if ((uint)d.Origin >= (uint)network.Nodes.Count || (uint)d.Destination >= (uint)network.Nodes.Count) throw new ArgumentException("Demand references an unknown node.", nameof(demand));
            if (d.Flow == 0 || d.Origin == d.Destination) continue;
            if (!byOrigin.TryGetValue(d.Origin, out var list)) byOrigin[d.Origin] = list = [];
            list.Add(d);
        }
        foreach (var (origin, list) in byOrigin)
        {
            var (pred, dist) = network.Tree(origin, cost);
            foreach (var d in list)
            {
                if (double.IsPositiveInfinity(dist[d.Destination])) throw new InvalidOperationException($"Destination {d.Destination} is unreachable from {origin}.");
                int n = d.Destination;
                while (n != origin) { int li = pred[n]; flows[li] += d.Flow; n = network.Links[li].From; }
            }
        }
        return flows;
    }
}
