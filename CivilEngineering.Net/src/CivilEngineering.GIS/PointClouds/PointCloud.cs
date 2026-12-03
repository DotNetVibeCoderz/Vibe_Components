using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.GIS.PointClouds;

/// <summary>ASPRS LAS 1.2–1.4 standard classification codes (ASPRS LAS Specification, Table 4.9).</summary>
public static class LasClass
{
    /// <summary>Created, never classified.</summary>
    public const byte NeverClassified = 0;
    /// <summary>Unclassified.</summary>
    public const byte Unclassified = 1;
    /// <summary>Ground.</summary>
    public const byte Ground = 2;
    /// <summary>Low vegetation.</summary>
    public const byte LowVegetation = 3;
    /// <summary>Medium vegetation.</summary>
    public const byte MediumVegetation = 4;
    /// <summary>High vegetation.</summary>
    public const byte HighVegetation = 5;
    /// <summary>Building.</summary>
    public const byte Building = 6;
    /// <summary>Low point (noise).</summary>
    public const byte LowPoint = 7;
    /// <summary>Water.</summary>
    public const byte Water = 9;
}

/// <summary>
/// A LiDAR / photogrammetric point cloud stored as structure-of-arrays. Positions are in CRS units
/// (metres for projected data). Optional attributes are null when absent.
/// </summary>
public sealed class PointCloud
{
    /// <summary>Point positions.</summary>
    public Vec3[] Positions { get; }
    /// <summary>Return intensity (0–65535).</summary>
    public ushort[] Intensity { get; }
    /// <summary>ASPRS class code per point (see <see cref="LasClass"/>).</summary>
    public byte[] Classification { get; }
    /// <summary>Return number (1-based; 0 if unknown).</summary>
    public byte[] ReturnNumber { get; }
    /// <summary>Number of returns of the pulse (0 if unknown).</summary>
    public byte[] NumberOfReturns { get; }
    /// <summary>GPS time per point (LAS formats 1 and 3), or null.</summary>
    public double[]? GpsTime { get; }
    /// <summary>Colour (LAS formats 2 and 3, 16-bit per channel) as R, G, B arrays, or null.</summary>
    public (ushort[] Red, ushort[] Green, ushort[] Blue)? Colors { get; }
    /// <summary>Optional EPSG code.</summary>
    public int? Epsg { get; init; }

    /// <summary>Creates a point cloud; missing attribute arrays are created zero-filled (classification defaults to 1, unclassified).</summary>
    /// <exception cref="ArgumentException">Attribute arrays whose length differs from the positions.</exception>
    public PointCloud(Vec3[] positions, ushort[]? intensity = null, byte[]? classification = null,
        byte[]? returnNumber = null, byte[]? numberOfReturns = null, double[]? gpsTime = null,
        (ushort[] Red, ushort[] Green, ushort[] Blue)? colors = null)
    {
        Positions = positions ?? throw new ArgumentNullException(nameof(positions));
        int n = positions.Length;
        Intensity = Check(intensity, n, nameof(intensity)) ?? new ushort[n];
        if (classification is null)
        {
            classification = new byte[n];
            Array.Fill(classification, LasClass.Unclassified);
        }
        Classification = Check(classification, n, nameof(classification))!;
        ReturnNumber = Check(returnNumber, n, nameof(returnNumber)) ?? new byte[n];
        NumberOfReturns = Check(numberOfReturns, n, nameof(numberOfReturns)) ?? new byte[n];
        GpsTime = Check(gpsTime, n, nameof(gpsTime));
        if (colors is { } col)
        {
            Check(col.Red, n, nameof(colors)); Check(col.Green, n, nameof(colors)); Check(col.Blue, n, nameof(colors));
            Colors = col;
        }
    }

    private static T[]? Check<T>(T[]? a, int n, string name) =>
        a is null || a.Length == n ? a : throw new ArgumentException($"{name} has {a.Length} entries but there are {n} points.", name);

    /// <summary>Number of points.</summary>
    public int Count => Positions.Length;

    /// <summary>3D bounding box.</summary>
    public BoundingBox3 Bounds => BoundingBox3.FromPoints(Positions);

    /// <summary>A new cloud with the points at the given indices (attributes copied).</summary>
    public PointCloud Subset(IReadOnlyList<int> indices)
    {
        ArgumentNullException.ThrowIfNull(indices);
        int n = indices.Count;
        var pos = new Vec3[n];
        var inten = new ushort[n];
        var cls = new byte[n];
        var rn = new byte[n];
        var nr = new byte[n];
        var gps = GpsTime is null ? null : new double[n];
        (ushort[], ushort[], ushort[])? col = Colors is null ? null : (new ushort[n], new ushort[n], new ushort[n]);
        for (int k = 0; k < n; k++)
        {
            int i = indices[k];
            pos[k] = Positions[i]; inten[k] = Intensity[i]; cls[k] = Classification[i];
            rn[k] = ReturnNumber[i]; nr[k] = NumberOfReturns[i];
            if (gps is not null) gps[k] = GpsTime![i];
            if (col is { } c)
            {
                c.Item1[k] = Colors!.Value.Red[i]; c.Item2[k] = Colors.Value.Green[i]; c.Item3[k] = Colors.Value.Blue[i];
            }
        }
        return new PointCloud(pos, inten, cls, rn, nr, gps, col) { Epsg = Epsg };
    }

    /// <summary>Points whose classification equals one of <paramref name="classes"/>.</summary>
    public PointCloud WhereClass(params byte[] classes)
    {
        var set = new bool[256];
        foreach (byte b in classes) set[b] = true;
        var idx = new List<int>();
        for (int i = 0; i < Count; i++) if (set[Classification[i]]) idx.Add(i);
        return Subset(idx);
    }

    /// <summary>Copy with a replaced classification array.</summary>
    public PointCloud WithClassification(byte[] classification) =>
        new(Positions, Intensity, classification, ReturnNumber, NumberOfReturns, GpsTime, Colors) { Epsg = Epsg };

    /// <summary>Number of points per class code (index = class).</summary>
    public int[] ClassHistogram()
    {
        var h = new int[256];
        foreach (byte b in Classification) h[b]++;
        return h;
    }
}
