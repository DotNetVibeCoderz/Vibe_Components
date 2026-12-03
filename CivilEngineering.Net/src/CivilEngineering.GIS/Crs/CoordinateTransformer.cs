using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.GIS.Crs;

/// <summary>
/// Transforms coordinates between two coordinate reference systems via WGS 84 geographic coordinates.
/// Instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code>
/// var t = CoordinateTransformer.Create(4326, 32748);          // WGS 84 → UTM 48S (Jakarta)
/// Vec2 en = t.Transform(new Vec2(106.8272, -6.1754));         // (easting, northing) m
/// </code>
/// </example>
public sealed class CoordinateTransformer
{
    /// <summary>Source CRS.</summary>
    public CoordinateReferenceSystem Source { get; }
    /// <summary>Target CRS.</summary>
    public CoordinateReferenceSystem Target { get; }

    /// <summary>Creates a transformer between two CRS objects.</summary>
    public CoordinateTransformer(CoordinateReferenceSystem source, CoordinateReferenceSystem target)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Target = target ?? throw new ArgumentNullException(nameof(target));
    }

    /// <summary>Creates a transformer between two EPSG codes (see <see cref="CoordinateReferenceSystem.FromEpsg"/>).</summary>
    public static CoordinateTransformer Create(int sourceEpsg, int targetEpsg) =>
        new(CoordinateReferenceSystem.FromEpsg(sourceEpsg), CoordinateReferenceSystem.FromEpsg(targetEpsg));

    /// <summary>The reverse transformer.</summary>
    public CoordinateTransformer Inverse() => new(Target, Source);

    /// <summary>Transforms one coordinate (geographic: X = longitude, Y = latitude in degrees; projected: metres).</summary>
    public Vec2 Transform(Vec2 coordinate)
    {
        if (ReferenceEquals(Source, Target) || (Source.Epsg != 0 && Source.Epsg == Target.Epsg)) return coordinate;
        return Target.FromGeographic(Source.ToGeographic(coordinate));
    }

    /// <summary>Transforms one 3D coordinate; Z (height) passes through unchanged.</summary>
    public Vec3 Transform(Vec3 coordinate)
    {
        var p = Transform(coordinate.XY);
        return new Vec3(p.X, p.Y, coordinate.Z);
    }

    /// <summary>Transforms coordinates in place.</summary>
    public void TransformInPlace(Span<Vec2> coordinates)
    {
        for (int i = 0; i < coordinates.Length; i++) coordinates[i] = Transform(coordinates[i]);
    }

    /// <summary>Transforms parallel X/Y arrays in place (parallelised for large inputs).</summary>
    public void TransformInPlace(double[] x, double[] y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        if (x.Length != y.Length) throw new ArgumentException("X and Y arrays must have the same length.", nameof(y));
        if (x.Length > 20000)
        {
            Parallel.For(0, (x.Length + 4095) / 4096, block =>
            {
                int end = Math.Min(x.Length, (block + 1) * 4096);
                for (int i = block * 4096; i < end; i++)
                {
                    var p = Transform(new Vec2(x[i], y[i]));
                    x[i] = p.X; y[i] = p.Y;
                }
            });
            return;
        }
        for (int i = 0; i < x.Length; i++)
        {
            var p = Transform(new Vec2(x[i], y[i]));
            x[i] = p.X; y[i] = p.Y;
        }
    }

    /// <summary>Transforms a sequence into a new array.</summary>
    public Vec2[] Transform(IReadOnlyList<Vec2> coordinates)
    {
        var result = new Vec2[coordinates.Count];
        for (int i = 0; i < result.Length; i++) result[i] = Transform(coordinates[i]);
        return result;
    }
}
