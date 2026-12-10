using OilGas.Numerics;

namespace OilGas.Geology;

/// <summary>Variogram model type.</summary>
public enum VariogramType { Spherical, Exponential, Gaussian }

/// <summary>
/// Variogram model γ(h) with nugget, partial sill and (practical) range, optional horizontal geometric anisotropy
/// (azimuth of the major axis, minor/major range ratio) and vertical anisotropy (vertical/major range ratio).
/// Exponential and Gaussian use the practical range (95% of sill reached at h = Range).
/// </summary>
public sealed record VariogramModel(VariogramType Type, double Nugget, double Sill, double Range,
    double AzimuthDeg = 0, double AnisotropyRatio = 1, double VerticalRatio = 1)
{
    /// <summary>Total sill = nugget + partial sill = C(0).</summary>
    public double TotalSill => Nugget + Sill;

    /// <summary>Anisotropy-reduced (isotropic-equivalent) lag distance.</summary>
    public double ReducedDistance(double dx, double dy, double dz = 0)
    {
        if (AnisotropyRatio == 1 && VerticalRatio == 1) return System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
        double a = AzimuthDeg * System.Math.PI / 180;
        double hMaj = dx * System.Math.Sin(a) + dy * System.Math.Cos(a);
        double hMin = (dx * System.Math.Cos(a) - dy * System.Math.Sin(a)) / AnisotropyRatio;
        double hV = dz / VerticalRatio;
        return System.Math.Sqrt(hMaj * hMaj + hMin * hMin + hV * hV);
    }

    /// <summary>Semivariance at isotropic lag h (γ(0) = 0).</summary>
    public double Gamma(double h)
    {
        if (h <= 1e-12) return 0;
        double r = h / Range;
        double s = Type switch
        {
            VariogramType.Spherical => r >= 1 ? 1 : 1.5 * r - 0.5 * r * r * r,
            VariogramType.Exponential => 1 - System.Math.Exp(-3 * r),
            VariogramType.Gaussian => 1 - System.Math.Exp(-3 * r * r),
            _ => throw new NotSupportedException(),
        };
        return Nugget + Sill * s;
    }

    /// <summary>Covariance C(h) = C(0) − γ(h).</summary>
    public double Covariance(double h) => TotalSill - Gamma(h);

    public double Covariance(double dx, double dy, double dz) => Covariance(ReducedDistance(dx, dy, dz));
}

/// <summary>Experimental (sample) semivariogram.</summary>
public sealed record ExperimentalVariogram(double[] Lag, double[] Gamma, int[] Pairs)
{
    /// <summary>
    /// Compute γ*(h) = 1/(2N(h)) Σ (z_i − z_j)² in lag bins of width <paramref name="lagSize"/> (tolerance ±lag/2).
    /// Optional directional variogram: azimuth (deg) with angular tolerance (deg). Large datasets are sub-sampled to
    /// <paramref name="maxPoints"/> (O(N²) pairs). Distances use X/Y (and Z when <paramref name="use3D"/>).
    /// </summary>
    public static ExperimentalVariogram Compute(IReadOnlyList<DataPoint> points, double lagSize, int lagCount,
        double? azimuthDeg = null, double angleToleranceDeg = 22.5, bool use3D = false, int maxPoints = 4000, int seed = 1)
    {
        var pts = points;
        if (points.Count > maxPoints)
        {
            var rng = new Random(seed);
            pts = points.OrderBy(_ => rng.Next()).Take(maxPoints).ToList();
        }
        var sum = new double[lagCount]; var dist = new double[lagCount]; var cnt = new int[lagCount];
        double az = azimuthDeg.HasValue ? azimuthDeg.Value * System.Math.PI / 180 : 0;
        double cosTol = System.Math.Cos(angleToleranceDeg * System.Math.PI / 180);
        for (int i = 0; i < pts.Count; i++)
            for (int j = i + 1; j < pts.Count; j++)
            {
                double dx = pts[j].X - pts[i].X, dy = pts[j].Y - pts[i].Y, dz = use3D ? pts[j].Z - pts[i].Z : 0;
                double h = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (h <= 0) continue;
                if (azimuthDeg.HasValue)
                {
                    double c = System.Math.Abs((dx * System.Math.Sin(az) + dy * System.Math.Cos(az)) / System.Math.Sqrt(dx * dx + dy * dy + 1e-30));
                    if (c < cosTol) continue;
                }
                int bin = (int)System.Math.Floor(h / lagSize + 0.5) - 1; // bins centred at lag·(b+1)
                if (bin < 0 || bin >= lagCount) continue;
                double d = pts[j].Value - pts[i].Value;
                sum[bin] += d * d; dist[bin] += h; cnt[bin]++;
            }
        var lags = new List<double>(); var gam = new List<double>(); var np = new List<int>();
        for (int b = 0; b < lagCount; b++)
        {
            if (cnt[b] == 0) continue;
            lags.Add(dist[b] / cnt[b]); gam.Add(sum[b] / (2.0 * cnt[b])); np.Add(cnt[b]);
        }
        return new ExperimentalVariogram(lags.ToArray(), gam.ToArray(), np.ToArray());
    }

    /// <summary>
    /// Fit a model by weighted least squares (Cressie 1985 weights N(h)/γ_model(h)²) using Nelder-Mead with bounds
    /// nugget ∈ [0, max γ], sill ∈ (0, 2·max γ], range ∈ (0, 2·max lag].
    /// </summary>
    public VariogramModel Fit(VariogramType type, bool fitNugget = true)
    {
        if (Lag.Length == 0) throw new InvalidOperationException("Empty experimental variogram.");
        double gMax = Gamma.Max(), hMax = Lag.Max();
        var lags = Lag; var gam = Gamma; var pairs = Pairs;
        double Obj(double[] p)
        {
            var m = new VariogramModel(type, fitNugget ? p[0] : 0, p[1], p[2]);
            double s = 0;
            for (int i = 0; i < lags.Length; i++)
            {
                double g = m.Gamma(lags[i]);
                double w = pairs[i] / System.Math.Max(g * g, 1e-12 * gMax * gMax + 1e-300);
                s += w * (gam[i] - g) * (gam[i] - g);
            }
            return s;
        }
        var res = Optimize.NelderMead(Obj, [fitNugget ? 0.05 * gMax : 0, 0.9 * gMax, 0.5 * hMax], [0.05 * gMax + 1e-9, 0.2 * gMax + 1e-9, 0.2 * hMax],
            lower: [0, 1e-9 * gMax + 1e-12, 1e-6 * hMax + 1e-12], upper: [fitNugget ? gMax : 0, 2 * gMax, 2 * hMax]);
        return new VariogramModel(type, fitNugget ? res.X[0] : 0, res.X[1], res.X[2]);
    }

    /// <summary>Fit all model types and return the one with the lowest unweighted residual sum of squares.</summary>
    public VariogramModel FitBest(bool fitNugget = true)
    {
        VariogramModel? best = null; double bestErr = double.MaxValue;
        foreach (var t in Enum.GetValues<VariogramType>())
        {
            var m = Fit(t, fitNugget);
            double e = 0;
            for (int i = 0; i < Lag.Length; i++) e += System.Math.Pow(Gamma[i] - m.Gamma(Lag[i]), 2);
            if (e < bestErr) { bestErr = e; best = m; }
        }
        return best!;
    }
}
