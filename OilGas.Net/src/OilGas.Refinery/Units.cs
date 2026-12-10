namespace OilGas.Refinery;

/// <summary>
/// A refinery stream on a daily basis. Liquid volumes in barrels per day (bbl/d) at 60 °F; mass in tonnes per day.
/// Gases and coke carry mass only (VolumeBpd = 0).
/// </summary>
/// <param name="Name">Stream name.</param>
/// <param name="VolumeBpd">Liquid volume rate, bbl/d.</param>
/// <param name="MassTpd">Mass rate, t/d.</param>
/// <param name="SpecificGravity">Specific gravity 60/60 °F (0 for gases/coke).</param>
/// <param name="SulfurWtPct">Sulfur, wt%.</param>
/// <param name="MidBoilingPointC">Mid boiling point, °C (0 if unknown).</param>
/// <param name="WatsonK">Watson K (0 if unknown).</param>
/// <param name="ConradsonCarbonWtPct">Conradson carbon, wt%.</param>
/// <param name="Ron">Research octane number (0 if not applicable).</param>
public sealed record RefineryStream(string Name, double VolumeBpd, double MassTpd, double SpecificGravity, double SulfurWtPct,
    double MidBoilingPointC = 0, double WatsonK = 0, double ConradsonCarbonWtPct = 0, double Ron = 0)
{
    /// <summary>API gravity (NaN for gases/coke).</summary>
    public double Api => SpecificGravity > 0 ? PetroleumCorrelations.ApiFromSpecificGravity(SpecificGravity) : double.NaN;

    /// <summary>Liquid stream from volume and SG.</summary>
    public static RefineryStream Liquid(string name, double bpd, double sg, double sulfurWtPct, double ron = 0, double midBpC = 0, double ccr = 0) =>
        new(name, bpd, PetroleumCorrelations.BpdToTpd(bpd, sg), sg, sulfurWtPct, midBpC, midBpC > 0 ? PetroleumCorrelations.WatsonK(midBpC, sg) : 0, ccr, ron);

    /// <summary>Liquid stream from mass and SG.</summary>
    public static RefineryStream LiquidFromMass(string name, double tpd, double sg, double sulfurWtPct, double ron = 0) =>
        new(name, PetroleumCorrelations.TpdToBpd(tpd, sg), tpd, sg, sulfurWtPct, 0, 0, 0, ron);

    /// <summary>Gas or solid stream (mass only).</summary>
    public static RefineryStream MassOnly(string name, double tpd, double sulfurWtPct = 0) => new(name, 0, tpd, 0, sulfurWtPct);

    /// <summary>Scale volume and mass by a factor.</summary>
    public RefineryStream Scale(double f) => this with { VolumeBpd = VolumeBpd * f, MassTpd = MassTpd * f };

    /// <summary>Sulfur mass rate, t/d.</summary>
    public double SulfurTpd => MassTpd * SulfurWtPct / 100;
}

/// <summary>Result of a separation or conversion unit.</summary>
/// <param name="Unit">Unit name.</param>
/// <param name="Feed">Feed actually processed.</param>
/// <param name="Products">Product streams.</param>
/// <param name="Bypass">Feed in excess of capacity (not processed), or null.</param>
/// <param name="HydrogenTpd">Hydrogen produced (+) or consumed (−), t/d.</param>
public sealed record UnitResult(string Unit, RefineryStream Feed, IReadOnlyList<RefineryStream> Products, RefineryStream? Bypass, double HydrogenTpd = 0)
{
    /// <summary>Find a product by name.</summary>
    public RefineryStream Product(string name)
    {
        foreach (var p in Products) if (p.Name == name) return p;
        throw new KeyNotFoundException($"Product '{name}' not found in {Unit}.");
    }

    /// <summary>Mass closure: (Σ products − H2 produced)/(feed) − 1.</summary>
    public double MassClosureError
    {
        get { double s = 0; foreach (var p in Products) s += p.MassTpd; return (s + HydrogenTpd) / Feed.MassTpd - 1; }
    }
}

internal static class Capacity
{
    public static (RefineryStream Processed, RefineryStream? Bypass) Limit(RefineryStream feed, double capacityBpd)
    {
        if (feed.VolumeBpd <= capacityBpd) return (feed, null);
        double f = capacityBpd / feed.VolumeBpd;
        return (feed.Scale(f), feed.Scale(1 - f) with { Name = feed.Name + " (excess)" });
    }
}

/// <summary>Atmospheric crude distillation unit: ideal TBP cuts of the crude assay.</summary>
public sealed class AtmosphericDistillationUnit
{
    /// <summary>Create an ADU.</summary>
    /// <param name="capacityBpd">Crude capacity, bbl/d.</param>
    /// <param name="cuts">Cut definitions (default: LPG, LightNaphtha, HeavyNaphtha, Kerosene, Diesel, AGO, AtmResidue at 370 °C).</param>
    public AtmosphericDistillationUnit(double capacityBpd, IReadOnlyList<CutDefinition>? cuts = null)
    {
        CapacityBpd = capacityBpd;
        Cuts = cuts ?? DefaultCuts;
    }

    /// <summary>Default atmospheric cuts.</summary>
    public static IReadOnlyList<CutDefinition> DefaultCuts { get; } =
    [
        new("LPG", double.NegativeInfinity, 30), new("LightNaphtha", 30, 90), new("HeavyNaphtha", 90, 180),
        new("Kerosene", 180, 240), new("Diesel", 240, 340), new("AGO", 340, 370), new("AtmResidue", 370, double.PositiveInfinity),
    ];

    /// <summary>Crude capacity, bbl/d.</summary>
    public double CapacityBpd { get; }
    /// <summary>Cut definitions.</summary>
    public IReadOnlyList<CutDefinition> Cuts { get; }

    /// <summary>Distil a crude. Throughput is limited to capacity.</summary>
    public UnitResult Run(CrudeAssay assay, double crudeBpd)
    {
        double rate = System.Math.Min(crudeBpd, CapacityBpd);
        var feed = RefineryStream.Liquid(assay.Name, rate, assay.SpecificGravity, assay.SulfurWtPct, 0, assay.TemperatureAtC(50), assay.ConradsonCarbonWtPct);
        var products = new List<RefineryStream>(Cuts.Count);
        foreach (var c in Cuts)
        {
            var p = assay.Cut(c.Name, c.StartC, c.EndC);
            double bpd = rate * p.VolumePercent / 100;
            products.Add(new RefineryStream(c.Name, bpd, feed.MassTpd * p.MassPercent / 100, p.SpecificGravity, p.SulfurWtPct,
                p.MidBoilingPointC, p.WatsonK, p.ConradsonCarbonWtPct));
        }
        RefineryStream? bypass = crudeBpd > CapacityBpd
            ? RefineryStream.Liquid(assay.Name + " (excess)", crudeBpd - CapacityBpd, assay.SpecificGravity, assay.SulfurWtPct) : null;
        return new UnitResult("ADU", feed, products, bypass);
    }
}

/// <summary>Vacuum distillation unit: splits atmospheric residue into VGO and vacuum residue at a TBP cut point.</summary>
public sealed class VacuumDistillationUnit
{
    /// <summary>Create a VDU.</summary>
    public VacuumDistillationUnit(double capacityBpd, double vgoEndPointC = 550, double atmosphericCutPointC = 370)
    {
        CapacityBpd = capacityBpd; VgoEndPointC = vgoEndPointC; AtmosphericCutPointC = atmosphericCutPointC;
    }

    /// <summary>Capacity, bbl/d.</summary>
    public double CapacityBpd { get; }
    /// <summary>VGO/VR cut point, °C.</summary>
    public double VgoEndPointC { get; }
    /// <summary>AR initial cut point, °C.</summary>
    public double AtmosphericCutPointC { get; }

    /// <summary>Fractionate atmospheric residue from <paramref name="assay"/>.</summary>
    public UnitResult Run(CrudeAssay assay, RefineryStream atmosphericResidue)
    {
        var (feed, bypass) = Capacity.Limit(atmosphericResidue, CapacityBpd);
        var vgo = assay.Cut("VGO", AtmosphericCutPointC, VgoEndPointC);
        var vr = assay.Cut("VacuumResidue", VgoEndPointC, double.PositiveInfinity);
        double vTot = vgo.VolumePercent + vr.VolumePercent, mTot = vgo.MassPercent + vr.MassPercent;
        var p1 = new RefineryStream("VGO", feed.VolumeBpd * vgo.VolumePercent / vTot, feed.MassTpd * vgo.MassPercent / mTot, vgo.SpecificGravity,
            vgo.SulfurWtPct, vgo.MidBoilingPointC, vgo.WatsonK, vgo.ConradsonCarbonWtPct);
        var p2 = new RefineryStream("VacuumResidue", feed.VolumeBpd * vr.VolumePercent / vTot, feed.MassTpd * vr.MassPercent / mTot, vr.SpecificGravity,
            vr.SulfurWtPct, vr.MidBoilingPointC, vr.WatsonK, vr.ConradsonCarbonWtPct);
        return new UnitResult("VDU", feed, [p1, p2], bypass);
    }
}

/// <summary>FCC result details.</summary>
/// <param name="Unit">Product streams and feed.</param>
/// <param name="ConversionWtPct">Conversion = 100 − LCO − slurry, wt%.</param>
/// <param name="GasolineRon">FCC gasoline RON.</param>
/// <param name="GasolineMon">FCC gasoline MON.</param>
public sealed record FccResult(UnitResult Unit, double ConversionWtPct, double GasolineRon, double GasolineMon);

/// <summary>
/// Fluid catalytic cracking yield model based on the Weekman–Nace (1970) three-lump kinetic scheme
/// (gas oil →k₁ gasoline, gas oil →k₃ C+G, gasoline →k₂ C+G; second-order gas-oil cracking), with space time ∝ catalyst/oil ratio,
/// Arrhenius temperature dependence and a Watson-K feed crackability factor. The C+G lump is split into coke, dry gas and LPG;
/// additive (Conradson) coke = 0.6·CCR. Unconverted oil splits into LCO (70 %) and slurry (30 %).
/// Calibrated to typical VGO performance (≈72 wt% conversion, ≈50 wt% gasoline at C/O = 6, 520 °C, Kw = 11.8).
/// </summary>
public sealed class FccUnit
{
    /// <summary>Create an FCC unit.</summary>
    public FccUnit(double capacityBpd) => CapacityBpd = capacityBpd;
    /// <summary>Capacity, bbl/d.</summary>
    public double CapacityBpd { get; }

    /// <summary>Weekman lumps after integrating to unit dimensionless time: (gas oil, gasoline, C+G) mass fractions.</summary>
    public static (double GasOil, double Gasoline, double CokeGas) Lumps(double catOilRatio, double riserOutletC, double watsonK)
    {
        const double tref = 793.15, r = 8.314;
        double t = riserOutletC + 273.15;
        double f0 = System.Math.Exp(-60000 / r * (1 / t - 1 / tref));
        double f2 = System.Math.Exp(-75000 / r * (1 / t - 1 / tref));
        double fk = System.Math.Exp(1.2 * (watsonK - 11.8));
        double k0 = 0.43 * catOilRatio * f0 * fk, k1 = 0.80 * k0, k2 = 0.04 * catOilRatio * f2;
        double y1 = 1, y2 = 0;
        const int n = 200; double h = 1.0 / n;
        for (int i = 0; i < n; i++) // RK4
        {
            static (double, double) D(double a, double b, double k0, double k1, double k2) => (-k0 * a * a, k1 * a * a - k2 * b);
            var (a1, b1) = D(y1, y2, k0, k1, k2);
            var (a2, b2) = D(y1 + h / 2 * a1, y2 + h / 2 * b1, k0, k1, k2);
            var (a3, b3) = D(y1 + h / 2 * a2, y2 + h / 2 * b2, k0, k1, k2);
            var (a4, b4) = D(y1 + h * a3, y2 + h * b3, k0, k1, k2);
            y1 += h / 6 * (a1 + 2 * a2 + 2 * a3 + a4);
            y2 += h / 6 * (b1 + 2 * b2 + 2 * b3 + b4);
        }
        return (y1, y2, 1 - y1 - y2);
    }

    /// <summary>Run the FCC.</summary>
    /// <param name="feed">FCC feed (VGO); uses its Watson K, sulfur and CCR.</param>
    /// <param name="catOilRatio">Catalyst-to-oil mass ratio (typ. 4–9).</param>
    /// <param name="riserOutletC">Riser outlet temperature, °C (typ. 500–540).</param>
    public FccResult Run(RefineryStream feed, double catOilRatio = 6, double riserOutletC = 520)
    {
        var (f, bypass) = Capacity.Limit(feed, CapacityBpd);
        double kw = f.WatsonK > 0 ? f.WatsonK : 11.8;
        var (go, gaso, cg) = Lumps(catOilRatio, riserOutletC, kw);
        double coke = 0.25 * cg, dryGas = 0.15 * cg, lpg = 0.60 * cg;
        double additive = 0.006 * f.ConradsonCarbonWtPct;
        double take = System.Math.Min(additive, 0.5 * (go + gaso));
        double share = go / (go + gaso);
        go -= take * share; gaso -= take * (1 - share);
        coke += take;
        double sum = go + gaso + coke + dryGas + lpg; // renormalise rounding
        go /= sum; gaso /= sum; coke /= sum; dryGas /= sum; lpg /= sum;
        double lco = 0.70 * go, slurry = 0.30 * go;
        double m = f.MassTpd, sT = f.SulfurTpd;
        double S(double share, double mass) => mass > 0 ? 100 * sT * share / mass : 0;
        double ron = 89.0 + 0.06 * (riserOutletC - 500) + 0.8 * (11.8 - kw);
        var products = new List<RefineryStream>
        {
            RefineryStream.MassOnly("DryGas", m * dryGas, S(0.45, m * dryGas)),
            RefineryStream.LiquidFromMass("LPG", m * lpg, 0.56, S(0.01, m * lpg)),
            RefineryStream.LiquidFromMass("FccGasoline", m * gaso, 0.75, S(0.05, m * gaso), ron),
            RefineryStream.LiquidFromMass("LCO", m * lco, 0.94, S(0.24, m * lco)),
            RefineryStream.LiquidFromMass("Slurry", m * slurry, 1.06, S(0.20, m * slurry)),
            RefineryStream.MassOnly("Coke", m * coke, S(0.05, m * coke)),
        };
        return new FccResult(new UnitResult("FCC", f, products, bypass), 100 * (1 - go), ron, ron - 11.5);
    }
}

/// <summary>Hydrocracker operating mode.</summary>
public enum HydrocrackerMode
{
    /// <summary>Maximum middle distillates (jet + diesel).</summary>
    MaxDistillate,
    /// <summary>Maximum naphtha.</summary>
    MaxNaphtha,
}

/// <summary>
/// VGO hydrocracker: conversion-based yield vectors (Gary &amp; Handwerk, <i>Petroleum Refining</i>, Ch. 7 typical yields) and hydrogen
/// consumption H₂[scf/bbl] = 700 + 1500·X + 200·S[wt%]. Product sulfur is ultra-low; removed sulfur leaves as H₂S in the light gas.
/// Mass balance closes including hydrogen.
/// </summary>
public sealed class Hydrocracker
{
    /// <summary>Create a hydrocracker.</summary>
    public Hydrocracker(double capacityBpd) => CapacityBpd = capacityBpd;
    /// <summary>Capacity, bbl/d.</summary>
    public double CapacityBpd { get; }

    /// <summary>Hydrogen consumption, scf per bbl of feed.</summary>
    public static double HydrogenScfPerBbl(double conversion, double feedSulfurWtPct) => 700 + 1500 * conversion + 200 * feedSulfurWtPct;

    /// <summary>Run the hydrocracker at a fractional conversion of the 370 °C+ feed.</summary>
    public UnitResult Run(RefineryStream feed, double conversion = 0.8, HydrocrackerMode mode = HydrocrackerMode.MaxDistillate)
    {
        var (f, bypass) = Capacity.Limit(feed, CapacityBpd);
        double x = System.Math.Clamp(conversion, 0, 0.99);
        double h2 = HydrogenScfPerBbl(x, f.SulfurWtPct) * f.VolumeBpd * 2.41e-6; // t/d (1 scf H2 = 2.41 g)
        (double gas, double lpg, double nap, double kero, double dsl) = mode == HydrocrackerMode.MaxDistillate
            ? (0.03, 0.04, 0.20, 0.30, 0.43) : (0.03, 0.07, 0.45, 0.20, 0.25);
        double sOut = 0;
        // sulfur left in products (wt%)
        double sNap = 0.0001, sKero = 0.0005, sDsl = 0.001, sUco = 0.002;
        double baseMass = f.MassTpd + h2; // hydrocarbon + H2S
        // iterate once: H2S mass depends on product masses
        double h2s = 0;
        double nM = 0, kM = 0, dM = 0, uM = 0, gM = 0, lM = 0;
        for (int it = 0; it < 3; it++)
        {
            double hc = baseMass - h2s;
            gM = hc * gas * x; lM = hc * lpg * x; nM = hc * nap * x; kM = hc * kero * x; dM = hc * dsl * x; uM = hc * (1 - x);
            sOut = (nM * sNap + kM * sKero + dM * sDsl + uM * sUco) / 100;
            h2s = System.Math.Max(0, f.SulfurTpd - sOut) * 34.08 / 32.06;
        }
        var products = new List<RefineryStream>
        {
            RefineryStream.MassOnly("LightGas", gM + h2s, 100 * (h2s * 32.06 / 34.08) / (gM + h2s)),
            RefineryStream.LiquidFromMass("LPG", lM, 0.56, 0),
            RefineryStream.LiquidFromMass("HckNaphtha", nM, 0.73, sNap, 76),
            RefineryStream.LiquidFromMass("HckKerosene", kM, 0.80, sKero),
            RefineryStream.LiquidFromMass("HckDiesel", dM, 0.84, sDsl),
            RefineryStream.LiquidFromMass("UnconvertedOil", uM, 0.85, sUco),
        };
        return new UnitResult("Hydrocracker", f, products, bypass, -h2);
    }
}

/// <summary>
/// Catalytic reformer yield model (correlations in the style of Gary &amp; Handwerk Fig. 6.6): C5+ reformate volume yield as a function of
/// severity (target RON) and feed quality N+2A; hydrogen yield rises with severity and naphthene/aromatic content.
/// If N+2A is not supplied it is estimated from Watson K: N+2A ≈ 35 + 43·(12.2 − Kw).
/// </summary>
public sealed class CatalyticReformer
{
    /// <summary>Create a reformer.</summary>
    public CatalyticReformer(double capacityBpd) => CapacityBpd = capacityBpd;
    /// <summary>Capacity, bbl/d.</summary>
    public double CapacityBpd { get; }

    /// <summary>C5+ reformate yield, vol% of feed.</summary>
    public static double ReformateYieldVolPct(double ron, double nPlus2A) =>
        System.Math.Clamp(86 + 0.35 * (nPlus2A - 60) - 0.9 * (ron - 95) - 0.04 * (ron - 95) * (ron - 95), 60, 98);

    /// <summary>Hydrogen yield, wt% of feed.</summary>
    public static double HydrogenYieldWtPct(double ron, double nPlus2A) =>
        System.Math.Clamp(1.5 + 0.08 * (ron - 90) + 0.025 * (nPlus2A - 50), 0.5, 4.5);

    /// <summary>Aromatics content of the reformate, vol%.</summary>
    public static double AromaticsVolPct(double ron) => System.Math.Clamp(20 + 2.5 * (ron - 80), 30, 80);

    /// <summary>Run the reformer.</summary>
    /// <param name="feed">Heavy naphtha feed.</param>
    /// <param name="targetRon">Reformate RON (severity), typically 92–102.</param>
    /// <param name="nPlus2A">Feed naphthenes + 2×aromatics, vol% (null = estimate from Watson K).</param>
    public UnitResult Run(RefineryStream feed, double targetRon = 98, double? nPlus2A = null)
    {
        var (f, bypass) = Capacity.Limit(feed, CapacityBpd);
        double n2a = nPlus2A ?? System.Math.Clamp(35 + 43 * (12.2 - (f.WatsonK > 0 ? f.WatsonK : 11.9)), 20, 90);
        double yv = ReformateYieldVolPct(targetRon, n2a) / 100;
        double sgRef = 0.80 + 0.003 * (targetRon - 95);
        double h2 = f.MassTpd * HydrogenYieldWtPct(targetRon, n2a) / 100;
        double refM = PetroleumCorrelations.BpdToTpd(f.VolumeBpd * yv, sgRef);
        refM = System.Math.Min(refM, 0.98 * (f.MassTpd - h2));
        double rest = f.MassTpd - h2 - refM;
        var products = new List<RefineryStream>
        {
            RefineryStream.MassOnly("Hydrogen", h2),
            RefineryStream.MassOnly("FuelGas", 0.4 * rest),
            RefineryStream.LiquidFromMass("LPG", 0.6 * rest, 0.56, 0),
            RefineryStream.LiquidFromMass("Reformate", refM, sgRef, 0.00005, targetRon),
        };
        // H2 reported as product stream; HydrogenTpd stays 0 so the mass closure counts it once.
        return new UnitResult("Reformer", f, products, bypass);
    }
}

/// <summary>
/// Delayed coker yields from Conradson carbon (Gary &amp; Handwerk correlations):
/// coke = 1.6·CCR, gas (C4−) = 7.8 + 0.144·CCR, naphtha = 11.29 + 0.343·CCR, gas oil = remainder (all wt%).
/// </summary>
public sealed class DelayedCoker
{
    /// <summary>Create a coker.</summary>
    public DelayedCoker(double capacityBpd) => CapacityBpd = capacityBpd;
    /// <summary>Capacity, bbl/d.</summary>
    public double CapacityBpd { get; }

    /// <summary>Coker yields (wt%) for a feed CCR (wt%).</summary>
    public static (double Coke, double Gas, double Naphtha, double GasOil) Yields(double ccrWtPct)
    {
        double coke = 1.6 * ccrWtPct, gas = 7.8 + 0.144 * ccrWtPct, nap = 11.29 + 0.343 * ccrWtPct;
        return (coke, gas, nap, 100 - coke - gas - nap);
    }

    /// <summary>Run the coker on vacuum residue.</summary>
    public UnitResult Run(RefineryStream feed)
    {
        var (f, bypass) = Capacity.Limit(feed, CapacityBpd);
        var (coke, gas, nap, go) = Yields(f.ConradsonCarbonWtPct);
        double m = f.MassTpd, sT = f.SulfurTpd;
        double S(double share, double mass) => mass > 0 ? 100 * sT * share / mass : 0;
        double cM = m * coke / 100, gM = m * gas / 100, nM = m * nap / 100, oM = m * go / 100;
        var products = new List<RefineryStream>
        {
            RefineryStream.MassOnly("CokerGas", gM, S(0.30, gM)),
            RefineryStream.LiquidFromMass("CokerNaphtha", nM, 0.76, S(0.05, nM), 65),
            RefineryStream.LiquidFromMass("CokerGasOil", oM, 0.93, S(0.35, oM)),
            RefineryStream.MassOnly("Coke", cM, S(0.30, cM)),
        };
        return new UnitResult("Coker", f, products, bypass);
    }
}
