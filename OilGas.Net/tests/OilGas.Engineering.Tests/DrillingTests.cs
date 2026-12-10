using OilGas.Drilling;

namespace OilGas.Engineering.Tests;

public class DrillingTests
{
    [Fact]
    public void MinimumCurvature_IsExactForConstantBuildArc()
    {
        // Build from 0 to 30 deg over 1000 ft at constant azimuth: R = L/θ
        var st = Survey.Compute([new SurveyInput(1000, 0, 90), new SurveyInput(2000, 30, 90)]);
        double theta = 30 * Math.PI / 180, r = 1000 / theta;
        Assert.Equal(1000 + r * Math.Sin(theta), st[1].TvdFt, 6);
        Assert.Equal(r * (1 - Math.Cos(theta)), st[1].EastFt, 6);
        Assert.Equal(0, st[1].NorthFt, 6);
        Assert.Equal(3.0, st[1].DlsDegPer100Ft, 6);
        // Radius-of-curvature is also exact for a planar arc; tangential is not.
        var roc = Survey.Compute([new SurveyInput(1000, 0, 90), new SurveyInput(2000, 30, 90)], SurveyMethod.RadiusOfCurvature);
        Assert.Equal(st[1].TvdFt, roc[1].TvdFt, 6);
        var tan = Survey.Compute([new SurveyInput(1000, 0, 90), new SurveyInput(2000, 30, 90)], SurveyMethod.Tangential);
        Assert.True(Math.Abs(tan[1].EastFt - st[1].EastFt) > 100);
    }

    [Fact]
    public void Interpolation_MatchesStationsAndArc()
    {
        var st = Survey.Compute([new SurveyInput(0, 0, 0), new SurveyInput(1000, 0, 0), new SurveyInput(2000, 30, 45), new SurveyInput(3000, 30, 45)]);
        var at = Survey.InterpolateAtMd(st, 2000);
        Assert.Equal(st[2].TvdFt, at.TvdFt, 6);
        Assert.Equal(st[2].NorthFt, at.NorthFt, 6);
        var mid = Survey.InterpolateAtMd(st, 1500);
        Assert.Equal(15, mid.IncDeg, 6);
        // Re-computing the survey including the interpolated station must give the same end point
        var st2 = Survey.Compute([new SurveyInput(0, 0, 0), new SurveyInput(1000, 0, 0), new SurveyInput(1500, mid.IncDeg, mid.AziDeg),
            new SurveyInput(2000, 30, 45), new SurveyInput(3000, 30, 45)]);
        Assert.Equal(st[3].TvdFt, st2[4].TvdFt, 4);
        Assert.Equal(st[3].EastFt, st2[4].EastFt, 4);
    }

    [Fact]
    public void JType_ReachesTarget()
    {
        var plan = TrajectoryPlanner.BuildAndHold(2500, 2, 9000, 3000, 60, 50);
        var td = plan.Stations[^1];
        Assert.Equal(9000, td.TvdFt, 1);
        Assert.Equal(3000, td.ClosureFt, 1);
        Assert.Equal(60, td.ClosureAziDeg, 3);
        Assert.InRange(plan.HoldInclinationDeg, 20, 40);
    }

    [Fact]
    public void SType_EndsVerticalAtTarget()
    {
        var plan = TrajectoryPlanner.BuildHoldDrop(2000, 2, 1.5, 10000, 2500, 120, dropEndTvdFt: 9000);
        var td = plan.Stations[^1];
        Assert.Equal(10000, td.TvdFt, 1);
        Assert.Equal(2500, td.ClosureFt, 1);
        Assert.Equal(0, td.IncDeg, 6);
    }

    [Fact]
    public void Horizontal_LandsAt90DegAtLandingTvd()
    {
        var plan = TrajectoryPlanner.Horizontal(6000, 8, 8000, 3000, 270);
        var landing = plan.KeyPoints.First(k => k.Name == "Landing");
        Assert.Equal(8000, landing.TvdFt, 1);
        Assert.Equal(90, landing.IncDeg, 4);
        Assert.Equal(8000, plan.Stations[^1].TvdFt, 1);
        Assert.Equal(landing.MdFt + 3000, plan.TotalMdFt, 6);
    }

    [Fact]
    public void AntiCollision_ParallelVerticalWells()
    {
        var st = Survey.Compute([new SurveyInput(0, 0, 0), new SurveyInput(5000, 0, 0)]);
        var a = new WellTrajectory("A", st);
        var b = new WellTrajectory("B", st, SurfaceNorthFt: 100);
        var res = AntiCollision.Scan(a, b, new ConeErrorModel(5, 5), 100);
        Assert.All(res.Profile, p => Assert.Equal(100, p.CenterToCenterFt, 6));
        // at TD radius = 5 + 25 = 30 each → SF = 100/60
        Assert.Equal(100.0 / 60.0, res.MinimumSeparation.SeparationFactor, 3);
        Assert.Equal(100, AntiCollision.CenterToCenter(a, 2500, b, 2500), 6);
    }

    [Fact]
    public void TorqueDrag_VerticalWellEqualsBuoyedWeight()
    {
        var st = Survey.Compute([new SurveyInput(0, 0, 0), new SurveyInput(10000, 0, 0)]);
        var ds = new DrillString([new StringComponent("DC", 500, 8, 3, 150), new StringComponent("DP", 9500, 5, 4.276, 21.9)]);
        var r = TorqueDrag.Run(st, ds, 10000, new TorqueDragOptions(10, BlockWeightKlbf: 0));
        double bf = 1 - 10 / 65.5;
        double expected = (500 * 150 + 9500 * 21.9) * bf / 1000;
        Assert.Equal(expected, r.TripOut.SurfaceHookloadKlbf, 3);
        Assert.Equal(expected, r.TripIn.SurfaceHookloadKlbf, 3);
        Assert.Equal(0, r.RotatingOffBottom.SurfaceTorqueKftLbf, 6);
    }

    [Fact]
    public void TorqueDrag_DeviatedWellOrdering()
    {
        var plan = TrajectoryPlanner.BuildAndHold(2000, 3, 8000, 4000, 30);
        var r = TorqueDrag.Run(plan.Stations, DrillString.Typical(), plan.TotalMdFt, new TorqueDragOptions(11, 0.2, 0.3, 3000));
        Assert.True(r.TripOut.SurfaceHookloadKlbf > r.RotatingOffBottom.SurfaceHookloadKlbf);
        Assert.True(r.RotatingOffBottom.SurfaceHookloadKlbf > r.TripIn.SurfaceHookloadKlbf);
        Assert.True(r.Drilling.SurfaceTorqueKftLbf > r.RotatingOffBottom.SurfaceTorqueKftLbf);
        Assert.True(r.RotatingOffBottom.SurfaceTorqueKftLbf > 1);
        double mu = TorqueDrag.CalibrateFriction(plan.Stations, DrillString.Typical(), plan.TotalMdFt, new TorqueDragOptions(11, 0.25, 0.25), r.TripOut.SurfaceHookloadKlbf);
        Assert.InRange(mu, 0.2, 0.3);
    }

    [Fact]
    public void Hydraulics_ModelsReduceToNewtonian()
    {
        var newt = new DrillingFluid(RheologyModel.Newtonian, 10, 60);
        var pl = new DrillingFluid(RheologyModel.PowerLaw, 10, FlowIndexN: 1, ConsistencyKEqCp: 60);
        var hb = new DrillingFluid(RheologyModel.HerschelBulkley, 10, FlowIndexN: 1, ConsistencyKEqCp: 60, YieldStressLbf100Ft2: 0);
        var bp = new DrillingFluid(RheologyModel.BinghamPlastic, 10, 60, 0);
        double q = 100; // laminar
        var a = Hydraulics.PipeLoss(newt, q, 4.276, 1000);
        Assert.False(a.IsTurbulent);
        Assert.Equal(a.PressureLossPsi, Hydraulics.PipeLoss(pl, q, 4.276, 1000).PressureLossPsi, a.PressureLossPsi * 0.005);
        Assert.Equal(a.PressureLossPsi, Hydraulics.PipeLoss(bp, q, 4.276, 1000).PressureLossPsi, 6);
        Assert.Equal(a.PressureLossPsi, Hydraulics.PipeLoss(hb, q, 4.276, 1000).PressureLossPsi, a.PressureLossPsi * 0.01);
        var an = Hydraulics.AnnulusLoss(newt, q, 8.5, 5, 1000);
        Assert.Equal(an.PressureLossPsi, Hydraulics.AnnulusLoss(pl, q, 8.5, 5, 1000).PressureLossPsi, an.PressureLossPsi * 0.005);
        Assert.Equal(an.PressureLossPsi, Hydraulics.AnnulusLoss(hb, q, 8.5, 5, 1000).PressureLossPsi, an.PressureLossPsi * 0.03);
    }

    [Fact]
    public void Hydraulics_BitAndCirculatingSystem()
    {
        var bit = Hydraulics.Bit(12, 400, 0.5);
        Assert.Equal(8.311e-5 * 12 * 400 * 400 / (0.95 * 0.95 * 0.25), bit.PressureDropPsi, 6);
        Assert.Equal(bit.PressureDropPsi * 400 / 1714, bit.HydraulicHorsepower, 6);
        Assert.Equal(3 * Math.PI / 4 * 0.375 * 0.375, Hydraulics.TotalFlowArea([12, 12, 12]), 9);

        var mud = DrillingFluid.BinghamFromFann(11, 60, 38);
        Assert.Equal(22, mud.PlasticViscosityCp);
        Assert.Equal(16, mud.YieldPointLbf100Ft2);
        var rep = Hydraulics.Circulate(mud, 450, [new PipeSection(4.276, 9000), new PipeSection(2.8125, 600)],
            [new AnnulusSection(8.835, 5, 6000), new AnnulusSection(8.5, 5, 3000), new AnnulusSection(8.5, 6.5, 600)], [12, 12, 12], 9200);
        Assert.True(rep.PipeLosses[0].IsTurbulent);
        Assert.True(rep.EcdPpg > 11 && rep.EcdPpg < 13, $"ECD {rep.EcdPpg}");
        Assert.Equal(rep.SurfaceLossPsi + rep.PipeLossPsi + rep.AnnulusLossPsi + rep.Bit.PressureDropPsi, rep.StandpipePressurePsi, 6);

        var hbMud = DrillingFluid.HerschelBulkleyFromFann(11, 60, 38, 6);
        var lam = Hydraulics.AnnulusLoss(hbMud, 300, 8.5, 5, 1000);
        Assert.True(lam.PressureLossPsi > 0);
        var ss = Hydraulics.SurgeSwab(mud, 90, 5, 4.276, 8.5, 9000, 9000);
        Assert.True(ss.SurgeEmwPpg > 11 && ss.SwabEmwPpg < 11);
    }

    [Fact]
    public void NozzleOptimization_FollowsBourgoyneCriteria()
    {
        var r = Hydraulics.OptimizeNozzles(3000, 400, 1200, 10, maximizeImpactForce: false, minFlowGpm: 100, maxFlowGpm: 800);
        Assert.Equal(3000 / 2.75, r.ParasiticLossPsi, 3);
        var j = Hydraulics.OptimizeNozzles(3000, 400, 1200, 10, maximizeImpactForce: true, minFlowGpm: 100, maxFlowGpm: 800);
        Assert.Equal(2 * 3000 / 3.75, j.ParasiticLossPsi, 3);
        var check = Hydraulics.Bit(10, r.FlowRateGpm, r.TfaIn2);
        Assert.Equal(r.BitPressureDropPsi, check.PressureDropPsi, 3);
    }

    [Fact]
    public void KillSheet_WaitAndWeight()
    {
        var k = WellControl.Compute(new KillSheetInput(10000, 10500, 10, 520, 700, 800, 0.1, 150, 600, PitGainBbl: 20,
            ShoeTvdFt: 5000, LeakOffEmwPpg: 14.5));
        Assert.Equal(11.0, k.KillMudWeightPpg, 6);
        Assert.Equal(1320, k.InitialCirculatingPressurePsi, 6);
        Assert.Equal(880, k.FinalCirculatingPressurePsi, 6);
        Assert.Equal(1500, k.StrokesToBit, 6);
        Assert.Equal(1320, k.Schedule[0].DrillPipePressurePsi, 6);
        Assert.Equal(880, k.Schedule[^1].DrillPipePressurePsi, 6);
        Assert.Equal((14.5 - 10) * 0.052 * 5000, k.MaaspPsi, 6);
        Assert.Equal("Gas", k.InfluxType);
    }

    [Fact]
    public void CasingDesign_EvaluateAndSelect()
    {
        var lc = new CasingLoadCase(9000, 10.5, 15.5, 13.0, 12500);
        var r = CasingDesign.Evaluate(CasingCatalog.All.First(c => c.Name.StartsWith("9-5/8in 47# N-80")), lc);
        Assert.True(r.MinCollapseSafetyFactor > 0 && r.MinBurstSafetyFactor > 0);
        var best = CasingDesign.SelectLightest(9.625, lc);
        Assert.NotNull(best);
        Assert.True(best!.Pass);
        Assert.Equal(0.052 * 10.5 * 9000, r.CollapseLoadPsi[^1], 6);
    }

    [Fact]
    public void CasingSeats_BottomUpSelection()
    {
        int n = 31;
        var tvd = new double[n]; var pore = new double[n]; var frac = new double[n];
        for (int i = 0; i < n; i++)
        {
            tvd[i] = i * 500;
            pore[i] = tvd[i] < 8000 ? 8.7 : 8.7 + (tvd[i] - 8000) / 7000 * 7.5;
            frac[i] = pore[i] + 3.0 + tvd[i] / 15000 * 1.5;
        }
        var seats = CasingDesign.SelectSeats(tvd, pore, frac);
        Assert.NotEmpty(seats);
        for (int i = 1; i < seats.Length; i++) Assert.True(seats[i].ShoeTvdFt < seats[i - 1].ShoeTvdFt);
        Assert.All(seats, s => Assert.True(s.KickTolerancePpg >= 0.5 - 1e-9));
        var win = CasingDesign.MudWindow(tvd, pore, frac);
        Assert.Equal(pore[10] + 0.3, win[10].MinMudWeightPpg, 9);
    }

    [Fact]
    public void Performance_MseRopAndCost()
    {
        double mse = DrillingPerformance.MechanicalSpecificEnergy(30, 8.5, 120, 10, 50);
        Assert.Equal(4 * 30000 / (Math.PI * 72.25) + 480 * 120 * 10000 / (72.25 * 50), mse, 6);
        Assert.Equal((5000 + 1000 * (20 + 2 + 8)) / 500.0, DrillingPerformance.CostPerFoot(5000, 1000, 20, 2, 8, 500), 9);

        var truth = new BourgoyneYoungCoefficients(3.5, 0.0001, 0.00008, 0.00003, 0.9, 0.5, 0.4, 0.3);
        var rng = new Random(3);
        var data = new List<RopParameters>(); var rop = new List<double>();
        for (int i = 0; i < 40; i++)
        {
            var p = new RopParameters(5000 + rng.NextDouble() * 8000, 9 + rng.NextDouble() * 3, 10 + rng.NextDouble() * 3, 10 + rng.NextDouble() * 30,
                8.5, 60 + rng.NextDouble() * 120, rng.NextDouble(), 500 + rng.NextDouble() * 1500);
            data.Add(p); rop.Add(DrillingPerformance.BourgoyneYoungRop(p, truth));
        }
        var fit = DrillingPerformance.FitBourgoyneYoung(data, rop.ToArray());
        Assert.Equal(truth.A5, fit.A5, 4);
        Assert.Equal(truth.A6, fit.A6, 4);
    }
}
