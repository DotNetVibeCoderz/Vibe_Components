using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Environment;

/// <summary>
/// Regular horizontal grid of analysis points (cell centres) at a constant elevation, used for
/// shadow masks, sun-hour maps and daylight-factor grids. Coordinates are metres in the model
/// frame (X = east, Y = north, Z = up). Cells are indexed column-major in X, row-major in Y:
/// <c>index = row * Columns + column</c>.
/// </summary>
/// <param name="Origin">Lower-left corner (minimum X, minimum Y) of the grid in metres.</param>
/// <param name="CellSize">Cell edge length in metres (&gt; 0).</param>
/// <param name="Columns">Number of cells along X.</param>
/// <param name="Rows">Number of cells along Y.</param>
/// <param name="Elevation">Elevation (Z) of the analysis points in metres, e.g. 0 for ground or 0.85 for a work plane.</param>
public sealed record AnalysisGrid(Vec2 Origin, double CellSize, int Columns, int Rows, double Elevation = 0)
{
    /// <summary>Total number of analysis points.</summary>
    public int Count => Columns * Rows;

    /// <summary>Checks the grid dimensions.</summary>
    /// <exception cref="ArgumentException">Non-positive cell size or dimensions.</exception>
    public AnalysisGrid Validate()
    {
        if (!(CellSize > 0)) throw new ArgumentException("Cell size must be positive.", nameof(CellSize));
        if (Columns <= 0 || Rows <= 0) throw new ArgumentException("Grid must have at least one column and one row.");
        return this;
    }

    /// <summary>Centre of the cell at (<paramref name="column"/>, <paramref name="row"/>) in metres.</summary>
    public Vec3 CellCenter(int column, int row) =>
        new(Origin.X + (column + 0.5) * CellSize, Origin.Y + (row + 0.5) * CellSize, Elevation);

    /// <summary>Centre of the cell with linear <paramref name="index"/> (row * Columns + column).</summary>
    public Vec3 Point(int index) => CellCenter(index % Columns, index / Columns);

    /// <summary>Grid covering <paramref name="bounds"/> with square cells of <paramref name="cellSize"/> metres.</summary>
    public static AnalysisGrid FromBounds(BoundingBox2 bounds, double cellSize, double elevation = 0)
    {
        if (bounds.IsEmpty) throw new ArgumentException("Bounds are empty.", nameof(bounds));
        if (!(cellSize > 0)) throw new ArgumentOutOfRangeException(nameof(cellSize), "Cell size must be positive.");
        int cols = Math.Max(1, (int)Math.Ceiling(bounds.Width / cellSize - 1e-9));
        int rows = Math.Max(1, (int)Math.Ceiling(bounds.Height / cellSize - 1e-9));
        return new AnalysisGrid(bounds.Min, cellSize, cols, rows, elevation);
    }
}

/// <summary>Scalar values computed on an <see cref="AnalysisGrid"/>, ready for heat-map display.</summary>
/// <param name="Grid">The grid the values belong to.</param>
/// <param name="Values">One value per cell, indexed <c>row * Columns + column</c>.</param>
/// <param name="Unit">Unit label of the values (e.g. "h", "%", "shadow").</param>
public sealed record GridResult(AnalysisGrid Grid, double[] Values, string Unit)
{
    /// <summary>Value at (<paramref name="column"/>, <paramref name="row"/>).</summary>
    public double this[int column, int row] => Values[row * Grid.Columns + column];

    /// <summary>Smallest value.</summary>
    public double Min { get { double m = double.PositiveInfinity; foreach (var v in Values) if (v < m) m = v; return m; } }

    /// <summary>Largest value.</summary>
    public double Max { get { double m = double.NegativeInfinity; foreach (var v in Values) if (v > m) m = v; return m; } }

    /// <summary>Arithmetic mean of all values.</summary>
    public double Mean { get { double s = 0; foreach (var v in Values) s += v; return Values.Length == 0 ? 0 : s / Values.Length; } }

    /// <summary>Fraction (0…1) of cells whose value satisfies <paramref name="predicate"/>.</summary>
    public double FractionWhere(Func<double, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (Values.Length == 0) return 0;
        int n = 0;
        foreach (var v in Values) if (predicate(v)) n++;
        return (double)n / Values.Length;
    }
}
