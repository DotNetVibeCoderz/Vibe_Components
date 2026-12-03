using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Builders;

/// <summary>Edge of a structured shell mesh.</summary>
public enum MeshEdge
{
    /// <summary>j = 0 (start of the second direction: y = 0 of a plate, base of a wall).</summary>
    Bottom,
    /// <summary>i = n₁ (end of the first direction).</summary>
    Right,
    /// <summary>j = n₂ (top of a wall).</summary>
    Top,
    /// <summary>i = 0 (start of the first direction).</summary>
    Left,
}

/// <summary>A structured grid of shells created by <see cref="ShellMesher"/>.</summary>
/// <param name="Nodes">Node names [i, j], i along the first direction (0…n₁), j along the second (0…n₂).</param>
/// <param name="Shells">Shell names [i, j] (0…n₁−1, 0…n₂−1).</param>
public sealed record ShellMesh(string[,] Nodes, string[,] Shells)
{
    /// <summary>Divisions along the first direction.</summary>
    public int Divisions1 => Nodes.GetLength(0) - 1;

    /// <summary>Divisions along the second direction.</summary>
    public int Divisions2 => Nodes.GetLength(1) - 1;

    /// <summary>All shell names.</summary>
    public IEnumerable<string> AllShells => Shells.Cast<string>();

    /// <summary>All node names.</summary>
    public IEnumerable<string> AllNodes => Nodes.Cast<string>();

    /// <summary>Nodes on one edge, corners included.</summary>
    public IReadOnlyList<string> EdgeNodes(MeshEdge edge)
    {
        int n1 = Divisions1, n2 = Divisions2;
        return edge switch
        {
            MeshEdge.Bottom => Enumerable.Range(0, n1 + 1).Select(i => Nodes[i, 0]).ToList(),
            MeshEdge.Top => Enumerable.Range(0, n1 + 1).Select(i => Nodes[i, n2]).ToList(),
            MeshEdge.Left => Enumerable.Range(0, n2 + 1).Select(j => Nodes[0, j]).ToList(),
            _ => Enumerable.Range(0, n2 + 1).Select(j => Nodes[n1, j]).ToList(),
        };
    }

    /// <summary>Nodes on the whole boundary (each once).</summary>
    public IReadOnlyList<string> BoundaryNodes() =>
        Enum.GetValues<MeshEdge>().SelectMany(EdgeNodes).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The node nearest to the middle of the grid.</summary>
    public string CenterNode => Nodes[Divisions1 / 2, Divisions2 / 2];
}

/// <summary>Structured quadrilateral meshes of rectangular plates and walls for <see cref="ShellElement"/>s.</summary>
public static class ShellMesher
{
    /// <summary>
    /// Horizontal rectangular plate (slab) of <paramref name="lx"/> × <paramref name="ly"/> metres in the XY plane at
    /// <paramref name="origin"/>, with <paramref name="nx"/> × <paramref name="ny"/> shells whose local z points up (+Z).
    /// Nodes are named "{prefix}N{i}_{j}", shells "{prefix}S{i}_{j}".
    /// </summary>
    public static ShellMesh RectangularPlate(StructuralModel model, string prefix, double lx, double ly, int nx, int ny,
        string material, double thickness, Vec3? origin = null)
    {
        var o = origin ?? Vec3.Zero;
        return Grid(model, prefix, nx, ny, material, thickness, (i, j) => o + new Vec3(lx * i / nx, ly * j / ny, 0));
    }

    /// <summary>
    /// Vertical rectangular wall from <paramref name="start"/> to <paramref name="end"/> (base line) up to
    /// <paramref name="height"/> metres, with <paramref name="nAlong"/> × <paramref name="nUp"/> shells. Local x runs
    /// along the wall, local y up, local z = x × y (the wall normal).
    /// </summary>
    public static ShellMesh Wall(StructuralModel model, string prefix, Vec3 start, Vec3 end, double height, int nAlong, int nUp,
        string material, double thickness) =>
        Grid(model, prefix, nAlong, nUp, material, thickness, (i, j) => Vec3.Lerp(start, end, (double)i / nAlong) + new Vec3(0, 0, height * j / nUp));

    private static ShellMesh Grid(StructuralModel model, string prefix, int n1, int n2, string material, double thickness, Func<int, int, Vec3> position)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentOutOfRangeException.ThrowIfLessThan(n1, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(n2, 1);
        var nodes = new string[n1 + 1, n2 + 1];
        for (int j = 0; j <= n2; j++)
            for (int i = 0; i <= n1; i++)
            {
                string name = $"{prefix}N{i}_{j}";
                if (!model.HasNode(name))
                {
                    var p = position(i, j);
                    model.AddNode(name, p.X, p.Y, p.Z);
                }
                nodes[i, j] = name;
            }
        var shells = new string[n1, n2];
        for (int j = 0; j < n2; j++)
            for (int i = 0; i < n1; i++)
            {
                string name = $"{prefix}S{i}_{j}";
                model.AddShell(name, nodes[i, j], nodes[i + 1, j], nodes[i + 1, j + 1], nodes[i, j + 1], material, thickness);
                shells[i, j] = name;
            }
        return new ShellMesh(nodes, shells);
    }
}
