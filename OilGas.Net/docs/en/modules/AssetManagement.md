# OilGas.AssetManagement

## Overview

`OilGas.AssetManagement` brings Maximo-style maintenance and integrity management to OilGas.Net: an ISO 14224 asset hierarchy with criticality ranking, work orders with a validated lifecycle, labor/parts costing and domain events, preventive maintenance plans (calendar and running-hours) with an idempotent scheduler, spare parts with EOQ and reorder points, risk-based inspection (simplified API 580/581), corrosion rates and remaining life (API 510/570 style), reliability analysis (MTBF/MTTR/availability, Weibull median-rank regression with suspensions) and maintenance KPIs for dashboards.

## Features

- **Registry**: ISO 14224 levels Installation → Plant → Section → EquipmentUnit → Subunit → MaintainableItem (level ordering enforced), equipment classes (pump, compressor, separator, valve, heat exchanger, pipeline segment, ESP, ...), linked SCADA tags, runtime meters, `CriticalityAssessment` (safety/environment/production/cost × likelihood → A/B/C)
- **Work orders**: Requested → Approved → Planned → Scheduled → InProgress → Completed → Closed (+ OnHold, Cancelled), types Corrective/Preventive/Predictive/Inspection/Emergency, labor & parts cost, downtime, failure mode, history; `WorkOrderCreatedEvent`, `WorkOrderStatusChangedEvent`, `WorkOrderCompletedEvent`
- **PM**: `PmPlan` calendar or meter trigger; `PmScheduler.Forecast` and `GenerateWorkOrders` (each occurrence generated once; overdue collapsed)
- **Inventory**: `SparePart` EOQ √(2DS/H), reorder point, safety stock, issue/order/receive, `ReorderPointReachedEvent`
- **RBI**: 5×5 matrix (POF 1–5 × COF A–E → Low/Medium/Medium-High/High), POF from probability or damage factor, COF from area or cost, interval recommendation capped at half remaining life
- **Corrosion**: short-term, long-term and regression rates, governing rate, remaining life, retirement and next-inspection dates; ASME UG-27 shell and B31.3 pipe minimum thickness
- **Reliability**: metrics from failure records or work orders, `Weibull` (reliability, hazard, pdf, mean life, B-life, conditional reliability), `Weibull.FitMedianRank` with Johnson adjusted ranks
- **KPIs**: PM compliance, backlog (count, hours), planned/emergency work %, MTTR, cost by asset, completed by type

## Quick start

```csharp
using OilGas.AssetManagement;
using OilGas.Core.Events;

var bus = new EventBus();
bus.Subscribe<WorkOrderCreatedEvent>(e => Console.WriteLine($"WO {e.WorkOrderId}: {e.Title}"));
var reg = new AssetRegistry();
reg.Add("FLD", "Field A", AssetLevel.Installation);
reg.Add("CPF", "Central Processing Facility", AssetLevel.Plant, parentId: "FLD");
reg.Add("COMP", "Gas compression", AssetLevel.Section, parentId: "CPF");
var k101 = reg.Add("K-101", "Export compressor", AssetLevel.EquipmentUnit, EquipmentClass.Compressor, "COMP");
k101.Criticality = new CriticalityAssessment(Safety: 4, Environment: 3, Production: 5, Cost: 4, Likelihood: 3);

var inv = new SparePartsInventory(bus);
inv.Add(new SparePart("BRG-1", "Journal bearing", 4500) { AnnualDemand = 4, LeadTimeDays = 45, SafetyStock = 1 }, initialStock: 3);
var wom = new WorkOrderManager(bus, reg, inv);
var wo = wom.Create("K-101", "High vibration – replace bearing", WorkOrderType.Corrective, WorkOrderPriority.High);
wom.ApproveAndSchedule(wo.Id, DateTime.UtcNow.AddHours(2));
wom.Transition(wo.Id, WorkOrderStatus.InProgress);
wom.AddLabor(wo.Id, new LaborEntry("Mechanic", 8, 85));
wom.IssuePart(wo.Id, "BRG-1", 1);
wom.Complete(wo.Id, downtime: TimeSpan.FromHours(9), failureMode: "Bearing wear");

var pm = new PmScheduler(reg);
pm.Add(new PmPlan("PM-K101", "K-101", "4000 h service", PmTrigger.Meter) { MeterInterval = 4000 });
pm.GenerateWorkOrders(wom, DateTime.UtcNow, DateTime.UtcNow.AddDays(365));

var rbi = RbiAssessment.Assess(pofPerYear: 2e-3, consequenceUsd: 3e6, remainingLifeYears: 12);
var corr = CorrosionAnalysis.Evaluate([new(new DateTime(2018, 1, 1), 12.7), new(new DateTime(2022, 1, 1), 11.9), new(new DateTime(2025, 1, 1), 11.2)], requiredThickness: 8.0);
var weibull = Weibull.FitMedianRank([1200, 2600, 3100, 4500, 5200], suspensions: [3000, 6000]);
var kpi = MaintenanceKpi.Compute(wom.All, DateTime.UtcNow.AddDays(-30), DateTime.UtcNow.AddDays(1));
Console.WriteLine($"{rbi.Risk} → inspect every {rbi.RecommendedIntervalYears} y; RL {corr.RemainingLifeYears:F1} y; " +
                  $"β={weibull.Distribution.Beta:F2} η={weibull.Distribution.Eta:F0} h; MTTR {kpi.MttrHours:F1} h");
```

## Key API

| Type | Key members |
|---|---|
| `AssetRegistry`, `Asset` | `Add(id, name, level, cls, parentId)`, `Get`, `Children`, `Descendants`, `Path`, `FindByClass`, `FindByTag`, `RankByCriticality`, `AddRuntime` |
| `WorkOrderManager`, `WorkOrder` | `Create(assetId, title, type, priority, createdAt, dueDate, ...)`, `Transition`, `ApproveAndSchedule`, `Complete`, `AddLabor`, `IssuePart`, `Backlog`, `ForAsset`, `HasOpen`; `TotalCost`, `History` |
| `PmScheduler`, `PmPlan` | `Add`, `Forecast(from, to)`, `GenerateWorkOrders(manager, from, to)`, `MarkDone` |
| `SparePartsInventory`, `SparePart`, `Inventory` | `Add`, `Issue`, `Order`, `Receive`, `BelowReorderPoint`; `EconomicOrderQuantity`, `ReorderPoint`; `Eoq`, `SafetyStock` |
| `RiskMatrix`, `RbiAssessment` | `Evaluate(pof, cof)`, `PofCategory`, `CofCategoryFromCost/Area`, `ProbabilityOfFailure`; `Assess(...)` |
| `CorrosionAnalysis` | `Evaluate(readings, tRequired, maxIntervalYears)`, `RequiredThicknessShell`, `RequiredThicknessPipe` |
| `Reliability`, `Weibull` | `Compute(failures, from, to)`, `FromWorkOrders`, `Availability`; `Reliability(t)`, `Hazard(t)`, `Mean`, `BLife`, `FitMedianRank` |
| `MaintenanceKpi` | `Compute(orders, from, to, graceDays)` → `MaintenanceKpis` |

## References

- ISO 14224:2016, *Collection and exchange of reliability and maintenance data for equipment*
- API RP 580 (2016) *Risk-Based Inspection*; API RP 581 (2016) *RBI Methodology*
- API 510 *Pressure Vessel Inspection Code*; API 570 *Piping Inspection Code*; ASME BPVC VIII-1 UG-27; ASME B31.3
- Abernethy, R.B., *The New Weibull Handbook*, 5th ed.
- SMRP, *Best Practices – Maintenance & Reliability Body of Knowledge* (KPI definitions)

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
