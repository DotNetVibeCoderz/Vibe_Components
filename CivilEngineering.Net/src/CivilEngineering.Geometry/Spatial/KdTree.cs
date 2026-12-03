using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Geometry.Spatial;

/// <summary>
/// Static 3D KD-tree over points stored in an implicit, array-based layout (no node objects).
/// Used for point-cloud neighbourhoods, nearest sensor lookup and survey point snapping.
/// </summary>
public sealed class KdTree3
{
    private readonly Vec3[] _points;
    private readonly int[] _order;

    public int Count => _points.Length;

    public KdTree3(IReadOnlyList<Vec3> points)
    {
        _points = [.. points];
        _order = Enumerable.Range(0, _points.Length).ToArray();
        Build(0, _order.Length, 0);
    }

    public Vec3 this[int index] => _points[index];

    private void Build(int lo, int hi, int depth)
    {
        if (hi - lo <= 1) return;
        int axis = depth % 3;
        int mid = (lo + hi) >>> 1;
        // Partial sort around the median (introselect-lite via Array.Sort on the slice).
        Array.Sort(_order, lo, hi - lo, Comparer<int>.Create((a, b) => _points[a][axis].CompareTo(_points[b][axis])));
        Build(lo, mid, depth + 1);
        Build(mid + 1, hi, depth + 1);
    }

    /// <summary>Index of the nearest point (into the original list) and its distance.</summary>
    public (int Index, double Distance) Nearest(Vec3 query)
    {
        if (_points.Length == 0) throw new InvalidOperationException("Tree is empty.");
        int best = -1;
        double bestD2 = double.PositiveInfinity;
        Search(0, _order.Length, 0, query, ref best, ref bestD2);
        return (best, Math.Sqrt(bestD2));
    }

    private void Search(int lo, int hi, int depth, Vec3 q, ref int best, ref double bestD2)
    {
        if (lo >= hi) return;
        int mid = (lo + hi) >>> 1;
        int idx = _order[mid];
        double d2 = Vec3.DistanceSquared(q, _points[idx]);
        if (d2 < bestD2) { bestD2 = d2; best = idx; }
        int axis = depth % 3;
        double diff = q[axis] - _points[idx][axis];
        if (diff < 0)
        {
            Search(lo, mid, depth + 1, q, ref best, ref bestD2);
            if (diff * diff < bestD2) Search(mid + 1, hi, depth + 1, q, ref best, ref bestD2);
        }
        else
        {
            Search(mid + 1, hi, depth + 1, q, ref best, ref bestD2);
            if (diff * diff < bestD2) Search(lo, mid, depth + 1, q, ref best, ref bestD2);
        }
    }

    /// <summary>All point indices within <paramref name="radius"/> of <paramref name="query"/>.</summary>
    public List<int> RadiusSearch(Vec3 query, double radius)
    {
        var result = new List<int>();
        Radius(0, _order.Length, 0, query, radius * radius, result);
        return result;
    }

    private void Radius(int lo, int hi, int depth, Vec3 q, double r2, List<int> result)
    {
        if (lo >= hi) return;
        int mid = (lo + hi) >>> 1;
        int idx = _order[mid];
        if (Vec3.DistanceSquared(q, _points[idx]) <= r2) result.Add(idx);
        int axis = depth % 3;
        double diff = q[axis] - _points[idx][axis];
        if (diff <= 0 || diff * diff <= r2) Radius(lo, mid, depth + 1, q, r2, result);
        if (diff >= 0 || diff * diff <= r2) Radius(mid + 1, hi, depth + 1, q, r2, result);
    }

    /// <summary>The k nearest point indices, closest first.</summary>
    public IReadOnlyList<(int Index, double Distance)> KNearest(Vec3 query, int k)
    {
        var heap = new PriorityQueue<int, double>(Comparer<double>.Create((a, b) => b.CompareTo(a)));
        KNearest(0, _order.Length, 0, query, k, heap);
        var list = new List<(int, double)>(heap.Count);
        while (heap.TryDequeue(out int i, out double d2)) list.Add((i, Math.Sqrt(d2)));
        list.Reverse();
        return list;
    }

    private void KNearest(int lo, int hi, int depth, Vec3 q, int k, PriorityQueue<int, double> heap)
    {
        if (lo >= hi) return;
        int mid = (lo + hi) >>> 1;
        int idx = _order[mid];
        double d2 = Vec3.DistanceSquared(q, _points[idx]);
        if (heap.Count < k) heap.Enqueue(idx, d2);
        else if (heap.TryPeek(out _, out double worst) && d2 < worst) { heap.Dequeue(); heap.Enqueue(idx, d2); }
        int axis = depth % 3;
        double diff = q[axis] - _points[idx][axis];
        int nearLo = diff < 0 ? lo : mid + 1, nearHi = diff < 0 ? mid : hi;
        int farLo = diff < 0 ? mid + 1 : lo, farHi = diff < 0 ? hi : mid;
        KNearest(nearLo, nearHi, depth + 1, q, k, heap);
        if (heap.Count < k || (heap.TryPeek(out _, out double w) && diff * diff < w))
            KNearest(farLo, farHi, depth + 1, q, k, heap);
    }
}
