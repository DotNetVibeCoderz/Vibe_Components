using CivilEngineering.GIS.Raster;

namespace CivilEngineering.GIS.RemoteSensing;

/// <summary>One class of a threshold classification: values in [<paramref name="Min"/>, <paramref name="Max"/>) get <paramref name="Value"/>.</summary>
/// <param name="Name">Class label (e.g. "Dense vegetation").</param>
/// <param name="Min">Inclusive lower bound.</param>
/// <param name="Max">Exclusive upper bound.</param>
/// <param name="Value">Output class code.</param>
public sealed record ClassRange(string Name, double Min, double Max, int Value);

/// <summary>Per-class summary of a classification.</summary>
/// <param name="Name">Class label.</param>
/// <param name="Value">Class code.</param>
/// <param name="CellCount">Number of cells in the class.</param>
/// <param name="Area">Area in CRS units² (m² for projected grids).</param>
/// <param name="Fraction">Share of classified cells (0–1).</param>
public sealed record ClassSummary(string Name, int Value, long CellCount, double Area, double Fraction);

/// <summary>A classified raster with its class statistics.</summary>
/// <param name="Classes">Class codes per cell (NoData where no class matched or the input was NoData).</param>
/// <param name="Summary">Area per class.</param>
public sealed record ClassificationResult(RasterGrid Classes, IReadOnlyList<ClassSummary> Summary);

/// <summary>
/// Spectral indices and threshold classification for multispectral imagery (e.g. Sentinel-2, Landsat 8/9
/// surface reflectance bands loaded as <see cref="RasterGrid"/>s of identical geometry).
/// </summary>
public static class SpectralIndices
{
    /// <summary>Generic normalised difference (a − b) / (a + b), in [−1, 1]; NoData where a + b = 0.</summary>
    public static RasterGrid NormalizedDifference(RasterGrid a, RasterGrid b)
    {
        float nd = a.NoData;
        return RasterGrid.Combine(a, b, (x, y) =>
        {
            float s = x + y;
            return s == 0 ? nd : (x - y) / s;
        });
    }

    /// <summary>
    /// Normalised Difference Vegetation Index NDVI = (NIR − Red)/(NIR + Red) (Rouse et al. 1974).
    /// Sentinel-2: NIR = B8, Red = B4; Landsat 8/9: NIR = B5, Red = B4.
    /// </summary>
    public static RasterGrid Ndvi(RasterGrid nir, RasterGrid red) => NormalizedDifference(nir, red);

    /// <summary>
    /// Normalised Difference Water Index NDWI = (Green − NIR)/(Green + NIR) (McFeeters 1996); open water is typically &gt; 0.
    /// Sentinel-2: Green = B3, NIR = B8.
    /// </summary>
    public static RasterGrid Ndwi(RasterGrid green, RasterGrid nir) => NormalizedDifference(green, nir);

    /// <summary>
    /// Modified NDWI = (Green − SWIR)/(Green + SWIR) (Xu 2006), better at suppressing built-up areas.
    /// Sentinel-2: SWIR = B11 (resample to 10 m first).
    /// </summary>
    public static RasterGrid Mndwi(RasterGrid green, RasterGrid swir) => NormalizedDifference(green, swir);

    /// <summary>
    /// Soil-Adjusted Vegetation Index SAVI = (1 + L)(NIR − Red)/(NIR + Red + L) (Huete 1988), L = 0.5 by default.
    /// </summary>
    public static RasterGrid Savi(RasterGrid nir, RasterGrid red, double l = 0.5)
    {
        float nd = nir.NoData;
        float lf = (float)l;
        return RasterGrid.Combine(nir, red, (n, r) =>
        {
            float d = n + r + lf;
            return d == 0 ? nd : (1 + lf) * (n - r) / d;
        });
    }

    /// <summary>Standard NDVI classes (water/bare/sparse/moderate/dense), useful for land-cover summaries.</summary>
    public static IReadOnlyList<ClassRange> DefaultNdviClasses { get; } =
    [
        new("Water / non-vegetated", -1.0, 0.0, 1),
        new("Bare soil / built-up", 0.0, 0.2, 2),
        new("Sparse vegetation", 0.2, 0.4, 3),
        new("Moderate vegetation", 0.4, 0.6, 4),
        new("Dense vegetation", 0.6, 1.000001, 5),
    ];

    /// <summary>
    /// Threshold (density-slice) classification. The first matching range wins; unmatched cells become NoData.
    /// </summary>
    public static ClassificationResult Classify(RasterGrid grid, IReadOnlyList<ClassRange> classes)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(classes);
        if (classes.Count == 0) throw new ArgumentException("At least one class is required.", nameof(classes));
        var output = grid.CreateLike(noData: -9999f);
        var counts = new long[classes.Count];
        for (int i = 0; i < grid.Data.Length; i++)
        {
            float v = grid.Data[i];
            if (grid.IsNoData(v)) continue;
            for (int k = 0; k < classes.Count; k++)
            {
                var cr = classes[k];
                if (v >= cr.Min && v < cr.Max)
                {
                    output.Data[i] = cr.Value;
                    counts[k]++;
                    break;
                }
            }
        }
        long total = counts.Sum();
        var summary = new ClassSummary[classes.Count];
        for (int k = 0; k < classes.Count; k++)
            summary[k] = new ClassSummary(classes[k].Name, classes[k].Value, counts[k], counts[k] * grid.CellArea, total > 0 ? (double)counts[k] / total : 0);
        return new ClassificationResult(output, summary);
    }

    /// <summary>Binary threshold: 1 where value ≥ <paramref name="threshold"/> (or ≤ when <paramref name="above"/> is false), else 0.</summary>
    public static RasterGrid Threshold(RasterGrid grid, double threshold, bool above = true)
    {
        ArgumentNullException.ThrowIfNull(grid);
        return grid.Map(v => (above ? v >= threshold : v <= threshold) ? 1f : 0f);
    }
}
