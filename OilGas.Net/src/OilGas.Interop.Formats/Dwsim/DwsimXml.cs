using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace OilGas.Interop.Formats.Dwsim;

/// <summary>
/// Reads and writes the flowsheet subset of DWSIM simulation files: plain XML (<c>.dwxml</c>) or the zipped form (<c>.dwxmz</c>,
/// a zip archive holding the XML document, plus a small database file in recent versions). The layout was validated against real
/// DWSIM 5.x–8.x sample files (root <c>DWSIM_Simulation_Data</c>):
/// <list type="bullet">
/// <item><c>GeneralInfo/BuildVersion</c>; <c>Settings/SimulationName</c>; <c>Compounds/Compound/{Name, CAS_Number, Formula}</c>;
/// <c>PropertyPackages/PropertyPackage/{ComponentName, Tag}</c>.</item>
/// <item><c>SimulationObjects/SimulationObject</c> with <c>Type</c> (.NET type name) and <c>Name</c> (object id). Material streams carry
/// <c>Phases/Phase</c> (ID 0 / "Mixture" = overall). A real phase holds <c>Compounds</c> and <c>Properties</c> twice: once as a
/// type-name text element and once with the data; the element with children is used. Compounds give
/// <c>{Name, MoleFraction, MassFraction}</c>, properties <c>{temperature [K], pressure [Pa], massflow [kg/s], molarflow [mol/s]}</c>.
/// Unit operations carry scalar specs as child elements (<c>CalcMode</c>, <c>OutletPressure</c>, <c>POut</c>/<c>Pout</c>, <c>DeltaP</c> [Pa],
/// <c>OutletTemperature</c> [K], <c>DeltaQ</c> [kW], <c>Eficiencia</c>/<c>AdiabaticEfficiency</c> [%], heat exchanger
/// <c>CalculationMode</c>/<c>HotSideOutletTemperature</c>/<c>ColdSideOutletTemperature</c>/<c>OverallCoefficient</c>/<c>Area</c>,
/// splitter <c>SplitRatios/SplitRatio</c>). DWSIM saves solved values too, so a spec can fall back on the solved value.</item>
/// <item><c>GraphicObjects/GraphicObject</c> with <c>Name</c> (id), <c>Tag</c> (the label shown on the flowsheet), <c>ObjectType</c> and
/// <c>InputConnectors</c>/<c>OutputConnectors</c> holding <c>Connector</c> elements with the attributes <c>IsAttached</c>,
/// <c>AttachedFromObjID</c>/<c>AttachedFromConnIndex</c> (inputs) and <c>AttachedToObjID</c>/<c>AttachedToConnIndex</c> (outputs).</item>
/// </list>
/// Element names are matched case-insensitively.
/// </summary>
public static class DwsimXml
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Load a <c>.dwxml</c> or <c>.dwxmz</c> file.</summary>
    public static DwsimDocument Load(string path)
    {
        using var fs = File.OpenRead(path);
        return Load(fs);
    }

    /// <summary>Load from a stream; zip archives (<c>.dwxmz</c>) are detected by their signature.</summary>
    public static DwsimDocument Load(Stream stream)
    {
        var ms = new MemoryStream();
        stream.CopyTo(ms);
        ms.Position = 0;
        var buf = ms.GetBuffer();
        if (ms.Length > 4 && buf[0] == (byte)'P' && buf[1] == (byte)'K')
        {
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                                                        e.FullName.EndsWith(".dwxml", StringComparison.OrdinalIgnoreCase))
                        ?? zip.Entries.FirstOrDefault() ?? throw new InvalidDataException("Empty .dwxmz archive.");
            using var es = entry.Open();
            return Parse(XDocument.Load(es));
        }
        return Parse(XDocument.Load(ms));
    }

    /// <summary>Parse XML text.</summary>
    public static DwsimDocument ParseText(string xml) => Parse(XDocument.Parse(xml));

    /// <summary>Parse an XML document.</summary>
    public static DwsimDocument Parse(XDocument xml)
    {
        var root = xml.Root ?? throw new InvalidDataException("Empty XML document.");
        if (!root.Name.LocalName.Contains("DWSIM", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Not a DWSIM document (root element '{root.Name.LocalName}').");
        var doc = new DwsimDocument
        {
            BuildVersion = Child(root, "GeneralInfo") is { } gi ? Text(gi, "BuildVersion") ?? "" : "",
        };
        if (Child(root, "FlowsheetInfo") is { } fi) doc.Title = Text(fi, "Title") ?? Text(fi, "Name") ?? "";
        if (string.IsNullOrEmpty(doc.Title) && Child(root, "Settings") is { } st && Text(st, "SimulationName") is { Length: > 0 } sn && sn != "simulation_title")
            doc.Title = sn;
        if (string.IsNullOrEmpty(doc.Title) && Child(root, "GeneralInfo") is { } gi2) doc.Title = Text(gi2, "Title") ?? "";

        foreach (var c in Children(Child(root, "Compounds"), "Compound"))
            if ((NonEmpty(Text(c, "Name")) ?? NonEmpty(Text(c, "ComponentName")) ?? (string?)c.Attribute("Name")) is { Length: > 0 } nm && !doc.Compounds.Contains(nm))
            {
                doc.Compounds.Add(nm);
                if (NonEmpty(Text(c, "CAS_Number")) is { } cas) doc.CompoundCas[nm] = cas;
                if (NonEmpty(Text(c, "Formula")) is { } formula) doc.CompoundFormulas[nm] = formula;
            }
        foreach (var pp in Children(Child(root, "PropertyPackages"), "PropertyPackage"))
            doc.PropertyPackages.Add(NonEmpty(Text(pp, "ComponentName")) ?? NonEmpty(Text(pp, "Tag")) ?? Text(pp, "Name") ?? "");

        // graphic objects: tags, object types and connectors
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        var objTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        var graphics = new List<XElement>();
        foreach (var g in Children(Child(root, "GraphicObjects"), "GraphicObject"))
        {
            var id = Text(g, "Name");
            if (string.IsNullOrEmpty(id)) continue;
            graphics.Add(g);
            if (Text(g, "Tag") is { Length: > 0 } tag) tags[id] = tag;
            if (Text(g, "ObjectType") is { Length: > 0 } ot) objTypes[id] = ot;
        }

        var units = new Dictionary<string, DwsimUnitOperation>(StringComparer.Ordinal);
        var streams = new Dictionary<string, DwsimStream>(StringComparer.Ordinal);
        foreach (var so in Children(Child(root, "SimulationObjects"), "SimulationObject"))
        {
            string type = Text(so, "Type") ?? "";
            string id = Text(so, "Name") ?? Text(so, "ComponentName") ?? "";
            if (id.Length == 0) continue;
            string tag = tags.GetValueOrDefault(id) ?? Text(so, "Tag") ?? Text(so, "ComponentDescription") ?? id;
            string objType = objTypes.GetValueOrDefault(id) ?? "";
            if (type.EndsWith("MaterialStream", StringComparison.OrdinalIgnoreCase) || objType == "MaterialStream")
            {
                var s = ReadStream(so, id, tag);
                streams[id] = s; doc.Streams.Add(s);
                continue;
            }
            if (type.EndsWith("EnergyStream", StringComparison.OrdinalIgnoreCase) || objType == "EnergyStream") continue;
            var kind = Classify(type, objType);
            if (kind == DwsimUnitKind.Unknown) doc.Warnings.Add($"Unsupported DWSIM object '{tag}' ({(type.Length > 0 ? type : objType)}) skipped.");
            var u = new DwsimUnitOperation { Id = id, Tag = tag, Kind = kind, TypeName = type.Length > 0 ? type : objType };
            foreach (var e in so.Elements())
                if (!e.HasElements && e.Name.LocalName is not ("Type" or "Name")) u.Properties[e.Name.LocalName] = e.Value.Trim();
            if ((Data(so, "SplitRatios") ?? Data(so, "Ratios")) is { } ratios)
                u.Properties["Ratios"] = string.Join(";", ratios.Elements().Select(x => x.Value.Trim()));
            units[id] = u;
            if (kind != DwsimUnitKind.Unknown) doc.UnitOperations.Add(u);
        }

        // connectors (unit side first, then stream side as a fallback)
        foreach (var g in graphics)
        {
            string id = Text(g, "Name")!;
            if (units.TryGetValue(id, out var u))
            {
                int k = 0;
                foreach (var c in Children(Child(g, "InputConnectors"), "Connector"))
                {
                    if (Attached(c) && !Energy(c, "AttachedFromEnergyConn") && (string?)c.Attribute("AttachedFromObjID") is { Length: > 0 } from && streams.ContainsKey(from))
                        DwsimDocument.SetPort(u.InletIds, k, from);
                    k++;
                }
                k = 0;
                foreach (var c in Children(Child(g, "OutputConnectors"), "Connector"))
                {
                    if (Attached(c) && !Energy(c, "AttachedToEnergyConn") && (string?)c.Attribute("AttachedToObjID") is { Length: > 0 } to && streams.ContainsKey(to))
                        DwsimDocument.SetPort(u.OutletIds, k, to);
                    k++;
                }
            }
            else if (streams.ContainsKey(id))
            {
                foreach (var c in Children(Child(g, "OutputConnectors"), "Connector"))
                    if (Attached(c) && (string?)c.Attribute("AttachedToObjID") is { Length: > 0 } to && units.TryGetValue(to, out var tu))
                        DwsimDocument.SetPort(tu.InletIds, IntAttr(c, "AttachedToConnIndex"), id);
                foreach (var c in Children(Child(g, "InputConnectors"), "Connector"))
                    if (Attached(c) && (string?)c.Attribute("AttachedFromObjID") is { Length: > 0 } from && units.TryGetValue(from, out var fu))
                        DwsimDocument.SetPort(fu.OutletIds, IntAttr(c, "AttachedFromConnIndex"), id);
            }
        }
        return doc;
    }

    private static DwsimStream ReadStream(XElement so, string id, string tag)
    {
        var s = new DwsimStream { Id = id, Tag = tag };
        var phases = Children(Child(so, "Phases"), "Phase").ToList();
        var mix = phases.FirstOrDefault(p => (string?)p.Attribute("ID") == "0" || Text(p, "ID") == "0" ||
                                             string.Equals(Text(p, "Name") ?? Text(p, "ComponentName"), "Mixture", StringComparison.OrdinalIgnoreCase))
                  ?? phases.FirstOrDefault();
        if (mix is null) return s;
        if (Data(mix, "Properties") is { } pr)
        {
            s.TemperatureK = Num(pr, "temperature");
            s.PressurePa = Num(pr, "pressure");
            s.MassFlowKgPerS = Num(pr, "massflow");
            s.MolarFlowMolPerS = Num(pr, "molarflow");
        }
        foreach (var c in Children(Data(mix, "Compounds"), "Compound"))
        {
            var name = NonEmpty(Text(c, "Name")) ?? NonEmpty(Text(c, "ComponentName")) ?? (string?)c.Attribute("Name");
            if (string.IsNullOrEmpty(name)) continue;
            if (Num(c, "MoleFraction") is { } x) s.MoleFractions[name] = x;
            if (Num(c, "MassFraction") is { } w) s.MassFractions[name] = w;
        }
        return s;
    }

    /// <summary>Classify a DWSIM object from its .NET type name or graphic object type.</summary>
    public static DwsimUnitKind Classify(string typeName, string objectType = "")
    {
        string t = typeName.Length > 0 ? typeName[(typeName.LastIndexOf('.') + 1)..] : "";
        foreach (var name in new[] { t, objectType })
            switch (name.ToUpperInvariant())
            {
                case "MIXER": case "NODEIN": return DwsimUnitKind.Mixer;
                case "SPLITTER": case "NODEOUT": return DwsimUnitKind.Splitter;
                case "VALVE": return DwsimUnitKind.Valve;
                case "PUMP": return DwsimUnitKind.Pump;
                case "COMPRESSOR": return DwsimUnitKind.Compressor;
                case "EXPANDER": return DwsimUnitKind.Expander;
                case "HEATER": return DwsimUnitKind.Heater;
                case "COOLER": return DwsimUnitKind.Cooler;
                case "HEATEXCHANGER": return DwsimUnitKind.HeatExchanger;
                case "VESSEL": case "SEPARATOR": case "GASLIQUIDSEPARATOR": return DwsimUnitKind.Separator;
                case "RECYCLE": case "OT_RECYCLE": return DwsimUnitKind.Recycle;
            }
        return DwsimUnitKind.Unknown;
    }

    // ---------------------------------------------------------------- writing

    /// <summary>Save a document as <c>.dwxml</c> (XML) or, when the extension is <c>.dwxmz</c>, as a zip archive.</summary>
    public static void Save(string path, DwsimDocument doc)
    {
        var xml = ToXml(doc);
        if (path.EndsWith(".dwxmz", StringComparison.OrdinalIgnoreCase))
        {
            using var fs = File.Create(path);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
            var entry = zip.CreateEntry(Path.GetFileNameWithoutExtension(path) + ".xml");
            using var es = entry.Open();
            xml.Save(es);
        }
        else xml.Save(path);
    }

    /// <summary>Serialise a document to DWSIM-style XML.</summary>
    public static XDocument ToXml(DwsimDocument doc)
    {
        var root = new XElement("DWSIM_Simulation_Data",
            new XElement("GeneralInfo",
                new XElement("BuildVersion", doc.BuildVersion.Length > 0 ? doc.BuildVersion : "OilGas.Net"),
                new XElement("SavedOn", "2026-01-01T00:00:00"),
                new XElement("Title", doc.Title),
                new XElement("Comment", "Exported by OilGas.Net (Gravicode Studios, led by Kang Fadhil)")),
            new XElement("Settings", new XElement("SimulationName", doc.Title)),
            new XElement("Compounds", doc.Compounds.Select(c => new XElement("Compound",
                new XElement("Type", "DWSIM.Thermodynamics.BaseClasses.ConstantProperties"),
                new XElement("CAS_Number", doc.CompoundCas.GetValueOrDefault(c) ?? ""), new XElement("Formula", doc.CompoundFormulas.GetValueOrDefault(c) ?? ""),
                new XElement("Name", c)))),
            new XElement("PropertyPackages", (doc.PropertyPackages.Count > 0 ? doc.PropertyPackages : ["Peng-Robinson (PR)"])
                .Select((p, i) => new XElement("PropertyPackage", new XElement("ID", $"PP-{i + 1}"), new XElement("Type", "DWSIM.Thermodynamics.PropertyPackages.PengRobinson"),
                    new XElement("ComponentName", p), new XElement("Tag", $"PP_{i + 1}")))));

        var sims = new XElement("SimulationObjects");
        var gfx = new XElement("GraphicObjects");
        // which unit/port feeds or receives each stream
        var producedBy = new Dictionary<string, (string Unit, int Port)>();
        var consumedBy = new Dictionary<string, (string Unit, int Port)>();
        foreach (var u in doc.UnitOperations)
        {
            for (int k = 0; k < u.InletIds.Count; k++) if (u.InletIds[k] is { } s) consumedBy[s] = (u.Id, k);
            for (int k = 0; k < u.OutletIds.Count; k++) if (u.OutletIds[k] is { } s) producedBy[s] = (u.Id, k);
        }
        int pos = 0;
        foreach (var s in doc.Streams)
        {
            var mixture = new XElement("Phase",
                new XElement("ID", 0), new XElement("ComponentName", "Mixture"), new XElement("Name", "Mixture"),
                new XElement("Compounds", doc.Compounds.Select(c => new XElement("Compound",
                    new XElement("Name", c),
                    new XElement("MoleFraction", F(s.MoleFractions.GetValueOrDefault(c))),
                    new XElement("MassFraction", F(s.MassFractions.GetValueOrDefault(c)))))),
                new XElement("Properties",
                    Opt("temperature", s.TemperatureK), Opt("pressure", s.PressurePa), Opt("massflow", s.MassFlowKgPerS), Opt("molarflow", s.MolarFlowMolPerS)));
            sims.Add(new XElement("SimulationObject",
                new XElement("Type", "DWSIM.Thermodynamics.Streams.MaterialStream"),
                new XElement("ComponentName", s.Id),
                new XElement("Name", s.Id),
                new XElement("Phases", mixture)));
            var inConn = new XElement("InputConnectors", Connector("ConIn", producedBy.TryGetValue(s.Id, out var p) ? (p.Unit, p.Port) : null, true));
            var outConn = new XElement("OutputConnectors", Connector("ConOut", consumedBy.TryGetValue(s.Id, out var q) ? (q.Unit, q.Port) : null, false));
            gfx.Add(Graphic(s.Id, s.Tag, "MaterialStream", "DWSIM.Drawing.SkiaSharp.GraphicObjects.MaterialStreamGraphic", pos++, inConn, outConn));
        }
        foreach (var u in doc.UnitOperations)
        {
            var (type, objType) = TypeNames(u.Kind);
            var so = new XElement("SimulationObject", new XElement("Type", u.TypeName.Contains('.') ? u.TypeName : type),
                new XElement("ComponentName", u.Id), new XElement("Name", u.Id));
            foreach (var (k, v) in u.Properties)
            {
                if (k == "Ratios")
                {
                    so.Add(new XElement("OperationMode", "SplitRatios"));
                    so.Add(new XElement("SplitRatios", v.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(r => new XElement("SplitRatio", r))));
                }
                else if (k is not ("ComponentName" or "OperationMode")) so.Add(new XElement(k, v));
            }
            sims.Add(so);
            var inConn = new XElement("InputConnectors", u.InletIds.Select((s, k) => Connector("ConIn", s is null ? null : (s, 0), true)));
            var outConn = new XElement("OutputConnectors", u.OutletIds.Select((s, k) => Connector("ConOut", s is null ? null : (s, 0), false)));
            gfx.Add(Graphic(u.Id, u.Tag, objType, $"DWSIM.Drawing.SkiaSharp.GraphicObjects.Shapes.{objType}Graphic", pos++, inConn, outConn));
        }
        root.Add(sims, gfx);
        return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
    }

    private static XElement Graphic(string id, string tag, string objType, string type, int pos, XElement inputs, XElement outputs) =>
        new("GraphicObject",
            new XElement("Type", type), new XElement("ObjectType", objType), new XElement("Name", id), new XElement("Tag", tag),
            new XElement("X", F(100 + 150 * (pos % 6))), new XElement("Y", F(100 + 120 * (pos / 6))),
            new XElement("Width", 40), new XElement("Height", 40), inputs, outputs);

    private static XElement Connector(string connType, (string Obj, int Port)? link, bool input)
    {
        var c = new XElement("Connector", new XAttribute("IsAttached", link is null ? "false" : "true"), new XAttribute("ConnType", connType));
        if (input)
            c.Add(new XAttribute("AttachedFromObjID", link?.Obj ?? ""), new XAttribute("AttachedFromConnIndex", link?.Port.ToString(Inv) ?? ""),
                new XAttribute("AttachedFromEnergyConn", "False"));
        else
            c.Add(new XAttribute("AttachedToObjID", link?.Obj ?? ""), new XAttribute("AttachedToConnIndex", link?.Port.ToString(Inv) ?? ""),
                new XAttribute("AttachedToEnergyConn", "False"));
        return c;
    }

    /// <summary>DWSIM .NET type name and graphic object type for a unit family.</summary>
    public static (string TypeName, string ObjectType) TypeNames(DwsimUnitKind kind) => kind switch
    {
        DwsimUnitKind.Mixer => ("DWSIM.UnitOperations.UnitOperations.Mixer", "NodeIn"),
        DwsimUnitKind.Splitter => ("DWSIM.UnitOperations.UnitOperations.Splitter", "NodeOut"),
        DwsimUnitKind.Valve => ("DWSIM.UnitOperations.UnitOperations.Valve", "Valve"),
        DwsimUnitKind.Pump => ("DWSIM.UnitOperations.UnitOperations.Pump", "Pump"),
        DwsimUnitKind.Compressor => ("DWSIM.UnitOperations.UnitOperations.Compressor", "Compressor"),
        DwsimUnitKind.Expander => ("DWSIM.UnitOperations.UnitOperations.Expander", "Expander"),
        DwsimUnitKind.Heater => ("DWSIM.UnitOperations.UnitOperations.Heater", "Heater"),
        DwsimUnitKind.Cooler => ("DWSIM.UnitOperations.UnitOperations.Cooler", "Cooler"),
        DwsimUnitKind.HeatExchanger => ("DWSIM.UnitOperations.UnitOperations.HeatExchanger", "HeatExchanger"),
        DwsimUnitKind.Separator => ("DWSIM.UnitOperations.UnitOperations.Vessel", "Vessel"),
        DwsimUnitKind.Recycle => ("DWSIM.UnitOperations.SpecialOps.Recycle", "OT_Recycle"),
        _ => ("Unknown", "Unknown"),
    };

    // ---------------------------------------------------------------- helpers

    private static XElement? Child(XElement? e, string name) =>
        e?.Elements().FirstOrDefault(x => string.Equals(x.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<XElement> Children(XElement? e, string name) =>
        e is null ? [] : e.Elements().Where(x => string.Equals(x.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

    private static string? Text(XElement e, string name) => Child(e, name)?.Value.Trim();

    /// <summary>First child with the given name that has child elements (real files repeat Compounds/Properties as a type-name text element).</summary>
    private static XElement? Data(XElement? e, string name) =>
        Children(e, name).FirstOrDefault(x => x.HasElements);

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static double? Num(XElement e, string name) => Parse(Text(e, name));

    internal static double? Parse(string? s) =>
        s is { Length: > 0 } && double.TryParse(s, NumberStyles.Float, Inv, out var v) && double.IsFinite(v) ? v : null;

    private static bool Attached(XElement c) => string.Equals((string?)c.Attribute("IsAttached"), "True", StringComparison.OrdinalIgnoreCase);

    private static bool Energy(XElement c, string attr) => string.Equals((string?)c.Attribute(attr), "True", StringComparison.OrdinalIgnoreCase);

    private static int IntAttr(XElement c, string attr) => int.TryParse((string?)c.Attribute(attr), NumberStyles.Integer, Inv, out var i) ? i : 0;

    private static string F(double v) => v.ToString("R", Inv);

    private static XElement? Opt(string name, double? v) => v is { } x ? new XElement(name, F(x)) : null;
}
