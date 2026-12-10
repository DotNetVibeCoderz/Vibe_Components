using System.Collections.Concurrent;
using OilGas.Core.Events;

namespace OilGas.AssetManagement;

/// <summary>Work order lifecycle.</summary>
public enum WorkOrderStatus : byte { Requested, Approved, Planned, Scheduled, InProgress, Completed, Closed, Cancelled, OnHold }

public enum WorkOrderType : byte { Corrective, Preventive, Predictive, Inspection, Emergency }

public enum WorkOrderPriority : byte { Low = 1, Medium = 2, High = 3, Emergency = 4 }

/// <summary>Labor booking.</summary>
public sealed record LaborEntry(string Craft, double Hours, double RatePerHour, string? Technician = null)
{
    public double Cost => Hours * RatePerHour;
}

/// <summary>Spare part consumption.</summary>
public sealed record PartUsage(string PartNumber, double Quantity, double UnitCost)
{
    public double Cost => Quantity * UnitCost;
}

/// <summary>Status transition record.</summary>
public sealed record StatusChange(WorkOrderStatus From, WorkOrderStatus To, DateTime At, string? By);

/// <summary>A maintenance work order.</summary>
public sealed class WorkOrder
{
    private readonly List<LaborEntry> _labor = [];
    private readonly List<PartUsage> _parts = [];
    private readonly List<StatusChange> _history = [];

    internal WorkOrder(string id, string assetId, string title, WorkOrderType type, WorkOrderPriority priority, DateTime createdAt)
    {
        Id = id; AssetId = assetId; Title = title; Type = type; Priority = priority; CreatedAt = createdAt;
    }

    public string Id { get; }
    public string AssetId { get; }
    public string Title { get; set; }
    public string Description { get; set; } = "";
    public WorkOrderType Type { get; }
    public WorkOrderPriority Priority { get; set; }
    public WorkOrderStatus Status { get; internal set; } = WorkOrderStatus.Requested;
    public DateTime CreatedAt { get; }
    public DateTime? DueDate { get; set; }
    public DateTime? ScheduledStart { get; set; }
    public DateTime? StartedAt { get; internal set; }
    public DateTime? CompletedAt { get; internal set; }
    public DateTime? ClosedAt { get; internal set; }
    /// <summary>Planned labor hours (estimate).</summary>
    public double EstimatedHours { get; set; }
    /// <summary>Equipment downtime caused by the failure/repair (for MTTR).</summary>
    public TimeSpan? Downtime { get; set; }
    public string? FailureMode { get; set; }
    public string? PmPlanId { get; init; }
    public string? Source { get; init; }
    public double OtherCost { get; set; }
    public IReadOnlyList<LaborEntry> Labor => _labor;
    public IReadOnlyList<PartUsage> Parts => _parts;
    public IReadOnlyList<StatusChange> History => _history;
    public double LaborCost { get { double s = 0; foreach (var l in _labor) s += l.Cost; return s; } }
    public double PartsCost { get { double s = 0; foreach (var p in _parts) s += p.Cost; return s; } }
    public double TotalCost => LaborCost + PartsCost + OtherCost;
    public double ActualHours { get { double s = 0; foreach (var l in _labor) s += l.Hours; return s; } }
    public bool IsOpen => Status is not (WorkOrderStatus.Completed or WorkOrderStatus.Closed or WorkOrderStatus.Cancelled);

    internal void AddLabor(LaborEntry e) => _labor.Add(e);
    internal void AddPart(PartUsage p) => _parts.Add(p);
    internal void AddHistory(StatusChange c) => _history.Add(c);

    /// <summary>Allowed lifecycle transitions.</summary>
    public static bool CanTransition(WorkOrderStatus from, WorkOrderStatus to) => (from, to) switch
    {
        (WorkOrderStatus.Requested, WorkOrderStatus.Approved) => true,
        (WorkOrderStatus.Approved, WorkOrderStatus.Planned) => true,
        (WorkOrderStatus.Planned, WorkOrderStatus.Scheduled) => true,
        (WorkOrderStatus.Scheduled, WorkOrderStatus.InProgress) => true,
        (WorkOrderStatus.Approved or WorkOrderStatus.Planned, WorkOrderStatus.InProgress) => true, // break-in work
        (WorkOrderStatus.InProgress, WorkOrderStatus.Completed) => true,
        (WorkOrderStatus.Completed, WorkOrderStatus.Closed) => true,
        (WorkOrderStatus.InProgress or WorkOrderStatus.Scheduled or WorkOrderStatus.Planned, WorkOrderStatus.OnHold) => true,
        (WorkOrderStatus.OnHold, WorkOrderStatus.Planned or WorkOrderStatus.Scheduled or WorkOrderStatus.InProgress) => true,
        (WorkOrderStatus.Requested or WorkOrderStatus.Approved or WorkOrderStatus.Planned or WorkOrderStatus.Scheduled or WorkOrderStatus.OnHold, WorkOrderStatus.Cancelled) => true,
        _ => false,
    };

    public override string ToString() => $"{Id} [{Status}] {Type} {Title} ({AssetId})";
}

public sealed record WorkOrderCreatedEvent(string WorkOrderId, string AssetId, WorkOrderType Type, WorkOrderPriority Priority, string Title) : DomainEvent;
public sealed record WorkOrderStatusChangedEvent(string WorkOrderId, string AssetId, WorkOrderStatus From, WorkOrderStatus To) : DomainEvent;
public sealed record WorkOrderCompletedEvent(string WorkOrderId, string AssetId, double TotalCost, TimeSpan? Downtime) : DomainEvent;

/// <summary>Creates and manages work orders through their lifecycle; publishes events and consumes inventory.</summary>
public sealed class WorkOrderManager
{
    private readonly ConcurrentDictionary<string, WorkOrder> _orders = new(StringComparer.OrdinalIgnoreCase);
    private int _seq;

    public WorkOrderManager(EventBus? bus = null, AssetRegistry? assets = null, SparePartsInventory? inventory = null)
    {
        Bus = bus; Assets = assets; Inventory = inventory;
    }

    public EventBus? Bus { get; }
    public AssetRegistry? Assets { get; }
    public SparePartsInventory? Inventory { get; }
    /// <summary>Prefix for generated ids.</summary>
    public string IdPrefix { get; init; } = "WO";

    public IReadOnlyList<WorkOrder> All
    {
        get
        {
            var l = new List<WorkOrder>(_orders.Values);
            l.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            return l;
        }
    }

    public WorkOrder Get(string id) => _orders.TryGetValue(id, out var w) ? w : throw new KeyNotFoundException($"Work order '{id}' not found.");

    /// <summary>Create a new work order in <see cref="WorkOrderStatus.Requested"/> and publish <see cref="WorkOrderCreatedEvent"/>.</summary>
    public WorkOrder Create(string assetId, string title, WorkOrderType type, WorkOrderPriority priority = WorkOrderPriority.Medium,
        DateTime? createdAt = null, DateTime? dueDate = null, string? description = null, string? pmPlanId = null, string? source = null, double estimatedHours = 0)
    {
        if (Assets is not null && !Assets.TryGet(assetId, out _)) throw new KeyNotFoundException($"Asset '{assetId}' not found.");
        var id = $"{IdPrefix}-{Interlocked.Increment(ref _seq):000000}";
        var wo = new WorkOrder(id, assetId, title, type, priority, createdAt ?? DateTime.UtcNow)
        {
            DueDate = dueDate, Description = description ?? "", PmPlanId = pmPlanId, Source = source, EstimatedHours = estimatedHours,
        };
        _orders[id] = wo;
        Bus?.Publish(new WorkOrderCreatedEvent(id, assetId, type, priority, title));
        return wo;
    }

    /// <summary>Move a work order to a new status (validated against the lifecycle).</summary>
    public WorkOrder Transition(string id, WorkOrderStatus to, DateTime? at = null, string? by = null)
    {
        var wo = Get(id);
        WorkOrderStatus from;
        var ts = at ?? DateTime.UtcNow;
        lock (wo)
        {
            from = wo.Status;
            if (!WorkOrder.CanTransition(from, to)) throw new InvalidOperationException($"Invalid transition {from} → {to} for {id}.");
            wo.Status = to;
            if (to == WorkOrderStatus.InProgress && wo.StartedAt is null) wo.StartedAt = ts;
            if (to == WorkOrderStatus.Completed) wo.CompletedAt = ts;
            if (to == WorkOrderStatus.Closed) wo.ClosedAt = ts;
            wo.AddHistory(new StatusChange(from, to, ts, by));
        }
        Bus?.Publish(new WorkOrderStatusChangedEvent(id, wo.AssetId, from, to));
        if (to == WorkOrderStatus.Completed) Bus?.Publish(new WorkOrderCompletedEvent(id, wo.AssetId, wo.TotalCost, wo.Downtime));
        return wo;
    }

    /// <summary>Approve → Plan → Schedule in one call.</summary>
    public WorkOrder ApproveAndSchedule(string id, DateTime scheduledStart, DateTime? at = null)
    {
        var wo = Get(id);
        if (wo.Status == WorkOrderStatus.Requested) Transition(id, WorkOrderStatus.Approved, at);
        if (wo.Status == WorkOrderStatus.Approved) Transition(id, WorkOrderStatus.Planned, at);
        wo.ScheduledStart = scheduledStart;
        if (wo.Status == WorkOrderStatus.Planned) Transition(id, WorkOrderStatus.Scheduled, at);
        return wo;
    }

    /// <summary>Complete a work order (auto-advancing through intermediate states) recording downtime.</summary>
    public WorkOrder Complete(string id, DateTime? at = null, TimeSpan? downtime = null, string? failureMode = null)
    {
        var wo = Get(id);
        var ts = at ?? DateTime.UtcNow;
        if (wo.Status == WorkOrderStatus.Requested) Transition(id, WorkOrderStatus.Approved, ts);
        if (wo.Status is WorkOrderStatus.Approved or WorkOrderStatus.Planned or WorkOrderStatus.Scheduled) Transition(id, WorkOrderStatus.InProgress, downtime is { } d ? ts - d : ts);
        if (downtime is not null) wo.Downtime = downtime;
        if (failureMode is not null) wo.FailureMode = failureMode;
        return Transition(id, WorkOrderStatus.Completed, ts);
    }

    public void AddLabor(string id, LaborEntry entry) { var wo = Get(id); lock (wo) wo.AddLabor(entry); }

    /// <summary>Issue a part to a work order; deducts stock when an inventory is attached (unit cost from inventory).</summary>
    public void IssuePart(string id, string partNumber, double quantity, double? unitCost = null)
    {
        var wo = Get(id);
        double cost = unitCost ?? 0;
        if (Inventory is not null)
        {
            var part = Inventory.Issue(partNumber, quantity, id);
            cost = unitCost ?? part.UnitCost;
        }
        lock (wo) wo.AddPart(new PartUsage(partNumber, quantity, cost));
    }

    /// <summary>Open work orders (backlog).</summary>
    public IReadOnlyList<WorkOrder> Backlog()
    {
        var l = new List<WorkOrder>();
        foreach (var w in _orders.Values) if (w.IsOpen) l.Add(w);
        l.Sort((a, b) => b.Priority != a.Priority ? b.Priority.CompareTo(a.Priority) : a.CreatedAt.CompareTo(b.CreatedAt));
        return l;
    }

    public IReadOnlyList<WorkOrder> ForAsset(string assetId)
    {
        var l = new List<WorkOrder>();
        foreach (var w in _orders.Values) if (string.Equals(w.AssetId, assetId, StringComparison.OrdinalIgnoreCase)) l.Add(w);
        l.Sort((a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
        return l;
    }

    /// <summary>True if an open work order exists for the asset with the given source tag (deduplication for automated triggers).</summary>
    public bool HasOpen(string assetId, string? source = null)
    {
        foreach (var w in _orders.Values)
            if (w.IsOpen && string.Equals(w.AssetId, assetId, StringComparison.OrdinalIgnoreCase) && (source is null || w.Source == source)) return true;
        return false;
    }
}
