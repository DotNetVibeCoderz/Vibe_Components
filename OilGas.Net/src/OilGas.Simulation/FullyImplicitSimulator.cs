using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

namespace OilGas.Simulation;

/// <summary>Numerical options of the <see cref="FullyImplicitSimulator"/>.</summary>
/// <param name="InitialDtDays">First time step, days.</param>
/// <param name="MaxDtDays">Largest time step, days.</param>
/// <param name="MinDtDays">Smallest time step (below it a non-converged step is accepted with a warning flag), days.</param>
/// <param name="MaxNewtonIterations">Newton iterations before the step is chopped.</param>
/// <param name="TargetNewtonIterations">Newton iterations the time-step controller aims for.</param>
/// <param name="ResidualTolerance">Convergence tolerance on the scaled (CNV, saturation-units) residual max |R|·Δt/(Vp·b).</param>
/// <param name="MaxSaturationUpdate">Appleyard chop: largest Sw change per Newton iteration.</param>
/// <param name="MaxPressureUpdatePsi">Largest pressure change per Newton iteration, psi.</param>
/// <param name="TargetSaturationChange">Sw change per step the controller aims for.</param>
/// <param name="TargetPressureChangePsi">Pressure change per step the controller aims for, psi.</param>
/// <param name="MaxDtGrowth">Maximum growth factor of Δt between steps.</param>
/// <param name="ChopFactor">Δt reduction factor after a failed step.</param>
/// <param name="LinearTolerance">Relative tolerance of the linear solver.</param>
/// <param name="MaxLinearIterations">Maximum linear iterations per Newton iteration.</param>
public sealed record FullyImplicitOptions(double InitialDtDays = 1, double MaxDtDays = 365, double MinDtDays = 1e-5,
    int MaxNewtonIterations = 15, int TargetNewtonIterations = 6, double ResidualTolerance = 1e-6, double MaxSaturationUpdate = 0.2,
    double MaxPressureUpdatePsi = 1000, double TargetSaturationChange = 0.3, double TargetPressureChangePsi = 1500, double MaxDtGrowth = 2.5,
    double ChopFactor = 0.3, double LinearTolerance = 1e-9, int MaxLinearIterations = 400);

/// <summary>Convergence statistics of one accepted time step.</summary>
/// <param name="Step">Accepted step number.</param>
/// <param name="TimeDays">Time at the end of the step, days.</param>
/// <param name="DtDays">Step size, days.</param>
/// <param name="NewtonIterations">Newton iterations of the accepted attempt.</param>
/// <param name="LinearIterations">Linear iterations (all attempts of this step).</param>
/// <param name="Chops">Failed attempts (time-step cuts) before acceptance.</param>
/// <param name="Converged">False if the step was accepted at the minimum Δt without convergence.</param>
public readonly record struct StepStatistics(int Step, double TimeDays, double DtDays, int NewtonIterations, int LinearIterations, int Chops, bool Converged);

/// <summary>
/// Fully implicit (FIM) two-phase oil-water black-oil simulator on a Cartesian grid. Primary unknowns per cell are pressure and
/// water saturation, plus one bottom-hole pressure per well. Each time step solves the discrete mass balances
/// R_α = [(Vp·Sα/Bα)ⁿ⁺¹ − (Vp·Sα/Bα)ⁿ]/Δt − Σ T·(krα/(μα·Bα))_up·ΔΦα − qα = 0 (α = oil, water)
/// with Newton-Raphson and an analytical Jacobian assembled in CSR (2×2 blocks per cell connection plus well rows/columns).
/// Fluxes use the two-point flux approximation with phase-potential upstream weighting and gravity; wells use the Peaceman
/// (1978/1983) index under rate or BHP control with automatic switching. The linear systems (non-symmetric) are solved by a
/// pluggable <see cref="ILinearSolver"/> (default BiCGSTAB + ILU(0)) after an IMPES-like algebraic decoupling of the oil row
/// (oil row ← Bo·oil + Bw·water). Time steps adapt to Newton iteration counts and saturation/pressure changes, and failed steps
/// are chopped. Shares grid, rock, PVT, relative permeability, well and report types with the IMPES
/// <see cref="BlackOilSimulator"/>, so both are interchangeable.
/// </summary>
public sealed class FullyImplicitSimulator : ICoupledReservoirModel
{
    private const double Ft3PerBbl = 5.614583;
    private readonly CartesianGrid _g;
    private readonly RockProperties _rock;
    private readonly BlackOilPvt _pvt;
    private readonly CoreyRelPerm _kr;
    private readonly FullyImplicitOptions _opt;
    private readonly ILinearSolver _solver;
    private readonly int _n, _nw, _nu;
    private readonly double[] _p, _sw, _pOld, _swOld, _vpRef, _accOOld, _accWOld;
    // cell properties at the current Newton iterate
    private readonly double[] _vp, _dvp, _bo, _dbo, _bw, _dbw, _mo, _dmoP, _dmoS, _mw, _dmwP, _dmwS, _lt, _dltP, _dltS, _go, _dgo, _gw, _dgw;
    private readonly int[] _f1, _f2;
    private readonly double[] _fT, _fDz;
    private readonly int[] _posF; // per face: 8 positions: [c1 rows→c2 cols (4)], [c2 rows→c1 cols (4)]
    private readonly int[] _posD; // per cell: 4 positions of the diagonal 2×2 block
    private readonly CsrMatrix _j;
    private readonly double[] _r, _dx;
    private readonly WellState[] _wells;
    private readonly Dictionary<string, int> _wellIndex = new(StringComparer.OrdinalIgnoreCase);
    private double _dt;

    private sealed class WellState
    {
        public required SimWell Def;
        public required int[] Cells;
        public required double[] Wi;
        public required int[] PosCW; // per completion: [oil row→well col, water row→well col]
        public required int[] PosWC; // per completion: [well row→p col, well row→Sw col]
        public SimWellControl Control;
        public double Target, Limit, Bhp, BhpOld;
        public double CumOil, CumWater, CumInj, OilRate, WaterRate, InjRate;
        public double RefDepth;
        public bool OriginallyRate;
    }

    /// <summary>Create a fully implicit simulator.</summary>
    /// <param name="grid">Cartesian grid.</param>
    /// <param name="rock">Rock properties.</param>
    /// <param name="pvt">Dead-oil / water PVT.</param>
    /// <param name="relPerm">Corey relative permeability.</param>
    /// <param name="wells">Wells (rate targets in surface STB/d; BHP in psia).</param>
    /// <param name="initialPressurePsi">Initial pressure at <paramref name="datumDepthFt"/> (hydrostatic oil gradient elsewhere).</param>
    /// <param name="initialWaterSaturation">Initial water saturation.</param>
    /// <param name="datumDepthFt">Datum depth (defaults to the grid top).</param>
    /// <param name="options">Numerical options.</param>
    /// <param name="solver">Linear solver (default <see cref="BiCgStabSolver"/> with ILU(0)).</param>
    /// <param name="poreVolumeMultipliers">Optional per-cell pore-volume multipliers (e.g. large values on edge cells to model an aquifer).</param>
    public FullyImplicitSimulator(CartesianGrid grid, RockProperties rock, BlackOilPvt pvt, CoreyRelPerm relPerm, IReadOnlyList<SimWell> wells,
        double initialPressurePsi, double initialWaterSaturation, double? datumDepthFt = null, FullyImplicitOptions? options = null,
        ILinearSolver? solver = null, double[]? poreVolumeMultipliers = null)
    {
        _g = grid; _rock = rock; _pvt = pvt; _kr = relPerm; _opt = options ?? new FullyImplicitOptions();
        _solver = solver ?? new BiCgStabSolver();
        _n = grid.CellCount; _nw = wells.Count; _nu = 2 * _n + _nw;
        (_solver as IBlockStructureAware)?.SetBlockStructure(2, _n);
        if (poreVolumeMultipliers is not null && poreVolumeMultipliers.Length != _n)
            throw new ArgumentException("One pore-volume multiplier per cell is required.", nameof(poreVolumeMultipliers));
        double[] A() => new double[_n];
        _p = A(); _sw = A(); _pOld = A(); _swOld = A(); _vpRef = A(); _accOOld = A(); _accWOld = A();
        _vp = A(); _dvp = A(); _bo = A(); _dbo = A(); _bw = A(); _dbw = A(); _mo = A(); _dmoP = A(); _dmoS = A(); _mw = A(); _dmwP = A(); _dmwS = A();
        _lt = A(); _dltP = A(); _dltS = A(); _go = A(); _dgo = A(); _gw = A(); _dgw = A();
        double datum = datumDepthFt ?? grid.TopDepthFt;
        double grad = pvt.OilGradient(initialPressurePsi);
        for (int c = 0; c < _n; c++)
        {
            _p[c] = initialPressurePsi + grad * (grid.Depth[c] - datum);
            _sw[c] = initialWaterSaturation;
            _vpRef[c] = grid.BulkVolume(c) * rock.Porosity[c] / Ft3PerBbl * (poreVolumeMultipliers?[c] ?? 1.0);
        }
        // connections (same TPFA transmissibilities as the IMPES simulator)
        var f1 = new List<int>(); var f2 = new List<int>(); var ft = new List<double>();
        for (int k = 0; k < grid.Nz; k++)
        for (int j = 0; j < grid.Ny; j++)
        for (int i = 0; i < grid.Nx; i++)
        {
            int c = grid.Index(i, j, k);
            if (i < grid.Nx - 1) { int d = c + 1; f1.Add(c); f2.Add(d); ft.Add(BlackOilSimulator.Trans(grid.Dx[i], rock.Kx[c], grid.Dy[j] * grid.Dz[k], grid.Dx[i + 1], rock.Kx[d], grid.Dy[j] * grid.Dz[k])); }
            if (j < grid.Ny - 1) { int d = c + grid.Nx; f1.Add(c); f2.Add(d); ft.Add(BlackOilSimulator.Trans(grid.Dy[j], rock.Ky[c], grid.Dx[i] * grid.Dz[k], grid.Dy[j + 1], rock.Ky[d], grid.Dx[i] * grid.Dz[k])); }
            if (k < grid.Nz - 1) { int d = c + grid.Nx * grid.Ny; f1.Add(c); f2.Add(d); ft.Add(BlackOilSimulator.Trans(grid.Dz[k], rock.Kz[c], grid.Dx[i] * grid.Dy[j], grid.Dz[k + 1], rock.Kz[d], grid.Dx[i] * grid.Dy[j])); }
        }
        _f1 = f1.ToArray(); _f2 = f2.ToArray(); _fT = ft.ToArray();
        _fDz = new double[_f1.Length];
        for (int f = 0; f < _f1.Length; f++) _fDz[f] = grid.Depth[_f2[f]] - grid.Depth[_f1[f]];

        // sparsity pattern: rows 2c and 2c+1 share one column set
        var rows = new HashSet<int>[_nu];
        for (int r = 0; r < _nu; r++) rows[r] = [];
        void Couple(int c, int d) { for (int a = 0; a < 2; a++) { rows[2 * c + a].Add(2 * d); rows[2 * c + a].Add(2 * d + 1); } }
        for (int c = 0; c < _n; c++) Couple(c, c);
        for (int f = 0; f < _f1.Length; f++) { Couple(_f1[f], _f2[f]); Couple(_f2[f], _f1[f]); }
        var wellCells = new int[_nw][]; var wellWi = new double[_nw][];
        for (int w = 0; w < _nw; w++)
        {
            var def = wells[w];
            int nc = def.KBottom - def.KTop + 1;
            var cells = new int[nc]; var wi = new double[nc];
            for (int m = 0; m < nc; m++)
            {
                int c = grid.Index(def.I, def.J, def.KTop + m);
                cells[m] = c;
                wi[m] = BlackOilSimulator.PeacemanWellIndex(rock.Kx[c], rock.Ky[c], grid.Dx[def.I], grid.Dy[def.J], grid.Dz[def.KTop + m], def.WellboreRadiusFt, def.Skin);
                rows[2 * c].Add(2 * _n + w); rows[2 * c + 1].Add(2 * _n + w);
                rows[2 * _n + w].Add(2 * c); rows[2 * _n + w].Add(2 * c + 1);
            }
            wellCells[w] = cells; wellWi[w] = wi;
        }
        _j = SparsePattern.FromRows(_nu, rows);
        _r = new double[_nu]; _dx = new double[_nu];
        _posD = new int[4 * _n];
        for (int c = 0; c < _n; c++)
            for (int a = 0; a < 2; a++) for (int b = 0; b < 2; b++) _posD[4 * c + 2 * a + b] = _j.Find(2 * c + a, 2 * c + b);
        _posF = new int[8 * _f1.Length];
        for (int f = 0; f < _f1.Length; f++)
            for (int a = 0; a < 2; a++) for (int b = 0; b < 2; b++)
            {
                _posF[8 * f + 2 * a + b] = _j.Find(2 * _f1[f] + a, 2 * _f2[f] + b);
                _posF[8 * f + 4 + 2 * a + b] = _j.Find(2 * _f2[f] + a, 2 * _f1[f] + b);
            }
        _wells = new WellState[_nw];
        for (int w = 0; w < _nw; w++)
        {
            var def = wells[w];
            var cells = wellCells[w];
            var pcw = new int[2 * cells.Length]; var pwc = new int[2 * cells.Length];
            for (int m = 0; m < cells.Length; m++)
                for (int a = 0; a < 2; a++)
                {
                    pcw[2 * m + a] = _j.Find(2 * cells[m] + a, 2 * _n + w);
                    pwc[2 * m + a] = _j.Find(2 * _n + w, 2 * cells[m] + a);
                }
            double pAvg = _p[cells[0]];
            var ws = new WellState
            {
                Def = def, Cells = cells, Wi = wellWi[w], PosCW = pcw, PosWC = pwc, Control = def.Control,
                Target = def.TargetRateStbPerDay, Limit = def.BhpPsi,
                RefDepth = grid.Depth[cells[0]], OriginallyRate = def.Control == SimWellControl.Rate,
            };
            ws.Bhp = def.Control == SimWellControl.Bhp ? def.BhpPsi : (def.Type == SimWellType.Producer ? pAvg - 100 : pAvg + 100);
            _wells[w] = ws;
            _wellIndex[def.Name] = w;
        }
        _dt = _opt.InitialDtDays;
    }

    /// <summary>Grid.</summary>
    public CartesianGrid Grid => _g;
    /// <summary>Current simulation time, days.</summary>
    public double TimeDays { get; private set; }
    /// <summary>Accepted steps.</summary>
    public int StepCount { get; private set; }
    /// <summary>Current cell pressures, psia (live view).</summary>
    public ReadOnlySpan<double> Pressure => _p;
    /// <summary>Current cell water saturations (live view).</summary>
    public ReadOnlySpan<double> WaterSaturation => _sw;
    /// <summary>Linear solver in use.</summary>
    public ILinearSolver Solver => _solver;
    /// <summary>Number of unknowns (2 per cell + 1 per well).</summary>
    public int UnknownCount => _nu;
    /// <summary>Non-zeros of the Jacobian.</summary>
    public int JacobianNonZeros => _j.NonZeros;
    /// <summary>Total Newton iterations of accepted and rejected attempts.</summary>
    public long TotalNewtonIterations { get; private set; }
    /// <summary>Total linear iterations.</summary>
    public long TotalLinearIterations { get; private set; }
    /// <summary>Total time-step chops.</summary>
    public int TotalChops { get; private set; }
    /// <summary>Statistics of every accepted step.</summary>
    public List<StepStatistics> Statistics { get; } = [];
    /// <summary>Well names in definition order.</summary>
    public IEnumerable<string> WellNames => _wells.Select(w => w.Def.Name);

    /// <summary>Total pore volume at current pressure, rb.</summary>
    public double PoreVolumeRb { get { double s = 0; for (int c = 0; c < _n; c++) s += PoreVolume(c, _p[c]); return s; } }

    /// <summary>Oil in place at the current state, STB (capture before running to get OOIP).</summary>
    public double OilInPlaceStb
    {
        get { double s = 0; for (int c = 0; c < _n; c++) s += PoreVolume(c, _p[c]) * (1 - _sw[c]) / _pvt.OilFvf(_p[c]); return s; }
    }

    /// <summary>Water in place at the current state, STB.</summary>
    public double WaterInPlaceStb
    {
        get { double s = 0; for (int c = 0; c < _n; c++) s += PoreVolume(c, _p[c]) * _sw[c] / _pvt.WaterFvf(_p[c]); return s; }
    }

    private double PoreVolume(int c, double p) => _vpRef[c] * (1 + _rock.CompressibilityPerPsi * (p - _rock.ReferencePressurePsi));

    /// <summary>Run until <paramref name="endTimeDays"/>, returning reports every <paramref name="reportIntervalDays"/> (0 = every step).</summary>
    public IReadOnlyList<TimeStepReport> Run(double endTimeDays, double reportIntervalDays = 0, Action<TimeStepReport>? onStep = null)
    {
        var list = new List<TimeStepReport>();
        double nextReport = TimeDays + reportIntervalDays;
        while (TimeDays < endTimeDays - 1e-9)
        {
            double maxDt = endTimeDays - TimeDays;
            if (reportIntervalDays > 0) maxDt = Math.Min(maxDt, nextReport - TimeDays);
            var r = Step(maxDt);
            onStep?.Invoke(r);
            if (reportIntervalDays <= 0 || TimeDays >= nextReport - 1e-9 || TimeDays >= endTimeDays - 1e-9)
            {
                list.Add(r);
                while (reportIntervalDays > 0 && nextReport <= TimeDays + 1e-9) nextReport += reportIntervalDays;
            }
        }
        return list;
    }

    /// <inheritdoc />
    public void SetWellControl(string wellName, SimWellControl control, double target)
    {
        var w = _wells[_wellIndex[wellName]];
        w.Control = control;
        w.OriginallyRate = control == SimWellControl.Rate;
        if (control == SimWellControl.Bhp) { w.Limit = target; w.Bhp = target; }
        else w.Target = target;
    }

    /// <summary>Change the BHP limit (minimum for producers, maximum for injectors) used under rate control.</summary>
    public void SetWellBhpLimit(string wellName, double bhpLimitPsia) => _wells[_wellIndex[wellName]].Limit = bhpLimitPsia;

    /// <inheritdoc />
    public WellInflowState GetWellInflow(string wellName)
    {
        var w = _wells[_wellIndex[wellName]];
        ComputeProperties();
        double j = 0, jp = 0, jw = 0;
        for (int m = 0; m < w.Cells.Length; m++)
        {
            int c = w.Cells[m];
            double grad = w.Def.Type == SimWellType.WaterInjector ? _gw[c] : _go[c];
            double hyd = grad * (_g.Depth[c] - w.RefDepth);
            double mob = w.Def.Type == SimWellType.WaterInjector ? _lt[c] * _bw[c] : _mo[c] + _mw[c];
            j += w.Wi[m] * mob;
            jp += w.Wi[m] * mob * (_p[c] - hyd);
            jw += w.Wi[m] * _mw[c];
        }
        double pbar = j > 0 ? jp / j : _p[w.Cells[0]];
        double wc = w.Def.Type == SimWellType.WaterInjector ? 1 : (j > 0 ? jw / j : 0);
        return new WellInflowState(w.Def.Name, j, pbar, wc, w.Bhp, w.OilRate, w.Def.Type == SimWellType.WaterInjector ? w.InjRate : w.WaterRate);
    }

    /// <summary>Advance one adaptive time step, not exceeding <paramref name="maxDtDays"/>.</summary>
    public TimeStepReport Step(double maxDtDays = double.MaxValue)
    {
        Array.Copy(_p, _pOld, _n);
        Array.Copy(_sw, _swOld, _n);
        foreach (var w in _wells) w.BhpOld = w.Bhp;
        var ctrl = new SimWellControl[_nw];
        for (int i = 0; i < _nw; i++) ctrl[i] = _wells[i].Control;
        ComputeProperties();
        for (int c = 0; c < _n; c++) { _accOOld[c] = _vp[c] * (1 - _sw[c]) * _bo[c]; _accWOld[c] = _vp[c] * _sw[c] * _bw[c]; }
        int chops = 0, linTotal = 0;
        while (true)
        {
            double natural = Math.Max(_opt.MinDtDays, Math.Min(_dt, _opt.MaxDtDays));
            double dt = Math.Min(natural, maxDtDays);
            bool clipped = dt < natural;
            bool ok = Newton(dt, out int newtonIts, out int linIts);
            linTotal += linIts;
            TotalNewtonIterations += newtonIts;
            if (!ok && dt > _opt.MinDtDays * 1.0001)
            {
                chops++; TotalChops++;
                Array.Copy(_pOld, _p, _n);
                Array.Copy(_swOld, _sw, _n);
                for (int i = 0; i < _nw; i++) { _wells[i].Bhp = _wells[i].BhpOld; _wells[i].Control = ctrl[i]; }
                _dt = Math.Max(_opt.MinDtDays, dt * _opt.ChopFactor);
                continue;
            }
            // accept
            TimeDays += dt;
            StepCount++;
            double dS = 0, dP = 0;
            for (int c = 0; c < _n; c++) { dS = Math.Max(dS, Math.Abs(_sw[c] - _swOld[c])); dP = Math.Max(dP, Math.Abs(_p[c] - _pOld[c])); }
            double f = Math.Min((double)_opt.TargetNewtonIterations / Math.Max(1, newtonIts),
                Math.Min(_opt.TargetSaturationChange / Math.Max(dS, 1e-9), _opt.TargetPressureChangePsi / Math.Max(dP, 1e-9)));
            double next = dt * Math.Clamp(f, 0.25, _opt.MaxDtGrowth);
            _dt = Math.Min(_opt.MaxDtDays, clipped ? Math.Max(next, natural) : next);
            Statistics.Add(new StepStatistics(StepCount, TimeDays, dt, newtonIts, linTotal, chops, ok));
            TotalLinearIterations += linTotal;
            return Report(dt, linTotal);
        }
    }

    private TimeStepReport Report(double dt, int iters)
    {
        double fo = 0, fw = 0, cumO = 0, cumW = 0;
        var wr = new WellReport[_nw];
        for (int i = 0; i < _nw; i++)
        {
            var w = _wells[i];
            w.CumOil += w.OilRate * dt; w.CumWater += w.WaterRate * dt; w.CumInj += w.InjRate * dt;
            double liq = w.OilRate + w.WaterRate;
            wr[i] = new WellReport(w.Def.Name, w.OilRate, w.WaterRate, liq > 0 ? w.WaterRate / liq : 0, w.InjRate, w.CumOil, w.CumWater, w.CumInj, w.Bhp, w.Control);
            fo += w.OilRate; fw += w.WaterRate; cumO += w.CumOil; cumW += w.CumWater;
        }
        double pv = 0, pvp = 0;
        for (int c = 0; c < _n; c++) { double v = PoreVolume(c, _p[c]); pv += v; pvp += v * _p[c]; }
        return new TimeStepReport(StepCount, TimeDays, dt, (double[])_p.Clone(), (double[])_sw.Clone(), wr, iters, fo, fw,
            fo + fw > 0 ? fw / (fo + fw) : 0, cumO, cumW, pvp / pv);
    }

    private bool Newton(double dt, out int iterations, out int linearIterations)
    {
        linearIterations = 0;
        int switches = 0;
        for (int it = 0; it <= _opt.MaxNewtonIterations; it++)
        {
            iterations = it;
            ComputeProperties();
            Assemble(dt);
            if (!double.IsFinite(Sum(_r))) { iterations = it; return false; }
            if (Converged(dt))
            {
                // check well constraints on the converged state; a switch continues the Newton loop
                if (switches >= 2 * _nw + 2 || !SwitchControls()) return true;
                switches++;
                ComputeProperties();
                Assemble(dt);
            }
            if (it == _opt.MaxNewtonIterations) break;
            // right-hand side in the decoupled form (oil row ← Bo·oil + Bw·water), negated
            for (int c = 0; c < _n; c++) _r[2 * c] = _r[2 * c] / _bo[c] + _r[2 * c + 1] / _bw[c];
            for (int i = 0; i < _nu; i++) _r[i] = -_r[i];
            Array.Clear(_dx);
            var ls = _solver.Solve(_j, _r, _dx, _opt.LinearTolerance, _opt.MaxLinearIterations);
            linearIterations += ls.Iterations;
            if (!ls.Converged && !(ls.RelativeResidual < 1e-3)) return false;
            ApplyUpdate();
        }
        iterations = _opt.MaxNewtonIterations;
        return false;
    }

    private bool SwitchControls()
    {
        bool any = false;
        foreach (var w in _wells)
        {
            if (!w.OriginallyRate) continue;
            if (w.Control == SimWellControl.Rate)
            {
                bool violate = w.Def.Type == SimWellType.Producer ? w.Bhp < w.Limit : w.Bhp > w.Limit;
                if (violate) { w.Control = SimWellControl.Bhp; w.Bhp = w.Limit; any = true; }
            }
            else
            {
                double rate = w.Def.Type == SimWellType.Producer ? w.OilRate + w.WaterRate : w.InjRate;
                if (rate > w.Target * (1 + 1e-4)) { w.Control = SimWellControl.Rate; any = true; }
            }
        }
        return any;
    }

    private static double Sum(double[] a) { double s = 0; foreach (var v in a) s += v; return s; }

    private bool Converged(double dt)
    {
        double cnv = 0, mbO = 0, mbW = 0, pvT = 0, bO = 0, bW = 0;
        for (int c = 0; c < _n; c++)
        {
            cnv = Math.Max(cnv, Math.Abs(_r[2 * c]) * dt / (_vp[c] * _bo[c]));
            cnv = Math.Max(cnv, Math.Abs(_r[2 * c + 1]) * dt / (_vp[c] * _bw[c]));
            mbO += _r[2 * c]; mbW += _r[2 * c + 1]; pvT += _vp[c]; bO += _vp[c] * _bo[c]; bW += _vp[c] * _bw[c];
        }
        if (!double.IsFinite(cnv)) return false;
        double mb = Math.Max(Math.Abs(mbO) * dt / bO, Math.Abs(mbW) * dt / bW);
        double wellErr = 0;
        for (int w = 0; w < _nw; w++)
        {
            var ws = _wells[w];
            double scale = ws.Control == SimWellControl.Bhp ? 1.0 : Math.Max(1.0, Math.Abs(ws.Target));
            wellErr = Math.Max(wellErr, Math.Abs(_r[2 * _n + w]) / scale);
        }
        return cnv < _opt.ResidualTolerance && mb < _opt.ResidualTolerance * 1e-2 && wellErr < 1e-6;
    }

    private void ApplyUpdate()
    {
        double sMin = _kr.Swc, sMax = 1 - _kr.Sor;
        for (int c = 0; c < _n; c++)
        {
            double dp = Math.Clamp(_dx[2 * c], -_opt.MaxPressureUpdatePsi, _opt.MaxPressureUpdatePsi);
            double ds = Math.Clamp(_dx[2 * c + 1], -_opt.MaxSaturationUpdate, _opt.MaxSaturationUpdate);
            if (!double.IsFinite(dp)) dp = 0;
            if (!double.IsFinite(ds)) ds = 0;
            double sOld = _sw[c], sNew = sOld + ds;
            // Appleyard: stop at relative-permeability end points when crossing them
            if (sOld > sMin + 1e-9 && sNew < sMin) sNew = sMin;
            else if (sOld < sMax - 1e-9 && sNew > sMax) sNew = sMax;
            else if (sOld < sMin - 1e-9 && sNew > sMin + 1e-9) sNew = sMin + 1e-9;
            else if (sOld > sMax + 1e-9 && sNew < sMax - 1e-9) sNew = sMax - 1e-9;
            _sw[c] = Math.Clamp(sNew, 0, 1);
            _p[c] = Math.Max(14.7, _p[c] + dp);
        }
        for (int w = 0; w < _nw; w++)
        {
            double db = Math.Clamp(_dx[2 * _n + w], -_opt.MaxPressureUpdatePsi, _opt.MaxPressureUpdatePsi);
            if (double.IsFinite(db)) _wells[w].Bhp = Math.Max(14.7, _wells[w].Bhp + db);
        }
    }

    private void ComputeProperties()
    {
        const double h = 0.5;
        double cr = _rock.CompressibilityPerPsi, pref = _rock.ReferencePressurePsi;
        double muw = _pvt.MuW, cw = _pvt.Cw;
        double rhoO = _pvt.OilDensitySc / 144.0, rhoW = _pvt.WaterDensitySc / 144.0;
        double span = 1 - _kr.Swc - _kr.Sor;
        for (int c = 0; c < _n; c++)
        {
            double p = _p[c], s = _sw[c];
            _vp[c] = _vpRef[c] * (1 + cr * (p - pref));
            _dvp[c] = _vpRef[c] * cr;
            double bo = 1 / _pvt.OilFvf(p);
            double dbo = (1 / _pvt.OilFvf(p + h) - 1 / _pvt.OilFvf(p - h)) / (2 * h);
            double muo = _pvt.OilViscosity(p);
            double dmuo = (_pvt.OilViscosity(p + h) - _pvt.OilViscosity(p - h)) / (2 * h);
            double bw = 1 / _pvt.WaterFvf(p), dbw = cw * bw;
            _bo[c] = bo; _dbo[c] = dbo; _bw[c] = bw; _dbw[c] = dbw;
            double sn = (s - _kr.Swc) / span;
            double krw, dkrw, kro, dkro;
            if (sn <= 0) { krw = 0; dkrw = 0; kro = _kr.KroMax; dkro = 0; }
            else if (sn >= 1) { krw = _kr.KrwMax; dkrw = 0; kro = 0; dkro = 0; }
            else
            {
                krw = _kr.KrwMax * Math.Pow(sn, _kr.Nw);
                dkrw = _kr.KrwMax * _kr.Nw * Math.Pow(sn, _kr.Nw - 1) / span;
                kro = _kr.KroMax * Math.Pow(1 - sn, _kr.No);
                dkro = -_kr.KroMax * _kr.No * Math.Pow(1 - sn, _kr.No - 1) / span;
            }
            double lo = kro / muo, lw = krw / muw;
            _lt[c] = lo + lw;
            _dltP[c] = -kro * dmuo / (muo * muo);
            _dltS[c] = dkro / muo + dkrw / muw;
            _mo[c] = lo * bo;
            _dmoP[c] = kro * (dbo / muo - bo * dmuo / (muo * muo));
            _dmoS[c] = dkro / muo * bo;
            _mw[c] = lw * bw;
            _dmwP[c] = lw * dbw;
            _dmwS[c] = dkrw / muw * bw;
            _go[c] = rhoO * bo; _dgo[c] = rhoO * dbo;
            _gw[c] = rhoW * bw; _dgw[c] = rhoW * dbw;
        }
    }

    private void Assemble(double dt)
    {
        var v = _j.Values;
        Array.Clear(v);
        Array.Clear(_r);
        // accumulation
        for (int c = 0; c < _n; c++)
        {
            double so = 1 - _sw[c];
            double ao = _vp[c] * so * _bo[c], aw = _vp[c] * _sw[c] * _bw[c];
            _r[2 * c] = (ao - _accOOld[c]) / dt;
            _r[2 * c + 1] = (aw - _accWOld[c]) / dt;
            int d = 4 * c;
            v[_posD[d + 0]] += (_dvp[c] * so * _bo[c] + _vp[c] * so * _dbo[c]) / dt;     // dRo/dp
            v[_posD[d + 1]] += -_vp[c] * _bo[c] / dt;                                       // dRo/dSw
            v[_posD[d + 2]] += (_dvp[c] * _sw[c] * _bw[c] + _vp[c] * _sw[c] * _dbw[c]) / dt; // dRw/dp
            v[_posD[d + 3]] += _vp[c] * _bw[c] / dt;                                        // dRw/dSw
        }
        // fluxes
        for (int f = 0; f < _f1.Length; f++)
        {
            int c1 = _f1[f], c2 = _f2[f];
            double t = _fT[f], dz = _fDz[f];
            if (t == 0) continue;
            for (int a = 0; a < 2; a++)
            {
                double[] m = a == 0 ? _mo : _mw, dmP = a == 0 ? _dmoP : _dmwP, dmS = a == 0 ? _dmoS : _dmwS;
                double[] g = a == 0 ? _go : _gw, dg = a == 0 ? _dgo : _dgw;
                double gam = 0.5 * (g[c1] + g[c2]);
                double dphi = _p[c2] - _p[c1] - gam * dz;
                int up = dphi >= 0 ? c2 : c1;
                double mu = m[up];
                double flux = t * mu * dphi; // into c1
                double dF1p = t * mu * (-1 - 0.5 * dg[c1] * dz), dF2p = t * mu * (1 - 0.5 * dg[c2] * dz), dF1s = 0, dF2s = 0;
                if (up == c1) { dF1p += t * dmP[c1] * dphi; dF1s = t * dmS[c1] * dphi; }
                else { dF2p += t * dmP[c2] * dphi; dF2s = t * dmS[c2] * dphi; }
                _r[2 * c1 + a] -= flux;
                _r[2 * c2 + a] += flux;
                // row c1: −dF ; row c2: +dF
                v[_posD[4 * c1 + 2 * a]] -= dF1p; v[_posD[4 * c1 + 2 * a + 1]] -= dF1s;
                v[_posF[8 * f + 2 * a]] -= dF2p; v[_posF[8 * f + 2 * a + 1]] -= dF2s;
                v[_posD[4 * c2 + 2 * a]] += dF2p; v[_posD[4 * c2 + 2 * a + 1]] += dF2s;
                v[_posF[8 * f + 4 + 2 * a]] += dF1p; v[_posF[8 * f + 4 + 2 * a + 1]] += dF1s;
            }
        }
        // wells
        for (int wi = 0; wi < _nw; wi++)
        {
            var w = _wells[wi];
            int row = 2 * _n + wi;
            int wd = _j.DiagonalIndex[row];
            bool inj = w.Def.Type == SimWellType.WaterInjector;
            double rateSum = 0, dRateDb = 0;
            double oil = 0, wat = 0;
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                double wi_ = w.Wi[m];
                double dzw = _g.Depth[c] - w.RefDepth;
                if (!inj)
                {
                    double dd = _p[c] - (w.Bhp + _go[c] * dzw); // drawdown
                    if (dd <= 0) continue;
                    double ddP = 1 - _dgo[c] * dzw;
                    // production rates (positive), source q = −rate
                    double qo = wi_ * _mo[c] * dd, qw = wi_ * _mw[c] * dd;
                    oil += qo; wat += qw;
                    _r[2 * c] += qo; _r[2 * c + 1] += qw;
                    v[_posD[4 * c + 0]] += wi_ * (_dmoP[c] * dd + _mo[c] * ddP);
                    v[_posD[4 * c + 1]] += wi_ * _dmoS[c] * dd;
                    v[_posD[4 * c + 2]] += wi_ * (_dmwP[c] * dd + _mw[c] * ddP);
                    v[_posD[4 * c + 3]] += wi_ * _dmwS[c] * dd;
                    v[w.PosCW[2 * m]] += -wi_ * _mo[c];
                    v[w.PosCW[2 * m + 1]] += -wi_ * _mw[c];
                    if (w.Control == SimWellControl.Rate)
                    {
                        rateSum += qo + qw;
                        dRateDb += -wi_ * (_mo[c] + _mw[c]);
                        v[w.PosWC[2 * m]] += wi_ * ((_dmoP[c] + _dmwP[c]) * dd + (_mo[c] + _mw[c]) * ddP);
                        v[w.PosWC[2 * m + 1]] += wi_ * (_dmoS[c] + _dmwS[c]) * dd;
                    }
                }
                else
                {
                    double dd = w.Bhp + _gw[c] * dzw - _p[c];
                    if (dd <= 0) continue;
                    double ddP = _dgw[c] * dzw - 1;
                    double mob = _lt[c] * _bw[c];
                    double qw = wi_ * mob * dd;
                    wat += qw;
                    _r[2 * c + 1] -= qw;
                    double dmobP = _dltP[c] * _bw[c] + _lt[c] * _dbw[c], dmobS = _dltS[c] * _bw[c];
                    v[_posD[4 * c + 2]] -= wi_ * (dmobP * dd + mob * ddP);
                    v[_posD[4 * c + 3]] -= wi_ * dmobS * dd;
                    v[w.PosCW[2 * m + 1]] -= wi_ * mob;
                    if (w.Control == SimWellControl.Rate)
                    {
                        rateSum += qw;
                        dRateDb += wi_ * mob;
                        v[w.PosWC[2 * m]] += wi_ * (dmobP * dd + mob * ddP);
                        v[w.PosWC[2 * m + 1]] += wi_ * dmobS * dd;
                    }
                }
            }
            if (inj) { w.InjRate = wat; w.OilRate = 0; w.WaterRate = 0; }
            else { w.OilRate = oil; w.WaterRate = wat; w.InjRate = 0; }
            if (w.Control == SimWellControl.Bhp)
            {
                _r[row] = w.Bhp - w.Limit;
                v[wd] = 1;
            }
            else
            {
                _r[row] = rateSum - w.Target;
                // keep the row non-singular when all completions are closed
                double eps = 0;
                for (int m = 0; m < w.Cells.Length; m++) eps += w.Wi[m] * Math.Max(_lt[w.Cells[m]], 1e-3);
                v[wd] = Math.Abs(dRateDb) > 1e-12 * eps ? dRateDb : (inj ? 1 : -1) * 1e-6 * eps;
            }
        }
        // IMPES-like algebraic decoupling: oil row ← Bo·oil row + Bw·water row (reservoir-volume total balance)
        var rp = _j.RowPtr;
        for (int c = 0; c < _n; c++)
        {
            double wo = 1 / _bo[c], ww = 1 / _bw[c];
            int r0 = rp[2 * c], r1 = rp[2 * c + 1], len = r1 - r0;
            for (int k = 0; k < len; k++) v[r0 + k] = wo * v[r0 + k] + ww * v[r1 + k];
        }
    }
}
