using OilGas.Numerics;

namespace OilGas.Exploration;

/// <summary>
/// A regular 3D seismic cube stored in one contiguous <c>float[]</c> with layout [inline][crossline][sample]
/// (index = (i·nXl + j)·nS + k), so each trace is a contiguous span.
/// </summary>
public sealed class SeismicVolume
{
    public SeismicVolume(int inlineCount, int crosslineCount, int sampleCount, float[]? data = null)
    {
        if (inlineCount <= 0 || crosslineCount <= 0 || sampleCount <= 0) throw new ArgumentOutOfRangeException(nameof(inlineCount), "Dimensions must be positive.");
        InlineCount = inlineCount; CrosslineCount = crosslineCount; SampleCount = sampleCount;
        long len = (long)inlineCount * crosslineCount * sampleCount;
        if (data != null && data.LongLength != len) throw new ArgumentException($"Data length {data.LongLength} != {len}.");
        Data = data ?? new float[len];
        Inlines = Enumerable.Range(1, inlineCount).ToArray();
        Crosslines = Enumerable.Range(1, crosslineCount).ToArray();
    }

    public int InlineCount { get; }
    public int CrosslineCount { get; }
    public int SampleCount { get; }
    /// <summary>Inline numbers for each inline index.</summary>
    public int[] Inlines { get; }
    /// <summary>Crossline numbers for each crossline index.</summary>
    public int[] Crosslines { get; }
    public double SampleIntervalMs { get; set; } = 4;
    public double StartTimeMs { get; set; }
    public float[] Data { get; }
    /// <summary>IL/XL ↔ world-coordinate transform (optional).</summary>
    public SurveyGeometry? Geometry { get; set; }

    public float this[int i, int j, int k]
    {
        get => Data[((long)i * CrosslineCount + j) * SampleCount + k];
        set => Data[((long)i * CrosslineCount + j) * SampleCount + k] = value;
    }

    public double TimeOfSample(int k) => StartTimeMs + k * SampleIntervalMs;
    public int TraceCount => InlineCount * CrosslineCount;

    /// <summary>Trace at inline index i, crossline index j (contiguous span over the data).</summary>
    public Span<float> Trace(int i, int j) => Data.AsSpan((int)(((long)i * CrosslineCount + j) * SampleCount), SampleCount);

    public int IndexOfInline(int inlineNumber) => Array.IndexOf(Inlines, inlineNumber);
    public int IndexOfCrossline(int crosslineNumber) => Array.IndexOf(Crosslines, crosslineNumber);

    /// <summary>Inline section [crossline][sample] (copy).</summary>
    public float[] InlineSlice(int i) => Data.AsSpan(i * CrosslineCount * SampleCount, CrosslineCount * SampleCount).ToArray();

    /// <summary>Crossline section [inline][sample] (copy).</summary>
    public float[] CrosslineSlice(int j)
    {
        var r = new float[InlineCount * SampleCount];
        for (int i = 0; i < InlineCount; i++) Trace(i, j).CopyTo(r.AsSpan(i * SampleCount, SampleCount));
        return r;
    }

    /// <summary>Time slice [inline][crossline] at sample k (copy).</summary>
    public float[] TimeSlice(int k)
    {
        var r = new float[InlineCount * CrosslineCount];
        for (int t = 0; t < r.Length; t++) r[t] = Data[(long)t * SampleCount + k];
        return r;
    }

    /// <summary>Global min, max and RMS amplitude.</summary>
    public (float Min, float Max, double Rms) Statistics()
    {
        var span = Data.AsSpan();
        float min = System.Numerics.Tensors.TensorPrimitives.Min(span);
        float max = System.Numerics.Tensors.TensorPrimitives.Max(span);
        double ss = System.Numerics.Tensors.TensorPrimitives.SumOfSquares(span);
        return (min, max, System.Math.Sqrt(ss / span.Length));
    }

    /// <summary>Amplitude at a robust percentile of |a| (useful for display clipping).</summary>
    public double AbsPercentile(double p, int maxSamples = 200_000)
    {
        int stride = System.Math.Max(1, Data.Length / maxSamples);
        var s = new List<double>(Data.Length / stride + 1);
        for (int i = 0; i < Data.Length; i += stride) s.Add(System.Math.Abs(Data[i]));
        return Stats.Percentile(s.ToArray(), p);
    }
}

/// <summary>
/// Survey geometry: affine transform between inline/crossline numbers and world coordinates
/// X = X0 + a·(IL − IL0) + b·(XL − XL0), Y = Y0 + c·(IL − IL0) + d·(XL − XL0).
/// </summary>
public sealed record SurveyGeometry(double OriginX, double OriginY, double OriginInline, double OriginCrossline,
    double DxPerInline, double DxPerCrossline, double DyPerInline, double DyPerCrossline)
{
    /// <summary>
    /// Build from an origin, the inline azimuth (degrees clockwise from grid north of the direction in which crossline numbers
    /// increase along a line) and bin sizes. Inline numbers increase toward azimuth + 90° (right-handed) or −90° (left-handed).
    /// </summary>
    public static SurveyGeometry FromParameters(double originX, double originY, int originInline, int originCrossline,
        double inlineAzimuthDeg, double inlineSpacing, double crosslineSpacing, bool leftHanded = false)
    {
        double t = inlineAzimuthDeg * System.Math.PI / 180;
        double t2 = t + (leftHanded ? -1 : 1) * System.Math.PI / 2;
        return new SurveyGeometry(originX, originY, originInline, originCrossline,
            inlineSpacing * System.Math.Sin(t2), crosslineSpacing * System.Math.Sin(t),
            inlineSpacing * System.Math.Cos(t2), crosslineSpacing * System.Math.Cos(t));
    }

    /// <summary>Least-squares fit of the affine transform from (IL, XL, X, Y) samples (e.g. trace headers). Needs ≥ 3 non-collinear points.</summary>
    public static SurveyGeometry Fit(IReadOnlyList<(double Inline, double Crossline, double X, double Y)> points)
    {
        if (points.Count < 3) throw new ArgumentException("At least three points are required.");
        double il0 = points[0].Inline, xl0 = points[0].Crossline;
        var a = new Matrix(points.Count, 3);
        var bx = new double[points.Count]; var by = new double[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            a[i, 0] = 1; a[i, 1] = points[i].Inline - il0; a[i, 2] = points[i].Crossline - xl0;
            bx[i] = points[i].X; by[i] = points[i].Y;
        }
        var cx = Solvers.LeastSquares(a, bx);
        var cy = Solvers.LeastSquares(a, by);
        if (cx.Any(double.IsNaN) || cy.Any(double.IsNaN)) throw new InvalidOperationException("Degenerate geometry (collinear points).");
        return new SurveyGeometry(cx[0], cy[0], il0, xl0, cx[1], cx[2], cy[1], cy[2]);
    }

    public (double X, double Y) ToWorld(double inline, double crossline)
    {
        double di = inline - OriginInline, dj = crossline - OriginCrossline;
        return (OriginX + DxPerInline * di + DxPerCrossline * dj, OriginY + DyPerInline * di + DyPerCrossline * dj);
    }

    /// <summary>Inverse transform (fractional IL/XL).</summary>
    public (double Inline, double Crossline) ToGrid(double x, double y)
    {
        double det = DxPerInline * DyPerCrossline - DxPerCrossline * DyPerInline;
        if (System.Math.Abs(det) < 1e-12) throw new InvalidOperationException("Singular survey geometry.");
        double dx = x - OriginX, dy = y - OriginY;
        double di = (DyPerCrossline * dx - DxPerCrossline * dy) / det;
        double dj = (-DyPerInline * dx + DxPerInline * dy) / det;
        return (OriginInline + di, OriginCrossline + dj);
    }

    /// <summary>Distance between adjacent inlines.</summary>
    public double InlineSpacing => System.Math.Sqrt(DxPerInline * DxPerInline + DyPerInline * DyPerInline);
    /// <summary>Distance between adjacent crosslines (bin size along an inline).</summary>
    public double CrosslineSpacing => System.Math.Sqrt(DxPerCrossline * DxPerCrossline + DyPerCrossline * DyPerCrossline);
    /// <summary>Azimuth (deg from north, clockwise, 0-360) of the inline direction (increasing crossline).</summary>
    public double InlineAzimuthDeg => (System.Math.Atan2(DxPerCrossline, DyPerCrossline) * 180 / System.Math.PI + 360) % 360;
    /// <summary>True when inline numbers increase to the left of the inline direction.</summary>
    public bool IsLeftHanded => DxPerCrossline * DyPerInline - DyPerCrossline * DxPerInline > 0;
    /// <summary>Area of one bin.</summary>
    public double BinArea => System.Math.Abs(DxPerInline * DyPerCrossline - DxPerCrossline * DyPerInline);

    /// <summary>World coordinates of the four survey corners.</summary>
    public (double X, double Y)[] Corners(int ilMin, int ilMax, int xlMin, int xlMax) =>
        [ToWorld(ilMin, xlMin), ToWorld(ilMin, xlMax), ToWorld(ilMax, xlMax), ToWorld(ilMax, xlMin)];
}
