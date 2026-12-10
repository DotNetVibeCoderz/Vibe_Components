using System.Collections.Concurrent;
using OilGas.Core.Events;

namespace OilGas.AssetManagement;

/// <summary>A stocked spare part with inventory-control parameters.</summary>
public sealed class SparePart
{
    public SparePart(string partNumber, string description, double unitCost)
    {
        PartNumber = partNumber; Description = description; UnitCost = unitCost;
    }

    public string PartNumber { get; }
    public string Description { get; set; }
    public double UnitCost { get; set; }
    public double OnHand { get; internal set; }
    public double OnOrder { get; internal set; }
    /// <summary>Expected annual demand (units/year).</summary>
    public double AnnualDemand { get; set; }
    /// <summary>Cost per purchase order.</summary>
    public double OrderingCost { get; set; } = 150;
    /// <summary>Annual holding cost as a fraction of unit cost (e.g. 0.25).</summary>
    public double HoldingRate { get; set; } = 0.25;
    public double LeadTimeDays { get; set; } = 30;
    public double SafetyStock { get; set; }
    /// <summary>Critical (insurance) spares are kept regardless of demand.</summary>
    public bool Critical { get; set; }

    /// <summary>Economic order quantity √(2DS/H).</summary>
    public double EconomicOrderQuantity => Inventory.Eoq(AnnualDemand, OrderingCost, UnitCost * HoldingRate);
    /// <summary>Reorder point = demand during lead time + safety stock.</summary>
    public double ReorderPoint => AnnualDemand / 365.0 * LeadTimeDays + SafetyStock;
    public bool BelowReorderPoint => OnHand + OnOrder <= ReorderPoint;
    public double StockValue => OnHand * UnitCost;
}

/// <summary>Inventory-control formulas.</summary>
public static class Inventory
{
    /// <summary>Economic order quantity √(2·D·S / H).</summary>
    public static double Eoq(double annualDemand, double orderingCost, double holdingCostPerUnitYear) =>
        annualDemand <= 0 || holdingCostPerUnitYear <= 0 ? 0 : Math.Sqrt(2 * annualDemand * orderingCost / holdingCostPerUnitYear);

    /// <summary>Safety stock z·σ_d·√L for daily demand standard deviation and lead time in days.</summary>
    public static double SafetyStock(double dailyDemandStdDev, double leadTimeDays, double serviceLevelZ = 1.65) =>
        serviceLevelZ * dailyDemandStdDev * Math.Sqrt(leadTimeDays);

    /// <summary>Total annual cost (ordering + holding) for an order quantity.</summary>
    public static double TotalAnnualCost(double annualDemand, double orderingCost, double holdingCostPerUnitYear, double orderQuantity) =>
        annualDemand / orderQuantity * orderingCost + orderQuantity / 2 * holdingCostPerUnitYear;
}

/// <summary>Stock transaction.</summary>
public sealed record StockTransaction(string PartNumber, double Quantity, string Kind, string? Reference, DateTime At);

public sealed record ReorderPointReachedEvent(string PartNumber, double OnHand, double ReorderPoint, double SuggestedOrderQuantity) : DomainEvent;

/// <summary>Spare-parts store with issue/receive transactions and reorder notifications. Thread-safe.</summary>
public sealed class SparePartsInventory(EventBus? bus = null)
{
    private readonly ConcurrentDictionary<string, SparePart> _parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<StockTransaction> _transactions = [];

    public IReadOnlyCollection<SparePart> Parts => [.. _parts.Values];
    public IReadOnlyList<StockTransaction> Transactions { get { lock (_transactions) return [.. _transactions]; } }

    public SparePart Add(SparePart part, double initialStock = 0)
    {
        part.OnHand = initialStock;
        if (!_parts.TryAdd(part.PartNumber, part)) throw new ArgumentException($"Part '{part.PartNumber}' exists.");
        return part;
    }

    public SparePart Get(string partNumber) => _parts.TryGetValue(partNumber, out var p) ? p : throw new KeyNotFoundException($"Part '{partNumber}' not found.");

    /// <summary>Issue stock (throws if insufficient). Publishes <see cref="ReorderPointReachedEvent"/> when crossing the reorder point.</summary>
    public SparePart Issue(string partNumber, double quantity, string? reference = null, DateTime? at = null)
    {
        var p = Get(partNumber);
        bool reorder;
        lock (p)
        {
            if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
            if (p.OnHand < quantity) throw new InvalidOperationException($"Insufficient stock of {partNumber}: {p.OnHand} < {quantity}.");
            bool wasAbove = p.OnHand + p.OnOrder > p.ReorderPoint;
            p.OnHand -= quantity;
            reorder = wasAbove && p.BelowReorderPoint;
        }
        lock (_transactions) _transactions.Add(new StockTransaction(partNumber, -quantity, "Issue", reference, at ?? DateTime.UtcNow));
        if (reorder) bus?.Publish(new ReorderPointReachedEvent(partNumber, p.OnHand, p.ReorderPoint, Math.Max(1, Math.Ceiling(p.EconomicOrderQuantity))));
        return p;
    }

    /// <summary>Place a purchase order (adds to on-order).</summary>
    public void Order(string partNumber, double quantity, string? reference = null, DateTime? at = null)
    {
        var p = Get(partNumber);
        lock (p) p.OnOrder += quantity;
        lock (_transactions) _transactions.Add(new StockTransaction(partNumber, quantity, "Order", reference, at ?? DateTime.UtcNow));
    }

    /// <summary>Receive stock (reduces on-order first).</summary>
    public void Receive(string partNumber, double quantity, string? reference = null, DateTime? at = null)
    {
        var p = Get(partNumber);
        lock (p)
        {
            p.OnHand += quantity;
            p.OnOrder = Math.Max(0, p.OnOrder - quantity);
        }
        lock (_transactions) _transactions.Add(new StockTransaction(partNumber, quantity, "Receive", reference, at ?? DateTime.UtcNow));
    }

    /// <summary>Parts at or below their reorder point.</summary>
    public IReadOnlyList<SparePart> BelowReorderPoint()
    {
        var l = new List<SparePart>();
        foreach (var p in _parts.Values) if (p.BelowReorderPoint) l.Add(p);
        return l;
    }

    public double TotalStockValue { get { double s = 0; foreach (var p in _parts.Values) s += p.StockValue; return s; } }
}
