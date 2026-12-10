using OilGas.Numerics;

namespace OilGas.Geology;

/// <summary>Normal-score transform (rank → standard normal quantile) with linear back-transform between table entries.</summary>
public sealed class NormalScoreTransform
{
    private readonly double[] _values, _scores;

    public NormalScoreTransform(ReadOnlySpan<double> values)
    {
        if (values.Length == 0) throw new ArgumentException("No values.");
        _values = values.ToArray();
        Array.Sort(_values);
        int n = _values.Length;
        _scores = new double[n];
        for (int i = 0; i < n; i++) _scores[i] = InverseNormalCdf((i + 0.5) / n);
    }

    public double Forward(double value) => Interp.Linear(_values, _scores, value);

    /// <summary>Back-transform (clamped to the data min/max — no tail extrapolation).</summary>
    public double Back(double score) => Interp.Linear(_scores, _values, score);

    /// <summary>Inverse standard normal CDF (Acklam's rational approximation, |rel. error| &lt; 1.15e-9).</summary>
    public static double InverseNormalCdf(double p)
    {
        if (p <= 0) return double.NegativeInfinity;
        if (p >= 1) return double.PositiveInfinity;
        double[] a = [-3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00];
        double[] b = [-5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01];
        double[] c = [-7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00];
        double[] d = [7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00];
        const double pl = 0.02425;
        if (p < pl)
        {
            double q = System.Math.Sqrt(-2 * System.Math.Log(p));
            return (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        if (p > 1 - pl)
        {
            double q = System.Math.Sqrt(-2 * System.Math.Log(1 - p));
            return -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        double r = p - 0.5, s = r * r;
        return (((((a[0] * s + a[1]) * s + a[2]) * s + a[3]) * s + a[4]) * s + a[5]) * r / (((((b[0] * s + b[1]) * s + b[2]) * s + b[3]) * s + b[4]) * s + 1);
    }
}

/// <summary>
/// Stochastic simulation: Sequential Gaussian Simulation (SGS; Deutsch &amp; Journel, GSLIB 1998) for continuous properties
/// and Sequential Indicator Simulation (SIS) for categorical facies. Both visit targets along a random path and condition
/// on data plus previously simulated nodes (k-nearest neighbours, simple kriging).
/// </summary>
public static class GeostatisticalSimulation
{
    /// <summary>
    /// SGS at arbitrary target locations. <paramref name="normalScoreVariogram"/> must describe the normal scores
    /// (total sill ≈ 1). Returns simulated values in data units (normal-score back-transformed).
    /// </summary>
    public static double[] SequentialGaussian(IReadOnlyList<DataPoint> data, IReadOnlyList<(double X, double Y, double Z)> targets,
        VariogramModel normalScoreVariogram, int seed = 42, int maxNeighbors = 16)
    {
        if (data.Count == 0) throw new ArgumentException("SGS needs conditioning data.");
        var nst = new NormalScoreTransform(data.Select(d => d.Value).ToArray());
        var rng = new Random(seed);
        var (index, locs, vals) = Prepare(data, targets, d => nst.Forward(d.Value));
        var model = normalScoreVariogram;
        var result = new double[targets.Count];
        foreach (int t in RandomPath(targets.Count, rng))
        {
            var (x, y, z) = targets[t];
            var nb = index.Nearest(x, y, z, maxNeighbors);
            double y0;
            if (nb.Count > 0 && nb[0].Distance < 1e-9) y0 = vals[nb[0].Id];
            else
            {
                var (mean, variance) = SimpleKriging(nb, locs, vals, model, x, y, z, 0);
                y0 = mean + System.Math.Sqrt(System.Math.Max(variance, 0)) * Gaussian(rng);
            }
            result[t] = y0;
            index.Add(x, y, z); locs.Add((x, y, z)); vals.Add(y0);
        }
        for (int t = 0; t < result.Length; t++) result[t] = nst.Back(result[t]);
        return result;
    }

    /// <summary>SGS of a 2D property map.</summary>
    public static SurfaceGrid SequentialGaussian(IReadOnlyList<DataPoint> data, GridSpec spec, VariogramModel normalScoreVariogram, int seed = 42, int maxNeighbors = 16)
    {
        var targets = new List<(double, double, double)>(spec.Nx * spec.Ny);
        for (int j = 0; j < spec.Ny; j++) for (int i = 0; i < spec.Nx; i++) targets.Add((spec.OriginX + i * spec.Dx, spec.OriginY + j * spec.Dy, 0));
        return new SurfaceGrid(spec, SequentialGaussian(data, targets, normalScoreVariogram, seed, maxNeighbors), "SGS");
    }

    /// <summary>SGS of a 3D grid property (cell centres); written to <paramref name="propertyName"/> and returned.</summary>
    public static double[] SequentialGaussian(GeoGrid3D grid, string propertyName, IReadOnlyList<DataPoint> data, VariogramModel normalScoreVariogram, int seed = 42, int maxNeighbors = 16)
    {
        var v = SequentialGaussian(data, grid.CellCenters(), normalScoreVariogram, seed, maxNeighbors);
        grid.AddProperty(propertyName, v);
        return v;
    }

    /// <summary>
    /// Sequential Indicator Simulation of categories (facies codes in <see cref="DataPoint.Value"/>). For each category, the
    /// local probability is estimated by simple indicator kriging around the global proportion; order relations are fixed
    /// by clipping to [0, 1] and renormalizing; a category is drawn from the resulting CDF.
    /// </summary>
    /// <param name="indicatorVariograms">One model per category (or a single model used for all), sill ≈ p(1 − p).</param>
    public static int[] SequentialIndicator(IReadOnlyList<DataPoint> data, IReadOnlyList<(double X, double Y, double Z)> targets,
        int[] categories, IReadOnlyList<VariogramModel> indicatorVariograms, int seed = 42, int maxNeighbors = 16, double[]? globalProportions = null)
    {
        if (data.Count == 0) throw new ArgumentException("SIS needs conditioning data.");
        int nc = categories.Length;
        var prop = globalProportions ?? categories.Select(c => data.Count(d => (int)System.Math.Round(d.Value) == c) / (double)data.Count).ToArray();
        var rng = new Random(seed);
        var (index, locs, vals) = Prepare(data, targets, d => d.Value);
        var result = new int[targets.Count];
        var p = new double[nc];
        foreach (int t in RandomPath(targets.Count, rng))
        {
            var (x, y, z) = targets[t];
            var nb = index.Nearest(x, y, z, maxNeighbors);
            int code;
            if (nb.Count > 0 && nb[0].Distance < 1e-9) code = (int)System.Math.Round(vals[nb[0].Id]);
            else
            {
                double sum = 0;
                for (int c = 0; c < nc; c++)
                {
                    var model = indicatorVariograms[System.Math.Min(c, indicatorVariograms.Count - 1)];
                    var w = SimpleKrigingWeights(nb, locs, model, x, y, z);
                    double est = prop[c];
                    for (int k = 0; k < nb.Count; k++) est += w[k] * (((int)System.Math.Round(vals[nb[k].Id]) == categories[c] ? 1 : 0) - prop[c]);
                    p[c] = System.Math.Clamp(est, 0, 1);
                    sum += p[c];
                }
                if (sum <= 0) { Array.Copy(prop, p, nc); sum = prop.Sum(); }
                double u = rng.NextDouble() * sum, acc = 0;
                code = categories[^1];
                for (int c = 0; c < nc; c++) { acc += p[c]; if (u <= acc) { code = categories[c]; break; } }
            }
            result[t] = code;
            index.Add(x, y, z); locs.Add((x, y, z)); vals.Add(code);
        }
        return result;
    }

    /// <summary>SIS on a 3D grid; result stored as a property (category codes as doubles).</summary>
    public static int[] SequentialIndicator(GeoGrid3D grid, string propertyName, IReadOnlyList<DataPoint> data, int[] categories,
        IReadOnlyList<VariogramModel> indicatorVariograms, int seed = 42, int maxNeighbors = 16)
    {
        var r = SequentialIndicator(data, grid.CellCenters(), categories, indicatorVariograms, seed, maxNeighbors);
        grid.AddProperty(propertyName, r.Select(v => (double)v).ToArray());
        return r;
    }

    private static (SpatialIndex, List<(double X, double Y, double Z)>, List<double>) Prepare(IReadOnlyList<DataPoint> data,
        IReadOnlyList<(double X, double Y, double Z)> targets, Func<DataPoint, double> value)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var t in targets) { minX = System.Math.Min(minX, t.X); minY = System.Math.Min(minY, t.Y); maxX = System.Math.Max(maxX, t.X); maxY = System.Math.Max(maxY, t.Y); }
        var index = SpatialIndex.Build(data, minX, minY, maxX, maxY, targets.Count);
        var locs = data.Select(d => (d.X, d.Y, d.Z)).ToList();
        var vals = data.Select(value).ToList();
        return (index, locs, vals);
    }

    private static int[] RandomPath(int n, Random rng)
    {
        var path = Enumerable.Range(0, n).ToArray();
        rng.Shuffle(path);
        return path;
    }

    private static double[] SimpleKrigingWeights(List<(int Id, double Distance)> nb, List<(double X, double Y, double Z)> locs, VariogramModel m, double x, double y, double z)
    {
        int n = nb.Count;
        if (n == 0) return Array.Empty<double>();
        var a = new Matrix(n, n);
        var b = new double[n];
        for (int i = 0; i < n; i++)
        {
            var pi = locs[nb[i].Id];
            for (int j = i; j < n; j++)
            {
                var pj = locs[nb[j].Id];
                double c = m.Covariance(pi.X - pj.X, pi.Y - pj.Y, pi.Z - pj.Z);
                a[i, j] = c; a[j, i] = c;
            }
            a[i, i] += 1e-8 * m.TotalSill;
            b[i] = m.Covariance(pi.X - x, pi.Y - y, pi.Z - z);
        }
        return Solvers.Solve(a, b);
    }

    private static (double Mean, double Variance) SimpleKriging(List<(int Id, double Distance)> nb, List<(double X, double Y, double Z)> locs, List<double> vals,
        VariogramModel m, double x, double y, double z, double globalMean)
    {
        if (nb.Count == 0) return (globalMean, m.TotalSill);
        var w = SimpleKrigingWeights(nb, locs, m, x, y, z);
        double mean = globalMean, var = m.TotalSill;
        for (int i = 0; i < nb.Count; i++)
        {
            var pi = locs[nb[i].Id];
            mean += w[i] * (vals[nb[i].Id] - globalMean);
            var -= w[i] * m.Covariance(pi.X - x, pi.Y - y, pi.Z - z);
        }
        return (mean, var);
    }

    private static double Gaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return System.Math.Sqrt(-2 * System.Math.Log(u1)) * System.Math.Cos(2 * System.Math.PI * u2);
    }
}
