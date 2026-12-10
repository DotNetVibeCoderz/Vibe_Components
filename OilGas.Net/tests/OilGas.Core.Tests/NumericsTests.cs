using OilGas.Numerics;

namespace OilGas.Core.Tests;

public class NumericsTests
{
    [Fact]
    public void Lu_solves_linear_system()
    {
        var a = new Matrix(new double[,] { { 4, -2, 1 }, { -2, 4, -2 }, { 1, -2, 4 } });
        var x = Solvers.Solve(a, [11, -16, 17]);
        Assert.Equal(1, x[0], 9);
        Assert.Equal(-2, x[1], 9);
        Assert.Equal(3, x[2], 9);
        Assert.Equal(36, LU.Decompose(a).Determinant(), 9);
    }

    [Fact]
    public void Tridiagonal_matches_dense()
    {
        double[] a = [0, -1, -1, -1], b = [2, 2, 2, 2], c = [-1, -1, -1, 0], d = [1, 0, 0, 1];
        var x = new double[4];
        Solvers.Tridiagonal(a, b, c, d, x);
        foreach (var v in x) Assert.Equal(1, v, 9);
    }

    [Fact]
    public void Cubic_roots_are_found()
    {
        var r = Roots.Cubic(-6, 11, -6);
        Assert.Equal([1, 2, 3], r.Select(v => Math.Round(v, 9)));
        Assert.Single(Roots.Cubic(0, 1, 1));
    }

    [Fact]
    public void Brent_finds_root() => Assert.Equal(Math.Sqrt(2), Roots.Brent(x => x * x - 2, 0, 2), 10);

    [Fact]
    public void Nelder_mead_minimizes_rosenbrock()
    {
        var r = Optimize.NelderMead(p => Math.Pow(1 - p[0], 2) + 100 * Math.Pow(p[1] - p[0] * p[0], 2), [-1.2, 1], tol: 1e-14, maxIter: 20000);
        Assert.Equal(1, r.X[0], 3);
        Assert.Equal(1, r.X[1], 3);
    }

    [Fact]
    public void Levenberg_marquardt_fits_exponential_decline()
    {
        var t = Interp.Linspace(0, 36, 37);
        var q = t.Select(x => 1000 * Math.Exp(-0.05 * x)).ToArray();
        var fit = Optimize.LevenbergMarquardt((x, p) => p[0] * Math.Exp(-p[1] * x), t, q, [800, 0.1]);
        Assert.Equal(1000, fit.X[0], 3);
        Assert.Equal(0.05, fit.X[1], 6);
    }

    [Fact]
    public void Cubic_spline_reproduces_smooth_function()
    {
        var x = Interp.Linspace(0, Math.PI, 20);
        var s = new CubicSpline(x, x.Select(Math.Sin).ToArray());
        Assert.Equal(Math.Sin(1.0), s.Evaluate(1.0), 4);
    }

    [Fact]
    public void Statistics_and_probabilistic_range()
    {
        var x = Enumerable.Range(1, 101).Select(i => (double)i).ToArray();
        Assert.Equal(51, Stats.Mean(x), 9);
        var (p90, p50, p10) = Stats.ProbabilisticRange(x);
        Assert.Equal(11, p90, 9);
        Assert.Equal(51, p50, 9);
        Assert.Equal(91, p10, 9);
        var fit = Stats.LinearRegression([1, 2, 3, 4], [3, 5, 7, 9]);
        Assert.Equal(2, fit.Slope, 9);
        Assert.Equal(1, fit.RSquared, 9);
    }

    [Fact]
    public void Kalman_smooths_noise()
    {
        var rng = new Random(1);
        var noisy = Enumerable.Range(0, 500).Select(_ => 100 + (rng.NextDouble() - 0.5) * 10).ToArray();
        var smooth = KalmanFilter.Smooth(noisy, 1e-5, 4);
        Assert.True(Stats.StdDev(smooth.AsSpan(100)) < Stats.StdDev(noisy.AsSpan(100)) / 3);
    }

    [Fact]
    public void Lognormal_from_p90_p10_round_trips()
    {
        var d = LogNormalDist.FromP90P10(50, 200);
        var s = d.Sample(new Random(7), 200_000);
        var (p90, _, p10) = Stats.ProbabilisticRange(s);
        Assert.InRange(p90, 48, 52);
        Assert.InRange(p10, 192, 208);
    }

    [Fact]
    public void Simpson_integrates() => Assert.Equal(2, Interp.Simpson(Math.Sin, 0, Math.PI), 8);
}
