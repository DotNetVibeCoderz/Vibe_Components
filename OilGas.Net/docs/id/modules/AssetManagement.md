# OilGas.AssetManagement

## Ringkasan

`OilGas.AssetManagement` menghadirkan manajemen pemeliharaan dan integritas bergaya Maximo ke OilGas.Net: hierarki aset ISO 14224 dengan peringkat kekritisan, work order dengan siklus hidup tervalidasi, perhitungan biaya tenaga kerja/suku cadang dan domain event, rencana pemeliharaan preventif (kalender dan jam operasi) dengan penjadwal idempoten, suku cadang dengan EOQ dan titik pemesanan ulang, inspeksi berbasis risiko (API 580/581 yang disederhanakan), laju korosi dan sisa umur (gaya API 510/570), analisis keandalan (MTBF/MTTR/ketersediaan, regresi median-rank Weibull dengan data tersensor) serta KPI pemeliharaan untuk dasbor.

## Fitur

- **Registri**: level ISO 14224 Installation → Plant → Section → EquipmentUnit → Subunit → MaintainableItem (urutan level ditegakkan), kelas peralatan (pompa, kompresor, separator, valve, heat exchanger, segmen pipa, ESP, ...), tag SCADA terkait, meter jam operasi, `CriticalityAssessment` (keselamatan/lingkungan/produksi/biaya × kemungkinan → A/B/C)
- **Work order**: Requested → Approved → Planned → Scheduled → InProgress → Completed → Closed (+ OnHold, Cancelled), tipe Corrective/Preventive/Predictive/Inspection/Emergency, biaya tenaga kerja & suku cadang, downtime, mode kegagalan, riwayat; `WorkOrderCreatedEvent`, `WorkOrderStatusChangedEvent`, `WorkOrderCompletedEvent`
- **PM**: `PmPlan` dengan pemicu kalender atau meter; `PmScheduler.Forecast` dan `GenerateWorkOrders` (setiap kejadian hanya dibuat sekali; yang terlambat digabung)
- **Inventori**: `SparePart` EOQ √(2DS/H), titik pemesanan ulang, safety stock, pengeluaran/pemesanan/penerimaan, `ReorderPointReachedEvent`
- **RBI**: matriks 5×5 (POF 1–5 × COF A–E → Low/Medium/Medium-High/High), POF dari probabilitas atau damage factor, COF dari luas area atau biaya, rekomendasi interval yang dibatasi setengah sisa umur
- **Korosi**: laju jangka pendek, jangka panjang dan regresi, laju yang menentukan, sisa umur, tanggal pensiun dan inspeksi berikutnya; ketebalan minimum shell ASME UG-27 dan pipa B31.3
- **Keandalan**: metrik dari catatan kegagalan atau work order, `Weibull` (keandalan, hazard, pdf, umur rata-rata, B-life, keandalan bersyarat), `Weibull.FitMedianRank` dengan adjusted rank Johnson
- **KPI**: kepatuhan PM, backlog (jumlah, jam), % pekerjaan terencana/darurat, MTTR, biaya per aset, penyelesaian per tipe

## Mulai cepat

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

## API utama

| Tipe | Anggota utama |
|---|---|
| `AssetRegistry`, `Asset` | `Add(id, name, level, cls, parentId)`, `Get`, `Children`, `Descendants`, `Path`, `FindByClass`, `FindByTag`, `RankByCriticality`, `AddRuntime` |
| `WorkOrderManager`, `WorkOrder` | `Create(assetId, title, type, priority, createdAt, dueDate, ...)`, `Transition`, `ApproveAndSchedule`, `Complete`, `AddLabor`, `IssuePart`, `Backlog`, `ForAsset`, `HasOpen`; `TotalCost`, `History` |
| `PmScheduler`, `PmPlan` | `Add`, `Forecast(from, to)`, `GenerateWorkOrders(manager, from, to)`, `MarkDone` |
| `SparePartsInventory`, `SparePart`, `Inventory` | `Add`, `Issue`, `Order`, `Receive`, `BelowReorderPoint`; `EconomicOrderQuantity`, `ReorderPoint`; `Eoq`, `SafetyStock` |
| `RiskMatrix`, `RbiAssessment` | `Evaluate(pof, cof)`, `PofCategory`, `CofCategoryFromCost/Area`, `ProbabilityOfFailure`; `Assess(...)` |
| `CorrosionAnalysis` | `Evaluate(readings, tRequired, maxIntervalYears)`, `RequiredThicknessShell`, `RequiredThicknessPipe` |
| `Reliability`, `Weibull` | `Compute(failures, from, to)`, `FromWorkOrders`, `Availability`; `Reliability(t)`, `Hazard(t)`, `Mean`, `BLife`, `FitMedianRank` |
| `MaintenanceKpi` | `Compute(orders, from, to, graceDays)` → `MaintenanceKpis` |

## Referensi

- ISO 14224:2016, *Collection and exchange of reliability and maintenance data for equipment*
- API RP 580 (2016) *Risk-Based Inspection*; API RP 581 (2016) *RBI Methodology*
- API 510 *Pressure Vessel Inspection Code*; API 570 *Piping Inspection Code*; ASME BPVC VIII-1 UG-27; ASME B31.3
- Abernethy, R.B., *The New Weibull Handbook*, edisi ke-5
- SMRP, *Best Practices – Maintenance & Reliability Body of Knowledge* (definisi KPI)

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
