using OilGas.Physics;

namespace OilGas.Fluids.Tests;

public class PhysicsTests
{
    [Fact]
    public void Colebrook_MatchesMoodyChartAndSatisfiesEquation()
    {
        // Moody chart: Re = 1e6, ε/D = 1e-4 → f ≈ 0.0134
        double f = Friction.Colebrook(1e6, 1e-4);
        Assert.InRange(f, 0.0131, 0.0137);
        double lhs = 1 / Math.Sqrt(f), rhs = -2 * Math.Log10(1e-4 / 3.7 + 2.51 / (1e6 * Math.Sqrt(f)));
        Assert.Equal(lhs, rhs, 9);
    }

    [Theory]
    [InlineData(1e4, 1e-3)]
    [InlineData(1e5, 1e-4)]
    [InlineData(1e7, 1e-5)]
    public void ExplicitFrictionFactors_AgreeWithColebrook(double re, double e)
    {
        double c = Friction.Colebrook(re, e);
        Assert.InRange(Friction.SwameeJain(re, e) / c, 0.98, 1.02);
        Assert.InRange(Friction.Chen(re, e) / c, 0.995, 1.005);
        Assert.InRange(Friction.Haaland(re, e) / c, 0.98, 1.02);
    }

    [Fact]
    public void Laminar_And_Reynolds()
    {
        Assert.Equal(0.064, Friction.DarcyFactor(1000, 1e-4), 12);
        // Water 62.4 lbm/ft3, 3 ft/s, 4 in, 1 cP → Re = 124*62.4*3*4/1 = 92851
        Assert.Equal(92851.2, Dimensionless.ReynoldsField(62.4, 3, 4, 1), 1);
    }

    [Fact]
    public void WaterProperties_MatchReferenceValues()
    {
        Assert.Equal(998.2, Water.DensityKgM3(20), 1);       // Kell
        Assert.Equal(958.4, Water.DensityKgM3(100), 0);
        Assert.InRange(Water.ViscosityCp(20), 0.99, 1.012);   // 1.002 mPa·s
        Assert.InRange(Water.ViscosityCp(80), 0.35, 0.36);    // 0.355 mPa·s
        Assert.Equal(66.91, Water.BrineDensityStandardLbmFt3(10), 2);
    }

    [Fact]
    public void DittusBoelter_And_Gnielinski_AreConsistent()
    {
        double nuDb = HeatTransfer.DittusBoelter(1e5, 5);
        Assert.Equal(0.023 * Math.Pow(1e5, 0.8) * Math.Pow(5, 0.4), nuDb, 9);
        double nuG = HeatTransfer.Gnielinski(1e5, 5);
        Assert.InRange(nuG / nuDb, 0.85, 1.25);
    }

    [Fact]
    public void OverallU_SingleLayerMatchesHandCalculation()
    {
        // 6 in bore, 0.5 in steel (k=26), 2 in insulation (k=0.02), hi=100, ho=5
        PipeLayer[] layers = [new(0.5, 26), new(2.0, 0.02)];
        var u = HeatTransfer.OverallCoefficient(6, layers, 100, 5);
        double ri = 3.0 / 12, r1 = 3.5 / 12, r2 = 5.5 / 12;
        double inv = r2 / (ri * 100) + r2 * Math.Log(r1 / ri) / 26 + r2 * Math.Log(r2 / r1) / 0.02 + 1 / 5.0;
        Assert.Equal(1 / inv, u.UoBtuHrFt2F, 9);
        Assert.Equal(11.0, u.OuterDiameterIn, 9);
        Assert.InRange(u.UoBtuHrFt2F, 0.08, 0.12); // insulation dominated
    }

    [Fact]
    public void Hydrostatics_GasColumn()
    {
        Assert.Equal(4330, Hydrostatics.PressureAtDepthPsia(0, Hydrostatics.GradientFromSpecificGravityPsiFt(1.0), 10000), 6);
        Assert.Equal(520, Hydrostatics.GradientFromMudWeightPsiFt(10) * 1000, 9);
        double p = Hydrostatics.GasColumnPressurePsia(1000, 0.65, 8000, 150, 0.9);
        Assert.Equal(1000 * Math.Exp(0.01875 * 0.65 * 8000 / (0.9 * 609.67)), p, 9);
        Assert.Equal(0.0764, IdealGas.DensityLbmFt3(14.696, 60, 28.9647), 3);
    }
}
