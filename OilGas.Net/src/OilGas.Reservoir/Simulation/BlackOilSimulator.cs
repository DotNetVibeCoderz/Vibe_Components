namespace OilGas.Reservoir.Simulation;

/// <summary>
/// Two-phase (oil-water) black-oil reservoir simulator on a 2D/3D Cartesian grid using the IMPES formulation
/// (implicit pressure, explicit saturation; Aziz &amp; Settari 1979, Peaceman 1977). Features: two-point flux approximation with harmonic
/// transmissibilities, phase-potential upstream weighting, gravity, rock and fluid compressibility, Corey relative permeability,
/// Peaceman (1978/1983) well index, rate or BHP control with automatic switching, adaptive time stepping on saturation/pressure change.
/// The pressure linear system (SPD, 7-point stencil in CSR) is solved through a pluggable <see cref="IPressureSolver"/>.
/// </summary>
public sealed class BlackOilSimulator
{
    private const double Ft3PerBbl = 5.614583;
    private readonly CartesianGrid _g;
    private readonly RockProperties _rock;
    private readonly BlackOilPvt _pvt;
    private readonly CoreyRelPerm _kr;
    private readonly SimulationOptions _opt;
    private readonly IPressureSolver _solver;
    private readonly int _n;
    private readonly double[] _p, _sw, _pNew, _swNew, _vpRef;
    private readonly double[] _bo, _bw, _lw, _lo, _ct, _vp, _go, _gw, _rhs, _netW, _qCell;
    private readonly int[] _f1, _f2, _pos12, _pos21;
    private readonly double[] _fT, _fDz;
    private readonly CsrMatrix _a;
    private readonly WellState[] _wells;
    private double _dt;

    private sealed class WellState
    {
        public required SimWell Def;
        public required int[] Cells;
        public required double[] Wi;
        public SimWellControl Control;
        public double Bhp, CumOil, CumWater, CumInj, OilRate, WaterRate, InjRate;
        public double[] Q = [];
        public double RefDepth;
    }

    /// <summary>Create a simulator.</summary>
    /// <param name="grid">Cartesian grid.</param>
    /// <param name="rock">Rock properties.</param>
    /// <param name="pvt">Oil/water PVT.</param>
    /// <param name="relPerm">Corey relative permeability.</param>
    /// <param name="wells">Wells.</param>
    /// <param name="initialPressurePsi">Initial pressure at <paramref name="datumDepthFt"/>; cells are initialized hydrostatically with the oil gradient.</param>
    /// <param name="initialWaterSaturation">Initial water saturation (scalar).</param>
    /// <param name="datumDepthFt">Datum depth (defaults to grid top).</param>
    /// <param name="options">Numerical options.</param>
    /// <param name="solver">Pressure solver (default: managed PCG with IC(0)).</param>
    public BlackOilSimulator(CartesianGrid grid, RockProperties rock, BlackOilPvt pvt, CoreyRelPerm relPerm, IReadOnlyList<SimWell> wells,
        double initialPressurePsi, double initialWaterSaturation, double? datumDepthFt = null, SimulationOptions? options = null, IPressureSolver? solver = null)
    {
        _g = grid; _rock = rock; _pvt = pvt; _kr = relPerm; _opt = options ?? new SimulationOptions();
        _solver = solver ?? new PcgSolver();
        _n = grid.CellCount;
        _p = new double[_n]; _sw = new double[_n]; _pNew = new double[_n]; _swNew = new double[_n]; _vpRef = new double[_n];
        _bo = new double[_n]; _bw = new double[_n]; _lw = new double[_n]; _lo = new double[_n]; _ct = new double[_n]; _vp = new double[_n];
        _go = new double[_n]; _gw = new double[_n]; _rhs = new double[_n]; _netW = new double[_n]; _qCell = new double[_n];
        double datum = datumDepthFt ?? grid.TopDepthFt;
        double grad = pvt.OilGradient(initialPressurePsi);
        for (int c = 0; c < _n; c++)
        {
            _p[c] = initialPressurePsi + grad * (grid.Depth[c] - datum);
            _sw[c] = initialWaterSaturation;
            _vpRef[c] = grid.BulkVolume(c) * rock.Porosity[c] / Ft3PerBbl;
        }
        _a = CsrMatrix.SevenPoint(grid.Nx, grid.Ny, grid.Nz);
        // connections
        var f1 = new List<int>(); var f2 = new List<int>(); var ft = new List<double>();
        for (int k = 0; k < grid.Nz; k++)
        for (int j = 0; j < grid.Ny; j++)
        for (int i = 0; i < grid.Nx; i++)
        {
            int c = grid.Index(i, j, k);
            if (i < grid.Nx - 1) { int d = c + 1; f1.Add(c); f2.Add(d); ft.Add(Trans(grid.Dx[i], rock.Kx[c], grid.Dy[j] * grid.Dz[k], grid.Dx[i + 1], rock.Kx[d], grid.Dy[j] * grid.Dz[k])); }
            if (j < grid.Ny - 1) { int d = c + grid.Nx; f1.Add(c); f2.Add(d); ft.Add(Trans(grid.Dy[j], rock.Ky[c], grid.Dx[i] * grid.Dz[k], grid.Dy[j + 1], rock.Ky[d], grid.Dx[i] * grid.Dz[k])); }
            if (k < grid.Nz - 1) { int d = c + grid.Nx * grid.Ny; f1.Add(c); f2.Add(d); ft.Add(Trans(grid.Dz[k], rock.Kz[c], grid.Dx[i] * grid.Dy[j], grid.Dz[k + 1], rock.Kz[d], grid.Dx[i] * grid.Dy[j])); }
        }
        _f1 = f1.ToArray(); _f2 = f2.ToArray(); _fT = ft.ToArray();
        _fDz = new double[_f1.Length]; _pos12 = new int[_f1.Length]; _pos21 = new int[_f1.Length];
        for (int f = 0; f < _f1.Length; f++)
        {
            _fDz[f] = grid.Depth[_f2[f]] - grid.Depth[_f1[f]];
            _pos12[f] = _a.Find(_f1[f], _f2[f]); _pos21[f] = _a.Find(_f2[f], _f1[f]);
        }
        _wells = new WellState[wells.Count];
        for (int w = 0; w < wells.Count; w++)
        {
            var def = wells[w];
            int nc = def.KBottom - def.KTop + 1;
            var cells = new int[nc]; var wi = new double[nc];
            for (int m = 0; m < nc; m++)
            {
                int c = grid.Index(def.I, def.J, def.KTop + m);
                cells[m] = c;
                wi[m] = PeacemanWellIndex(rock.Kx[c], rock.Ky[c], grid.Dx[def.I], grid.Dy[def.J], grid.Dz[def.KTop + m], def.WellboreRadiusFt, def.Skin);
            }
            _wells[w] = new WellState { Def = def, Cells = cells, Wi = wi, Control = def.Control, Bhp = def.BhpPsi, Q = new double[nc], RefDepth = grid.Depth[cells[0]] };
        }
        _dt = _opt.InitialDtDays;
    }

    /// <summary>Two-point harmonic transmissibility, rb/d/psi·cP: T = 0.001127·2/(L1/(k1A1) + L2/(k2A2)).</summary>
    public static double Trans(double l1, double k1, double a1, double l2, double k2, double a2)
    {
        if (k1 <= 0 || k2 <= 0) return 0;
        return 0.001127 * 2 / (l1 / (k1 * a1) + l2 / (k2 * a2));
    }

    /// <summary>
    /// Peaceman well index for an anisotropic cell: r0 = 0.28·√(√(ky/kx)·Δx² + √(kx/ky)·Δy²)/((ky/kx)^¼ + (kx/ky)^¼),
    /// WI = 0.001127·2π·√(kx·ky)·h/(ln(r0/rw) + s).
    /// </summary>
    public static double PeacemanWellIndex(double kxMd, double kyMd, double dxFt, double dyFt, double hFt, double rwFt, double skin)
    {
        double r1 = Math.Sqrt(kyMd / kxMd), r2 = Math.Sqrt(kxMd / kyMd);
        double r0 = 0.28 * Math.Sqrt(r1 * dxFt * dxFt + r2 * dyFt * dyFt) / (Math.Pow(kyMd / kxMd, 0.25) + Math.Pow(kxMd / kyMd, 0.25));
        return 0.001127 * 2 * Math.PI * Math.Sqrt(kxMd * kyMd) * hFt / (Math.Log(r0 / rwFt) + skin);
    }

    /// <summary>Grid.</summary>
    public CartesianGrid Grid => _g;
    /// <summary>Current simulation time, days.</summary>
    public double TimeDays { get; private set; }
    /// <summary>Number of accepted steps.</summary>
    public int StepCount { get; private set; }
    /// <summary>Current cell pressures, psi (live view).</summary>
    public ReadOnlySpan<double> Pressure => _p;
    /// <summary>Current cell water saturations (live view).</summary>
    public ReadOnlySpan<double> WaterSaturation => _sw;
    /// <summary>Pressure solver in use.</summary>
    public IPressureSolver Solver => _solver;
    /// <summary>Total pore volume at current pressure, rb.</summary>
    public double PoreVolumeRb { get { double s = 0; for (int c = 0; c < _n; c++) s += PoreVolume(c, _p[c]); return s; } }

    /// <summary>Oil in place at current state, STB.</summary>
    public double OilInPlaceStb
    {
        get { double s = 0; for (int c = 0; c < _n; c++) s += PoreVolume(c, _p[c]) * (1 - _sw[c]) / _pvt.OilFvf(_p[c]); return s; }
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

    /// <summary>Advance one (adaptive) time step, not exceeding <paramref name="maxDtDays"/>.</summary>
    public TimeStepReport Step(double maxDtDays = double.MaxValue)
    {
        while (true)
        {
            double dt = Math.Max(_opt.MinDtDays, Math.Min(Math.Min(_dt, _opt.MaxDtDays), maxDtDays));
            int iters = SolveStep(dt, out double dSmax, out double dPmax);
            bool reject = (dSmax > _opt.MaxSaturationChange * 1.5 || dPmax > _opt.MaxPressureChangePsi * 1.5) && dt > _opt.MinDtDays * 1.0001;
            double fs = Math.Min(_opt.MaxSaturationChange / Math.Max(dSmax, 1e-12), _opt.MaxPressureChangePsi / Math.Max(dPmax, 1e-12));
            if (reject)
            {
                _dt = Math.Max(_opt.MinDtDays, dt * Math.Max(0.1, 0.8 * fs));
                continue;
            }
            // accept
            Array.Copy(_pNew, _p, _n);
            Array.Copy(_swNew, _sw, _n);
            TimeDays += dt;
            StepCount++;
            double fo = 0, fw = 0, cumO = 0, cumW = 0;
            var wr = new WellReport[_wells.Length];
            for (int i = 0; i < _wells.Length; i++)
            {
                var w = _wells[i];
                w.CumOil += w.OilRate * dt; w.CumWater += w.WaterRate * dt; w.CumInj += w.InjRate * dt;
                double liq = w.OilRate + w.WaterRate;
                wr[i] = new WellReport(w.Def.Name, w.OilRate, w.WaterRate, liq > 0 ? w.WaterRate / liq : 0, w.InjRate, w.CumOil, w.CumWater, w.CumInj, w.Bhp, w.Control);
                fo += w.OilRate; fw += w.WaterRate; cumO += w.CumOil; cumW += w.CumWater;
            }
            _dt = Math.Min(_opt.MaxDtDays, dt * Math.Min(2.0, Math.Max(0.5, 0.9 * fs)));
            double pv = 0, pvp = 0;
            for (int c = 0; c < _n; c++) { double v = PoreVolume(c, _p[c]); pv += v; pvp += v * _p[c]; }
            return new TimeStepReport(StepCount, TimeDays, dt, (double[])_p.Clone(), (double[])_sw.Clone(), wr, iters, fo, fw,
                fo + fw > 0 ? fw / (fo + fw) : 0, cumO, cumW, pvp / pv);
        }
    }

    private int SolveStep(double dt, out double dSmax, out double dPmax)
    {
        // properties at old time level
        for (int c = 0; c < _n; c++)
        {
            double p = _p[c], s = _sw[c];
            _bo[c] = _pvt.OilFvf(p); _bw[c] = _pvt.WaterFvf(p);
            _lw[c] = _kr.Krw(s) / _pvt.MuW;
            _lo[c] = _kr.Kro(s) / _pvt.OilViscosity(p);
            _ct[c] = _rock.CompressibilityPerPsi + s * _pvt.Cw + (1 - s) * _pvt.OilCompressibility(p);
            _vp[c] = PoreVolume(c, p);
            _go[c] = _pvt.OilDensitySc / _bo[c] / 144.0;
            _gw[c] = _pvt.WaterDensitySc / _bw[c] / 144.0;
        }
        int iters = 0;
        for (int attempt = 0; attempt < 1 + 2 * _wells.Length + 1; attempt++)
        {
            Assemble(dt);
            Array.Copy(_p, _pNew, _n);
            iters += _solver.Solve(_a, _rhs, _pNew, _opt.SolverTolerance, _opt.MaxSolverIterations);
            if (!UpdateWells()) break;
        }
        // explicit saturation update
        Array.Clear(_netW);
        for (int f = 0; f < _f1.Length; f++)
        {
            int c1 = _f1[f], c2 = _f2[f];
            double gw = 0.5 * (_gw[c1] + _gw[c2]);
            double dphi = (_pNew[c2] - _pNew[c1]) - gw * _fDz[f];
            double lam = dphi >= 0 ? _lw[c2] : _lw[c1];
            double flux = _fT[f] * lam * dphi; // into c1
            _netW[c1] += flux; _netW[c2] -= flux;
        }
        foreach (var w in _wells)
        {
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                double q = w.Q[m];
                if (w.Def.Type == SimWellType.WaterInjector) _netW[c] += q;
                else { double lt = _lw[c] + _lo[c]; _netW[c] += lt > 0 ? q * _lw[c] / lt : 0; }
            }
        }
        dSmax = 0; dPmax = 0;
        for (int c = 0; c < _n; c++)
        {
            double bwNew = _pvt.WaterFvf(_pNew[c]);
            double vpNew = PoreVolume(c, _pNew[c]);
            double s = (_vp[c] * _sw[c] * bwNew / _bw[c] + dt * _netW[c]) / vpNew;
            s = Math.Clamp(s, 0, 1);
            _swNew[c] = s;
            dSmax = Math.Max(dSmax, Math.Abs(s - _sw[c]));
            dPmax = Math.Max(dPmax, Math.Abs(_pNew[c] - _p[c]));
        }
        // surface rates
        foreach (var w in _wells)
        {
            double o = 0, wa = 0, inj = 0;
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                double q = w.Q[m];
                if (w.Def.Type == SimWellType.WaterInjector) inj += q / _pvt.WaterFvf(_pNew[c]);
                else
                {
                    double lt = _lw[c] + _lo[c];
                    if (lt <= 0) continue;
                    o += -q * _lo[c] / lt / _pvt.OilFvf(_pNew[c]);
                    wa += -q * _lw[c] / lt / _pvt.WaterFvf(_pNew[c]);
                }
            }
            w.OilRate = o; w.WaterRate = wa; w.InjRate = inj;
        }
        return iters;
    }

    private void Assemble(double dt)
    {
        var v = _a.Values;
        Array.Clear(v);
        for (int c = 0; c < _n; c++)
        {
            double acc = _vp[c] * _ct[c] / dt;
            v[_a.DiagonalIndex[c]] = acc;
            _rhs[c] = acc * _p[c];
        }
        for (int f = 0; f < _f1.Length; f++)
        {
            int c1 = _f1[f], c2 = _f2[f];
            double dz = _fDz[f];
            double gw = 0.5 * (_gw[c1] + _gw[c2]), go = 0.5 * (_go[c1] + _go[c2]);
            double dp = _p[c2] - _p[c1];
            double lw = dp - gw * dz >= 0 ? _lw[c2] : _lw[c1];
            double lo = dp - go * dz >= 0 ? _lo[c2] : _lo[c1];
            double t = _fT[f] * (lw + lo);
            double grav = _fT[f] * (lw * gw + lo * go) * dz;
            v[_a.DiagonalIndex[c1]] += t; v[_a.DiagonalIndex[c2]] += t;
            v[_pos12[f]] -= t; v[_pos21[f]] -= t;
            _rhs[c1] -= grav; _rhs[c2] += grav;
        }
        foreach (var w in _wells)
        {
            if (w.Control == SimWellControl.Bhp)
            {
                for (int m = 0; m < w.Cells.Length; m++)
                {
                    int c = w.Cells[m];
                    double wl = w.Wi[m] * (_lw[c] + _lo[c]);
                    double pb = w.Bhp + WellGradient(w, c) * (_g.Depth[c] - w.RefDepth);
                    v[_a.DiagonalIndex[c]] += wl;
                    _rhs[c] += wl * pb;
                }
            }
            else
            {
                AllocateRate(w);
                for (int m = 0; m < w.Cells.Length; m++) _rhs[w.Cells[m]] += w.Q[m];
            }
        }
    }

    private double WellGradient(WellState w, int c) => w.Def.Type == SimWellType.WaterInjector ? _gw[c] : _go[c];

    /// <summary>Names of the wells, in definition order.</summary>
    public IReadOnlyList<string> WellNames => _wells.Select(w => w.Def.Name).ToArray();

    private WellState FindWell(string name) =>
        _wells.FirstOrDefault(w => string.Equals(w.Def.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"Well '{name}' is not defined in this simulator.");

    /// <summary>
    /// Change a well's control between time steps: <see cref="SimWellControl.Rate"/> with a surface rate target (STB/d)
    /// or <see cref="SimWellControl.Bhp"/> with a bottom-hole pressure (psia). Used for wellbore/network coupling.
    /// </summary>
    public void SetWellControl(string wellName, SimWellControl control, double target)
    {
        var w = FindWell(wellName);
        w.Def = control == SimWellControl.Rate
            ? w.Def with { Control = SimWellControl.Rate, TargetRateStbPerDay = target }
            : w.Def with { Control = SimWellControl.Bhp, BhpPsi = target };
        w.Control = control;
        if (control == SimWellControl.Bhp) w.Bhp = target;
    }

    /// <summary>
    /// Linearized inflow of a well at the current state (surface units): q_liquid ≈ PI·(p̄ − p_wf).
    /// PI sums Peaceman index × phase mobility / FVF over the completions; p̄ is the mobility-weighted block pressure
    /// referred to the well's reference depth.
    /// </summary>
    public WellInflow GetWellInflow(string wellName)
    {
        var w = FindWell(wellName);
        double pi = 0, piW = 0, lt = 0, ltp = 0;
        for (int m = 0; m < w.Cells.Length; m++)
        {
            int c = w.Cells[m];
            double p = _p[c], s = _sw[c];
            double bo = _pvt.OilFvf(p), bw = _pvt.WaterFvf(p);
            double lw = _kr.Krw(s) / _pvt.MuW, lo = _kr.Kro(s) / _pvt.OilViscosity(p);
            double grad = w.Def.Type == SimWellType.WaterInjector ? _pvt.WaterDensitySc / bw / 144.0 : _pvt.OilDensitySc / bo / 144.0;
            double hyd = grad * (_g.Depth[c] - w.RefDepth);
            double mobTotal = w.Wi[m] * (lw + lo);
            lt += mobTotal;
            ltp += mobTotal * (p - hyd);
            if (w.Def.Type == SimWellType.WaterInjector) { pi += w.Wi[m] * (lw + lo) / bw; piW += w.Wi[m] * (lw + lo) / bw; }
            else { pi += w.Wi[m] * (lw / bw + lo / bo); piW += w.Wi[m] * lw / bw; }
        }
        double pbar = lt > 0 ? ltp / lt : _p[w.Cells[0]];
        return new WellInflow(w.Def.Name, pi, pbar, pi > 0 ? piW / pi : 0, w.Bhp, w.OilRate,
            w.Def.Type == SimWellType.WaterInjector ? w.InjRate : w.WaterRate, w.Control);
    }

    private void AllocateRate(WellState w)
    {
        double sum = 0;
        for (int m = 0; m < w.Cells.Length; m++) { int c = w.Cells[m]; sum += w.Wi[m] * (_lw[c] + _lo[c]); }
        if (sum <= 0) { Array.Clear(w.Q); return; }
        if (w.Def.Type == SimWellType.WaterInjector)
        {
            double qRes = w.Def.TargetRateStbPerDay;
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                w.Q[m] = qRes * _bw[c] * w.Wi[m] * (_lw[c] + _lo[c]) / sum;
            }
        }
        else
        {
            // surface liquid per unit reservoir volume, weighted by allocation
            double surfPerRes = 0;
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                double lt = _lw[c] + _lo[c];
                double alloc = w.Wi[m] * lt / sum;
                surfPerRes += alloc * (_lw[c] / lt / _bw[c] + _lo[c] / lt / _bo[c]);
            }
            double qRes = w.Def.TargetRateStbPerDay / surfPerRes;
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                w.Q[m] = -qRes * w.Wi[m] * (_lw[c] + _lo[c]) / sum;
            }
        }
    }

    /// <summary>Compute well completion rates/BHP from the new pressure; returns true if a control switch requires re-solving.</summary>
    private bool UpdateWells()
    {
        bool switched = false;
        foreach (var w in _wells)
        {
            double sumWl = 0, sumTerm = 0;
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                double wl = w.Wi[m] * (_lw[c] + _lo[c]);
                double hyd = WellGradient(w, c) * (_g.Depth[c] - w.RefDepth);
                sumWl += wl;
                if (w.Control == SimWellControl.Bhp)
                {
                    double pb = w.Bhp + hyd;
                    w.Q[m] = wl * (pb - _pNew[c]);
                    if (w.Def.Type == SimWellType.Producer && w.Q[m] > 0) w.Q[m] = 0; // no cross-flow into producers
                    if (w.Def.Type == SimWellType.WaterInjector && w.Q[m] < 0) w.Q[m] = 0;
                }
                else sumTerm += wl * (_pNew[c] - hyd) + w.Q[m];
            }
            if (w.Control == SimWellControl.Rate && sumWl > 0)
            {
                double pwf = sumTerm / sumWl;
                w.Bhp = pwf;
                bool violate = w.Def.Type == SimWellType.Producer ? pwf < w.Def.BhpPsi : pwf > w.Def.BhpPsi;
                if (violate) { w.Control = SimWellControl.Bhp; w.Bhp = w.Def.BhpPsi; switched = true; }
            }
        }
        return switched;
    }
}
