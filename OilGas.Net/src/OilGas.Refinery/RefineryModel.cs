namespace OilGas.Refinery;

/// <summary>Refinery configuration: unit capacities (bbl/d) and operating severities.</summary>
public sealed record RefineryConfiguration
{
    /// <summary>Crude distillation capacity.</summary>
    public double CduCapacityBpd { get; init; } = 100_000;
    /// <summary>Vacuum distillation capacity.</summary>
    public double VduCapacityBpd { get; init; } = 50_000;
    /// <summary>FCC capacity.</summary>
    public double FccCapacityBpd { get; init; } = 25_000;
    /// <summary>Hydrocracker capacity.</summary>
    public double HydrocrackerCapacityBpd { get; init; } = 15_000;
    /// <summary>Catalytic reformer capacity.</summary>
    public double ReformerCapacityBpd { get; init; } = 20_000;
    /// <summary>Delayed coker capacity.</summary>
    public double CokerCapacityBpd { get; init; } = 20_000;
    /// <summary>Fraction of VGO routed to FCC (rest to hydrocracker).</summary>
    public double FccShareOfVgo { get; init; } = 0.6;
    /// <summary>FCC catalyst/oil ratio.</summary>
    public double FccCatOilRatio { get; init; } = 6;
    /// <summary>FCC riser outlet temperature, °C.</summary>
    public double FccRiserOutletC { get; init; } = 520;
    /// <summary>Hydrocracker conversion (0–1).</summary>
    public double HydrocrackerConversion { get; init; } = 0.8;
    /// <summary>Hydrocracker mode.</summary>
    public HydrocrackerMode HydrocrackerMode { get; init; } = HydrocrackerMode.MaxDistillate;
    /// <summary>Reformer severity (reformate RON).</summary>
    public double ReformerTargetRon { get; init; } = 98;

    /// <summary>Configuration with effectively unlimited conversion capacity (for per-barrel yield vectors).</summary>
    public RefineryConfiguration Unlimited() => this with
    {
        CduCapacityBpd = 1e12, VduCapacityBpd = 1e12, FccCapacityBpd = 1e12, HydrocrackerCapacityBpd = 1e12,
        ReformerCapacityBpd = 1e12, CokerCapacityBpd = 1e12,
    };
}

/// <summary>Market prices. Liquids in USD/bbl; coke, fuel gas and hydrogen in USD/t.</summary>
public sealed record RefineryPrices
{
    /// <summary>Crude price, USD/bbl.</summary>
    public double CrudeUsdPerBbl { get; init; } = 75;
    /// <summary>LPG, USD/bbl.</summary>
    public double LpgUsdPerBbl { get; init; } = 45;
    /// <summary>Gasoline, USD/bbl.</summary>
    public double GasolineUsdPerBbl { get; init; } = 95;
    /// <summary>Jet/kerosene, USD/bbl.</summary>
    public double JetUsdPerBbl { get; init; } = 100;
    /// <summary>Diesel, USD/bbl.</summary>
    public double DieselUsdPerBbl { get; init; } = 102;
    /// <summary>Fuel oil, USD/bbl.</summary>
    public double FuelOilUsdPerBbl { get; init; } = 65;
    /// <summary>Petroleum coke, USD/t.</summary>
    public double CokeUsdPerTonne { get; init; } = 60;
    /// <summary>Fuel gas (fuel-oil equivalent credit), USD/t.</summary>
    public double FuelGasUsdPerTonne { get; init; } = 300;
    /// <summary>Hydrogen (purchase price for deficits, credit for surplus), USD/t.</summary>
    public double HydrogenUsdPerTonne { get; init; } = 2000;
    /// <summary>Variable operating cost per barrel of crude, USD/bbl.</summary>
    public double OpexUsdPerBbl { get; init; } = 4;
}

/// <summary>A blended product pool.</summary>
/// <param name="Name">Pool name: LPG, Gasoline, Jet, Diesel, FuelOil, Coke, FuelGas.</param>
/// <param name="VolumeBpd">Volume, bbl/d (0 for coke/fuel gas).</param>
/// <param name="MassTpd">Mass, t/d.</param>
/// <param name="SulfurWtPct">Mass-blended sulfur, wt%.</param>
/// <param name="Ron">Linear-volumetric RON (gasoline pool only).</param>
/// <param name="ValueUsdPerDay">Revenue from this pool.</param>
/// <param name="Components">Contributing streams.</param>
public sealed record ProductPool(string Name, double VolumeBpd, double MassTpd, double SulfurWtPct, double Ron, double ValueUsdPerDay, IReadOnlyList<RefineryStream> Components);

/// <summary>Whole-refinery simulation result.</summary>
public sealed record RefineryResult(
    double CrudeBpd, double CrudeTpd,
    IReadOnlyList<UnitResult> Units, IReadOnlyList<ProductPool> Pools,
    double NetHydrogenTpd, double RevenueUsdPerDay, double CrudeCostUsdPerDay, double OpexUsdPerDay, double HydrogenCostUsdPerDay,
    double MarginUsdPerDay, double MarginUsdPerBbl, double MassClosurePct, FccResult? Fcc)
{
    /// <summary>Find a pool by name.</summary>
    public ProductPool Pool(string name)
    {
        foreach (var p in Pools) if (p.Name == name) return p;
        throw new KeyNotFoundException(name);
    }
}

/// <summary>
/// Chained refinery model: ADU → VDU → (FCC + hydrocracker on VGO, coker on vacuum residue, reformer on heavy naphtha)
/// → product pools (LPG, gasoline, jet, diesel, fuel oil, coke, fuel gas) → margin summary.
/// Feed beyond a unit's capacity bypasses to the relevant pool (naphtha → gasoline, VGO/residue → fuel oil).
/// </summary>
public sealed class RefineryModel
{
    /// <summary>Create a model.</summary>
    public RefineryModel(RefineryConfiguration? configuration = null) => Configuration = configuration ?? new RefineryConfiguration();
    /// <summary>Configuration.</summary>
    public RefineryConfiguration Configuration { get; }

    /// <summary>Simulate the refinery for one crude.</summary>
    public RefineryResult Run(CrudeAssay assay, double crudeBpd, RefineryPrices? prices = null)
    {
        var c = Configuration; var pr = prices ?? new RefineryPrices();
        var units = new List<UnitResult>();
        var adu = new AtmosphericDistillationUnit(c.CduCapacityBpd).Run(assay, crudeBpd); units.Add(adu);
        var vdu = new VacuumDistillationUnit(c.VduCapacityBpd).Run(assay, adu.Product("AtmResidue")); units.Add(vdu);
        var vgo = vdu.Product("VGO");
        var fccFeed = vgo.Scale(c.FccShareOfVgo) with { Name = "VGO to FCC" };
        var hckFeed = vgo.Scale(1 - c.FccShareOfVgo) with { Name = "VGO to HCK" };
        var fcc = new FccUnit(c.FccCapacityBpd).Run(fccFeed, c.FccCatOilRatio, c.FccRiserOutletC); units.Add(fcc.Unit);
        var hck = new Hydrocracker(c.HydrocrackerCapacityBpd).Run(hckFeed, c.HydrocrackerConversion, c.HydrocrackerMode); units.Add(hck);
        var ref_ = new CatalyticReformer(c.ReformerCapacityBpd).Run(adu.Product("HeavyNaphtha"), c.ReformerTargetRon); units.Add(ref_);
        var cok = new DelayedCoker(c.CokerCapacityBpd).Run(vdu.Product("VacuumResidue")); units.Add(cok);

        var lpg = new List<RefineryStream> { adu.Product("LPG"), fcc.Unit.Product("LPG"), hck.Product("LPG"), ref_.Product("LPG") };
        var gasoline = new List<RefineryStream>
        {
            adu.Product("LightNaphtha") with { Ron = 70 }, ref_.Product("Reformate"), fcc.Unit.Product("FccGasoline"),
            hck.Product("HckNaphtha"), cok.Product("CokerNaphtha"),
        };
        if (ref_.Bypass is { } hn) gasoline.Add(hn with { Ron = 55 });
        var jet = new List<RefineryStream> { adu.Product("Kerosene"), hck.Product("HckKerosene") };
        var diesel = new List<RefineryStream> { adu.Product("Diesel"), adu.Product("AGO"), hck.Product("HckDiesel"), fcc.Unit.Product("LCO"), cok.Product("CokerGasOil") };
        var fuelOil = new List<RefineryStream> { fcc.Unit.Product("Slurry"), hck.Product("UnconvertedOil") };
        foreach (var u in new[] { vdu, fcc.Unit, hck, cok }) if (u.Bypass is { } b) fuelOil.Add(b);
        var coke = new List<RefineryStream> { fcc.Unit.Product("Coke"), cok.Product("Coke") };
        var fuelGas = new List<RefineryStream> { fcc.Unit.Product("DryGas"), hck.Product("LightGas"), ref_.Product("FuelGas"), cok.Product("CokerGas") };

        var pools = new List<ProductPool>
        {
            Pool("LPG", lpg, pr.LpgUsdPerBbl, false),
            Pool("Gasoline", gasoline, pr.GasolineUsdPerBbl, false),
            Pool("Jet", jet, pr.JetUsdPerBbl, false),
            Pool("Diesel", diesel, pr.DieselUsdPerBbl, false),
            Pool("FuelOil", fuelOil, pr.FuelOilUsdPerBbl, false),
            Pool("Coke", coke, pr.CokeUsdPerTonne, true),
            Pool("FuelGas", fuelGas, pr.FuelGasUsdPerTonne, true),
        };
        double netH2 = ref_.Product("Hydrogen").MassTpd + hck.HydrogenTpd;
        double revenue = 0, outMass = 0;
        foreach (var p in pools) { revenue += p.ValueUsdPerDay; outMass += p.MassTpd; }
        double h2Cost = -netH2 * pr.HydrogenUsdPerTonne; // negative cost = credit for surplus
        double crudeCost = adu.Feed.VolumeBpd * pr.CrudeUsdPerBbl;
        double opex = adu.Feed.VolumeBpd * pr.OpexUsdPerBbl;
        double margin = revenue - crudeCost - opex - h2Cost;
        double closure = 100 * (outMass + netH2) / adu.Feed.MassTpd;
        return new RefineryResult(adu.Feed.VolumeBpd, adu.Feed.MassTpd, units, pools, netH2, revenue, crudeCost, opex, h2Cost,
            margin, adu.Feed.VolumeBpd > 0 ? margin / adu.Feed.VolumeBpd : 0, closure, fcc);
    }

    private static ProductPool Pool(string name, List<RefineryStream> comps, double price, bool massPriced)
    {
        double v = 0, m = 0, s = 0, ronV = 0, vRon = 0;
        foreach (var x in comps)
        {
            v += x.VolumeBpd; m += x.MassTpd; s += x.SulfurTpd;
            if (x.Ron > 0) { ronV += x.Ron * x.VolumeBpd; vRon += x.VolumeBpd; }
        }
        double value = massPriced ? m * price : v * price;
        return new ProductPool(name, massPriced ? 0 : v, m, m > 0 ? 100 * s / m : 0, vRon > 0 ? ronV / vRon : 0, value, comps);
    }

    /// <summary>
    /// Per-barrel yield vector and unit loads of a crude for LP planning (computed with unlimited conversion capacity).
    /// Product keys: LPG, Gasoline, Jet, Diesel, FuelOil (bbl/bbl), Coke, FuelGas, Hydrogen (t/bbl). Unit keys: CDU, VDU, FCC, HCK, Reformer, Coker.
    /// </summary>
    public CrudeOption ToCrudeOption(CrudeAssay assay, double priceUsdPerBbl, double maxBpd, double opexUsdPerBbl = 4)
    {
        var unl = new RefineryModel(Configuration.Unlimited());
        const double basis = 10_000;
        var r = unl.Run(assay, basis);
        var yields = new Dictionary<string, double>();
        foreach (var p in r.Pools) yields[p.Name] = (p.VolumeBpd > 0 ? p.VolumeBpd : p.MassTpd) / basis;
        yields["Hydrogen"] = r.NetHydrogenTpd / basis;
        var loads = new Dictionary<string, double>
        {
            ["CDU"] = 1.0,
            ["VDU"] = r.Units[1].Feed.VolumeBpd / basis,
            ["FCC"] = r.Units[2].Feed.VolumeBpd / basis,
            ["HCK"] = r.Units[3].Feed.VolumeBpd / basis,
            ["Reformer"] = r.Units[4].Feed.VolumeBpd / basis,
            ["Coker"] = r.Units[5].Feed.VolumeBpd / basis,
        };
        return new CrudeOption(assay.Name, priceUsdPerBbl, maxBpd, yields, loads, 0, opexUsdPerBbl);
    }

    /// <summary>Unit capacities of this configuration keyed as in <see cref="ToCrudeOption"/>.</summary>
    public IReadOnlyDictionary<string, double> UnitCapacities() => new Dictionary<string, double>
    {
        ["CDU"] = Configuration.CduCapacityBpd, ["VDU"] = Configuration.VduCapacityBpd, ["FCC"] = Configuration.FccCapacityBpd,
        ["HCK"] = Configuration.HydrocrackerCapacityBpd, ["Reformer"] = Configuration.ReformerCapacityBpd, ["Coker"] = Configuration.CokerCapacityBpd,
    };

    /// <summary>Default product markets from a price set (LP product keys).</summary>
    public static IReadOnlyList<ProductMarket> Markets(RefineryPrices prices) =>
    [
        new("LPG", prices.LpgUsdPerBbl), new("Gasoline", prices.GasolineUsdPerBbl), new("Jet", prices.JetUsdPerBbl),
        new("Diesel", prices.DieselUsdPerBbl), new("FuelOil", prices.FuelOilUsdPerBbl), new("Coke", prices.CokeUsdPerTonne),
        new("FuelGas", prices.FuelGasUsdPerTonne), new("Hydrogen", prices.HydrogenUsdPerTonne, double.PositiveInfinity, double.NegativeInfinity),
    ];
}

/// <summary>A crude available to the planner.</summary>
/// <param name="Name">Crude name.</param>
/// <param name="PriceUsdPerBbl">Delivered price, USD/bbl.</param>
/// <param name="MaxBpd">Availability, bbl/d.</param>
/// <param name="ProductYields">Product per bbl of crude (bbl/bbl or t/bbl, matching the market price basis).</param>
/// <param name="UnitLoads">Unit feed per bbl of crude (bbl/bbl).</param>
/// <param name="MinBpd">Minimum (contract) purchase, bbl/d.</param>
/// <param name="OpexUsdPerBbl">Variable processing cost, USD/bbl.</param>
public sealed record CrudeOption(string Name, double PriceUsdPerBbl, double MaxBpd, IReadOnlyDictionary<string, double> ProductYields,
    IReadOnlyDictionary<string, double> UnitLoads, double MinBpd = 0, double OpexUsdPerBbl = 0);

/// <summary>A product market.</summary>
/// <param name="Name">Product key.</param>
/// <param name="Price">Price per unit of the product yield basis.</param>
/// <param name="MaxDemand">Maximum saleable quantity per day.</param>
/// <param name="MinDemand">Minimum required production per day (use −∞ to leave unconstrained).</param>
public sealed record ProductMarket(string Name, double Price, double MaxDemand = double.PositiveInfinity, double MinDemand = 0);

/// <summary>Crude-slate optimisation result.</summary>
public sealed record PlanResult(LpStatus Status, double MarginUsdPerDay, IReadOnlyDictionary<string, double> CrudeRatesBpd,
    IReadOnlyDictionary<string, double> ProductRates, IReadOnlyDictionary<string, double> UnitUtilization,
    IReadOnlyList<string> BindingConstraints, IReadOnlyDictionary<string, double> ShadowPrices);

/// <summary>
/// Refinery "LP-lite": choose crude rates to maximise gross margin Σ_c (Σ_p price_p·yield_pc − price_c − opex_c)·x_c subject to
/// crude availability, unit capacities Σ_c load_uc·x_c ≤ cap_u and product demand limits, solved with <see cref="LinearProgram"/>.
/// </summary>
public static class RefineryPlanner
{
    /// <summary>Optimise the crude slate.</summary>
    public static PlanResult Optimize(IReadOnlyList<CrudeOption> crudes, IReadOnlyList<ProductMarket> markets, IReadOnlyDictionary<string, double> unitCapacitiesBpd)
    {
        int n = crudes.Count;
        var lp = new LinearProgram(n, maximize: true);
        for (int j = 0; j < n; j++)
        {
            var cr = crudes[j];
            double v = -cr.PriceUsdPerBbl - cr.OpexUsdPerBbl;
            foreach (var mk in markets) if (cr.ProductYields.TryGetValue(mk.Name, out double y)) v += y * mk.Price;
            lp.Objective[j] = v;
        }
        var names = new List<string>();
        for (int j = 0; j < n; j++)
        {
            lp.AddUpperBound(j, crudes[j].MaxBpd, $"Avail:{crudes[j].Name}"); names.Add($"Avail:{crudes[j].Name}");
            if (crudes[j].MinBpd > 0)
            {
                var a = new double[n]; a[j] = 1;
                lp.AddConstraint(a, ConstraintType.GreaterOrEqual, crudes[j].MinBpd, $"Min:{crudes[j].Name}"); names.Add($"Min:{crudes[j].Name}");
            }
        }
        foreach (var (unit, cap) in unitCapacitiesBpd)
        {
            var a = new double[n];
            for (int j = 0; j < n; j++) a[j] = crudes[j].UnitLoads.TryGetValue(unit, out double l) ? l : 0;
            lp.AddConstraint(a, ConstraintType.LessOrEqual, cap, $"Cap:{unit}"); names.Add($"Cap:{unit}");
        }
        foreach (var mk in markets)
        {
            var a = new double[n];
            for (int j = 0; j < n; j++) a[j] = crudes[j].ProductYields.TryGetValue(mk.Name, out double y) ? y : 0;
            if (double.IsFinite(mk.MaxDemand)) { lp.AddConstraint(a, ConstraintType.LessOrEqual, mk.MaxDemand, $"MaxDemand:{mk.Name}"); names.Add($"MaxDemand:{mk.Name}"); }
            if (mk.MinDemand > 0) { lp.AddConstraint(a, ConstraintType.GreaterOrEqual, mk.MinDemand, $"MinDemand:{mk.Name}"); names.Add($"MinDemand:{mk.Name}"); }
        }
        var sol = lp.Solve();
        var crudeRates = new Dictionary<string, double>();
        var prod = new Dictionary<string, double>();
        var util = new Dictionary<string, double>();
        var binding = new List<string>();
        var shadow = new Dictionary<string, double>();
        if (sol.Status == LpStatus.Optimal)
        {
            for (int j = 0; j < n; j++) crudeRates[crudes[j].Name] = sol.X[j];
            foreach (var mk in markets)
            {
                double s = 0;
                for (int j = 0; j < n; j++) if (crudes[j].ProductYields.TryGetValue(mk.Name, out double y)) s += y * sol.X[j];
                prod[mk.Name] = s;
            }
            foreach (var (unit, cap) in unitCapacitiesBpd)
            {
                double s = 0;
                for (int j = 0; j < n; j++) if (crudes[j].UnitLoads.TryGetValue(unit, out double l)) s += l * sol.X[j];
                util[unit] = cap > 0 ? s / cap : 0;
            }
            for (int i = 0; i < names.Count; i++)
            {
                shadow[names[i]] = sol.ShadowPrices[i];
                if (System.Math.Abs(sol.Slacks[i]) < 1e-4) binding.Add(names[i]);
            }
        }
        return new PlanResult(sol.Status, sol.ObjectiveValue, crudeRates, prod, util, binding, shadow);
    }
}
