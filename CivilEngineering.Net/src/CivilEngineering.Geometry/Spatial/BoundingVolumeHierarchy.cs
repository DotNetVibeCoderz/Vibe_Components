using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Geometry.Spatial;

/// <summary>
/// Static AABB tree over arbitrary items (median split on the longest axis). Turns all-pairs
/// overlap tests (clash detection, spatial joins) from O(n²) into roughly O(n log n).
/// </summary>
public sealed class BoundingVolumeHierarchy<T>
{
    private readonly Node? _root;
    private readonly (T Item, BoundingBox3 Box)[] _items;

    public int Count => _items.Length;

    public BoundingVolumeHierarchy(IEnumerable<(T Item, BoundingBox3 Box)> items, int leafSize = 4)
    {
        _items = [.. items];
        if (_items.Length > 0) _root = Build(0, _items.Length, leafSize);
    }

    private Node Build(int lo, int hi, int leafSize)
    {
        var box = BoundingBox3.Empty;
        for (int i = lo; i < hi; i++) box = box.Union(_items[i].Box);
        if (hi - lo <= leafSize) return new Node(box, lo, hi, null, null);

        var size = box.Size;
        int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        Array.Sort(_items, lo, hi - lo, Comparer<(T, BoundingBox3 Box)>.Create((a, b) => a.Box.Center[axis].CompareTo(b.Box.Center[axis])));
        int mid = (lo + hi) >>> 1;
        return new Node(box, lo, hi, Build(lo, mid, leafSize), Build(mid, hi, leafSize));
    }

    /// <summary>Items whose boxes intersect <paramref name="query"/>.</summary>
    public IEnumerable<T> Query(BoundingBox3 query)
    {
        if (_root is null) yield break;
        var stack = new Stack<Node>();
        stack.Push(_root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (!n.Box.Intersects(query)) continue;
            if (n.Left is null)
            {
                for (int i = n.Start; i < n.End; i++)
                    if (_items[i].Box.Intersects(query)) yield return _items[i].Item;
            }
            else
            {
                stack.Push(n.Left);
                stack.Push(n.Right!);
            }
        }
    }

    /// <summary>All distinct pairs of items whose boxes overlap (self-join).</summary>
    public IEnumerable<(T A, T B)> OverlappingPairs()
    {
        for (int i = 0; i < _items.Length; i++)
        {
            var (item, box) = _items[i];
            foreach (int j in QueryIndices(box))
                if (j > i) yield return (item, _items[j].Item);
        }
    }

    private IEnumerable<int> QueryIndices(BoundingBox3 query)
    {
        if (_root is null) yield break;
        var stack = new Stack<Node>();
        stack.Push(_root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (!n.Box.Intersects(query)) continue;
            if (n.Left is null)
            {
                for (int i = n.Start; i < n.End; i++)
                    if (_items[i].Box.Intersects(query)) yield return i;
            }
            else
            {
                stack.Push(n.Left);
                stack.Push(n.Right!);
            }
        }
    }

    private sealed record Node(BoundingBox3 Box, int Start, int End, Node? Left, Node? Right);
}
