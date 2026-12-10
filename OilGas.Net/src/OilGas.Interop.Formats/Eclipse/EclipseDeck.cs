namespace OilGas.Interop.Formats.Eclipse;

/// <summary>Unit system declared in RUNSPEC.</summary>
public enum EclipseUnitSystem
{
    /// <summary>FIELD: ft, psia, mD, STB/d, lb/ft³, cP.</summary>
    Field,
    /// <summary>METRIC: m, bar, mD, sm³/d, kg/m³, cP.</summary>
    Metric,
    /// <summary>LAB: cm, atm, mD, scc/h, g/cc, cP (parsed, not converted).</summary>
    Lab,
}

/// <summary>One SWOF row: water saturation, krw, krow and oil-water capillary pressure.</summary>
public readonly record struct SwofRow(double Sw, double Krw, double Kro, double Pcow);

/// <summary>One PVDO row: pressure, oil FVF and oil viscosity (dead oil).</summary>
public readonly record struct PvdoRow(double Pressure, double Bo, double ViscosityCp);

/// <summary>PVTW record: reference pressure, Bw at reference, water compressibility, viscosity and viscosibility.</summary>
public sealed record PvtwData(double ReferencePressure, double Bw, double Compressibility, double ViscosityCp, double Viscosibility = 0);

/// <summary>DENSITY record: stock-tank oil, water and gas densities (deck units).</summary>
public sealed record DensityData(double Oil, double Water, double Gas);

/// <summary>ROCK record: reference pressure and pore-volume compressibility (deck units).</summary>
public sealed record RockData(double ReferencePressure, double Compressibility);

/// <summary>EQUIL record (first equilibration region).</summary>
public sealed record EquilData(double DatumDepth, double DatumPressure, double OwcDepth, double PcAtOwc = 0, double GocDepth = 0, double PcAtGoc = 0);

/// <summary>WELSPECS record.</summary>
/// <param name="Name">Well name.</param>
/// <param name="Group">Group name.</param>
/// <param name="I">Wellhead I (1-based).</param>
/// <param name="J">Wellhead J (1-based).</param>
/// <param name="ReferenceDepth">BHP reference depth (null = default, top completion).</param>
/// <param name="Phase">Preferred phase (OIL, WATER, GAS, LIQ).</param>
public sealed record EclipseWellSpec(string Name, string Group, int I, int J, double? ReferenceDepth, string Phase);

/// <summary>COMPDAT record (1-based indices).</summary>
/// <param name="Well">Well name.</param>
/// <param name="I">Cell I (1-based; 0 = wellhead).</param>
/// <param name="J">Cell J (1-based; 0 = wellhead).</param>
/// <param name="K1">Upper completed layer (1-based).</param>
/// <param name="K2">Lower completed layer (1-based).</param>
/// <param name="Open">True when the connection is OPEN.</param>
/// <param name="WellboreDiameter">Wellbore diameter (deck units), if given.</param>
/// <param name="Skin">Skin factor.</param>
public sealed record EclipseCompletion(string Well, int I, int J, int K1, int K2, bool Open, double? WellboreDiameter, double Skin);

/// <summary>WCONPROD record. Rates are in deck surface units; <see cref="TimeDays"/> is when the control was set.</summary>
public sealed record EclipseProductionControl(string Well, bool Open, string Mode, double? OilRate, double? WaterRate, double? GasRate,
    double? LiquidRate, double? ReservoirRate, double? Bhp, double TimeDays);

/// <summary>WCONINJE record. <see cref="TimeDays"/> is when the control was set.</summary>
public sealed record EclipseInjectionControl(string Well, string Phase, bool Open, string Mode, double? SurfaceRate, double? ReservoirRate,
    double? Bhp, double TimeDays);

/// <summary>
/// In-memory model of an Eclipse / OPM Flow input deck (the commonly used keyword subset). Array keywords of the GRID,
/// EDIT and SOLUTION sections are kept in <see cref="Arrays"/> fully expanded (repeat counts applied); values are in deck units.
/// </summary>
public sealed class EclipseDeck
{
    /// <summary>Case title (TITLE).</summary>
    public string Title { get; set; } = "";
    /// <summary>Unit system.</summary>
    public EclipseUnitSystem Units { get; set; } = EclipseUnitSystem.Metric;
    /// <summary>Grid dimensions (DIMENS or SPECGRID).</summary>
    public int Nx { get; set; }
    /// <summary>Grid dimension along J.</summary>
    public int Ny { get; set; }
    /// <summary>Grid dimension along K.</summary>
    public int Nz { get; set; }
    /// <summary>Number of cells.</summary>
    public int CellCount => Nx * Ny * Nz;
    /// <summary>OIL phase active.</summary>
    public bool HasOil { get; set; }
    /// <summary>WATER phase active.</summary>
    public bool HasWater { get; set; }
    /// <summary>GAS phase active.</summary>
    public bool HasGas { get; set; }
    /// <summary>DISGAS (dissolved gas) active.</summary>
    public bool HasDisGas { get; set; }
    /// <summary>VAPOIL (vaporised oil) active.</summary>
    public bool HasVapOil { get; set; }
    /// <summary>Simulation start date (START).</summary>
    public DateTime? StartDate { get; set; }

    /// <summary>Expanded array keywords (DX, DY, DZ, TOPS, COORD, ZCORN, PERMX/Y/Z, PORO, NTG, ACTNUM, PRESSURE, SWAT, ...).</summary>
    public Dictionary<string, double[]> Arrays { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>SWOF tables (one per saturation region).</summary>
    public List<List<SwofRow>> SwofTables { get; } = [];
    /// <summary>PVDO tables (one per PVT region).</summary>
    public List<List<PvdoRow>> PvdoTables { get; } = [];
    /// <summary>PVTW (first PVT region).</summary>
    public PvtwData? Pvtw { get; set; }
    /// <summary>DENSITY (first PVT region).</summary>
    public DensityData? Density { get; set; }
    /// <summary>ROCK (first region).</summary>
    public RockData? Rock { get; set; }
    /// <summary>EQUIL (first equilibration region).</summary>
    public EquilData? Equil { get; set; }

    /// <summary>Well specifications.</summary>
    public List<EclipseWellSpec> Wells { get; } = [];
    /// <summary>Connections.</summary>
    public List<EclipseCompletion> Completions { get; } = [];
    /// <summary>Producer controls in schedule order.</summary>
    public List<EclipseProductionControl> ProductionControls { get; } = [];
    /// <summary>Injector controls in schedule order.</summary>
    public List<EclipseInjectionControl> InjectionControls { get; } = [];
    /// <summary>Cumulative report times, days from start (from TSTEP and DATES).</summary>
    public List<double> ReportTimesDays { get; } = [];

    /// <summary>Keywords that were recognised syntactically but not interpreted.</summary>
    public List<string> IgnoredKeywords { get; } = [];
    /// <summary>Parser warnings (unsupported features, inconsistent sizes, ...).</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>Get an array keyword or null.</summary>
    public double[]? GetArray(string keyword) => Arrays.TryGetValue(keyword, out var a) ? a : null;

    /// <summary>Linear (natural Eclipse) cell index from 0-based i, j, k.</summary>
    public int Index(int i, int j, int k) => i + j * Nx + k * Nx * Ny;

    /// <summary>End of the schedule in days (last report time, or 0).</summary>
    public double EndTimeDays => ReportTimesDays.Count == 0 ? 0 : ReportTimesDays[^1];
}
