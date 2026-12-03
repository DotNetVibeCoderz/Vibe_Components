using CivilEngineering.Hydrology.Rainfall;

namespace CivilEngineering.Hydrology.Tests;

public class RainfallTests
{
    private static readonly double[] AnnualMax = [86, 112, 95, 140, 101, 78, 123, 99, 156, 108, 91, 117, 130, 84, 104, 97, 145, 111, 89, 126];

    [Theory]
    [InlineData(0.5, 0.0)]
    [InlineData(0.975, 1.959963984540054)]
    [InlineData(0.99, 2.326347874040841)]
    [InlineData(0.001, -3.090232306167814)]
    [InlineData(1e-10, -6.361340902404056)]
    public void NormalQuantile_MatchesReferenceValues(double p, double z) =>
        // Reference quantiles: Abramowitz & Stegun Table 26.5 / R qnorm.
        Assert.Equal(z, Distributions.NormalQuantile(p), 1e-12);

    [Theory]
    [InlineData(0.0, 0.5)]
    [InlineData(1.96, 0.9750021048517795)]
    [InlineData(-1.0, 0.15865525393145707)]
    [InlineData(4.5, 0.9999966023268753)]
    public void NormalCdf_MatchesReferenceValues(double z, double p) => Assert.Equal(p, Distributions.NormalCdf(z), 1e-13);

    [Fact]
    public void GumbelReducedMeanStd_MatchTables()
    {
        // Gumbel reduced mean/std tables (Soemarto 1987; SNI 2415:2016 Table): n = 10: 0.4952 / 0.9496; n = 20: 0.5236 / 1.0628.
        var (y10, s10) = Distributions.GumbelReducedMeanAndStd(10);
        Assert.Equal(0.4952, y10, 1e-4);
        Assert.Equal(0.9496, s10, 2e-4);
        var (y20, s20) = Distributions.GumbelReducedMeanAndStd(20);
        Assert.Equal(0.5236, y20, 1e-4);
        Assert.Equal(1.0628, s20, 2e-4);
    }

    [Fact]
    public void GumbelFrequencyFactor_ChowExample()
    {
        // Chow, Maidment & Mays (1988) Example 12.3.2: K_5 = 0.719; x̄ = 0.649 in, s = 0.177 in -> x_5 = 0.776 in.
        Assert.Equal(0.719, Distributions.GumbelFrequencyFactor(5), 1e-3);
        Assert.Equal(3.137, Distributions.GumbelFrequencyFactor(100), 1e-3);
        Assert.Equal(0.776, 0.649 + Distributions.GumbelFrequencyFactor(5) * 0.177, 1e-3);
    }

    [Theory]
    [InlineData(0.0, 100, 2.326)]
    [InlineData(1.0, 100, 3.022)]
    [InlineData(-0.5, 100, 1.955)]
    [InlineData(0.5, 10, 1.323)]
    public void PearsonFrequencyFactor_WithinBulletin17BTable(double cs, double t, double k) =>
        // Interagency Advisory Committee (1982) Bulletin 17B, Appendix 3 frequency factors.
        Assert.Equal(k, Distributions.PearsonIIIFrequencyFactor(cs, t), 0.01);

    [Fact]
    public void Gumbel_DesignValuesFollowFrequencyFactor()
    {
        var r = FrequencyAnalysis.Gumbel(AnnualMax);
        var st = r.Statistics;
        var (yn, sn) = Distributions.GumbelReducedMeanAndStd(20);
        double k100 = (-Math.Log(-Math.Log(0.99)) - yn) / sn;
        var d100 = r.DesignValues.Single(d => d.ReturnPeriod == 100);
        Assert.Equal(st.Mean + k100 * st.StandardDeviation, d100.Value, 1e-9);
        Assert.Equal(d100.Value, r.ValueFor(100), 1e-6);
        // Values increase with T.
        for (int i = 1; i < r.DesignValues.Count; i++) Assert.True(r.DesignValues[i].Value > r.DesignValues[i - 1].Value);
    }

    [Fact]
    public void LogNormalAndLp3_ConsistentWithLogMoments()
    {
        var ln = FrequencyAnalysis.LogNormal(AnnualMax, [2]);
        // Median (T = 2) of a log-normal is exp(mean of ln x).
        Assert.Equal(Math.Exp(ln.LogStatistics!.Mean), ln.DesignValues[0].Value, 1e-9);
        var lp3 = FrequencyAnalysis.LogPearsonIII(AnnualMax);
        var ls = lp3.LogStatistics!;
        double k = Distributions.PearsonIIIFrequencyFactor(ls.Skewness, 50);
        Assert.Equal(Math.Pow(10, ls.Mean + k * ls.StandardDeviation), lp3.ValueFor(50), 1e-6);
        var all = FrequencyAnalysis.FitAll(AnnualMax);
        Assert.Equal(4, all.Count);
        Assert.True(all[0].KolmogorovSmirnovD <= all[^1].KolmogorovSmirnovD);
        Assert.All(all, f => Assert.True(f.PassesKolmogorovSmirnov));
        Assert.Throws<ArgumentException>(() => FrequencyAnalysis.LogNormal([10, -1, 5]));
    }

    [Fact]
    public void SampleStatistics_KnownValues()
    {
        var s = SampleStatistics.Of([2, 4, 4, 4, 5, 5, 7, 9]);
        Assert.Equal(5, s.Mean, 1e-12);
        Assert.Equal(Math.Sqrt(32.0 / 7), s.StandardDeviation, 1e-12);
        // Skewness n·Σd³/((n−1)(n−2)s³) with Σd³ = 42.
        Assert.Equal(8 * 42.0 / (7 * 6 * Math.Pow(32.0 / 7, 1.5)), s.Skewness, 1e-12);
        var pp = FrequencyAnalysis.PlottingPositions([3, 1, 2]);
        Assert.Equal(3, pp[0].Value);
        Assert.Equal(4.0, pp[0].ReturnPeriod);
    }

    [Fact]
    public void Mononobe_HandCalculation()
    {
        // I = R24/24·(24/t)^(2/3): R24 = 100 mm, t = 1 h -> 4.1667·8.3203 = 34.668 mm/h; t = 24 h -> R24/24.
        Assert.Equal(34.668, Idf.Mononobe(100, 1), 1e-3);
        Assert.Equal(100.0 / 24, Idf.Mononobe(100, 24), 1e-12);
        var table = Idf.MononobeTable(FrequencyAnalysis.Gumbel(AnnualMax).DesignValues);
        Assert.Equal(12, table.DurationsMinutes.Length);
        Assert.True(table.Intensities[0, 0] > table.Intensities[11, 0]);
        var f = Idf.MononobeHourlyFractions(5);
        Assert.Equal(1, f.Sum(), 1e-12);
        Assert.Equal(0.585, f[0], 1e-3); // (1/5)^(1/3)
    }

    [Theory]
    [InlineData(IdfFormulaType.Talbot, 5000, 40, 0)]
    [InlineData(IdfFormulaType.Ishiguro, 600, 2.5, 0)]
    [InlineData(IdfFormulaType.Sherman, 400, 0, 0.6)]
    public void IdfFit_RecoversExactCoefficients(IdfFormulaType type, double a, double b, double n)
    {
        var truth = new IdfFormula(type, a, b, n, 0);
        double[] t = [5, 10, 15, 30, 45, 60, 120, 180, 360];
        var i = t.Select(truth.Intensity).ToArray();
        var fit = Idf.Fit(type, t, i);
        Assert.Equal(a, fit.A, a * 1e-9);
        Assert.Equal(b, fit.B, 1e-9);
        Assert.Equal(n, fit.N, 1e-9);
        Assert.True(fit.RootMeanSquareError < 1e-9);
        Assert.Equal(type, Idf.FitAll(t, i)[0].Type);
    }

    [Fact]
    public void AlternatingBlock_PreservesDepthAndCentresPeak()
    {
        Func<double, double> idf = t => 5000 / (t + 40);
        var blocks = Idf.AlternatingBlock(idf, 120, 10);
        Assert.Equal(12, blocks.Count);
        Assert.Equal(idf(120) * 2, blocks.Sum(b => b.DepthMm), 1e-9);
        double peak = blocks.Max(b => b.DepthMm);
        Assert.Equal(peak, blocks[5].DepthMm);
        Assert.Equal(idf(10) * 10 / 60, peak, 1e-9);
    }

    [Fact]
    public void TimeOfConcentration_Formulas()
    {
        // Kirpich: L = 1000 m, S = 0.01 -> 0.0195·1000^0.77·0.01^-0.385 = 23.45 min;
        // same as Indonesian form (0.87·L²/(1000·S))^0.385 h with L = 1 km.
        double tc = TimeOfConcentration.Kirpich(1000, 0.01);
        Assert.Equal(23.45, tc, 0.02);
        Assert.Equal(Math.Pow(0.87 * 1 / (1000 * 0.01), 0.385) * 60, tc, 0.1);
        // Bransby-Williams: 58·L·A^-0.1·S^-0.2 (S in m/km): L = 5 km, A = 10 km², S = 5 m/km.
        Assert.Equal(58 * 5 * Math.Pow(10, -0.1) * Math.Pow(5, -0.2), TimeOfConcentration.BransbyWilliams(5, 10, 0.005), 1e-9);
        Assert.True(TimeOfConcentration.Kerby(100, 0.02, 0.4) > TimeOfConcentration.Kerby(100, 0.02, 0.02));
        Assert.True(TimeOfConcentration.ScsLag(2000, 0.02, 70) > 0);
        Assert.Equal(Math.Pow(2.0 / 3 * 3.28 * 50 * 0.02 / Math.Sqrt(0.01), 0.167) + 500 / 60.0, TimeOfConcentration.BinaMarga(50, 0.02, 0.01, 500, 1), 1e-9);
        Assert.Throws<ArgumentOutOfRangeException>(() => TimeOfConcentration.Kirpich(-1, 0.01));
    }
}
