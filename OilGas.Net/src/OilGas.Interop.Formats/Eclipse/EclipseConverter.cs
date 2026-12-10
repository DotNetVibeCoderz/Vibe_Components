using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

namespace OilGas.Interop.Formats.Eclipse;

/// <summary>
/// Converts between <see cref="EclipseDeck"/> and <see cref="ReservoirSimulationCase"/> (two-phase oil-water IMPES simulator).
/// METRIC decks are converted to oilfield units. Approximations (non-uniform cell sizes, deviated wells, ORAT taken as liquid rate,
/// later control changes, multiple regions, ...) are reported in <see cref="ReservoirSimulationCase.Warnings"/>.
/// </summary>
public static class EclipseConverter
{
    private const double FtPerM = 1 / 0.3048;
    private const double PsiPerBar = 14.503773773;
    private const double StbPerSm3 = 6.289810770;
    private const double LbFt3PerKgM3 = 0.0624279606;

    private readonly record struct Factors(double Length, double Pressure, double Rate, double Density);

    private static Factors UnitFactors(EclipseUnitSystem u) => u == EclipseUnitSystem.Metric
        ? new Factors(FtPerM, PsiPerBar, StbPerSm3, LbFt3PerKgM3)
        : new Factors(1, 1, 1, 1);

    /// <summary>Convert a parsed deck to a simulator case (water-oil subset).</summary>
    /// <exception cref="EclipseParseException">Missing grid dimensions/geometry or undefined property values.</exception>
    public static ReservoirSimulationCase ToSimulationCase(EclipseDeck deck)
    {
        var warn = new List<string>(deck.Warnings);
        if (deck.Nx <= 0 || deck.Ny <= 0 || deck.Nz <= 0) throw new EclipseParseException("Deck has no grid dimensions (DIMENS/SPECGRID).");
        if (!deck.HasOil && (deck.HasWater || deck.HasGas))
            throw new EclipseParseException($"Deck has no OIL phase ({(deck.HasGas ? "gas" : "")}{(deck.HasGas && deck.HasWater ? "-" : "")}{(deck.HasWater ? "water" : "")}): outside the oil-water converter's scope.");
        if (deck.HasGas) warn.Add("GAS phase present: the converted case is two-phase oil-water; gas is ignored.");
        var f = UnitFactors(deck.Units);
        int nx = deck.Nx, ny = deck.Ny, nz = deck.Nz, n = deck.CellCount;

        var grid = BuildGrid(deck, f, warn);

        // rock
        double[] poro = Require(deck, "PORO", n);
        double[] kx = Require(deck, "PERMX", n);
        double[] ky = deck.GetArray("PERMY") is { } py && py.Length == n ? py : (double[])kx.Clone();
        double[] kz;
        if (deck.GetArray("PERMZ") is { } pz && pz.Length == n) kz = pz;
        else { kz = kx.Select(v => v * 0.1).ToArray(); warn.Add("PERMZ missing: kz = 0.1·kx assumed."); }
        var ntg = deck.GetArray("NTG");
        var act = deck.GetArray("ACTNUM");
        var phi = new double[n]; var kxs = new double[n]; var kys = new double[n]; var kzs = new double[n];
        int inactive = 0;
        for (int c = 0; c < n; c++)
        {
            double g = ntg is { } a && a.Length == n && !double.IsNaN(a[c]) ? a[c] : 1;
            phi[c] = poro[c] * g; kxs[c] = kx[c] * g; kys[c] = ky[c] * g; kzs[c] = kz[c];
            if (act is { } ac && ac.Length == n && ac[c] == 0) { inactive++; phi[c] = 1e-6; kxs[c] = kys[c] = kzs[c] = 1e-6; }
        }
        if (inactive > 0) warn.Add($"{inactive} inactive cells (ACTNUM = 0) are kept as near-zero pore-volume, near-impermeable cells.");
        foreach (var m in new[] { "MULTX", "MULTY", "MULTZ", "TRANX", "TRANY", "TRANZ", "PORV", "MULTPV" })
            if (deck.Arrays.ContainsKey(m)) warn.Add($"{m} is not applied by the converter.");
        double cr = deck.Rock is { } rk ? rk.Compressibility / f.Pressure : 4e-6;
        double pref = deck.Rock is { } rk2 ? rk2.ReferencePressure * f.Pressure : 3000;
        if (deck.Rock is null) warn.Add("ROCK missing: cr = 4e-6 1/psi at 3000 psi assumed.");
        var rock = new RockProperties(phi, kxs, kys, kzs, cr, pref);

        // PVT
        BlackOilPvt pvt;
        double rhoO = deck.Density is { } dn ? dn.Oil * f.Density : 53.0, rhoW = deck.Density is { } dn2 ? dn2.Water * f.Density : 64.0;
        if (deck.Density is null) warn.Add("DENSITY missing: 53 / 64 lb/ft³ assumed.");
        var w = deck.Pvtw;
        if (w is null) warn.Add("PVTW missing: Bw = 1.01, cw = 3e-6 1/psi, μw = 0.5 cP assumed.");
        double bw = w?.Bw ?? 1.01, cw = w is null ? 3e-6 : w.Compressibility / f.Pressure, muw = w?.ViscosityCp ?? 0.5;
        double pw = w is null ? 3000 : w.ReferencePressure * f.Pressure;
        if (w is { Viscosibility: not 0 }) warn.Add("PVTW viscosibility is ignored (constant water viscosity).");
        if (deck.PvdoTables.Count > 0)
        {
            var t = deck.PvdoTables[0].OrderBy(r => r.Pressure).ToArray();
            pvt = new BlackOilPvt(t.Select(r => r.Pressure * f.Pressure).ToArray(), t.Select(r => r.Bo).ToArray(), t.Select(r => r.ViscosityCp).ToArray(),
                bw, cw, muw, pw, rhoO, rhoW);
        }
        else if (deck.PvtoTables.Count > 0 && deck.PvtoTables[0].Count > 0)
        {
            double rsInit = InitialRs(deck, out string rsSource);
            var t = DeadOilFromPvto(deck.PvtoTables[0], rsInit, out double pb);
            pvt = new BlackOilPvt(t.Select(r => r.Pressure * f.Pressure).ToArray(), t.Select(r => r.Bo).ToArray(), t.Select(r => r.ViscosityCp).ToArray(),
                bw, cw, muw, pw, rhoO, rhoW);
            warn.Add($"PVTO (live oil) approximated as dead oil at the initial Rs = {rsInit:G5} ({rsSource}); bubble point {pb * f.Pressure:F1} psia. " +
                     "Gas liberation below the bubble point is not modelled.");
        }
        else
        {
            warn.Add("PVDO missing: slightly compressible oil (Bo 1.2, co 1e-5 1/psi, μo 2 cP) assumed.");
            var s = BlackOilPvt.SlightlyCompressible();
            pvt = new BlackOilPvt(s.P, s.Bo, s.MuO, bw, cw, muw, pw, rhoO, rhoW);
        }
        foreach (var region in new[] { "SATNUM", "PVTNUM", "EQLNUM" })
            if (deck.GetArray(region) is { } ra && ra.Where(v => !double.IsNaN(v)).Distinct().Count() > 1)
                warn.Add($"{region} defines several regions; region 1 tables are applied to every cell.");

        // relative permeability
        CoreyRelPerm kr;
        List<SwofRow>? swof = deck.SwofTables.Count > 0 ? deck.SwofTables[0] : null;
        if (swof is not null)
        {
            kr = CoreyFit.FromSwof(swof);
            if (swof.Any(r => r.Pcow != 0)) warn.Add("SWOF capillary pressure is ignored by the simulator.");
        }
        else { kr = new CoreyRelPerm(); warn.Add("SWOF missing: default Corey curves assumed."); }

        // initial state
        double pInit, swInit; double? datum;
        if (deck.Equil is { } eq)
        {
            pInit = eq.DatumPressure * f.Pressure; datum = eq.DatumDepth * f.Length;
            double owc = eq.OwcDepth * f.Length, top = grid.TopDepthFt, bottom = grid.TopDepthFt + grid.Dz.Sum();
            if (owc >= bottom || owc <= 0) swInit = kr.Swc;
            else if (owc <= top) { swInit = 1 - kr.Sor; warn.Add("EQUIL: OWC above the reservoir; reservoir initialised at Sw = 1 − Sor."); }
            else { swInit = kr.Swc; warn.Add("EQUIL: OWC inside the reservoir; the simulator uses a uniform initial Sw = Swc (transition zone not modelled)."); }
            double goc = eq.GocDepth * f.Length;
            if (deck.HasGas && goc > top && goc < Math.Min(owc, bottom))
                warn.Add($"EQUIL: gas cap (GOC {goc:F1} ft below the top {top:F1} ft); the gas cap is initialised as oil.");
        }
        else if (deck.GetArray("PRESSURE") is { } pr && pr.Length == n)
        {
            pInit = pr[0] * f.Pressure; datum = grid.Depth[0];
            warn.Add("Enumerated PRESSURE: initialised hydrostatically from the first cell.");
            swInit = kr.Swc;
        }
        else throw new EclipseParseException("Deck has no initial conditions (EQUIL or PRESSURE).");
        if (deck.GetArray("SWAT") is { } sw && sw.Length == n)
        {
            swInit = sw.Average();
            if (sw.Max() - sw.Min() > 1e-6) warn.Add($"SWAT is not uniform; its mean {swInit:F4} is used.");
        }

        var events = new List<WellControlEvent>();
        var wells = BuildWells(deck, f, grid, warn, events);
        var times = deck.ReportTimesDays.Count > 0 ? deck.ReportTimesDays.ToArray() : null;
        return new ReservoirSimulationCase(grid, rock, pvt, kr, wells, pInit, swInit, datum, times)
        {
            Title = deck.Title,
            StartDate = deck.StartDate ?? new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            SwofTable = swof,
            ControlEvents = events,
            Warnings = [.. warn.Distinct()],
        };
    }

    private static double[] Require(EclipseDeck deck, string key, int n)
    {
        var a = deck.GetArray(key) ?? throw new EclipseParseException($"Required keyword {key} is missing.");
        if (a.Length != n) throw new EclipseParseException($"{key} has {a.Length} values, expected {n}.");
        if (a.Any(double.IsNaN)) throw new EclipseParseException($"{key} has undefined cells (defaulted values or incomplete BOX).");
        return a;
    }

    private static CartesianGrid BuildGrid(EclipseDeck d, Factors f, List<string> warn)
    {
        int nx = d.Nx, ny = d.Ny, nz = d.Nz;
        var dx = new double[nx]; var dy = new double[ny]; var dz = new double[nz];
        double top;
        if (d.GetArray("DX") is { } ax && d.GetArray("DY") is { } ay && d.GetArray("DZ") is { } az)
        {
            int n = d.CellCount;
            if (ax.Length != n || ay.Length != n || az.Length != n) throw new EclipseParseException("DX/DY/DZ sizes do not match DIMENS.");
            for (int i = 0; i < nx; i++) dx[i] = ax[d.Index(i, 0, 0)] * f.Length;
            for (int j = 0; j < ny; j++) dy[j] = ay[d.Index(0, j, 0)] * f.Length;
            for (int k = 0; k < nz; k++) dz[k] = az[d.Index(0, 0, k)] * f.Length;
            bool irregular = false;
            for (int k = 0; k < nz && !irregular; k++) for (int j = 0; j < ny && !irregular; j++) for (int i = 0; i < nx; i++)
            {
                int c = d.Index(i, j, k);
                if (Math.Abs(ax[c] * f.Length - dx[i]) > 1e-6 * dx[i] || Math.Abs(ay[c] * f.Length - dy[j]) > 1e-6 * dy[j] ||
                    Math.Abs(az[c] * f.Length - dz[k]) > 1e-6 * dz[k]) { irregular = true; break; }
            }
            if (irregular) warn.Add("DX/DY/DZ vary in ways a tensor-product grid cannot represent; first row/column/layer sizes are used.");
            var tops = d.GetArray("TOPS") ?? throw new EclipseParseException("TOPS is required with DX/DY/DZ.");
            double tmin = double.MaxValue, tmax = double.MinValue;
            for (int c = 0; c < Math.Min(nx * ny, tops.Length); c++) if (!double.IsNaN(tops[c])) { tmin = Math.Min(tmin, tops[c]); tmax = Math.Max(tmax, tops[c]); }
            if (tmin == double.MaxValue) throw new EclipseParseException("TOPS has no defined values for the top layer.");
            if (tmax - tmin > 1e-6) warn.Add("TOPS is not flat; the shallowest top is used (structure/dip is not modelled).");
            top = tmin * f.Length;
        }
        else if (d.GetArray("COORD") is { } coord && d.GetArray("ZCORN") is { } zcorn)
        {
            if (coord.Length < (nx + 1) * (ny + 1) * 6 || zcorn.Length < 8 * d.CellCount) throw new EclipseParseException("COORD/ZCORN sizes do not match the grid.");
            double Px(int i, int j) => coord[(j * (nx + 1) + i) * 6];
            double Py(int i, int j) => coord[(j * (nx + 1) + i) * 6 + 1];
            for (int i = 0; i < nx; i++) dx[i] = Math.Abs(Px(i + 1, 0) - Px(i, 0)) * f.Length;
            for (int j = 0; j < ny; j++) dy[j] = Math.Abs(Py(0, j + 1) - Py(0, j)) * f.Length;
            int Z(int i, int j, int k, int face, int jj, int ii) => ((((2 * k + face) * ny + j) * 2 + jj) * nx + i) * 2 + ii;
            double ztop = double.MaxValue;
            for (int k = 0; k < nz; k++)
            {
                double sum = 0;
                for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) for (int jj = 0; jj < 2; jj++) for (int ii = 0; ii < 2; ii++)
                {
                    sum += zcorn[Z(i, j, k, 1, jj, ii)] - zcorn[Z(i, j, k, 0, jj, ii)];
                    if (k == 0) ztop = Math.Min(ztop, zcorn[Z(i, j, k, 0, jj, ii)]);
                }
                dz[k] = sum / (4.0 * nx * ny) * f.Length;
            }
            top = ztop * f.Length;
            warn.Add("Corner-point geometry (COORD/ZCORN) approximated by a Cartesian grid (average layer thickness, flat top).");
        }
        else throw new EclipseParseException("Deck has no geometry (DX/DY/DZ/TOPS or COORD/ZCORN).");
        foreach (var v in dx.Concat(dy).Concat(dz)) if (!(v > 0)) throw new EclipseParseException("Non-positive cell size in the grid geometry.");
        return new CartesianGrid(dx, dy, dz, top);
    }

    private static List<SimWell> BuildWells(EclipseDeck d, Factors f, CartesianGrid grid, List<string> warn, List<WellControlEvent> events)
    {
        var wells = new List<SimWell>();
        const double minBhp = 14.7, maxBhp = 100_000;
        foreach (var spec in d.Wells)
        {
            if (wells.Any(w => Same(w.Name, spec.Name))) continue; // WELSPECS repeated later in the schedule
            var comps = d.Completions.Where(c => WellMatches(c.Well, spec.Name) && c.Open).ToList();
            if (comps.Count == 0) { warn.Add($"Well {spec.Name} has no open COMPDAT connections; skipped."); continue; }
            int i = (comps[0].I > 0 ? comps[0].I : spec.I) - 1, j = (comps[0].J > 0 ? comps[0].J : spec.J) - 1;
            if (comps.Any(c => (c.I > 0 ? c.I : spec.I) - 1 != i || (c.J > 0 ? c.J : spec.J) - 1 != j))
                warn.Add($"Well {spec.Name} is deviated; it is modelled as vertical in column ({i + 1},{j + 1}).");
            int kTop = comps.Min(c => Math.Min(c.K1, c.K2)) - 1, kBot = comps.Max(c => Math.Max(c.K1, c.K2)) - 1;
            if (i < 0 || i >= grid.Nx || j < 0 || j >= grid.Ny || kTop < 0 || kBot >= grid.Nz)
            { warn.Add($"Well {spec.Name} is outside the grid; skipped."); continue; }
            double rw = comps[0].WellboreDiameter is { } dia ? dia * f.Length / 2 : 0.25;
            double skin = comps[0].Skin;

            var inj = d.InjectionControls.Where(c => WellMatches(c.Well, spec.Name)).ToList();
            var prod = d.ProductionControls.Where(c => WellMatches(c.Well, spec.Name)).ToList();
            if (inj.Count + prod.Count == 0) { warn.Add($"Well {spec.Name} has no WCONPROD/WCONINJE/WCONHIST control; skipped."); continue; }
            // the well type is that of its first open control (history decks often declare every well with a shut WCONHIST first)
            var openInj = inj.FirstOrDefault(c => c.Open && (c.Mode == "BHP" || (c.SurfaceRate ?? c.ReservoirRate ?? 0) > 0));
            var openProd = prod.FirstOrDefault(c => c.Open && (c.Mode == "BHP" || (c.IsHistory ? c.LiquidRate > 0 || c.GasRate > 0 : true)));
            bool injector = openInj is not null ? openProd is null || openInj.TimeDays <= openProd.TimeDays
                : inj.Count > 0 && (prod.Count == 0 || inj[0].TimeDays <= prod[0].TimeDays) && openProd is null;
            if (injector && prod.Count > 0) warn.Add($"Well {spec.Name} switches between injection and production; only its injection controls are used.");
            if (!injector && inj.Count > 0) warn.Add($"Well {spec.Name} switches between production and injection; only its production controls are used.");

            // (time, control, rate target, bhp) for each record of the chosen type
            var steps = new List<(double T, SimWellControl Control, double Rate, double Bhp)>();
            if (injector)
            {
                if (inj.Any(c => c.Open && !c.Phase.StartsWith("WAT", StringComparison.Ordinal)))
                { warn.Add($"Injector {spec.Name} injects {inj.First(c => !c.Phase.StartsWith("WAT", StringComparison.Ordinal)).Phase}; only water injection is supported, skipped."); continue; }
                foreach (var c in inj)
                {
                    double bhp = c.Bhp is { } b && b > 0 ? b * f.Pressure : maxBhp;
                    if (!c.Open) { steps.Add((c.TimeDays, SimWellControl.Rate, 0, bhp)); continue; }
                    if (c.Mode == "BHP") { steps.Add((c.TimeDays, SimWellControl.Bhp, 0, bhp)); continue; }
                    if (c.Mode == "RESV") warn.Add($"Injector {spec.Name}: RESV rate taken as surface rate.");
                    if (c.Mode is "GRUP" or "THP") warn.Add($"Injector {spec.Name}: control {c.Mode} not supported; surface rate used.");
                    steps.Add((c.TimeDays, SimWellControl.Rate, (c.SurfaceRate ?? c.ReservoirRate ?? 0) * f.Rate, bhp));
                }
            }
            else
            {
                foreach (var c in prod)
                {
                    double bhp = c.Bhp is { } b && b > 0 ? b * f.Pressure : minBhp;
                    if (!c.Open) { steps.Add((c.TimeDays, SimWellControl.Rate, 0, bhp)); continue; }
                    double? rate = c.IsHistory ? c.LiquidRate : c.Mode switch
                    {
                        "LRAT" => c.LiquidRate,
                        "ORAT" => c.OilRate,
                        "WRAT" => c.WaterRate,
                        "RESV" => c.ReservoirRate,
                        _ => null,
                    };
                    if (c.IsHistory) warn.Add($"Producer {spec.Name}: WCONHIST observed oil + water rate applied as a liquid-rate target.");
                    else if (c.Mode is "ORAT" or "WRAT" or "RESV") warn.Add($"Producer {spec.Name}: {c.Mode} target applied as a liquid-rate target.");
                    if (c.Mode is "BHP" || rate is null)
                    {
                        if (c.Mode is not "BHP") warn.Add($"Producer {spec.Name}: control {c.Mode} not supported; BHP control used.");
                        steps.Add((c.TimeDays, SimWellControl.Bhp, 0, bhp));
                    }
                    else steps.Add((c.TimeDays, SimWellControl.Rate, rate.Value * f.Rate, bhp));
                }
            }
            steps = [.. steps.OrderBy(x => x.T)];
            // the control in force at t = 0 is the last record before the first report step; a well opened later starts shut
            int first = steps.FindLastIndex(x => x.T <= 1e-9);
            var init = first >= 0 ? steps[first] : (T: 0.0, Control: SimWellControl.Rate, Rate: 0.0, Bhp: steps[0].Bhp);
            var type = injector ? SimWellType.WaterInjector : SimWellType.Producer;
            wells.Add(new SimWell(spec.Name, type, i, j, kTop, kBot, init.Control, init.Rate, init.Bhp, rw, skin));
            var last = init;
            foreach (var st in steps.Skip(first + 1))
            {
                if (Math.Abs(st.Bhp - init.Bhp) > 1e-6 && st.Control == SimWellControl.Rate)
                    warn.Add($"Well {spec.Name}: BHP limit changes over the schedule; the initial limit {init.Bhp:F1} psia is kept.");
                if (st.Control == last.Control && Math.Abs((st.Control == SimWellControl.Rate ? st.Rate - last.Rate : st.Bhp - last.Bhp)) < 1e-9) continue;
                events.Add(new WellControlEvent(st.T, spec.Name, st.Control, st.Control == SimWellControl.Rate ? st.Rate : st.Bhp));
                last = st;
            }
        }
        return wells;
    }

    /// <summary>Initial solution GOR: RSVD at the datum depth, else the saturated Rs at the datum pressure (deck units).</summary>
    private static double InitialRs(EclipseDeck d, out string source)
    {
        var eq = d.Equil;
        if (d.RsvdTables.Count > 0 && d.RsvdTables[0].Count > 0)
        {
            var t = d.RsvdTables[0].OrderBy(r => r.Depth).ToArray();
            double z = eq?.DatumDepth ?? t[0].Depth;
            source = "RSVD at the datum depth";
            return Interp(t.Select(r => r.Depth).ToArray(), t.Select(r => r.Value).ToArray(), z);
        }
        var sat = d.PvtoTables[0].OrderBy(r => r.Rs).ToArray();
        double p = eq?.DatumPressure ?? sat[^1].Rows[0].Pressure;
        source = "saturated Rs at the datum pressure";
        return Interp(sat.Select(r => r.Rows[0].Pressure).ToArray(), sat.Select(r => r.Rs).ToArray(), p);
    }

    /// <summary>
    /// Dead-oil (PVDO-like) table for a live oil kept at constant <paramref name="rs"/>: the bubble point, Bo and viscosity are
    /// interpolated on the saturated curve, the undersaturated branch takes the shape (relative Bo and μ versus p − Pb) of the nearest
    /// PVTO record with undersaturated data, and one point below the bubble point extends the first undersaturated slope.
    /// </summary>
    public static List<PvdoRow> DeadOilFromPvto(IReadOnlyList<PvtoRecord> table, double rs, out double bubblePoint)
    {
        var recs = table.Where(r => r.Rows.Count > 0).OrderBy(r => r.Rs).ToArray();
        if (recs.Length == 0) throw new EclipseParseException("PVTO table is empty.");
        var rsv = recs.Select(r => r.Rs).ToArray();
        double pb = Interp(rsv, recs.Select(r => r.Rows[0].Pressure).ToArray(), rs);
        double bob = Interp(rsv, recs.Select(r => r.Rows[0].Bo).ToArray(), rs);
        double mub = Interp(rsv, recs.Select(r => r.Rows[0].ViscosityCp).ToArray(), rs);
        bubblePoint = pb;
        var under = recs.Where(r => r.Rows.Count >= 2).ToArray();
        if (under.Length == 0) throw new EclipseParseException("PVTO has no undersaturated data; a dead-oil table cannot be derived.");
        var reference = under.FirstOrDefault(r => r.Rs >= rs - 1e-12) ?? under[^1];
        var r0 = reference.Rows[0];
        var rows = new List<PvdoRow>();
        double dp1 = reference.Rows[1].Pressure - r0.Pressure;
        double sB = (reference.Rows[1].Bo / r0.Bo - 1) / dp1, sMu = (reference.Rows[1].ViscosityCp / r0.ViscosityCp - 1) / dp1;
        double pLow = Math.Min(recs[0].Rows[0].Pressure, 0.1 * pb);
        if (pLow < pb - 1e-9)
            rows.Add(new PvdoRow(pLow, bob * Math.Max(1 + sB * (pLow - pb), 0.5), mub * Math.Max(1 + sMu * (pLow - pb), 0.2)));
        rows.Add(new PvdoRow(pb, bob, mub));
        foreach (var x in reference.Rows.Skip(1))
            rows.Add(new PvdoRow(pb + (x.Pressure - r0.Pressure), bob * x.Bo / r0.Bo, mub * x.ViscosityCp / r0.ViscosityCp));
        return rows;
    }

    private static double Interp(double[] x, double[] y, double v)
    {
        if (v <= x[0]) return y[0];
        for (int k = 1; k < x.Length; k++)
            if (v <= x[k]) return x[k] == x[k - 1] ? y[k] : y[k - 1] + (y[k] - y[k - 1]) * (v - x[k - 1]) / (x[k] - x[k - 1]);
        return y[^1];
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Eclipse well-name pattern match: exact, or a template ending in '*' (e.g. 'PRODU*').</summary>
    public static bool WellMatches(string pattern, string wellName) =>
        pattern.EndsWith('*') ? wellName.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase) : Same(pattern, wellName);

    /// <summary>
    /// Build an Eclipse deck (FIELD units, OIL + WATER, dead oil) from a simulator case. Initialisation uses EQUIL when the initial
    /// water saturation equals Swc (OWC placed below the reservoir), otherwise enumerated PRESSURE/SWAT.
    /// </summary>
    /// <param name="c">Simulator case.</param>
    /// <param name="swofRows">Rows used to tabulate the Corey curves.</param>
    public static EclipseDeck ToDeck(ReservoirSimulationCase c, int swofRows = 21)
    {
        var g = c.Grid;
        var d = new EclipseDeck
        {
            Title = string.IsNullOrWhiteSpace(c.Title) ? "OilGas.Net case" : c.Title,
            Units = EclipseUnitSystem.Field,
            Nx = g.Nx, Ny = g.Ny, Nz = g.Nz,
            HasOil = true, HasWater = true,
            StartDate = c.StartDate,
        };
        int n = g.CellCount;
        var dx = new double[n]; var dy = new double[n]; var dz = new double[n];
        for (int cell = 0; cell < n; cell++) { var (i, j, k) = g.Ijk(cell); dx[cell] = g.Dx[i]; dy[cell] = g.Dy[j]; dz[cell] = g.Dz[k]; }
        d.Arrays["DX"] = dx; d.Arrays["DY"] = dy; d.Arrays["DZ"] = dz;
        var tops = new double[g.Nx * g.Ny]; Array.Fill(tops, g.TopDepthFt);
        d.Arrays["TOPS"] = tops;
        d.Arrays["PERMX"] = (double[])c.Rock.Kx.Clone();
        d.Arrays["PERMY"] = (double[])c.Rock.Ky.Clone();
        d.Arrays["PERMZ"] = (double[])c.Rock.Kz.Clone();
        d.Arrays["PORO"] = (double[])c.Rock.Porosity.Clone();

        d.SwofTables.Add(c.SwofTable is { Count: > 1 } t ? [.. t] : CoreyFit.ToSwof(c.RelPerm, swofRows));
        var pvt = c.Pvt;
        d.PvdoTables.Add([.. pvt.P.Select((p, i) => new PvdoRow(p, pvt.Bo[i], pvt.MuO[i]))]);
        d.Pvtw = new PvtwData(pvt.WaterRefPressure, pvt.BwRef, pvt.Cw, pvt.MuW, 0);
        d.Density = new DensityData(pvt.OilDensitySc, pvt.WaterDensitySc, 0.0458);
        d.Rock = new RockData(c.Rock.ReferencePressurePsi, c.Rock.CompressibilityPerPsi);

        double datum = c.DatumDepthFt ?? g.TopDepthFt;
        double bottom = g.TopDepthFt + g.Dz.Sum();
        if (Math.Abs(c.InitialWaterSaturation - c.RelPerm.Swc) < 1e-9)
            d.Equil = new EquilData(datum, c.InitialPressurePsi, bottom + 100, 0, Math.Max(0, g.TopDepthFt - 100), 0);
        else
        {
            double grad = pvt.OilGradient(c.InitialPressurePsi);
            d.Arrays["PRESSURE"] = g.Depth.Select(z => c.InitialPressurePsi + grad * (z - datum)).ToArray();
            var swat = new double[n]; Array.Fill(swat, c.InitialWaterSaturation);
            d.Arrays["SWAT"] = swat;
        }

        foreach (var w in c.Wells)
        {
            bool inj = w.Type == SimWellType.WaterInjector;
            d.Wells.Add(new EclipseWellSpec(w.Name, inj ? "INJ" : "PROD", w.I + 1, w.J + 1, null, inj ? "WATER" : "OIL"));
            d.Completions.Add(new EclipseCompletion(w.Name, w.I + 1, w.J + 1, w.KTop + 1, w.KBottom + 1, true, 2 * w.WellboreRadiusFt, w.Skin));
            if (inj)
                d.InjectionControls.Add(new EclipseInjectionControl(w.Name, "WATER", true, w.Control == SimWellControl.Bhp ? "BHP" : "RATE",
                    w.Control == SimWellControl.Rate ? w.TargetRateStbPerDay : null, null, w.BhpPsi, 0));
            else
                d.ProductionControls.Add(new EclipseProductionControl(w.Name, true, w.Control == SimWellControl.Bhp ? "BHP" : "LRAT", null, null, null,
                    w.Control == SimWellControl.Rate ? w.TargetRateStbPerDay : null, null, w.BhpPsi, 0));
        }
        foreach (var e in c.ControlEvents)
        {
            var w = c.Wells.FirstOrDefault(x => Same(x.Name, e.Well));
            if (w is null) continue;
            bool rate = e.Control == SimWellControl.Rate;
            if (w.Type == SimWellType.WaterInjector)
                d.InjectionControls.Add(new EclipseInjectionControl(w.Name, "WATER", true, rate ? "RATE" : "BHP", rate ? e.Target : null, null,
                    rate ? w.BhpPsi : e.Target, e.TimeDays));
            else
                d.ProductionControls.Add(new EclipseProductionControl(w.Name, true, rate ? "LRAT" : "BHP", null, null, null, rate ? e.Target : null, null,
                    rate ? w.BhpPsi : e.Target, e.TimeDays));
        }
        d.ReportTimesDays.AddRange(c.EffectiveReportTimes);
        return d;
    }
}
