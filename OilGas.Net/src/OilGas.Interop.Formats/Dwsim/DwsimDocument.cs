namespace OilGas.Interop.Formats.Dwsim;

/// <summary>DWSIM unit-operation families supported by the importer.</summary>
public enum DwsimUnitKind
{
    /// <summary>Unrecognised object (kept for diagnostics).</summary>
    Unknown,
    /// <summary>Stream mixer (DWSIM <c>Mixer</c>, object type <c>NodeIn</c>).</summary>
    Mixer,
    /// <summary>Stream splitter (DWSIM <c>Splitter</c>, object type <c>NodeOut</c>).</summary>
    Splitter,
    /// <summary>Valve.</summary>
    Valve,
    /// <summary>Pump.</summary>
    Pump,
    /// <summary>Compressor.</summary>
    Compressor,
    /// <summary>Expander (turbine).</summary>
    Expander,
    /// <summary>Heater.</summary>
    Heater,
    /// <summary>Cooler.</summary>
    Cooler,
    /// <summary>Two-stream heat exchanger.</summary>
    HeatExchanger,
    /// <summary>Gas-liquid separator (DWSIM <c>Vessel</c>).</summary>
    Separator,
    /// <summary>Recycle block (DWSIM <c>Recycle</c>): copies its inlet to its outlet; the loop is converged by the flowsheet tear logic.</summary>
    Recycle,
}

/// <summary>A DWSIM material stream (overall "Mixture" phase, SI units as stored by DWSIM).</summary>
public sealed class DwsimStream
{
    /// <summary>Internal object id (DWSIM <c>Name</c>, e.g. <c>MAT-…</c>).</summary>
    public string Id { get; set; } = "";
    /// <summary>User tag shown on the flowsheet.</summary>
    public string Tag { get; set; } = "";
    /// <summary>Temperature, K.</summary>
    public double? TemperatureK { get; set; }
    /// <summary>Pressure, Pa.</summary>
    public double? PressurePa { get; set; }
    /// <summary>Mass flow, kg/s.</summary>
    public double? MassFlowKgPerS { get; set; }
    /// <summary>Molar flow, mol/s.</summary>
    public double? MolarFlowMolPerS { get; set; }
    /// <summary>Overall mole fractions by DWSIM compound name.</summary>
    public Dictionary<string, double> MoleFractions { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Overall mass fractions by DWSIM compound name.</summary>
    public Dictionary<string, double> MassFractions { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A DWSIM unit operation with its raw properties and port connections (by connector index).</summary>
public sealed class DwsimUnitOperation
{
    /// <summary>Internal object id.</summary>
    public string Id { get; set; } = "";
    /// <summary>User tag.</summary>
    public string Tag { get; set; } = "";
    /// <summary>Recognised family.</summary>
    public DwsimUnitKind Kind { get; set; }
    /// <summary>Full DWSIM .NET type name (or object type).</summary>
    public string TypeName { get; set; } = "";
    /// <summary>Raw scalar properties (element name → text), case-insensitive.</summary>
    public Dictionary<string, string> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Inlet stream ids by connector index (null = not attached).</summary>
    public List<string?> InletIds { get; } = [];
    /// <summary>Outlet stream ids by connector index (null = not attached).</summary>
    public List<string?> OutletIds { get; } = [];
}

/// <summary>The subset of a DWSIM simulation file (<c>DWSIM_Simulation_Data</c>) used for flowsheet exchange.</summary>
public sealed class DwsimDocument
{
    /// <summary>DWSIM build version string (GeneralInfo/BuildVersion).</summary>
    public string BuildVersion { get; set; } = "";
    /// <summary>Flowsheet title, if any.</summary>
    public string Title { get; set; } = "";
    /// <summary>Compound names in the simulation (Compounds/Compound/Name; older files use Portuguese names such as <c>Metano</c>).</summary>
    public List<string> Compounds { get; } = [];
    /// <summary>CAS numbers by compound name (Compounds/Compound/CAS_Number), used for name-independent mapping.</summary>
    public Dictionary<string, string> CompoundCas { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Chemical formulas by compound name (Compounds/Compound/Formula).</summary>
    public Dictionary<string, string> CompoundFormulas { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Property package tags.</summary>
    public List<string> PropertyPackages { get; } = [];
    /// <summary>Material streams.</summary>
    public List<DwsimStream> Streams { get; } = [];
    /// <summary>Unit operations.</summary>
    public List<DwsimUnitOperation> UnitOperations { get; } = [];
    /// <summary>Reader warnings (skipped objects, energy streams, ...).</summary>
    public List<string> Warnings { get; } = [];

    internal static void SetPort(List<string?> list, int index, string id)
    {
        while (list.Count <= index) list.Add(null);
        list[index] ??= id;
    }
}
