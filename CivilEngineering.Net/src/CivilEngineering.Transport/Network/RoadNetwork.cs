using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Transport.Network;

/// <summary>Network node.</summary>
/// <param name="Id">Node index.</param>
/// <param name="Position">Coordinates in metres.</param>
/// <param name="Name">Display name.</param>
public sealed record NetworkNode(int Id, Vec2 Position, string Name);

/// <summary>Directed link with a BPR volume-delay function t = t₀[1 + α(v/c)^β] (Bureau of Public Roads, 1964).</summary>
/// <param name="Id">Link index.</param>
/// <param name="From">Tail node.</param>
/// <param name="To">Head node.</param>
/// <param name="Length">Length in metres.</param>
/// <param name="FreeFlowSpeed">Free-flow speed in km/h.</param>
/// <param name="Capacity">Practical capacity in veh/h.</param>
/// <param name="Alpha">BPR α (0.15).</param>
/// <param name="Beta">BPR β (4).</param>
public sealed record NetworkLink(int Id, int From, int To, double Length, double FreeFlowSpeed, double Capacity, double Alpha = 0.15, double Beta = 4)
{
    /// <summary>Free-flow travel time t₀ in seconds.</summary>
    public double FreeFlowTime => Length / (FreeFlowSpeed / 3.6);

    /// <summary>BPR travel time in seconds at <paramref name="flow"/> veh/h.</summary>
    public double TravelTime(double flow) => FreeFlowTime * (1 + Alpha * Math.Pow(Math.Max(0, flow) / Capacity, Beta));

    /// <summary>Integral of the BPR function from 0 to <paramref name="flow"/> (Beckmann objective term, veh·s/h).</summary>
    public double TravelTimeIntegral(double flow)
    {
        double f = Math.Max(0, flow);
        return FreeFlowTime * (f + Alpha * Capacity / (Beta + 1) * Math.Pow(f / Capacity, Beta + 1));
    }
}

/// <summary>Shortest path.</summary>
/// <param name="Nodes">Node sequence from origin to destination (empty when unreachable).</param>
/// <param name="Links">Link sequence.</param>
/// <param name="Cost">Total cost (seconds for travel-time costs); +∞ when unreachable.</param>
/// <param name="NodesVisited">Nodes settled by the search (to compare Dijkstra and A*).</param>
public sealed record PathResult(IReadOnlyList<int> Nodes, IReadOnlyList<int> Links, double Cost, int NodesVisited)
{
    /// <summary>True if a path exists.</summary>
    public bool Found => !double.IsPositiveInfinity(Cost);
}

/// <summary>Directed road graph with Dijkstra and A* shortest paths.</summary>
public sealed class RoadNetwork
{
    private readonly List<NetworkNode> _nodes = [];
    private readonly List<NetworkLink> _links = [];
    private int[]? _outStart, _outLinks;

    /// <summary>Nodes.</summary>
    public IReadOnlyList<NetworkNode> Nodes => _nodes;

    /// <summary>Links.</summary>
    public IReadOnlyList<NetworkLink> Links => _links;

    /// <summary>Adds a node at <paramref name="position"/> (m) and returns its id.</summary>
    public int AddNode(Vec2 position, string? name = null)
    {
        int id = _nodes.Count;
        _nodes.Add(new NetworkNode(id, position, name ?? $"N{id}"));
        _outStart = null;
        return id;
    }

    /// <summary>Adds a directed link; length defaults to the straight-line node distance (m).</summary>
    public int AddLink(int from, int to, double freeFlowSpeedKmh, double capacity, double? length = null, double alpha = 0.15, double beta = 4)
    {
        if ((uint)from >= (uint)_nodes.Count || (uint)to >= (uint)_nodes.Count) throw new ArgumentOutOfRangeException(nameof(from), "Unknown node.");
        if (from == to) throw new ArgumentException("Self-loops are not allowed.", nameof(to));
        double len = length ?? Vec2.Distance(_nodes[from].Position, _nodes[to].Position);
        if (!(len > 0) || !(freeFlowSpeedKmh > 0) || !(capacity > 0)) throw new ArgumentOutOfRangeException(nameof(capacity), "Length, speed and capacity must be positive.");
        int id = _links.Count;
        _links.Add(new NetworkLink(id, from, to, len, freeFlowSpeedKmh, capacity, alpha, beta));
        _outStart = null;
        return id;
    }

    /// <summary>Adds links in both directions.</summary>
    public (int Forward, int Backward) AddTwoWayLink(int a, int b, double freeFlowSpeedKmh, double capacity, double? length = null) =>
        (AddLink(a, b, freeFlowSpeedKmh, capacity, length), AddLink(b, a, freeFlowSpeedKmh, capacity, length));

    private void EnsureAdjacency()
    {
        if (_outStart is not null) return;
        int n = _nodes.Count;
        var start = new int[n + 1];
        foreach (var l in _links) start[l.From + 1]++;
        for (int i = 0; i < n; i++) start[i + 1] += start[i];
        var fill = (int[])start.Clone();
        var outs = new int[_links.Count];
        foreach (var l in _links) outs[fill[l.From]++] = l.Id;
        _outLinks = outs;
        _outStart = start;
    }

    /// <summary>Free-flow link times in seconds.</summary>
    public double[] FreeFlowTimes()
    {
        var t = new double[_links.Count];
        for (int i = 0; i < t.Length; i++) t[i] = _links[i].FreeFlowTime;
        return t;
    }

    /// <summary>Dijkstra shortest path with per-link costs (default: free-flow times in s).</summary>
    public PathResult ShortestPath(int origin, int destination, double[]? linkCosts = null) =>
        Search(origin, destination, linkCosts ?? FreeFlowTimes(), useHeuristic: false);

    /// <summary>
    /// A* shortest path on free-flow travel time with the admissible heuristic
    /// straight-line distance / maximum free-flow speed.
    /// </summary>
    public PathResult AStar(int origin, int destination) => Search(origin, destination, FreeFlowTimes(), useHeuristic: true);

    private PathResult Search(int origin, int destination, double[] cost, bool useHeuristic)
    {
        if ((uint)origin >= (uint)_nodes.Count || (uint)destination >= (uint)_nodes.Count) throw new ArgumentOutOfRangeException(nameof(origin), "Unknown node.");
        if (cost.Length != _links.Count) throw new ArgumentException("One cost per link is required.", nameof(cost));
        EnsureAdjacency();
        double vmax = 0;
        if (useHeuristic) foreach (var l in _links) vmax = Math.Max(vmax, l.FreeFlowSpeed / 3.6);
        var target = _nodes[destination].Position;
        double H(int n) => useHeuristic && vmax > 0 ? Vec2.Distance(_nodes[n].Position, target) / vmax : 0;

        int nn = _nodes.Count;
        var dist = new double[nn];
        var pred = new int[nn];
        var done = new bool[nn];
        Array.Fill(dist, double.PositiveInfinity);
        Array.Fill(pred, -1);
        dist[origin] = 0;
        var pq = new PriorityQueue<int, double>();
        pq.Enqueue(origin, H(origin));
        int visited = 0;
        while (pq.TryDequeue(out int u, out _))
        {
            if (done[u]) continue;
            done[u] = true;
            visited++;
            if (u == destination) break;
            for (int k = _outStart![u]; k < _outStart[u + 1]; k++)
            {
                int li = _outLinks![k];
                double c = cost[li];
                if (c < 0) throw new ArgumentException("Link costs must be non-negative.", nameof(cost));
                int v = _links[li].To;
                double nd = dist[u] + c;
                if (nd < dist[v]) { dist[v] = nd; pred[v] = li; pq.Enqueue(v, nd + H(v)); }
            }
        }
        if (double.IsPositiveInfinity(dist[destination])) return new PathResult([], [], double.PositiveInfinity, visited);
        var links = new List<int>();
        var nodes = new List<int> { destination };
        int x = destination;
        while (x != origin) { int li = pred[x]; links.Add(li); x = _links[li].From; nodes.Add(x); }
        links.Reverse();
        nodes.Reverse();
        return new PathResult(nodes, links, dist[destination], visited);
    }

    /// <summary>Shortest-path tree from <paramref name="origin"/>: predecessor link per node (−1 if unreached) and distances.</summary>
    internal (int[] PredLink, double[] Dist) Tree(int origin, double[] cost)
    {
        EnsureAdjacency();
        int nn = _nodes.Count;
        var dist = new double[nn];
        var pred = new int[nn];
        var done = new bool[nn];
        Array.Fill(dist, double.PositiveInfinity);
        Array.Fill(pred, -1);
        dist[origin] = 0;
        var pq = new PriorityQueue<int, double>();
        pq.Enqueue(origin, 0);
        while (pq.TryDequeue(out int u, out _))
        {
            if (done[u]) continue;
            done[u] = true;
            for (int k = _outStart![u]; k < _outStart[u + 1]; k++)
            {
                int li = _outLinks![k];
                int v = _links[li].To;
                double nd = dist[u] + cost[li];
                if (nd < dist[v]) { dist[v] = nd; pred[v] = li; pq.Enqueue(v, nd); }
            }
        }
        return (pred, dist);
    }

    /// <summary>Grid network of <paramref name="columns"/> × <paramref name="rows"/> nodes spaced <paramref name="spacing"/> m with two-way links (demo helper).</summary>
    public static RoadNetwork Grid(int columns, int rows, double spacing, double freeFlowSpeedKmh = 50, double capacity = 1800)
    {
        if (columns < 2 || rows < 2 || !(spacing > 0)) throw new ArgumentOutOfRangeException(nameof(columns));
        var net = new RoadNetwork();
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < columns; i++) net.AddNode(new Vec2(i * spacing, j * spacing));
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < columns; i++)
            {
                int id = j * columns + i;
                if (i + 1 < columns) net.AddTwoWayLink(id, id + 1, freeFlowSpeedKmh, capacity);
                if (j + 1 < rows) net.AddTwoWayLink(id, id + columns, freeFlowSpeedKmh, capacity);
            }
        return net;
    }
}
