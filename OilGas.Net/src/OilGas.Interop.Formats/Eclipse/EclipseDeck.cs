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

/// <summary>PVTW record (first PVT region): reference pressure, Bw at reference, water compressibility, viscosity and viscosibility.</summary>
public sealed record PvtwData(double ReferencePressure, double Bw, double Compressibility, double ViscosityCp, double Viscosibility = 0);

/// <summary>DENSITY record: stock-tank oil, water and gas densities (deck units).</summary>
public sealed record DensityData(double Oil, double Water, double Gas);

/// <summary>ROCK record: reference pressure and pore-volume compressibility (deck units).</summary>
public sealed record RockData(double ReferencePressure, double Compressibility);

/// <summary>One PVDG row: pressure, gas FVF (rb/Mscf or rm³/sm³) and gas viscosity (dry gas).</summary>
public readonly record struct PvdgRow(double Pressure, double Bg, double ViscosityCp);

/// <summary>
/// One PVTO record (live oil): dissolved GOR <see cref="Rs"/> and its rows (pressure, Bo, viscosity). The first row is the saturated
/// (bubble-point) state; any further rows are the undersaturated branch for the same Rs.
/// </summary>
public sealed record PvtoRecord(double Rs, IReadOnlyList<PvdoRow> Rows);

/// <summary>One SGOF row: gas saturation, krg, krog and gas-oil capillary pressure.</summary>
public readonly record struct SgofRow(double Sg, double Krg, double Krog, double Pcog);

/// <summary>One SOF3 row: oil saturation, krow and krog.</summary>
public readonly record struct Sof3Row(double So, double Krow, double Krog);

/// <summary>One SWFN / SGFN row: phase saturation, phase relative permeability and capillary pressure.</summary>
public readonly record struct SaturationFunctionRow(double S, double Kr, double Pc);

/// <summary>One row of a depth table (RSVD, PBVD): depth and value.</summary>
public readonly record struct DepthTableRow(double Depth, double Value);

/// <summary>TABDIMS record: number of saturation tables, PVT tables, rows per table and FIP regions (Eclipse defaults applied).</summary>
/// <param name="SaturationTables">NTSFUN.</param>
/// <param name="PvtTables">NTPVT.</param>
/// <param name="SaturationRows">NSSFUN.</param>
/// <param name="PvtRows">NPPVT.</param>
/// <param name="FipRegions">NTFIP.</param>
/// <param name="RsNodes">NRPVT.</param>
public sealed record TableDimensions(int SaturationTables = 1, int PvtTables = 1, int SaturationRows = 20, int PvtRows = 20, int FipRegions = 1, int RsNodes = 20);

/// <summary>Support status of a keyword met while parsing (see <see cref="EclipseDeck.KeywordUsage"/>).</summary>
public enum EclipseKeywordSupport
{
    /// <summary>Section header (RUNSPEC, GRID, ...).</summary>
    Section,
    /// <summary>Read into the deck model.</summary>
    Interpreted,
    /// <summary>Skipped without consequence for the converted model (output control, summary vectors, solver tuning, ...).</summary>
    Ignored,
    /// <summary>Skipped although it changes the physics (reported in <see cref="EclipseDeck.Warnings"/>).</summary>
    Unsupported,
}

/// <summary>EQUIL record (one equilibration region).</summary>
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
    double? LiquidRate, double? ReservoirRate, double? Bhp, double TimeDays)
{
    /// <summary>True for a WCONHIST record (observed rates of a history-matched well).</summary>
    public bool IsHistory { get; init; }
}

/// <summary>WCONINJE record. <see cref="TimeDays"/> is when the control was set.</summary>
public sealed record EclipseInjectionControl(string Well, string Phase, bool Open, string Mode, double? SurfaceRate, double? ReservoirRate,
    double? Bhp, double TimeDays)
{
    /// <summary>True for a WCONINJH record (observed injection rate).</summary>
    public bool IsHistory { get; init; }
}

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
    public EquilData? Equil { get => EquilRegions.Count > 0 ? EquilRegions[0] : null; set { EquilRegions.Clear(); if (value is not null) EquilRegions.Add(value); } }
    /// <summary>EQUIL records, one per equilibration region (EQLNUM).</summary>
    public List<EquilData> EquilRegions { get; } = [];
    /// <summary>TABDIMS (defaults when absent).</summary>
    public TableDimensions TableDimensions { get; set; } = new();
    /// <summary>Number of equilibration regions declared by EQLDIMS (NTEQUL, default 1).</summary>
    public int EquilibrationRegions { get; set; } = 1;
    /// <summary>PVTO tables (live oil), one per PVT region.</summary>
    public List<List<PvtoRecord>> PvtoTables { get; } = [];
    /// <summary>PVDG tables (dry gas), one per PVT region.</summary>
    public List<List<PvdgRow>> PvdgTables { get; } = [];
    /// <summary>SGOF tables, one per saturation region.</summary>
    public List<List<SgofRow>> SgofTables { get; } = [];
    /// <summary>SOF3 tables, one per saturation region.</summary>
    public List<List<Sof3Row>> Sof3Tables { get; } = [];
    /// <summary>SWFN tables, one per saturation region.</summary>
    public List<List<SaturationFunctionRow>> SwfnTables { get; } = [];
    /// <summary>SGFN tables, one per saturation region.</summary>
    public List<List<SaturationFunctionRow>> SgfnTables { get; } = [];
    /// <summary>RSVD tables (Rs versus depth), one per equilibration region.</summary>
    public List<List<DepthTableRow>> RsvdTables { get; } = [];
    /// <summary>PBVD tables (bubble point versus depth), one per equilibration region.</summary>
    public List<List<DepthTableRow>> PbvdTables { get; } = [];
    /// <summary>VFP table numbers met (VFPPROD/VFPINJ), skipped by the parser.</summary>
    public List<int> SkippedVfpTables { get; } = [];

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
    /// <summary>Every keyword met (INCLUDE files expanded) with its support status, in first-seen order.</summary>
    public Dictionary<string, EclipseKeywordSupport> KeywordUsage { get; } = new(StringComparer.Ordinal);

    /// <summary>Keywords met with the given support status, in first-seen order.</summary>
    public IReadOnlyList<string> KeywordsWith(EclipseKeywordSupport support) => [.. KeywordUsage.Where(kv => kv.Value == support).Select(kv => kv.Key)];
    /// <summary>Parser warnings (unsupported features, inconsistent sizes, ...).</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>Get an array keyword or null.</summary>
    public double[]? GetArray(string keyword) => Arrays.TryGetValue(keyword, out var a) ? a : null;

    /// <summary>Linear (natural Eclipse) cell index from 0-based i, j, k.</summary>
    public int Index(int i, int j, int k) => i + j * Nx + k * Nx * Ny;

    /// <summary>End of the schedule in days (last report time, or 0).</summary>
    public double EndTimeDays => ReportTimesDays.Count == 0 ? 0 : ReportTimesDays[^1];
}
