using System.Globalization;

namespace OilGas.Interop.Formats.Eclipse;

/// <summary>
/// Parser for the commonly used Eclipse / OPM Flow keyword subset:
/// RUNSPEC (TITLE, DIMENS, OIL/WATER/GAS/DISGAS/VAPOIL, FIELD/METRIC/LAB, START, TABDIMS, EQLDIMS),
/// GRID/EDIT (DX/DY/DZ/TOPS, DXV/DYV/DZV, SPECGRID/COORD/ZCORN, PERMX/Y/Z, PORO, NTG, ACTNUM, BOX/ENDBOX, EQUALS, MULTIPLY, ADD, COPY),
/// PROPS (SWOF, SGOF, SOF3, SWFN, SGFN, PVDO, PVTO, PVDG, PVTW, DENSITY, ROCK), REGIONS (SATNUM, PVTNUM, EQLNUM, FIPNUM, ...),
/// SOLUTION (EQUIL, RSVD, PBVD, PRESSURE, SWAT, SGAS) and SCHEDULE (WELSPECS, COMPDAT, WCONPROD, WCONINJE, WCONHIST, WCONINJH,
/// TSTEP, DATES). Every keyword met is classified in <see cref="EclipseDeck.KeywordUsage"/>; skipped keywords are listed in
/// <see cref="EclipseDeck.IgnoredKeywords"/> and those that change the physics (VFP tables, aquifers, faults, end-point scaling,
/// group controls, ...) are also reported in <see cref="EclipseDeck.Warnings"/>. Unknown keywords never throw.
/// </summary>
public static class EclipseDeckParser
{
    private static readonly HashSet<string> Sections = ["RUNSPEC", "GRID", "EDIT", "PROPS", "REGIONS", "SOLUTION", "SUMMARY", "SCHEDULE"];

    private static readonly HashSet<string> ArrayKeywords =
    [
        "DX", "DY", "DZ", "TOPS", "COORD", "ZCORN", "PERMX", "PERMY", "PERMZ", "PORO", "NTG", "ACTNUM", "PRESSURE", "SWAT", "SGAS",
        "MULTX", "MULTY", "MULTZ", "MULTX-", "MULTY-", "MULTZ-", "PORV", "TRANX", "TRANY", "TRANZ", "SATNUM", "PVTNUM", "EQLNUM",
        "FIPNUM", "MULTPV", "DXV", "DYV", "DZV", "FLUXNUM", "MULTNUM", "IMBNUM", "ROCKNUM", "OPERNUM", "KRNUM", "MISCNUM",
        // arrays that are read (so EQUALS/COPY on them work) but not used by the converter
        "SOIL", "RS", "RV", "PBUB", "PDEW", "SWATINIT", "SWL", "SWCR", "SWU", "SGL", "SGCR", "SGU", "SOWCR", "SOGCR",
        "KRW", "KRO", "KRG", "KRORW", "KRORG", "KRWR", "KRGR", "PCW", "PCG", "TEMPI", "DEPTH",
    ];

    /// <summary>Keywords read into the model (besides <see cref="ArrayKeywords"/> and section headers).</summary>
    private static readonly HashSet<string> Interpreted =
    [
        "TITLE", "DIMENS", "SPECGRID", "OIL", "WATER", "GAS", "DISGAS", "VAPOIL", "FIELD", "METRIC", "LAB", "START", "TABDIMS", "EQLDIMS",
        "BOX", "ENDBOX", "EQUALS", "MULTIPLY", "ADD", "COPY", "SWOF", "SGOF", "SOF3", "SWFN", "SGFN", "PVDO", "PVTO", "PVDG", "PVTW",
        "DENSITY", "ROCK", "EQUIL", "RSVD", "PBVD", "WELSPECS", "COMPDAT", "WCONPROD", "WCONINJE", "WCONHIST", "WCONINJH", "TSTEP", "DATES",
    ];

    /// <summary>Keywords that only control output, dimensions, numerics or bookkeeping: skipped silently.</summary>
    private static readonly HashSet<string> Harmless =
    [
        "NOECHO", "ECHO", "INIT", "UNIFIN", "UNIFOUT", "FMTIN", "FMTOUT", "MULTOUT", "MULTIN", "NOSIM", "NOINSPEC", "NORSSPEC",
        "RPTSCHED", "RPTRST", "RPTSOL", "RPTGRID", "RPTPROPS", "RPTREGS", "RPTSMRY", "RPTRUNSP", "RPTONLY", "GRIDFILE", "GRIDUNIT",
        "MAPAXES", "MAPUNITS", "NEWTRAN", "OLDTRAN", "TUNING", "TUNINGDP", "NSTACK", "MESSAGES", "WELLDIMS", "REGDIMS", "VFPPDIMS",
        "VFPIDIMS", "FAULTDIM", "AQUDIMS", "SMRYDIMS", "NUPCOL", "MONITOR", "WRFT", "WRFTPLT", "GRUPTREE", "OPTIONS", "SAVE", "SKIPREST",
        "UDQDIMS", "UDADIMS", "ACTDIMS", "NETWORK", "NINENUM", "GRIDOPTS", "EQLOPTS", "DATUM", "ALL", "MSUMLINS", "MSUMNEWT",
        "SEPARATE", "RUNSUM", "EXCEL", "PERFORMA", "CPR", "NONNC", "FILLEPS", "PIMULTAB", "LGRCOPY", "NOWARN", "WARN", "MINVALUE",
        "MAXVALUE", "TRACERS", "PATHS", "NEXTSTEP", "WSEGDIMS", "ZIPPY2", "WPAVEDEP", "WELLSTRE", "NOGGF", "DIMPES", "IMPES",
    ];

    private static readonly HashSet<string> PhysicsNotSupported =
    [
        "PVTG", "PVCDO", "PVTWSALT", "SOF2", "SLGOF", "SGWFN", "WCONHIST", "AQUFETP", "AQUCT", "AQUANCON", "AQUNUM", "AQUCON", "FAULTS",
        "MULTFLT", "MULTREGT", "NNC", "EDITNNC", "THPRES", "VFPPROD", "VFPINJ", "WECON", "GCONPROD", "GCONINJE", "GECON", "SWATINIT",
        "MINPV", "MINPVV", "PINCH", "COMPDATL", "WELSEGS", "COMPSEGS", "LGR", "CARFIN", "RS", "PBUB", "SGCR", "SWCR", "SWL", "SWU", "SGL",
        "SGU", "SOWCR", "SOGCR", "KRW", "KRO", "KRG", "KRORW", "KRORG", "ENDSCALE", "SCALECRS", "EHYSTR", "SATOPTS", "DRSDT", "DRSDTR",
        "DRVDT", "VAPPARS", "WELTARG", "WTEST", "WPIMULT", "WELPI", "ACTIONX", "ACTIONW", "ROCKTAB", "ROCKCOMP", "ROCKOPTS", "THERMAL",
        "TEMP", "POLYMER", "SOLVENT", "BRINE", "DISPERSE", "OPERATE", "OPERATER", "EQUALREG", "MULTIREG", "ADDREG", "COPYREG",
        "WSEGVALV", "WSEGSICD", "WSEGAICD", "WSEGITER", "WCONINJP", "WGRUPCON", "GCONSUMP", "GCONSALE", "GLIFTOPT", "LIFTOPT", "WLIFTOPT",
        "WINJMULT", "WPOLYMER", "WSOLVENT", "WTEMP", "WSALT", "RVVD", "PDVD", "SWFN", "SGFN", "SOF3", "SGOF", "PVTO", "PVDG", "WCONINJH",
        "IMPTVD", "TZONE", "STONE", "STONE1", "STONE2", "TOLCRIT", "JFUNC", "HYSTER", "MISCIBLE", "MULTSIG", "DUALPORO", "DUALPERM",
    ];

    /// <summary>Load a deck from file; INCLUDE paths resolve relative to the file.</summary>
    public static EclipseDeck Load(string path)
    {
        var full = Path.GetFullPath(path);
        return Parse(File.ReadAllText(full), Path.GetDirectoryName(full), Path.GetFileName(full));
    }

    /// <summary>Parse deck text.</summary>
    /// <param name="text">Deck text.</param>
    /// <param name="baseDirectory">Directory for INCLUDE resolution.</param>
    /// <param name="sourceName">Name used in diagnostics.</param>
    public static EclipseDeck Parse(string text, string? baseDirectory = null, string sourceName = "<text>")
    {
        var keywords = EclipseTokenizer.Tokenize(text, baseDirectory, sourceName);
        var ctx = new Context(new EclipseDeck());
        foreach (var kw in keywords)
        {
            try { ctx.Apply(kw); }
            catch (EclipseParseException) { throw; }
            catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or ArgumentException)
            {
                throw new EclipseParseException($"Invalid data for keyword {kw.Name} at {kw.Source}:{kw.Line}: {ex.Message}");
            }
        }
        ctx.Finish();
        return ctx.Deck;
    }

    /// <summary>Support status the parser assigns to a keyword name (outside the SUMMARY section).</summary>
    public static EclipseKeywordSupport Classify(string keyword) =>
        Sections.Contains(keyword) ? EclipseKeywordSupport.Section
        : Interpreted.Contains(keyword) || ArrayKeywords.Contains(keyword) ? (PhysicsNotSupported.Contains(keyword) && !InterpretedPhysics.Contains(keyword)
            ? EclipseKeywordSupport.Unsupported : EclipseKeywordSupport.Interpreted)
        : PhysicsNotSupported.Contains(keyword) ? EclipseKeywordSupport.Unsupported
        : EclipseKeywordSupport.Ignored;

    // read into the model although the dead-oil converter cannot use them (tables for three-phase / live-oil models)
    private static readonly HashSet<string> InterpretedPhysics = ["SWFN", "SGFN", "SOF3", "SGOF", "PVTO", "PVDG", "WCONHIST", "WCONINJH"];

    private sealed class Context(EclipseDeck deck)
    {
        public EclipseDeck Deck { get; } = deck;
        private string _section = "";
        private (int I1, int I2, int J1, int J2, int K1, int K2)? _box;
        private double _time;

        private void Mark(string name, EclipseKeywordSupport s)
        {
            var u = Deck.KeywordUsage;
            if (!u.TryGetValue(name, out var old) || s > old) u[name] = s; // keep the most severe status
        }

        public void Apply(EclipseKeyword kw)
        {
            var d = Deck;
            string name = kw.Name;
            if (Sections.Contains(name)) { _section = name; Mark(name, EclipseKeywordSupport.Section); return; }
            if (_section == "SUMMARY") { d.IgnoredKeywords.Add(name); Mark(name, EclipseKeywordSupport.Ignored); return; }
            if (ArrayKeywords.Contains(name))
            {
                SetArray(kw);
                bool physics = PhysicsNotSupported.Contains(name);
                Mark(name, physics ? EclipseKeywordSupport.Unsupported : EclipseKeywordSupport.Interpreted);
                if (physics) d.Warnings.Add($"Array {name} is read but not used by the converter ({kw.Source}:{kw.Line}).");
                return;
            }
            Mark(name, Interpreted.Contains(name) ? EclipseKeywordSupport.Interpreted
                : PhysicsNotSupported.Contains(name) ? EclipseKeywordSupport.Unsupported : EclipseKeywordSupport.Ignored);
            switch (name)
            {
                case "TITLE": d.Title = kw.RawLines.Count > 0 ? kw.RawLines[0] : ""; break;
                case "DIMENS":
                case "SPECGRID":
                    { var r = Rec(kw, 0); d.Nx = Int(r, 0, 0); d.Ny = Int(r, 1, 0); d.Nz = Int(r, 2, 0); break; }
                case "OIL": d.HasOil = true; break;
                case "WATER": d.HasWater = true; break;
                case "GAS": d.HasGas = true; break;
                case "DISGAS": d.HasDisGas = true; d.Warnings.Add("DISGAS: dissolved gas is not modelled by the dead-oil conversion."); break;
                case "VAPOIL": d.HasVapOil = true; d.Warnings.Add("VAPOIL: vaporised oil is not modelled by the dead-oil conversion."); break;
                case "FIELD": d.Units = EclipseUnitSystem.Field; break;
                case "METRIC": d.Units = EclipseUnitSystem.Metric; break;
                case "LAB": d.Units = EclipseUnitSystem.Lab; d.Warnings.Add("LAB units are parsed but not converted."); break;
                case "START": d.StartDate = ParseDate(Rec(kw, 0)); break;
                case "TABDIMS":
                    {
                        var r = kw.Records.Count > 0 ? kw.Records[0] : [];
                        d.TableDimensions = new TableDimensions(Int(r, 0, 1), Int(r, 1, 1), Int(r, 2, 20), Int(r, 3, 20), Int(r, 4, 1), Int(r, 5, 20));
                        break;
                    }
                case "EQLDIMS": d.EquilibrationRegions = Int(kw.Records.Count > 0 ? kw.Records[0] : [], 0, 1); break;
                case "BOX": { var r = Rec(kw, 0); _box = (Int(r, 0, 1) - 1, Int(r, 1, 1) - 1, Int(r, 2, 1) - 1, Int(r, 3, 1) - 1, Int(r, 4, 1) - 1, Int(r, 5, 1) - 1); break; }
                case "ENDBOX": _box = null; break;
                case "EQUALS": case "MULTIPLY": case "ADD": case "COPY": Operate(kw); break;
                case "SWOF": ReadTables(kw, 4, d.TableDimensions.SaturationTables, d.SwofTables, v => new SwofRow(v[0], v[1], v[2], v[3])); break;
                case "SGOF": ReadTables(kw, 4, d.TableDimensions.SaturationTables, d.SgofTables, v => new SgofRow(v[0], v[1], v[2], v[3])); break;
                case "SOF3": ReadTables(kw, 3, d.TableDimensions.SaturationTables, d.Sof3Tables, v => new Sof3Row(v[0], v[1], v[2])); break;
                case "SWFN": ReadTables(kw, 3, d.TableDimensions.SaturationTables, d.SwfnTables, v => new SaturationFunctionRow(v[0], v[1], v[2])); break;
                case "SGFN": ReadTables(kw, 3, d.TableDimensions.SaturationTables, d.SgfnTables, v => new SaturationFunctionRow(v[0], v[1], v[2])); break;
                case "PVDO": ReadTables(kw, 3, d.TableDimensions.PvtTables, d.PvdoTables, v => new PvdoRow(v[0], v[1], v[2])); break;
                case "PVDG": ReadTables(kw, 3, d.TableDimensions.PvtTables, d.PvdgTables, v => new PvdgRow(v[0], v[1], v[2])); break;
                case "RSVD": ReadTables(kw, 2, d.EquilibrationRegions, d.RsvdTables, v => new DepthTableRow(v[0], v[1])); break;
                case "PBVD": ReadTables(kw, 2, d.EquilibrationRegions, d.PbvdTables, v => new DepthTableRow(v[0], v[1])); break;
                case "PVTO": ParsePvto(kw); break;
                case "PVTW":
                    { var r = Rec(kw, 0); d.Pvtw = new PvtwData(Num(r, 0, 0), Num(r, 1, 1), Num(r, 2, 0), Num(r, 3, 0.5), Num(r, 4, 0)); break; }
                case "DENSITY":
                    {
                        var r = Rec(kw, 0);
                        bool field = d.Units == EclipseUnitSystem.Field;
                        d.Density = new DensityData(Num(r, 0, field ? 37.457 : 600), Num(r, 1, field ? 62.366 : 999.014), Num(r, 2, field ? 0.062428 : 1));
                        break;
                    }
                case "ROCK": { var r = Rec(kw, 0); d.Rock = new RockData(Num(r, 0, 1.0132), Num(r, 1, 0)); break; }
                case "EQUIL":
                    {
                        d.EquilRegions.Clear();
                        foreach (var r in Records(kw).Take(Math.Max(1, d.EquilibrationRegions)))
                            d.EquilRegions.Add(new EquilData(Num(r, 0, 0), Num(r, 1, 0), Num(r, 2, 0), Num(r, 3, 0), Num(r, 4, 0), Num(r, 5, 0)));
                        if (d.EquilRegions.Count > 1) d.Warnings.Add($"EQUIL: {d.EquilRegions.Count} equilibration regions; the converter uses the first.");
                        break;
                    }
                case "WELSPECS":
                    foreach (var r in Records(kw))
                        d.Wells.Add(new EclipseWellSpec(Str(r, 0) ?? "", Str(r, 1) ?? "FIELD", Int(r, 2, 0), Int(r, 3, 0), NumOrNull(r, 4), (Str(r, 5) ?? "OIL").ToUpperInvariant()));
                    break;
                case "COMPDAT":
                    foreach (var r in Records(kw))
                    {
                        string status = (Str(r, 5) ?? "OPEN").ToUpperInvariant();
                        d.Completions.Add(new EclipseCompletion(Str(r, 0) ?? "", Int(r, 1, 0), Int(r, 2, 0), Int(r, 3, 1), Int(r, 4, Int(r, 3, 1)),
                            status != "SHUT", NumOrNull(r, 8), Num(r, 10, 0)));
                    }
                    break;
                case "WCONPROD":
                    foreach (var r in Records(kw))
                        d.ProductionControls.Add(new EclipseProductionControl(Str(r, 0) ?? "", IsOpen(Str(r, 1)),
                            (Str(r, 2) ?? "ORAT").ToUpperInvariant(), NumOrNull(r, 3), NumOrNull(r, 4), NumOrNull(r, 5), NumOrNull(r, 6), NumOrNull(r, 7),
                            NumOrNull(r, 8), _time));
                    break;
                case "WCONHIST":
                    // well, status, control mode, observed ORAT, WRAT, GRAT, VFP table, ALQ, THP, BHP
                    foreach (var r in Records(kw))
                    {
                        double? o = NumOrNull(r, 3), w = NumOrNull(r, 4);
                        d.ProductionControls.Add(new EclipseProductionControl(Str(r, 0) ?? "", IsOpen(Str(r, 1)), (Str(r, 2) ?? "ORAT").ToUpperInvariant(),
                            o ?? 0, w ?? 0, NumOrNull(r, 5) ?? 0, (o ?? 0) + (w ?? 0), null, NumOrNull(r, 9), _time) { IsHistory = true });
                    }
                    if (!_historyWarned) { _historyWarned = true; d.Warnings.Add("WCONHIST: observed rates are imported as rate targets (no history-matching mode)."); }
                    break;
                case "WCONINJE":
                    foreach (var r in Records(kw))
                        d.InjectionControls.Add(new EclipseInjectionControl(Str(r, 0) ?? "", (Str(r, 1) ?? "WATER").ToUpperInvariant(),
                            IsOpen(Str(r, 2)), (Str(r, 3) ?? "RATE").ToUpperInvariant(), NumOrNull(r, 4), NumOrNull(r, 5), NumOrNull(r, 6), _time));
                    break;
                case "WCONINJH":
                    // well, phase, status, observed rate, BHP, THP, VFP, ..., control mode (item 12, default RATE)
                    foreach (var r in Records(kw))
                        d.InjectionControls.Add(new EclipseInjectionControl(Str(r, 0) ?? "", (Str(r, 1) ?? "WATER").ToUpperInvariant(), IsOpen(Str(r, 2)),
                            (Str(r, 11) ?? "RATE").ToUpperInvariant(), NumOrNull(r, 3) ?? 0, null, NumOrNull(r, 4), _time) { IsHistory = true });
                    break;
                case "TSTEP":
                    foreach (var r in kw.Records)
                        foreach (var t in r)
                        {
                            if (!EclipseTokenizer.TryNumber(t, out var dt)) throw new FormatException($"bad TSTEP value '{t}'");
                            _time += dt; d.ReportTimesDays.Add(_time);
                        }
                    break;
                case "DATES":
                    foreach (var r in Records(kw))
                    {
                        var date = ParseDate(r);
                        if (d.StartDate is null) { d.StartDate = date; d.Warnings.Add("DATES without START: first date taken as start."); }
                        double t = (date - d.StartDate.Value).TotalDays;
                        if (t < _time - 1e-9) d.Warnings.Add($"DATES {date:yyyy-MM-dd} goes backwards in time; ignored.");
                        else { _time = t; d.ReportTimesDays.Add(t); }
                    }
                    break;
                case "VFPPROD":
                case "VFPINJ":
                    {
                        d.IgnoredKeywords.Add(name);
                        int table = kw.Records.Count > 0 ? Int(kw.Records[0], 0, 0) : 0;
                        d.SkippedVfpTables.Add(table);
                        d.Warnings.Add($"{name} table {table} skipped: VFP lift curves are not modelled (wells use their BHP limits) ({kw.Source}:{kw.Line}).");
                        break;
                    }
                default:
                    d.IgnoredKeywords.Add(name);
                    if (PhysicsNotSupported.Contains(name)) d.Warnings.Add($"Keyword {name} is not supported and was ignored ({kw.Source}:{kw.Line}).");
                    break;
            }
        }

        private bool _historyWarned;

        private static bool IsOpen(string? status) =>
            !(string.Equals(status, "SHUT", StringComparison.OrdinalIgnoreCase) || string.Equals(status, "STOP", StringComparison.OrdinalIgnoreCase));

        public void Finish()
        {
            var d = Deck;
            if (d.Nx <= 0 || d.Ny <= 0 || d.Nz <= 0) d.Warnings.Add("Grid dimensions (DIMENS/SPECGRID) are missing.");
            // vector keywords DXV/DYV/DZV -> per-cell DX/DY/DZ
            ExpandVector("DXV", "DX", d.Nx, (i, j, k) => i);
            ExpandVector("DYV", "DY", d.Ny, (i, j, k) => j);
            ExpandVector("DZV", "DZ", d.Nz, (i, j, k) => k);
            int n = d.CellCount;
            foreach (var (key, arr) in d.Arrays)
            {
                if (key is "COORD" or "ZCORN" or "DXV" or "DYV" or "DZV") continue;
                if (key == "TOPS" && arr.Length == d.Nx * d.Ny) continue;
                if (n > 0 && arr.Length != n) d.Warnings.Add($"{key} has {arr.Length} values, expected {n}.");
            }
        }

        private void ExpandVector(string vec, string target, int len, Func<int, int, int, int> pick)
        {
            var d = Deck;
            if (!d.Arrays.TryGetValue(vec, out var v) || d.Arrays.ContainsKey(target) || v.Length < len) return;
            var a = new double[d.CellCount];
            for (int k = 0; k < d.Nz; k++) for (int j = 0; j < d.Ny; j++) for (int i = 0; i < d.Nx; i++) a[d.Index(i, j, k)] = v[pick(i, j, k)];
            d.Arrays[target] = a;
        }

        private void SetArray(EclipseKeyword kw)
        {
            var values = new List<double>();
            foreach (var r in kw.Records)
                foreach (var t in r)
                {
                    if (t is null) { values.Add(double.NaN); continue; }
                    if (!EclipseTokenizer.TryNumber(t, out var v)) throw new FormatException($"'{t}' is not a number");
                    values.Add(v);
                }
            var d = Deck;
            if (_box is { } b && kw.Name is not ("COORD" or "ZCORN" or "DXV" or "DYV" or "DZV"))
            {
                var full = Full(kw.Name);
                int p = 0;
                for (int k = b.K1; k <= b.K2; k++) for (int j = b.J1; j <= b.J2; j++) for (int i = b.I1; i <= b.I2; i++)
                    if (p < values.Count) full[d.Index(i, j, k)] = values[p++];
                if (p != values.Count || values.Count != (b.I2 - b.I1 + 1) * (b.J2 - b.J1 + 1) * (b.K2 - b.K1 + 1))
                    d.Warnings.Add($"{kw.Name}: {values.Count} values do not match the BOX size.");
                return;
            }
            d.Arrays[kw.Name] = [.. values];
        }

        private double[] Full(string name)
        {
            var d = Deck;
            if (d.Arrays.TryGetValue(name, out var a) && a.Length == d.CellCount) return a;
            var full = new double[d.CellCount];
            Array.Fill(full, double.NaN);
            if (a is not null) Array.Copy(a, full, Math.Min(a.Length, full.Length)); // e.g. TOPS given for the top layer only
            d.Arrays[name] = full;
            return full;
        }

        private void Operate(EclipseKeyword kw)
        {
            var d = Deck;
            if (d.CellCount <= 0) { d.Warnings.Add($"{kw.Name} before DIMENS: ignored."); return; }
            foreach (var r in Records(kw))
            {
                string target = (Str(r, 0) ?? "").ToUpperInvariant();
                const int o = 2; // box starts after (name, value) or (from, to)
                var (i1, i2, j1, j2, k1, k2) = _box ?? (0, d.Nx - 1, 0, d.Ny - 1, 0, d.Nz - 1);
                if (r.Count > o) i1 = Int(r, o, i1 + 1) - 1;
                if (r.Count > o + 1) i2 = Int(r, o + 1, i2 + 1) - 1;
                if (r.Count > o + 2) j1 = Int(r, o + 2, j1 + 1) - 1;
                if (r.Count > o + 3) j2 = Int(r, o + 3, j2 + 1) - 1;
                if (r.Count > o + 4) k1 = Int(r, o + 4, k1 + 1) - 1;
                if (r.Count > o + 5) k2 = Int(r, o + 5, k2 + 1) - 1;
                if (i1 < 0 || j1 < 0 || k1 < 0 || i2 >= d.Nx || j2 >= d.Ny || k2 >= d.Nz || i1 > i2 || j1 > j2 || k1 > k2)
                {
                    d.Warnings.Add($"{kw.Name} {target}: box ({i1 + 1}-{i2 + 1}, {j1 + 1}-{j2 + 1}, {k1 + 1}-{k2 + 1}) is outside the grid; record ignored.");
                    continue;
                }
                double[] dst;
                double[]? src = null;
                double value = 0;
                if (kw.Name == "COPY")
                {
                    string from = target;
                    target = (Str(r, 1) ?? "").ToUpperInvariant();
                    if (!d.Arrays.ContainsKey(from)) { d.Warnings.Add($"COPY: source {from} undefined."); continue; }
                    src = Full(from);
                }
                else value = Num(r, 1, 0);
                if (kw.Name is "MULTIPLY" or "ADD" && !d.Arrays.ContainsKey(target)) { d.Warnings.Add($"{kw.Name}: target {target} undefined; record ignored."); continue; }
                dst = Full(target);
                for (int k = k1; k <= k2; k++) for (int j = j1; j <= j2; j++) for (int i = i1; i <= i2; i++)
                {
                    int c = d.Index(i, j, k);
                    dst[c] = kw.Name switch
                    {
                        "EQUALS" => value,
                        "MULTIPLY" => dst[c] * value,
                        "ADD" => dst[c] + value,
                        _ => src![c],
                    };
                }
            }
        }

        /// <summary>Read one table per non-empty record (at most <paramref name="maxTables"/>, from TABDIMS/EQLDIMS).</summary>
        private void ReadTables<T>(EclipseKeyword kw, int cols, int maxTables, List<List<T>> target, Func<double[], T> row)
        {
            target.Clear();
            var recs = Records(kw).ToList();
            if (recs.Count > maxTables && maxTables > 0)
                Deck.Warnings.Add($"{kw.Name}: {recs.Count} tables but the dimension keyword allows {maxTables}; extra tables ignored.");
            foreach (var r in recs.Take(Math.Max(1, maxTables)))
            {
                var v = Table(r, cols, kw.Name);
                var t = new List<T>();
                for (int i = 0; i + cols - 1 < v.Length; i += cols) t.Add(row(v.AsSpan(i, cols).ToArray()));
                target.Add(t);
            }
            if (target.Count > 1) Deck.Warnings.Add($"{kw.Name}: {target.Count} regions present; the converter uses the first table.");
        }

        /// <summary>PVTO: one record per Rs (Rs P Bo mu [P Bo mu]...), tables separated by an empty record.</summary>
        private void ParsePvto(EclipseKeyword kw)
        {
            var d = Deck;
            d.PvtoTables.Clear();
            var table = new List<PvtoRecord>();
            foreach (var r in kw.Records)
            {
                if (r.Count == 0)
                {
                    if (table.Count > 0) { d.PvtoTables.Add(table); table = []; }
                    continue;
                }
                if ((r.Count - 1) % 3 != 0) d.Warnings.Add($"PVTO: record with {r.Count} items is not Rs followed by (P, Bo, mu) triplets.");
                double rs = Num(r, 0, 0);
                var rows = new List<PvdoRow>();
                for (int i = 1; i + 2 < r.Count; i += 3) rows.Add(new PvdoRow(Num(r, i, double.NaN), Num(r, i + 1, double.NaN), Num(r, i + 2, double.NaN)));
                table.Add(new PvtoRecord(rs, rows));
            }
            if (table.Count > 0) d.PvtoTables.Add(table);
            if (d.PvtoTables.Count > Math.Max(1, d.TableDimensions.PvtTables))
                d.Warnings.Add($"PVTO: {d.PvtoTables.Count} tables but TABDIMS allows {d.TableDimensions.PvtTables}.");
            if (d.PvtoTables.Count > 1) d.Warnings.Add($"PVTO: {d.PvtoTables.Count} regions present; the converter uses the first table.");
        }

        /// <summary>Read a table record with <paramref name="cols"/> columns; defaulted entries are linearly interpolated per column.</summary>
        private double[] Table(IReadOnlyList<string?> r, int cols, string name)
        {
            if (r.Count % cols != 0) Deck.Warnings.Add($"{name}: {r.Count} items is not a multiple of {cols}.");
            int rows = r.Count / cols;
            var v = new double[rows * cols];
            for (int i = 0; i < rows * cols; i++)
                v[i] = r[i] is null ? double.NaN : EclipseTokenizer.TryNumber(r[i], out var x) ? x : throw new FormatException($"'{r[i]}' is not a number");
            for (int c = 1; c < cols; c++)
                for (int row = 0; row < rows; row++)
                {
                    if (!double.IsNaN(v[row * cols + c])) continue;
                    int lo = row - 1, hi = row + 1;
                    while (hi < rows && double.IsNaN(v[hi * cols + c])) hi++;
                    if (lo < 0 || hi >= rows) { v[row * cols + c] = lo >= 0 ? v[lo * cols + c] : hi < rows ? v[hi * cols + c] : 0; continue; }
                    double x0 = v[lo * cols], x1 = v[hi * cols], f = x1 == x0 ? 0 : (v[row * cols] - x0) / (x1 - x0);
                    v[row * cols + c] = v[lo * cols + c] + f * (v[hi * cols + c] - v[lo * cols + c]);
                }
            return v;
        }

        private static IEnumerable<IReadOnlyList<string?>> Records(EclipseKeyword kw) => kw.Records.Where(r => r.Count > 0);

        private static IReadOnlyList<string?> Rec(EclipseKeyword kw, int i) =>
            i < kw.Records.Count ? kw.Records[i] : throw new EclipseParseException($"Keyword {kw.Name} at {kw.Source}:{kw.Line} has no data record.");

        private static string? Str(IReadOnlyList<string?> r, int i) => i < r.Count ? r[i] : null;

        private static double? NumOrNull(IReadOnlyList<string?> r, int i) =>
            i < r.Count && r[i] is { } s ? (EclipseTokenizer.TryNumber(s, out var v) ? v : throw new FormatException($"'{s}' is not a number")) : null;

        private static double Num(IReadOnlyList<string?> r, int i, double def) => NumOrNull(r, i) ?? def;

        private static int Int(IReadOnlyList<string?> r, int i, int def) => (int)Math.Round(Num(r, i, def));

        private static readonly string[] Months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JLY", "AUG", "SEP", "OCT", "NOV", "DEC"];

        private static DateTime ParseDate(IReadOnlyList<string?> r)
        {
            int day = Int(r, 0, 1);
            string m = (Str(r, 1) ?? "JAN").ToUpperInvariant();
            int month = Array.IndexOf(Months, m.Length >= 3 ? m[..3] : m) + 1;
            if (m.StartsWith("JUL", StringComparison.Ordinal)) month = 7;
            if (month <= 0) throw new FormatException($"unknown month '{m}'");
            int year = Int(r, 2, 2000);
            var date = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
            if (Str(r, 3) is { } time && TimeSpan.TryParse(time, CultureInfo.InvariantCulture, out var ts)) date += ts;
            return date;
        }
    }
}
