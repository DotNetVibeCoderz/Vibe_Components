namespace OilGas.AssetManagement;

/// <summary>Maintenance KPI snapshot for dashboards.</summary>
public sealed record MaintenanceKpis(
    DateTime From,
    DateTime To,
    int WorkOrdersCreated,
    int WorkOrdersCompleted,
    int Backlog,
    double BacklogHours,
    double PmCompliancePercent,
    double PlannedWorkPercent,
    double EmergencyWorkPercent,
    double MttrHours,
    double TotalCost,
    IReadOnlyDictionary<string, double> CostByAsset,
    IReadOnlyDictionary<WorkOrderType, int> CompletedByType);

/// <summary>KPI calculations (SMRP-style definitions, simplified).</summary>
public static class MaintenanceKpi
{
    /// <summary>
    /// Compute KPIs for [from, to]: PM compliance = PM work due in the period completed within the grace window;
    /// planned % = (preventive + predictive + inspection) / completed; MTTR from corrective/emergency downtime;
    /// cost of work completed in the period grouped by asset.
    /// </summary>
    public static MaintenanceKpis Compute(IEnumerable<WorkOrder> orders, DateTime from, DateTime to, double graceDays = 7)
    {
        int created = 0, completed = 0, backlog = 0, pmDue = 0, pmOnTime = 0, planned = 0, emergency = 0, repairs = 0;
        double backlogHours = 0, repairHours = 0, cost = 0;
        var byAsset = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var byType = new Dictionary<WorkOrderType, int>();
        foreach (var w in orders)
        {
            if (w.CreatedAt >= from && w.CreatedAt <= to) created++;
            if (w.IsOpen && w.Status != WorkOrderStatus.OnHold && w.CreatedAt <= to)
            {
                backlog++;
                backlogHours += Math.Max(0, w.EstimatedHours - w.ActualHours);
            }
            bool isPm = w.PmPlanId is not null || w.Source == "PM";
            if (isPm && w.DueDate is { } due && due >= from && due <= to)
            {
                pmDue++;
                if (w.CompletedAt is { } c && c <= due.AddDays(graceDays)) pmOnTime++;
            }
            if (w.CompletedAt is { } done && done >= from && done <= to && w.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed)
            {
                completed++;
                byType[w.Type] = byType.GetValueOrDefault(w.Type) + 1;
                if (w.Type is WorkOrderType.Preventive or WorkOrderType.Predictive or WorkOrderType.Inspection) planned++;
                if (w.Type == WorkOrderType.Emergency || w.Priority == WorkOrderPriority.Emergency) emergency++;
                if (w.Type is WorkOrderType.Corrective or WorkOrderType.Emergency)
                {
                    var d = w.Downtime ?? (w.StartedAt is { } s ? done - s : TimeSpan.Zero);
                    repairHours += d.TotalHours;
                    repairs++;
                }
                cost += w.TotalCost;
                byAsset[w.AssetId] = byAsset.GetValueOrDefault(w.AssetId) + w.TotalCost;
            }
        }
        return new MaintenanceKpis(from, to, created, completed, backlog, backlogHours,
            pmDue > 0 ? 100.0 * pmOnTime / pmDue : 100,
            completed > 0 ? 100.0 * planned / completed : 0,
            completed > 0 ? 100.0 * emergency / completed : 0,
            repairs > 0 ? repairHours / repairs : 0,
            cost, byAsset, byType);
    }
}
