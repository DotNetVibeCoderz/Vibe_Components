using System.Collections.Concurrent;

namespace OilGas.AssetManagement;

public enum PmTrigger : byte
{
    /// <summary>Fixed calendar interval (e.g. every 90 days).</summary>
    Calendar,
    /// <summary>Running-hours meter interval (e.g. every 4000 h), forecast from the asset's utilisation.</summary>
    Meter,
}

/// <summary>A preventive maintenance plan.</summary>
public sealed record PmPlan(string Id, string AssetId, string Title, PmTrigger Trigger)
{
    /// <summary>Calendar interval (Calendar trigger).</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromDays(90);
    /// <summary>Meter interval in running hours (Meter trigger).</summary>
    public double MeterInterval { get; init; } = 4000;
    /// <summary>Date the task was last performed (calendar baseline).</summary>
    public DateTime LastDone { get; init; }
    /// <summary>Meter reading when last performed (meter baseline).</summary>
    public double LastMeterReading { get; init; }
    public WorkOrderType WorkType { get; init; } = WorkOrderType.Preventive;
    public WorkOrderPriority Priority { get; init; } = WorkOrderPriority.Medium;
    public double EstimatedHours { get; init; } = 4;
    /// <summary>Days of tolerance after the due date before the PM counts as late (compliance window).</summary>
    public double GraceDays { get; init; } = 7;
    public string? Instructions { get; init; }
}

/// <summary>A forecast PM occurrence.</summary>
public sealed record PmDue(PmPlan Plan, DateTime DueDate, double? MeterAtDue, bool Overdue);

/// <summary>
/// Preventive maintenance scheduler: forecasts calendar- and meter-based occurrences over a horizon and generates
/// work orders (idempotently — an occurrence is only generated once).
/// </summary>
public sealed class PmScheduler(AssetRegistry assets)
{
    private readonly ConcurrentDictionary<string, PmPlan> _plans = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _lastGenerated = new(StringComparer.OrdinalIgnoreCase);

    public AssetRegistry Assets { get; } = assets;
    public IReadOnlyCollection<PmPlan> Plans => [.. _plans.Values];

    public PmPlan Add(PmPlan plan)
    {
        Assets.Get(plan.AssetId);
        _plans[plan.Id] = plan;
        return plan;
    }

    public PmPlan Get(string id) => _plans[id];

    /// <summary>Record completion: resets the plan baseline (date and meter).</summary>
    public PmPlan MarkDone(string planId, DateTime at, double? meterReading = null)
    {
        var p = _plans[planId];
        var updated = p with { LastDone = at, LastMeterReading = meterReading ?? Assets.Get(p.AssetId).RuntimeHours };
        _plans[planId] = updated;
        _lastGenerated.TryRemove(planId, out _);
        return updated;
    }

    /// <summary>Forecast occurrences due up to <paramref name="to"/>. Overdue occurrences (before <paramref name="from"/>) appear once with Overdue = true.</summary>
    public IReadOnlyList<PmDue> Forecast(DateTime from, DateTime to)
    {
        var result = new List<PmDue>();
        foreach (var p in _plans.Values)
        {
            if (p.Trigger == PmTrigger.Calendar)
            {
                if (p.Interval <= TimeSpan.Zero) continue;
                var due = p.LastDone + p.Interval;
                if (due < from)
                {
                    // collapse missed occurrences into one overdue item at the latest missed date
                    while (due + p.Interval < from) due += p.Interval;
                    result.Add(new PmDue(p, due, null, true));
                    due += p.Interval;
                }
                for (; due <= to; due += p.Interval) result.Add(new PmDue(p, due, null, false));
            }
            else
            {
                if (p.MeterInterval <= 0) continue;
                var asset = Assets.Get(p.AssetId);
                double meterNow = Math.Max(asset.RuntimeHours, p.LastMeterReading);
                double rate = Math.Max(1e-6, asset.RunHoursPerDay);
                double nextMeter = p.LastMeterReading + p.MeterInterval;
                if (nextMeter <= meterNow)
                {
                    result.Add(new PmDue(p, from, nextMeter, true));
                    while (nextMeter <= meterNow) nextMeter += p.MeterInterval;
                }
                while (true)
                {
                    var due = from.AddDays((nextMeter - meterNow) / rate);
                    if (due > to) break;
                    result.Add(new PmDue(p, due, nextMeter, false));
                    nextMeter += p.MeterInterval;
                }
            }
        }
        result.Sort((a, b) => a.DueDate.CompareTo(b.DueDate));
        return result;
    }

    /// <summary>Create work orders for occurrences due within [from, to] that were not generated yet.</summary>
    public IReadOnlyList<WorkOrder> GenerateWorkOrders(WorkOrderManager manager, DateTime from, DateTime to, DateTime? now = null)
    {
        var created = new List<WorkOrder>();
        foreach (var d in Forecast(from, to))
        {
            if (_lastGenerated.TryGetValue(d.Plan.Id, out var last) && d.DueDate <= last) continue;
            var title = d.MeterAtDue is { } m ? $"{d.Plan.Title} @ {m:0} h" : d.Plan.Title;
            var wo = manager.Create(d.Plan.AssetId, title, d.Plan.WorkType, d.Overdue ? WorkOrderPriority.High : d.Plan.Priority,
                createdAt: now ?? from, dueDate: d.DueDate, description: d.Plan.Instructions, pmPlanId: d.Plan.Id, source: "PM", estimatedHours: d.Plan.EstimatedHours);
            _lastGenerated[d.Plan.Id] = d.DueDate;
            created.Add(wo);
        }
        return created;
    }
}
