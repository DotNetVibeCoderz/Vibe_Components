using CivilEngineering.Hydrology.Runoff;

namespace CivilEngineering.Hydrology.Tests;

public class RunoffTests
{
    [Fact]
    public void Rational_HandCalculation()
    {
        // Q = 0.278·C·I·A = 0.278·0.6·50·2 = 16.68 m³/s.
        Assert.Equal(16.68, RationalMethod.PeakDischarge(0.6, 50, 2), 1e-9);
        // Weighted C: 0.9 on 1 km² (roofs/roads) and 0.3 on 3 km² (parks) -> 0.45.
        Assert.Equal(0.45, RationalMethod.WeightedCoefficient([0.9, 0.3], [1, 3]), 1e-12);
        Assert.Throws<ArgumentOutOfRangeException>(() => RationalMethod.PeakDischarge(1.2, 50, 2));
    }

    [Fact]
    public void ScsCurveNumber_ChowExample()
    {
        // Chow et al. (1988) Example 5.5.1: P = 5 in, CN = 80 -> S = 2.5 in, Q = (5 − 0.5)²/(5 + 2) = 2.893 in.
        Assert.Equal(2.893 * 25.4, ScsCurveNumber.Runoff(5 * 25.4, 80), 0.02);
        Assert.Equal(63.5, ScsCurveNumber.Retention(80), 1e-12);
        Assert.Equal(0, ScsCurveNumber.Runoff(10, 80)); // P < Ia = 12.7 mm
        Assert.Equal(100, ScsCurveNumber.Runoff(100, 100), 1e-12);
    }

    [Fact]
    public void ScsCurveNumber_MoistureAdjustmentAndComposite()
    {
        // Chow eq. 5.5.8: CN(I) = 4.2·80/(10 − 4.64) = 62.69; CN(III) = 23·80/(10 + 10.4) = 90.20.
        Assert.Equal(62.69, ScsCurveNumber.AdjustForMoisture(80, AntecedentMoisture.Dry), 0.01);
        Assert.Equal(90.20, ScsCurveNumber.AdjustForMoisture(80, AntecedentMoisture.Wet), 0.01);
        Assert.Equal(85, ScsCurveNumber.Composite([98, 72], [1, 1]), 1e-12);
    }

    [Fact]
    public void ExcessHyetograph_SumsToTotalRunoff()
    {
        double[] rain = [5, 10, 25, 30, 15, 5];
        var ex = ScsCurveNumber.ExcessHyetograph(rain, 75);
        Assert.Equal(ScsCurveNumber.Runoff(rain.Sum(), 75), ex.Sum(), 1e-9);
        Assert.Equal(0, ex[0]);
        Assert.All(ex, v => Assert.True(v >= 0));
    }

    [Fact]
    public void ScsUnitHydrograph_PeakAndVolume()
    {
        // A = 25 km², tc = 2 h, D = 0.25 h: Tp = 0.125 + 1.2 = 1.325 h, qp ≈ 0.208·25/1.325 = 3.92 m³/s/mm.
        var uh = UnitHydrographs.Scs(25, 2, 0.25);
        Assert.Equal(1.0, uh.DepthMm, 1e-9);
        Assert.Equal(0.208 * 25 / 1.325, uh.Peak, 0.25);
        Assert.Equal(1.325, uh.TimeToPeak, 0.25);
    }

    [Fact]
    public void Nakayasu_ParametersAndVolume()
    {
        // A = 100 km², L = 20 km: tg = 0.4 + 0.058·20 = 1.56 h; tr = 1.17 h; Tp = 2.496 h; T0.3 = 3.12 h;
        // Qp = 100·1/(3.6·(0.3·2.496 + 3.12)) = 7.180 m³/s/mm.
        var p = UnitHydrographs.NakayasuParameters(100, 20);
        Assert.Equal(1.56, p.Tg, 1e-12);
        Assert.Equal(2.496, p.Tp, 1e-12);
        Assert.Equal(3.12, p.T03, 1e-12);
        Assert.Equal(7.180, p.Qp, 1e-3);
        Assert.Equal(0.21 * Math.Pow(10, 0.7), UnitHydrographs.NakayasuParameters(50, 10).Tg, 1e-12);
        var uh = UnitHydrographs.Nakayasu(100, 20, 0.1);
        Assert.InRange(uh.DepthMm, 0.97, 1.03); // the Nakayasu Qp formula conserves volume to within ~2 %
        Assert.Equal(p.Qp, uh.Peak, 0.05);
        Assert.Equal(1.0, uh.Normalized().DepthMm, 1e-9);
    }

    [Fact]
    public void Convolution_HandCalculation()
    {
        var uh = new UnitHydrograph("test", 1, 1, [0, 1, 2, 1, 0]);
        var q = UnitHydrographs.Convolve(uh, [1, 2], baseflow: 0.5);
        Assert.Equal(new[] { 0.5, 1.5, 4.5, 5.5, 2.5, 0.5 }, q.Flows);
        Assert.Equal(5.5, q.Peak);
        Assert.Equal(3, q.TimeToPeak);
    }

    [Fact]
    public void Convolution_VolumeEqualsEffectiveRainTimesArea()
    {
        var uh = UnitHydrographs.Scs(40, 3, 0.5);
        double[] pe = [2, 8, 15, 6, 1];
        var q = UnitHydrographs.Convolve(uh, pe);
        Assert.Equal(pe.Sum() * 40 * 1000, q.Volume, pe.Sum() * 40 * 1000 * 1e-6);
    }
}
