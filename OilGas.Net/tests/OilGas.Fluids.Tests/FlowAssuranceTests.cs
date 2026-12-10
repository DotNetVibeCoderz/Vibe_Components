using OilGas.FlowAssurance;

namespace OilGas.Fluids.Tests;

public class FlowAssuranceTests
{
    [Fact]
    public void HydrateCurve_MatchesKatzChart()
    {
        // Katz chart: γ = 0.6 at 1000 psia ≈ 61 °F; γ = 0.7 at 1000 psia ≈ 64–66 °F
        Assert.InRange(Hydrate.FormationTemperatureF(1000, 0.6), 59, 63);
        Assert.InRange(Hydrate.FormationTemperatureF(1000, 0.7), 62.5, 67);
        Assert.InRange(Hydrate.FormationTemperatureF(1000, 0.7, HydrateCorrelation.Motiee), 60, 67);
        double p = Hydrate.FormationPressurePsia(Hydrate.FormationTemperatureF(1500, 0.65), 0.65);
        Assert.Equal(1500, p, 3);
        var curve = Hydrate.Curve(0.65);
        for (int i = 1; i < curve.Length; i++) Assert.True(curve[i].TemperatureF > curve[i - 1].TemperatureF);
    }

    [Fact]
    public void Inhibitors_HammerschmidtAndNielsenBucklin()
    {
        // 20 wt% methanol: Hammerschmidt ΔT = 2335·20/(32.04·80) = 18.22 °F; Nielsen-Bucklin ≈ 17.0 °F
        Assert.Equal(18.22, HydrateInhibition.HammerschmidtDepressionF(20, Inhibitor.Methanol), 2);
        Assert.InRange(HydrateInhibition.NielsenBucklinDepressionF(20, Inhibitor.Methanol), 16.9, 17.2);
        Assert.Equal(20, HydrateInhibition.HammerschmidtRequiredWtPct(HydrateInhibition.HammerschmidtDepressionF(20, Inhibitor.MEG), Inhibitor.MEG), 9);
        Assert.Equal(30, HydrateInhibition.NielsenBucklinRequiredWtPct(HydrateInhibition.NielsenBucklinDepressionF(30, Inhibitor.Methanol), Inhibitor.Methanol), 9);
    }

    [Fact]
    public void InhibitorDosing_MassBalance()
    {
        var r = HydrateInhibition.Dosing(100, 20, Inhibitor.MEG, leanWeightPercent: 80);
        double mw = 100 * 350.2;
        // rich concentration in the aqueous phase must equal W
        double rich = r.PureInhibitorRateLbPerDay / (mw + r.LeanSolutionRateLbPerDay) * 100;
        Assert.Equal(r.RichWeightPercent, rich, 9);
        Assert.True(r.TotalInjectionGalPerDay > 0);
    }

    [Fact]
    public void Wax_PureParaffinAppearsAtMeltingPoint()
    {
        double m20 = Wax.NParaffinMolarMass(20);
        Assert.InRange(Wax.MeltingPointK(m20), 308, 313); // eicosane melts at 310 K
        double wat = Wax.AppearanceTemperatureF([m20], [1.0]);
        Assert.Equal((Wax.MeltingPointK(m20) - 273.15) * 1.8 + 32, wat, 4);
    }

    [Fact]
    public void Wax_HeavierParaffinsRaiseWat_AndPrecipitationIncreasesWhenCooling()
    {
        double[] mmLight = [Wax.NParaffinMolarMass(18), Wax.NParaffinMolarMass(22)];
        double[] mmHeavy = [Wax.NParaffinMolarMass(26), Wax.NParaffinMolarMass(30)];
        double[] z = [0.03, 0.02];
        double watL = Wax.AppearanceTemperatureF(mmLight, z), watH = Wax.AppearanceTemperatureF(mmHeavy, z);
        Assert.True(watH > watL);
        Assert.InRange(watH, 60, 160);
        var curve = Wax.PrecipitationCurve(mmHeavy, z, 0, watH + 10, 10);
        Assert.Equal(0, curve[0].SolidMoleFraction);
        Assert.True(curve[^1].SolidMoleFraction > curve[5].SolidMoleFraction);
        Assert.True(curve[^1].SolidMoleFraction <= 0.05 + 1e-9);
    }

    [Fact]
    public void WaxDeposition_HandCalculation()
    {
        var input = new WaxDepositionInput(70, 60, 8, 5, 53, 0.075, 20, 0.0005);
        var r = Wax.DepositionRate(input);
        double tk = (60 - 32) / 1.8 + 273.15;
        double d = 13.3e-8 * Math.Pow(tk, 1.47) * Math.Pow(5, 10.2 / 430 - 0.791) / Math.Pow(430, 0.71);
        Assert.Equal(d, r.DiffusionCoefficientCm2S, 12);
        Assert.Equal(20 * 10 / 0.075, r.WallTemperatureGradientFPerFt, 6);
        Assert.InRange(r.ThicknessGrowthMmPerYear, 20, 200); // ≈ 70 mm/yr unmitigated
        Assert.Equal(0, Wax.DepositionRate(input with { WallTemperatureF = 120 }).MassFluxLbmFt2Day);
    }

    [Fact]
    public void Asphaltene_CiiAndDeBoer()
    {
        var sara = new SaraAnalysis(60, 20, 12, 8);
        Assert.Equal(68.0 / 32.0, sara.ColloidalInstabilityIndex, 12);
        Assert.Equal(AsphalteneRisk.High, Asphaltene.ClassifyCii(sara.ColloidalInstabilityIndex));
        Assert.Equal(AsphalteneRisk.Low, Asphaltene.ClassifyCii(0.5));
        // light, highly undersaturated oil → severe; heavy oil → no problems
        Assert.Equal(AsphalteneRisk.High, Asphaltene.DeBoer(7000, 2000, 0.65));
        Assert.Equal(AsphalteneRisk.Low, Asphaltene.DeBoer(3000, 2500, 0.92));
        Assert.Equal(AsphalteneRisk.High, Asphaltene.Screen(sara, 3000, 2500, 0.92).OverallRisk);
    }

    // Air-water, 1 atm, 2.5 cm (0.984 in) pipe — canonical Taitel-Dukler map regions
    [Theory]
    [InlineData(0.01, 1.0, TaitelDuklerRegime.StratifiedSmooth)]
    [InlineData(0.5, 1.0, TaitelDuklerRegime.Intermittent)]
    [InlineData(5.0, 0.3, TaitelDuklerRegime.DispersedBubble)]
    [InlineData(0.01, 40.0, TaitelDuklerRegime.AnnularDispersed)]
    public void TaitelDukler_AirWaterMap(double vslMs, double vsgMs, TaitelDuklerRegime expected)
    {
        var r = TaitelDukler.Predict(vslMs / 0.3048, vsgMs / 0.3048, 62.4, 0.0749, 1.0, 0.018, 0.984);
        Assert.Equal(expected, r.Regime);
        Assert.InRange(r.LiquidLevelRatio, 0, 1);
    }

    [Fact]
    public void SevereSlugging_PotsNumber()
    {
        double pi = SevereSlugging.PotsNumber(200, 0.5, 1.0, 55, 10000, 0.6);
        Assert.Equal(144.0 * 200 * 0.5 / (55 * 10000 * 0.6 * 1.0), pi, 12);
        // low gas rate, long downhill flowline at low pressure → severe slugging
        var r = SevereSlugging.Evaluate(0.3, 0.5, 55, 1.0, 2, 0.012, 8, -1.0, 15000, 150);
        Assert.True(r.StratifiedInFlowline);
        Assert.True(r.SevereSluggingLikely);
    }

    [Fact]
    public void SlugCatcher_Sizing()
    {
        Assert.InRange(SlugCatcher.MeanSlugLengthFt(6), 115, 125);   // Scott: ≈ 120 ft for 6-in
        Assert.Equal(0.5, SlugCatcher.GregorySlugHoldup(28.4), 12);
        var s = SlugCatcher.Size(12, 3, 10, piggingVolumeBbl: 50);
        Assert.True(s.DesignSlugLengthFt > s.MeanSlugLengthFt);
        Assert.Equal(Math.Max(s.DesignSlugVolumeBbl, 50) * 1.2, s.RequiredVolumeBbl, 9);
    }

    [Fact]
    public void ApiRp14e_ErosionalVelocity()
    {
        // P = 1000 psia, T = 100 °F, SL = 0.85, Sg = 0.65, R = 1000 scf/bbl, Z = 0.9 → ρm = 17.51 lbm/ft³, Ve = 23.9 ft/s
        double rho = Erosion.MixtureDensityLbmFt3(1000, 100, 0.85, 0.65, 1000, 0.9);
        Assert.Equal(17.515, rho, 2);
        Assert.Equal(100 / Math.Sqrt(rho), Erosion.ErosionalVelocityFtS(rho), 12);
        var chk = Erosion.Check(1000, 100, 5000, 1000, 0.85, 0.65, 4.0, 0.9);
        Assert.Equal(chk.ActualVelocityFtS <= chk.ErosionalVelocityFtS, chk.Acceptable);
    }

    [Fact]
    public void DeWaardMilliams_Corrosion()
    {
        // 60 °C (140 °F), pCO2 = 1 bar → log V = 5.8 − 1710/333.15 = 0.667 → 4.65 mm/yr
        double v = Co2Corrosion.DeWaardMilliams1975MmPerYear(140, 14.5037738);
        Assert.InRange(v, 4.55, 4.75);
        var r = Co2Corrosion.DeWaardMilliams1991(140, 1450.37738, 0.01, applyFugacity: false, applyScaleFactor: false);
        Assert.Equal(v, r.CorrosionRateMmPerYear, 9);
        var full = Co2Corrosion.DeWaardMilliams1991(200, 1450.37738, 0.03);
        Assert.True(full.ScaleFactor <= 1 && full.Co2FugacityBar < full.Co2PartialPressureBar);
    }
}
