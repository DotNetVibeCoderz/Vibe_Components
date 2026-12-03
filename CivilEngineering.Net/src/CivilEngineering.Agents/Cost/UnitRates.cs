using System.Globalization;
using System.Text.Json;
using CivilEngineering.Agents.Tools;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Quantities;

namespace CivilEngineering.Agents.Cost;

/// <summary>Which measured quantity a unit rate multiplies.</summary>
public enum RateBasis
{
    /// <summary>Volume, per m³.</summary>
    Volume,
    /// <summary>Area, per m² (wall face, slab plan, opening).</summary>
    Area,
    /// <summary>Length, per m.</summary>
    Length,
    /// <summary>Number of elements.</summary>
    Count,
    /// <summary>Steel mass, per kg (volume × 7850 kg/m³).</summary>
    SteelMass,
}

/// <summary>A unit rate and the elements it applies to.</summary>
/// <param name="Code">Item code.</param>
/// <param name="Description">Work item.</param>
/// <param name="IfcType">IFC type priced by this rate (subtypes included).</param>
/// <param name="Material">Text that the element's material must contain (ignoring case), or null for any material.</param>
/// <param name="Basis">Quantity multiplied.</param>
/// <param name="Rate">Price per unit.</param>
public sealed record UnitRate(string Code, string Description, string IfcType, string? Material, RateBasis Basis, double Rate)
{
    /// <summary>Unit symbol of the basis.</summary>
    public string Unit => Basis switch { RateBasis.Volume => "m3", RateBasis.Area => "m2", RateBasis.Length => "m", RateBasis.SteelMass => "kg", _ => "pcs" };

    /// <summary>True when the rate applies to an element.</summary>
    public bool Matches(ElementQuantities item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return IfcTypes.IsSubtypeOf(item.IfcType, IfcType)
            && (Material is null || item.Material?.Contains(Material, StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>The measured quantity, or null when the element does not have it.</summary>
    public double? QuantityOf(ElementQuantities item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Basis switch
        {
            RateBasis.Volume => item.Volume,
            RateBasis.Area => item.Area,
            RateBasis.Length => item.Length,
            RateBasis.SteelMass => item.Volume * 7850,
            _ => item.Count,
        };
    }
}

/// <summary>
/// An ordered list of unit rates; the first matching rate prices an element. The built-in <see cref="Illustrative"/>
/// table exists to demonstrate the workflow. Its prices are made-up round numbers: <b>not official AHSP prices</b>,
/// not a survey, and not valid for tenders or budgets.
/// </summary>
/// <param name="Currency">Currency code.</param>
/// <param name="Source">Origin of the prices, repeated in every estimate.</param>
/// <param name="Rates">Rates in matching order.</param>
public sealed record UnitRateTable(string Currency, string Source, IReadOnlyList<UnitRate> Rates)
{
    /// <summary>Label attached to every estimate that uses the built-in prices.</summary>
    public const string IllustrativeNotice = "Illustrative rates, not official AHSP prices. Replace them with local prices before any real use.";

    /// <summary>Built-in illustrative all-in rates in Indonesian rupiah (material, labour and equipment, before overhead and tax).</summary>
    public static UnitRateTable Illustrative { get; } = new("IDR", IllustrativeNotice,
    [
        new("STL-01", "Structural steel beam, supplied and erected", "IfcBeam", "steel", RateBasis.SteelMass, 28_000),
        new("STL-02", "Structural steel column, supplied and erected", "IfcColumn", "steel", RateBasis.SteelMass, 28_000),
        new("STL-03", "Steel member or bracing, supplied and erected", "IfcMember", null, RateBasis.SteelMass, 30_000),
        new("CON-01", "Reinforced concrete column incl. rebar and formwork", "IfcColumn", null, RateBasis.Volume, 6_200_000),
        new("CON-02", "Reinforced concrete beam incl. rebar and formwork", "IfcBeam", null, RateBasis.Volume, 5_800_000),
        new("CON-03", "Reinforced concrete slab incl. rebar and formwork", "IfcSlab", null, RateBasis.Volume, 4_600_000),
        new("CON-04", "Reinforced concrete footing incl. rebar and formwork", "IfcFooting", null, RateBasis.Volume, 3_800_000),
        new("CON-05", "Bored or driven pile", "IfcPile", null, RateBasis.Length, 850_000),
        new("CON-06", "Reinforced concrete wall incl. rebar and formwork", "IfcWall", "concrete", RateBasis.Volume, 5_200_000),
        new("CON-07", "Reinforced concrete stair incl. rebar and formwork", "IfcStair", null, RateBasis.Volume, 6_500_000),
        new("ARC-01", "Masonry wall, plastered and painted both sides", "IfcWall", null, RateBasis.Area, 375_000),
        new("ARC-02", "Aluminium window with glass", "IfcWindow", null, RateBasis.Area, 1_750_000),
        new("ARC-03", "Door leaf with frame and hardware", "IfcDoor", null, RateBasis.Count, 3_500_000),
        new("ARC-04", "Roof covering", "IfcRoof", null, RateBasis.Area, 325_000),
        new("ARC-05", "Floor, wall or ceiling finish", "IfcCovering", null, RateBasis.Area, 275_000),
        new("ARC-06", "Curtain wall", "IfcCurtainWall", null, RateBasis.Area, 2_750_000),
        new("ARC-07", "Railing", "IfcRailing", null, RateBasis.Length, 850_000),
        new("MEP-01", "Galvanised steel air duct with insulation", "IfcDuctSegment", null, RateBasis.Length, 650_000),
        new("MEP-02", "Piping with supports", "IfcPipeSegment", null, RateBasis.Length, 185_000),
    ]);

    /// <summary>The first rate that applies to an element, or null.</summary>
    public UnitRate? Find(ElementQuantities item)
    {
        foreach (var r in Rates)
            if (r.Matches(item)) return r;
        return null;
    }

    /// <summary>
    /// Reads rates from JSON and, unless <c>replaceDefaults</c> is true, puts them in front of <see cref="Illustrative"/>:
    /// <code>
    /// { "currency": "IDR", "source": "Unit prices, Bandung 2026", "replaceDefaults": false,
    ///   "rates": [ { "code": "CON-02", "description": "RC beam", "ifcType": "IfcBeam", "material": "concrete", "basis": "volume", "rate": 6100000 } ] }
    /// </code>
    /// A rate with the code of a built-in rate replaces it. <c>basis</c> is volume, area, length, count or steelMass.
    /// </summary>
    /// <exception cref="FormatException">The document is invalid; the message names the entry.</exception>
    public static UnitRateTable Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return Parse(doc.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid unit-rate JSON: {ex.Message}", ex);
        }
    }

    /// <summary>Reads rates from a JSON file. See <see cref="Parse(string)"/>.</summary>
    public static UnitRateTable Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>Reads rates from a JSON element. See <see cref="Parse(string)"/>.</summary>
    /// <exception cref="FormatException">The document is invalid.</exception>
    public static UnitRateTable Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("rates", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new FormatException("The unit-rate document needs a \"rates\" array.");
        var rates = new List<UnitRate>();
        int i = 0;
        foreach (var r in list.EnumerateArray())
        {
            i++;
            if (r.ValueKind != JsonValueKind.Object) throw new FormatException($"Unit rate {i} must be an object.");
            string Text(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
                ? v.GetString()!.Trim() : throw new FormatException($"Unit rate {i} needs the text \"{name}\".");
            string? Optional(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string type = Text("ifcType"), code = Optional("code") ?? $"USR-{i.ToString("00", CultureInfo.InvariantCulture)}";
            if (!Enum.TryParse<RateBasis>(Text("basis").Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out var basis) || !Enum.IsDefined(basis))
                throw new FormatException($"Unit rate {i} ({code}): \"basis\" must be volume, area, length, count or steelMass.");
            if (!r.TryGetProperty("rate", out var p) || p.ValueKind != JsonValueKind.Number || !double.IsFinite(p.GetDouble()) || p.GetDouble() < 0)
                throw new FormatException($"Unit rate {i} ({code}) needs a non-negative number \"rate\".");
            rates.Add(new UnitRate(code, Optional("description") ?? type, type, Optional("material"), basis, p.GetDouble()));
        }

        string currency = root.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : Illustrative.Currency;
        string source = root.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "User-supplied unit rates";
        bool replace = root.TryGetProperty("replaceDefaults", out var rd) && rd.ValueKind == JsonValueKind.True;
        if (replace) return new UnitRateTable(currency, source, rates);
        if (!currency.Equals(Illustrative.Currency, StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"The built-in rates are in {Illustrative.Currency}. Set \"replaceDefaults\": true to use {currency} rates only.");
        var codes = rates.Select(x => x.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new UnitRateTable(currency, $"{source}. Items without a supplied rate use: {IllustrativeNotice}", [.. rates, .. Illustrative.Rates.Where(x => !codes.Contains(x.Code))]);
    }
}

/// <summary>One priced line of a cost estimate.</summary>
/// <param name="Rate">Applied unit rate.</param>
/// <param name="Elements">Number of elements.</param>
/// <param name="Quantity">Total quantity in the rate's unit.</param>
public sealed record CostLine(UnitRate Rate, int Elements, double Quantity)
{
    /// <summary>Line amount.</summary>
    public double Amount => Quantity * Rate.Rate;
}

/// <summary>Elements that could not be priced.</summary>
/// <param name="IfcType">IFC type.</param>
/// <param name="Count">Number of elements.</param>
/// <param name="Reason">Why there is no price.</param>
public sealed record UnpricedItem(string IfcType, int Count, string Reason);

/// <summary>Cost estimate of a BIM quantity takeoff.</summary>
/// <param name="Table">Rates used.</param>
/// <param name="Lines">Priced lines in rate order.</param>
/// <param name="Unpriced">Elements without a matching rate or quantity.</param>
/// <param name="OverheadProfitPercent">Overhead and profit on the direct cost, %.</param>
/// <param name="TaxPercent">Value-added tax (PPN) on the direct cost plus overhead and profit, %.</param>
public sealed record CostEstimate(UnitRateTable Table, IReadOnlyList<CostLine> Lines, IReadOnlyList<UnpricedItem> Unpriced, double OverheadProfitPercent, double TaxPercent)
{
    /// <summary>Sum of the lines.</summary>
    public double DirectCost => Lines.Sum(l => l.Amount);

    /// <summary>Overhead and profit.</summary>
    public double OverheadProfit => DirectCost * OverheadProfitPercent / 100;

    /// <summary>Tax.</summary>
    public double Tax => (DirectCost + OverheadProfit) * TaxPercent / 100;

    /// <summary>Grand total.</summary>
    public double Total => DirectCost + OverheadProfit + Tax;

    /// <summary>Prices a takeoff: each element uses the first matching rate, and elements without one are reported, never silently dropped.</summary>
    public static CostEstimate Compute(QuantityTakeoff takeoff, UnitRateTable? table = null, double overheadProfitPercent = 10, double taxPercent = 11)
    {
        ArgumentNullException.ThrowIfNull(takeoff);
        if (!(overheadProfitPercent >= 0) || !double.IsFinite(overheadProfitPercent)) throw new ToolInputException("Overhead and profit must not be negative.");
        if (!(taxPercent >= 0) || !double.IsFinite(taxPercent)) throw new ToolInputException("Tax must not be negative.");
        table ??= UnitRateTable.Illustrative;
        var sums = new Dictionary<UnitRate, (int Count, double Quantity)>();
        var unpriced = new Dictionary<(string Type, string Reason), int>();
        foreach (var item in takeoff.Items)
        {
            var rate = table.Find(item);
            var quantity = rate?.QuantityOf(item);
            if (rate is null || quantity is not > 0)
            {
                var key = (item.IfcType, rate is null ? "no matching unit rate" : $"no {rate.Basis.ToString().ToLowerInvariant()} quantity in the model");
                unpriced[key] = unpriced.GetValueOrDefault(key) + 1;
                continue;
            }
            var (count, total) = sums.GetValueOrDefault(rate);
            sums[rate] = (count + 1, total + quantity.Value);
        }
        return new CostEstimate(table, [.. table.Rates.Where(sums.ContainsKey).Select(r => new CostLine(r, sums[r].Count, sums[r].Quantity))],
            [.. unpriced.Select(u => new UnpricedItem(u.Key.Type, u.Value, u.Key.Reason)).OrderBy(u => u.IfcType, StringComparer.Ordinal)], overheadProfitPercent, taxPercent);
    }
}
