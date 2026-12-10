using System.Globalization;
using OilGas.Process;

namespace OilGas.Interop.Formats.Dwsim;

/// <summary>Result of importing a DWSIM document into an OilGas.Process flowsheet.</summary>
/// <param name="Flowsheet">The flowsheet (feeds flashed; call <see cref="Flowsheet.Solve"/> to compute the units).</param>
/// <param name="Components">Component slate shared by all streams (mapped DWSIM compounds, document order).</param>
/// <param name="UnmappedCompounds">DWSIM compounds without an OilGas <see cref="ComponentLibrary"/> equivalent (dropped).</param>
/// <param name="Warnings">Approximations and skipped objects.</param>
/// <param name="StreamsById">Created streams by DWSIM object id.</param>
/// <param name="UnitsById">Created units by DWSIM object id.</param>
public sealed record DwsimImportResult(Flowsheet Flowsheet, IReadOnlyList<Component> Components, IReadOnlyList<string> UnmappedCompounds,
    IReadOnlyList<string> Warnings, IReadOnlyDictionary<string, MaterialStream> StreamsById, IReadOnlyDictionary<string, UnitOperation> UnitsById);

/// <summary>
/// Converts between <see cref="DwsimDocument"/> and <see cref="Flowsheet"/>. Stream tags become stream names, unit tags become unit
/// names; SI units are converted (Pa → kPa, mol/s → kmol/h, kg/s → kg/h, efficiencies in % → fraction).
/// </summary>
public static class DwsimConverter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // DWSIM compound name (normalised: lower case, no spaces/hyphens/commas) -> OilGas component
    private static readonly Dictionary<string, Component> Aliases = new()
    {
        ["methane"] = ComponentLibrary.Methane, ["ethane"] = ComponentLibrary.Ethane, ["propane"] = ComponentLibrary.Propane,
        ["isobutane"] = ComponentLibrary.IsoButane, ["ibutane"] = ComponentLibrary.IsoButane, ["2methylpropane"] = ComponentLibrary.IsoButane,
        ["nbutane"] = ComponentLibrary.NButane, ["butane"] = ComponentLibrary.NButane,
        ["isopentane"] = ComponentLibrary.IsoPentane, ["ipentane"] = ComponentLibrary.IsoPentane, ["2methylbutane"] = ComponentLibrary.IsoPentane,
        ["npentane"] = ComponentLibrary.NPentane, ["pentane"] = ComponentLibrary.NPentane,
        ["nhexane"] = ComponentLibrary.NHexane, ["hexane"] = ComponentLibrary.NHexane,
        ["nheptane"] = ComponentLibrary.NHeptane, ["heptane"] = ComponentLibrary.NHeptane,
        ["noctane"] = ComponentLibrary.NOctane, ["octane"] = ComponentLibrary.NOctane,
        ["ndecane"] = ComponentLibrary.NDecane, ["decane"] = ComponentLibrary.NDecane,
        ["water"] = ComponentLibrary.Water, ["nitrogen"] = ComponentLibrary.Nitrogen, ["oxygen"] = ComponentLibrary.Oxygen,
        ["carbondioxide"] = ComponentLibrary.CarbonDioxide, ["carbonmonoxide"] = ComponentLibrary.CarbonMonoxide,
        ["hydrogensulfide"] = ComponentLibrary.HydrogenSulfide, ["hydrogensulphide"] = ComponentLibrary.HydrogenSulfide,
        ["hydrogen"] = ComponentLibrary.Hydrogen, ["ethylene"] = ComponentLibrary.Ethylene, ["ethene"] = ComponentLibrary.Ethylene,
        ["benzene"] = ComponentLibrary.Benzene, ["toluene"] = ComponentLibrary.Toluene, ["methanol"] = ComponentLibrary.Methanol,
    };

    // OilGas component -> DWSIM (ChemSep database) compound name
    private static readonly Dictionary<Component, string> DwsimNames = new()
    {
        [ComponentLibrary.Methane] = "Methane", [ComponentLibrary.Ethane] = "Ethane", [ComponentLibrary.Propane] = "Propane",
        [ComponentLibrary.IsoButane] = "Isobutane", [ComponentLibrary.NButane] = "N-butane", [ComponentLibrary.IsoPentane] = "Isopentane",
        [ComponentLibrary.NPentane] = "N-pentane", [ComponentLibrary.NHexane] = "N-hexane", [ComponentLibrary.NHeptane] = "N-heptane",
        [ComponentLibrary.NOctane] = "N-octane", [ComponentLibrary.NDecane] = "N-decane", [ComponentLibrary.Water] = "Water",
        [ComponentLibrary.Nitrogen] = "Nitrogen", [ComponentLibrary.Oxygen] = "Oxygen", [ComponentLibrary.CarbonDioxide] = "Carbon dioxide",
        [ComponentLibrary.CarbonMonoxide] = "Carbon monoxide", [ComponentLibrary.HydrogenSulfide] = "Hydrogen sulfide",
        [ComponentLibrary.Hydrogen] = "Hydrogen", [ComponentLibrary.Ethylene] = "Ethylene", [ComponentLibrary.Benzene] = "Benzene",
        [ComponentLibrary.Toluene] = "Toluene", [ComponentLibrary.Methanol] = "Methanol",
    };

    /// <summary>Map a DWSIM compound name to an OilGas component (null when unknown).</summary>
    public static Component? MapCompound(string dwsimName)
    {
        var key = new string(dwsimName.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        if (Aliases.TryGetValue(key, out var c)) return c;
        foreach (var comp in ComponentLibrary.All)
            if (string.Equals(comp.Name, dwsimName, StringComparison.OrdinalIgnoreCase) || string.Equals(comp.Formula, dwsimName, StringComparison.OrdinalIgnoreCase))
                return comp;
        return null;
    }

    /// <summary>DWSIM compound name for an OilGas component.</summary>
    public static string DwsimName(Component c) => DwsimNames.TryGetValue(c, out var n) ? n : c.Name;

    /// <summary>Load a .dwxml/.dwxmz file and import it.</summary>
    public static DwsimImportResult ImportFile(string path, string? flowsheetName = null) =>
        Import(DwsimXml.Load(path), flowsheetName ?? Path.GetFileNameWithoutExtension(path));

    /// <summary>Import a DWSIM document into a new flowsheet.</summary>
    public static DwsimImportResult Import(DwsimDocument doc, string? flowsheetName = null)
    {
        var warn = new List<string>(doc.Warnings);
        var unmapped = new List<string>();
        var slate = new List<Component>();
        var names = doc.Compounds.Count > 0 ? doc.Compounds
            : doc.Streams.SelectMany(s => s.MoleFractions.Keys.Concat(s.MassFractions.Keys)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var c = MapCompound(name);
            if (c is null) { unmapped.Add(name); continue; }
            int idx = slate.IndexOf(c);
            if (idx < 0) { slate.Add(c); idx = slate.Count - 1; }
            map[name] = idx;
        }
        if (unmapped.Count > 0) warn.Add($"Unmapped compounds dropped: {string.Join(", ", unmapped)}.");
        if (slate.Count == 0) throw new InvalidDataException("No DWSIM compound could be mapped to the OilGas component library.");

        var fs = new Flowsheet(string.IsNullOrWhiteSpace(flowsheetName) ? (doc.Title.Length > 0 ? doc.Title : "DWSIM import") : flowsheetName);
        var streams = new Dictionary<string, MaterialStream>(StringComparer.Ordinal);
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in doc.Streams)
        {
            string name = Unique(s.Tag.Length > 0 ? s.Tag : s.Id, usedNames);
            var ms = new MaterialStream(name, slate);
            FillStream(ms, s, map, slate, warn);
            streams[s.Id] = ms;
        }

        var units = new Dictionary<string, UnitOperation>(StringComparer.Ordinal);
        var unitNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in doc.UnitOperations)
        {
            var ins = u.InletIds.Where(i => i is not null && streams.ContainsKey(i)).Select(i => streams[i!]).ToList();
            var outs = u.OutletIds.Select(i => i is not null && streams.TryGetValue(i, out var s) ? s : null).ToList();
            string name = Unique(u.Tag.Length > 0 ? u.Tag : u.Id, unitNames);
            try
            {
                var unit = Build(u, name, ins, outs, warn);
                if (unit is null) continue;
                fs.Add(unit);
                units[u.Id] = unit;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                warn.Add($"Unit '{u.Tag}' could not be created: {ex.Message}");
            }
        }
        foreach (var s in streams.Values) fs.AddStream(s);
        return new DwsimImportResult(fs, slate, unmapped, warn, streams, units);
    }

    private static string Unique(string name, HashSet<string> used)
    {
        string n = name; int k = 2;
        while (!used.Add(n)) n = $"{name}_{k++}";
        return n;
    }

    private static void FillStream(MaterialStream ms, DwsimStream s, Dictionary<string, int> map, List<Component> slate, List<string> warn)
    {
        int nc = slate.Count;
        var x = new double[nc];
        double kept = 0, total = 0;
        if (s.MoleFractions.Values.Sum() > 0)
        {
            foreach (var (name, v) in s.MoleFractions) { total += v; if (map.TryGetValue(name, out int i)) { x[i] += v; kept += v; } }
        }
        else if (s.MassFractions.Values.Sum() > 0)
        {
            // mass -> mole fractions over mapped compounds
            foreach (var (name, w) in s.MassFractions) { total += w; if (map.TryGetValue(name, out int i)) { x[i] += w / slate[i].MolarMass; kept += w; } }
            double sx = x.Sum();
            if (sx > 0) for (int i = 0; i < nc; i++) x[i] = x[i] / sx * (kept / Math.Max(total, 1e-300));
            kept = x.Sum(); total = 1;
        }
        if (total > 0 && kept < total * (1 - 1e-9)) warn.Add($"Stream '{ms.Name}': {(1 - kept / total):P2} of the composition belongs to unmapped compounds and was dropped.");
        double sum = x.Sum();
        ms.TemperatureK = s.TemperatureK ?? 298.15;
        ms.PressureKPa = (s.PressurePa ?? 101_325) / 1000.0;
        if (sum <= 0) return;
        double frac = total > 0 ? kept / total : 1;
        double kmolh;
        if (s.MolarFlowMolPerS is { } mol) kmolh = mol * 3.6 * frac;
        else if (s.MassFlowKgPerS is { } kg)
        {
            double mw = 0;
            for (int i = 0; i < nc; i++) mw += x[i] / sum * slate[i].MolarMass;
            kmolh = kg * 3600 * frac / mw;
        }
        else kmolh = 0;
        var flows = new double[nc];
        for (int i = 0; i < nc; i++) flows[i] = x[i] / sum * kmolh;
        ms.SetFlows(flows);
        if (kmolh > 0) ms.FlashPT();
    }

    private static double? P(DwsimUnitOperation u, params string[] keys)
    {
        foreach (var k in keys) if (u.Properties.TryGetValue(k, out var v) && DwsimXml.Parse(v) is { } d) return d;
        return null;
    }

    private static string S(DwsimUnitOperation u, string key) => u.Properties.TryGetValue(key, out var v) ? v : "";

    private static double Eff(double? v, double def) => v is { } e ? (e > 1 ? e / 100.0 : e) : def;

    private static UnitOperation? Build(DwsimUnitOperation u, string name, List<MaterialStream> ins, List<MaterialStream?> outs, List<string> warn)
    {
        var o = outs.Where(s => s is not null).Cast<MaterialStream>().ToList();
        bool Need(int ni, int no)
        {
            if (ins.Count >= ni && o.Count >= no) return true;
            warn.Add($"Unit '{u.Tag}' ({u.Kind}) needs {ni} inlet(s) and {no} outlet(s); found {ins.Count}/{o.Count}. Skipped.");
            return false;
        }
        double inP = ins.Count > 0 ? ins[0].PressureKPa : 101.325;
        double inT = ins.Count > 0 ? ins[0].TemperatureK : 298.15;
        double OutP(string pKey1, string pKey2)
        {
            bool delta = S(u, "CalcMode").Contains("Delta", StringComparison.OrdinalIgnoreCase);
            var pout = P(u, pKey1, pKey2, "OutletPressure");
            var dp = P(u, "DeltaP");
            if ((delta || pout is null) && dp is { } d) return inP + (u.Kind is DwsimUnitKind.Valve or DwsimUnitKind.Expander ? -Math.Abs(d) : Math.Abs(d)) / 1000.0;
            if (pout is { } p) return p / 1000.0;
            warn.Add($"Unit '{u.Tag}': no outlet pressure or ΔP; inlet pressure kept.");
            return inP;
        }
        switch (u.Kind)
        {
            case DwsimUnitKind.Mixer:
                return Need(1, 1) ? new Mixer(name, ins, o[0]) : null;
            case DwsimUnitKind.Splitter:
            {
                if (!Need(1, 1)) return null;
                var ratios = S(u, "Ratios").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(DwsimXml.Parse).Where(r => r is not null).Select(r => r!.Value).ToList();
                if (ratios.Count < o.Count) { if (ratios.Count > 0) warn.Add($"Splitter '{u.Tag}': ratios incomplete; equal split used."); ratios = [.. Enumerable.Repeat(1.0 / o.Count, o.Count)]; }
                return new Splitter(name, ins[0], o, ratios.Take(o.Count).ToList());
            }
            case DwsimUnitKind.Valve:
                return Need(1, 1) ? new Valve(name, ins[0], o[0], OutP("OutletPressure", "POut")) : null;
            case DwsimUnitKind.Pump:
                return Need(1, 1) ? new Pump(name, ins[0], o[0], OutP("Pout", "POut"), Eff(P(u, "Eficiencia", "Efficiency", "AdiabaticEfficiency"), 0.75)) : null;
            case DwsimUnitKind.Compressor:
            {
                if (!Need(1, 1)) return null;
                bool poly = S(u, "ProcessPath").Contains("Poly", StringComparison.OrdinalIgnoreCase);
                double eff = Eff(poly ? P(u, "PolytropicEfficiency", "AdiabaticEfficiency", "Eficiencia") : P(u, "AdiabaticEfficiency", "Eficiencia", "Efficiency"), 0.75);
                return new Compressor(name, ins[0], o[0], OutP("POut", "Pout"), eff, poly ? CompressionModel.Polytropic : CompressionModel.Isentropic);
            }
            case DwsimUnitKind.Expander:
                return Need(1, 1) ? new Expander(name, ins[0], o[0], OutP("POut", "Pout"), Eff(P(u, "AdiabaticEfficiency", "Eficiencia", "Efficiency"), 0.8)) : null;
            case DwsimUnitKind.Heater:
            case DwsimUnitKind.Cooler:
            {
                if (!Need(1, 1)) return null;
                bool cool = u.Kind == DwsimUnitKind.Cooler;
                double dp = (P(u, "DeltaP") ?? 0) / 1000.0;
                string mode = S(u, "CalcMode");
                double tOut = P(u, "OutletTemperature") ?? (P(u, "DeltaT") is { } dt ? inT + (cool ? -Math.Abs(dt) : Math.Abs(dt)) : inT);
                Heater h = cool ? new Cooler(name, ins[0], o[0], tOut, dp) : new Heater(name, ins[0], o[0], tOut, dp);
                if ((mode.Contains("Heat", StringComparison.OrdinalIgnoreCase) || mode.Contains("Duty", StringComparison.OrdinalIgnoreCase)) && P(u, "DeltaQ") is { } q)
                    h.SpecifiedDutyKW = cool ? -Math.Abs(q) : Math.Abs(q);
                return h;
            }
            case DwsimUnitKind.HeatExchanger:
            {
                if (ins.Count < 2 || outs.Count < 2 || outs[0] is null || outs[1] is null) { Need(2, 2); return null; }
                // the hotter inlet is the hot side; outlet with the same connector index belongs to the same side
                int hot = ins[0].TemperatureK >= ins[1].TemperatureK ? 0 : 1, cold = 1 - hot;
                string mode = S(u, "CalcMode");
                double u0 = P(u, "OverallCoefficient", "OverallU") ?? 500;
                ExchangerSpec spec; double value;
                if (mode.Contains("Hot", StringComparison.OrdinalIgnoreCase) && P(u, "TempHotOut") is { } th) { spec = ExchangerSpec.HotOutletTemperature; value = th; }
                else if (P(u, "TempColdOut") is { } tc) { spec = ExchangerSpec.ColdOutletTemperature; value = tc; }
                else if (P(u, "TempHotOut") is { } th2) { spec = ExchangerSpec.HotOutletTemperature; value = th2; }
                else if (P(u, "Area") is { } area) { spec = ExchangerSpec.UA; value = area * u0; }
                else { warn.Add($"Heat exchanger '{u.Tag}': no outlet temperature or area; skipped."); return null; }
                var hx = new HeatExchanger(name, ins[hot], outs[hot]!, ins[cold], outs[cold]!, spec, value, u0)
                {
                    HotPressureDropKPa = (P(u, "HotSidePressureDrop") ?? 0) / 1000.0,
                    ColdPressureDropKPa = (P(u, "ColdSidePressureDrop") ?? 0) / 1000.0,
                };
                return hx;
            }
            case DwsimUnitKind.Separator:
            {
                if (ins.Count < 1 || outs.Count < 2 || outs[0] is null || outs[1] is null) { warn.Add($"Separator '{u.Tag}' needs an inlet, a vapour (port 0) and a liquid (port 1) outlet. Skipped."); return null; }
                var feed = ins[0];
                if (ins.Count > 1)
                {
                    warn.Add($"Separator '{u.Tag}' has several inlets; only the first is used (add a mixer upstream).");
                }
                double? pSep = Truthy(S(u, "OverrideP")) || !u.Properties.ContainsKey("OverrideP") ? P(u, "FlashPressure") / 1000.0 : null;
                double? tSep = Truthy(S(u, "OverrideT")) || !u.Properties.ContainsKey("OverrideT") ? P(u, "FlashTemperature") : null;
                if (outs.Count > 2 && outs[2] is { } water)
                    return new ThreePhaseSeparator(name, feed, outs[0]!, outs[1]!, water) { PressureKPa = pSep, TemperatureK = tSep };
                return new Separator(name, feed, outs[0]!, outs[1]!) { PressureKPa = pSep, TemperatureK = tSep };
            }
            default:
                warn.Add($"Unit '{u.Tag}' of type {u.TypeName} is not supported.");
                return null;
        }
    }

    private static bool Truthy(string s) => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";

    /// <summary>
    /// Export a flowsheet to a DWSIM document. Units without a DWSIM equivalent in the supported subset are skipped
    /// (reported in <see cref="DwsimDocument.Warnings"/>).
    /// </summary>
    public static DwsimDocument Export(Flowsheet fs)
    {
        var doc = new DwsimDocument { BuildVersion = "OilGas.Net", Title = fs.Name };
        var comps = fs.Streams.Count > 0 ? fs.Streams[0].Components : [];
        foreach (var c in comps) doc.Compounds.Add(DwsimName(c));
        var ids = new Dictionary<MaterialStream, string>();
        int k = 0;
        foreach (var s in fs.Streams)
        {
            string id = $"MAT-{++k:D4}";
            ids[s] = id;
            var ds = new DwsimStream
            {
                Id = id, Tag = s.Name, TemperatureK = s.TemperatureK, PressurePa = s.PressureKPa * 1000,
                MolarFlowMolPerS = s.TotalMolarFlow / 3.6, MassFlowKgPerS = s.MassFlowKgPerH / 3600,
            };
            var x = s.TotalMolarFlow > 0 ? s.MoleFractions() : new double[s.Components.Count];
            double mw = s.MolarMass;
            for (int i = 0; i < s.Components.Count; i++)
            {
                string n = DwsimName(s.Components[i]);
                ds.MoleFractions[n] = x[i];
                ds.MassFractions[n] = mw > 0 ? x[i] * s.Components[i].MolarMass / mw : 0;
            }
            doc.Streams.Add(ds);
        }
        int u = 0;
        foreach (var unit in fs.Units)
        {
            var du = new DwsimUnitOperation { Id = $"UO-{++u:D4}", Tag = unit.Name };
            void Kv(string key, double v) => du.Properties[key] = v.ToString("R", Inv);
            switch (unit)
            {
                case Mixer: du.Kind = DwsimUnitKind.Mixer; break;
                case Splitter sp: du.Kind = DwsimUnitKind.Splitter; du.Properties["Ratios"] = string.Join(";", sp.Fractions.ToArray().Select(f => f.ToString("R", Inv))); break;
                case Valve v: du.Kind = DwsimUnitKind.Valve; du.Properties["CalcMode"] = "OutletPressure"; Kv("OutletPressure", v.OutletPressureKPa * 1000); break;
                case Pump p: du.Kind = DwsimUnitKind.Pump; du.Properties["CalcMode"] = "OutletPressure"; Kv("Pout", p.OutletPressureKPa * 1000); Kv("Eficiencia", p.Efficiency * 100); break;
                case Compressor c:
                    du.Kind = DwsimUnitKind.Compressor; du.Properties["CalcMode"] = "OutletPressure"; Kv("POut", c.OutletPressureKPa * 1000);
                    du.Properties["ProcessPath"] = c.Model == CompressionModel.Polytropic ? "Polytropic" : "Adiabatic";
                    Kv(c.Model == CompressionModel.Polytropic ? "PolytropicEfficiency" : "AdiabaticEfficiency", c.Efficiency * 100);
                    break;
                case Expander e: du.Kind = DwsimUnitKind.Expander; du.Properties["CalcMode"] = "OutletPressure"; Kv("POut", e.OutletPressureKPa * 1000); Kv("AdiabaticEfficiency", e.Efficiency * 100); break;
                case Heater h:
                    du.Kind = h is Cooler ? DwsimUnitKind.Cooler : DwsimUnitKind.Heater;
                    if (h.SpecifiedDutyKW is { } q) { du.Properties["CalcMode"] = h is Cooler ? "HeatRemoved" : "HeatAdded"; Kv("DeltaQ", Math.Abs(q)); }
                    else du.Properties["CalcMode"] = "OutletTemperature";
                    Kv("OutletTemperature", h.OutletTemperatureK); Kv("DeltaP", h.PressureDropKPa * 1000);
                    break;
                case HeatExchanger hx:
                    du.Kind = DwsimUnitKind.HeatExchanger;
                    Kv("OverallCoefficient", hx.OverallUWPerM2K);
                    Kv("HotSidePressureDrop", hx.HotPressureDropKPa * 1000); Kv("ColdSidePressureDrop", hx.ColdPressureDropKPa * 1000);
                    if (hx.Spec == ExchangerSpec.HotOutletTemperature) { du.Properties["CalcMode"] = "CalcTempHotOut"; Kv("TempHotOut", hx.SpecValue); }
                    else if (hx.Spec == ExchangerSpec.ColdOutletTemperature) { du.Properties["CalcMode"] = "CalcTempColdOut"; Kv("TempColdOut", hx.SpecValue); }
                    else { du.Properties["CalcMode"] = "CalcBothTemp_UA"; Kv("Area", hx.SpecValue / Math.Max(hx.OverallUWPerM2K, 1e-12)); }
                    break;
                case Separator s:
                    du.Kind = DwsimUnitKind.Separator;
                    du.Properties["OverrideP"] = s.PressureKPa is null ? "False" : "True"; du.Properties["OverrideT"] = s.TemperatureK is null ? "False" : "True";
                    if (s.PressureKPa is { } ps) Kv("FlashPressure", ps * 1000);
                    if (s.TemperatureK is { } ts) Kv("FlashTemperature", ts);
                    break;
                case ThreePhaseSeparator s3:
                    du.Kind = DwsimUnitKind.Separator;
                    du.Properties["OverrideP"] = s3.PressureKPa is null ? "False" : "True"; du.Properties["OverrideT"] = s3.TemperatureK is null ? "False" : "True";
                    if (s3.PressureKPa is { } p3) Kv("FlashPressure", p3 * 1000);
                    if (s3.TemperatureK is { } t3) Kv("FlashTemperature", t3);
                    break;
                default:
                    doc.Warnings.Add($"Unit '{unit.Name}' ({unit.GetType().Name}) has no DWSIM equivalent in the supported subset; skipped.");
                    continue;
            }
            du.TypeName = DwsimXml.TypeNames(du.Kind).TypeName;
            foreach (var s in unit.Inlets) du.InletIds.Add(ids.GetValueOrDefault(s));
            foreach (var s in unit.Outlets) du.OutletIds.Add(ids.GetValueOrDefault(s));
            doc.UnitOperations.Add(du);
        }
        return doc;
    }

    /// <summary>Export a flowsheet and save it as <c>.dwxml</c> or <c>.dwxmz</c>.</summary>
    public static DwsimDocument ExportFile(Flowsheet fs, string path)
    {
        var doc = Export(fs);
        DwsimXml.Save(path, doc);
        return doc;
    }
}
