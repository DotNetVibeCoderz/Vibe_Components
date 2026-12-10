using OilGas.AssetManagement;
using OilGas.Core.Events;

namespace OilGas.Operations.Tests;

public class AssetManagementTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static AssetRegistry Registry()
    {
        var r = new AssetRegistry();
        r.Add("FLD", "Field A", AssetLevel.Installation);
        r.Add("CPF", "CPF", AssetLevel.Plant, parentId: "FLD");
        r.Add("COMPSYS", "Compression", AssetLevel.Section, parentId: "CPF");
        var c = r.Add("K-101", "Export compressor", AssetLevel.EquipmentUnit, EquipmentClass.Compressor, "COMPSYS");
        c.Criticality = new CriticalityAssessment(4, 3, 5, 4, 3);
        c.RunHoursPerDay = 20;
        c.RuntimeHours = 3900;
        var p = r.Add("P-201", "Booster pump", AssetLevel.EquipmentUnit, EquipmentClass.Pump, "COMPSYS");
        p.Criticality = new CriticalityAssessment(1, 1, 2, 2, 2);
        r.Add("K-101-BRG", "Bearing", AssetLevel.MaintainableItem, EquipmentClass.Other, "K-101");
        return r;
    }

    [Fact]
    public void HierarchyEnforcesIso14224LevelsAndRanksCriticality()
    {
        var r = Registry();
        Assert.Throws<InvalidOperationException>(() => r.Add("BAD", "x", AssetLevel.Plant, parentId: "K-101"));
        Assert.Equal(["FLD", "CPF", "COMPSYS", "K-101", "K-101-BRG"], r.Path("K-101-BRG").Select(a => a.Id));
        Assert.Equal(4, r.Descendants("CPF").Count);
        Assert.Equal("K-101", r.RankByCriticality()[0].Id);
        Assert.Equal('A', r.Get("K-101").Criticality!.Class);
        Assert.Equal('C', r.Get("P-201").Criticality!.Class);
        Assert.Single(r.FindByClass(EquipmentClass.Pump));
    }

    [Fact]
    public void WorkOrderLifecycleCostsEventsAndInventory()
    {
        var bus = new EventBus();
        var created = 0; var reorder = 0;
        bus.Subscribe<WorkOrderCreatedEvent>(_ => created++);
        bus.Subscribe<ReorderPointReachedEvent>(_ => reorder++);
        var inv = new SparePartsInventory(bus);
        inv.Add(new SparePart("BRG-1", "Bearing", 500) { AnnualDemand = 12, LeadTimeDays = 30, SafetyStock = 1 }, 3);
        var wom = new WorkOrderManager(bus, Registry(), inv);
        var wo = wom.Create("K-101", "Replace bearing", WorkOrderType.Corrective, WorkOrderPriority.High, T0);
        Assert.Equal(WorkOrderStatus.Requested, wo.Status);
        Assert.Throws<InvalidOperationException>(() => wom.Transition(wo.Id, WorkOrderStatus.Completed, T0));
        wom.ApproveAndSchedule(wo.Id, T0.AddHours(4), T0.AddHours(1));
        Assert.Equal(WorkOrderStatus.Scheduled, wo.Status);
        wom.Transition(wo.Id, WorkOrderStatus.InProgress, T0.AddHours(4));
        wom.AddLabor(wo.Id, new LaborEntry("Mechanic", 6, 80));
        wom.IssuePart(wo.Id, "BRG-1", 2);
        wom.Complete(wo.Id, T0.AddHours(10), TimeSpan.FromHours(6), "Bearing wear");
        wom.Transition(wo.Id, WorkOrderStatus.Closed, T0.AddHours(12));
        Assert.Equal(6 * 80 + 2 * 500, wo.TotalCost);
        Assert.Equal(1, inv.Get("BRG-1").OnHand);
        Assert.Equal(1, created);
        Assert.Equal(1, reorder); // 3 → 1 crosses ROP (12/365·30 + 1 ≈ 1.99)
        Assert.Throws<InvalidOperationException>(() => wom.IssuePart(wo.Id, "BRG-1", 5));
        Assert.Equal(6, wo.History.Count);
    }

    [Fact]
    public void EoqAndReorderPoint()
    {
        Assert.Equal(Math.Sqrt(2 * 1200 * 100 / 5.0), Inventory.Eoq(1200, 100, 5), 9);
        var p = new SparePart("X", "x", 20) { AnnualDemand = 365, LeadTimeDays = 10, SafetyStock = 5, OrderingCost = 50, HoldingRate = 0.25 };
        Assert.Equal(15, p.ReorderPoint, 9);
        Assert.Equal(Math.Sqrt(2 * 365 * 50 / 5.0), p.EconomicOrderQuantity, 9);
        Assert.Equal(1.65 * 2 * Math.Sqrt(9), Inventory.SafetyStock(2, 9), 9);
    }

    [Fact]
    public void PmSchedulerGeneratesCalendarAndMeterWorkOrdersOnce()
    {
        var reg = Registry();
        var pm = new PmScheduler(reg);
        pm.Add(new PmPlan("PM1", "P-201", "Pump lube", PmTrigger.Calendar) { Interval = TimeSpan.FromDays(30), LastDone = T0.AddDays(-10) });
        pm.Add(new PmPlan("PM2", "K-101", "Compressor 4000 h", PmTrigger.Meter) { MeterInterval = 4000, LastMeterReading = 0 });
        var due = pm.Forecast(T0, T0.AddDays(90));
        Assert.Equal(3, due.Count(d => d.Plan.Id == "PM1")); // day 20, 50, 80
        var meter = due.Single(d => d.Plan.Id == "PM2");
        Assert.Equal(T0.AddDays(100.0 / 20), meter.DueDate); // 100 h left at 20 h/day
        var wom = new WorkOrderManager(assets: reg);
        var first = pm.GenerateWorkOrders(wom, T0, T0.AddDays(90));
        Assert.Equal(4, first.Count);
        Assert.Empty(pm.GenerateWorkOrders(wom, T0, T0.AddDays(90)));
        Assert.All(first, w => Assert.Equal("PM", w.Source));
    }

    [Fact]
    public void RbiMatrixAndIntervals()
    {
        Assert.Equal(RiskLevel.High, RiskMatrix.Evaluate(5, 'E'));
        Assert.Equal(RiskLevel.Low, RiskMatrix.Evaluate(1, 'A'));
        Assert.Equal(3, RiskMatrix.PofCategory(1e-3));
        Assert.Equal('D', RiskMatrix.CofCategoryFromCost(5e6));
        Assert.Equal('C', RiskMatrix.CofCategoryFromArea(2500));
        var r = RbiAssessment.Assess(2e-2, 5e6);
        Assert.Equal(RiskLevel.High, r.Risk);
        Assert.Equal(1, r.RecommendedIntervalYears);
        var low = RbiAssessment.Assess(1, 'A', remainingLifeYears: 8);
        Assert.Equal(4, low.RecommendedIntervalYears); // capped at RL/2
    }

    [Fact]
    public void CorrosionRatesAndRemainingLife()
    {
        var readings = new[]
        {
            new ThicknessReading(T0, 12.0),
            new ThicknessReading(T0.AddDays(365.25 * 4), 11.2),
            new ThicknessReading(T0.AddDays(365.25 * 6), 10.6),
        };
        var r = CorrosionAnalysis.Evaluate(readings, requiredThickness: 7.6);
        Assert.Equal(0.2333, r.LongTermRate, 3);
        Assert.Equal(0.3, r.ShortTermRate, 9);
        Assert.Equal(0.3, r.GoverningRate, 9);
        Assert.Equal(10, r.RemainingLifeYears, 6);
        Assert.Equal(5, r.InspectionIntervalYears, 6);
        // ASME UG-27: P=500, R=30, S=20000, E=1 → 0.7605
        Assert.Equal(500 * 30 / (20000 - 300.0), CorrosionAnalysis.RequiredThicknessShell(500, 30, 20000), 9);
    }

    [Fact]
    public void WeibullMedianRankRecoversParameters()
    {
        var w = new Weibull(2.0, 1000);
        // exact quantiles at Bernard median ranks → regression must recover β, η
        int n = 10;
        var times = Enumerable.Range(1, n).Select(i => 1000 * Math.Pow(-Math.Log(1 - (i - 0.3) / (n + 0.4)), 1 / 2.0)).ToArray();
        var fit = Weibull.FitMedianRank(times);
        Assert.Equal(2.0, fit.Distribution.Beta, 6);
        Assert.Equal(1000, fit.Distribution.Eta, 3);
        Assert.Equal(1, fit.RSquared, 9);
        Assert.Equal(Math.Exp(-0.25), w.Reliability(500), 12);
        Assert.Equal(2.0 / 1000 * 0.5, w.Hazard(500), 12);
        Assert.Equal(1000 * Math.Sqrt(Math.PI) / 2, w.Mean, 6);
        Assert.Equal("Wear-out", w.Pattern);
        var withSusp = Weibull.FitMedianRank(times, [300, 900, 1500]);
        Assert.Equal(3, withSusp.Suspensions);
        Assert.True(withSusp.Distribution.Eta > fit.Distribution.Eta); // suspensions push life up
    }

    [Fact]
    public void ReliabilityMetricsAndKpis()
    {
        var failures = new[]
        {
            new FailureRecord("K-101", T0.AddDays(10), T0.AddDays(10).AddHours(10)),
            new FailureRecord("K-101", T0.AddDays(40), T0.AddDays(40).AddHours(14)),
        };
        var m = Reliability.Compute(failures, T0, T0.AddDays(100));
        Assert.Equal(2, m.Failures);
        Assert.Equal(12, m.MttrHours, 9);
        Assert.Equal((2400 - 24) / 2.0, m.MtbfHours, 9);
        Assert.Equal(m.MtbfHours / (m.MtbfHours + 12), Reliability.Availability(m.MtbfHours, m.MttrHours), 12);

        var wom = new WorkOrderManager(assets: Registry());
        var pm = wom.Create("P-201", "PM", WorkOrderType.Preventive, createdAt: T0, dueDate: T0.AddDays(5), pmPlanId: "PM1");
        wom.Complete(pm.Id, T0.AddDays(6));
        var pmLate = wom.Create("P-201", "PM late", WorkOrderType.Preventive, createdAt: T0, dueDate: T0.AddDays(5), pmPlanId: "PM1");
        wom.Complete(pmLate.Id, T0.AddDays(20));
        var cm = wom.Create("K-101", "Repair", WorkOrderType.Corrective, createdAt: T0.AddDays(2), estimatedHours: 8);
        wom.AddLabor(cm.Id, new LaborEntry("Tech", 8, 100));
        wom.Complete(cm.Id, T0.AddDays(3), TimeSpan.FromHours(5));
        wom.Create("K-101", "Open", WorkOrderType.Corrective, createdAt: T0.AddDays(4), estimatedHours: 10);
        var k = MaintenanceKpi.Compute(wom.All, T0, T0.AddDays(30));
        Assert.Equal(50, k.PmCompliancePercent, 9);
        Assert.Equal(1, k.Backlog);
        Assert.Equal(10, k.BacklogHours);
        Assert.Equal(5, k.MttrHours, 9);
        Assert.Equal(800, k.CostByAsset["K-101"]);
        Assert.Equal(100.0 * 2 / 3, k.PlannedWorkPercent, 9);
        Assert.Single(Reliability.FromWorkOrders(wom.All));
    }
}
