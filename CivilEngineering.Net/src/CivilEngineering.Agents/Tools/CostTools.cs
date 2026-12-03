using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Cost;
using CivilEngineering.AI.Tools;
using CivilEngineering.BIM.Quantities;
using static CivilEngineering.Agents.Tools.ToolJson;

namespace CivilEngineering.Agents.Tools;

/// <summary>Cost estimation tools: BIM quantities × unit rates.</summary>
public static class CostTools
{
    /// <summary>Creates the tools.</summary>
    public static IReadOnlyList<Tool> Create(EngineeringToolContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return
        [
            EngineeringTool.Create("cost_estimate",
                "Estimates construction cost from an IFC quantity takeoff and unit rates, with overhead and profit, and tax. The built-in IDR rates are illustrative, NOT official AHSP prices: always say so. Override them with rates or rates_path.",
                JsonSchema.Object()
                    .String("ifc_path", "IFC file path, or \"sample\" for the built-in three-storey office (default)", required: false)
                    .String("rates_path", "JSON file with unit rates", required: false)
                    .ArrayOfObjects("rates", JsonSchema.Object()
                        .String("code", "Item code; the code of a built-in rate replaces that rate", required: false)
                        .String("description", "Work item", required: false)
                        .String("ifcType", "IFC type, e.g. IfcBeam")
                        .String("material", "Text the material name must contain", required: false)
                        .String("basis", "Quantity to multiply", enumValues: ["volume", "area", "length", "count", "steelMass"])
                        .Number("rate", "Price in IDR per m3, m2, m, piece or kg", minimum: 0), "Unit rates that take precedence over the built-in table", required: false)
                    .Number("overhead_profit_percent", "Overhead and profit (default 10)", required: false, minimum: 0, maximum: 100)
                    .Number("tax_percent", "Value-added tax PPN (default 11)", required: false, minimum: 0, maximum: 100),
                args =>
                {
                    if (args.Has("rates") && args.Has("rates_path")) throw new ToolInputException("Give either 'rates' or 'rates_path' (not both).");
                    var table = args.Has("rates_path") ? UnitRateTable.Load(context.ResolveFile(args.GetRequiredString("rates_path"), ".json"))
                        : args.Has("rates") ? UnitRateTable.Parse(args) : UnitRateTable.Illustrative;
                    var ifc = context.LoadIfc(args.GetString("ifc_path"));
                    var e = CostEstimate.Compute(QuantityTakeoff.Compute(ifc.Model, ifc.Geometry), table, args.GetDouble("overhead_profit_percent", 10), args.GetDouble("tax_percent", 11));
                    return Write(EstimateJson(e, ifc.Source));
                }),

            EngineeringTool.Create("cost_unit_rates",
                "Lists the built-in illustrative unit rates (IDR, NOT official AHSP prices) with the IFC types they apply to.",
                JsonSchema.Object(),
                _ => Write(new JsonObject
                {
                    ["currency"] = UnitRateTable.Illustrative.Currency, ["source"] = UnitRateTable.Illustrative.Source,
                    ["rates"] = Array(UnitRateTable.Illustrative.Rates, r => new JsonObject
                    {
                        ["code"] = r.Code, ["description"] = r.Description, ["ifc_type"] = r.IfcType, ["material"] = r.Material ?? "any", ["rate"] = r.Rate, ["per"] = r.Unit,
                    }),
                })),
        ];
    }

    private static JsonObject EstimateJson(CostEstimate e, string source)
    {
        var o = new JsonObject
        {
            ["source"] = source, ["currency"] = e.Table.Currency, ["total"] = Math.Round(e.Total), ["direct_cost"] = Math.Round(e.DirectCost),
            ["overhead_profit_percent"] = Num(e.OverheadProfitPercent), ["overhead_profit"] = Math.Round(e.OverheadProfit), ["tax_percent"] = Num(e.TaxPercent), ["tax"] = Math.Round(e.Tax),
            ["lines"] = Array(e.Lines, l => new JsonObject
            {
                ["code"] = l.Rate.Code, ["description"] = l.Rate.Description, ["elements"] = l.Elements, ["quantity"] = Num(l.Quantity, 6), ["unit"] = l.Rate.Unit, ["rate"] = l.Rate.Rate, ["amount"] = Math.Round(l.Amount),
            }),
            ["rates_source"] = e.Table.Source,
        };
        if (e.Unpriced.Count > 0) o["unpriced"] = Array(e.Unpriced, u => new JsonObject { ["type"] = u.IfcType, ["count"] = u.Count, ["reason"] = u.Reason });
        return o;
    }
}
