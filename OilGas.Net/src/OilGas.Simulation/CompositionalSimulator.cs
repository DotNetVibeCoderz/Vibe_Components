using OilGas.Reservoir.Simulation;
using OilGas.Thermo;

namespace OilGas.Simulation;

/// <summary>Compositional well type.</summary>
public enum CompositionalWellType
{
    /// <summary>Producer (BHP control).</summary>
    Producer,
    /// <summary>Gas injector (surface gas rate or BHP control) with a fixed injection composition.</summary>
    GasInjector,
}

/// <summary>A vertical well of the <see cref="CompositionalSimulator"/>, completed in layers KTop..KBottom of column (I, J).</summary>
/// <param name="Name">Well name.</param>
/// <param name="Type">Producer or gas injector.</param>
/// <param name="I">Column index i.</param>
/// <param name="J">Row index j.</param>
/// <param name="KTop">Top completed layer.</param>
/// <param name="KBottom">Bottom completed layer.</param>
/// <param name="Control">Control mode (producers support BHP only).</param>
/// <param name="TargetRateMscfPerDay">Injector surface gas rate, Mscf/d (1 lbmol = 0.37949 Mscf at 14.696 psia/60 °F).</param>
/// <param name="BhpPsia">BHP target (BHP control) or maximum (rate-controlled injector), psia.</param>
/// <param name="InjectionComposition">Injected gas mole fractions (injectors).</param>
/// <param name="WellboreRadiusFt">Wellbore radius, ft.</param>
/// <param name="Skin">Skin factor.</param>
public sealed record CompositionalWell(string Name, CompositionalWellType Type, int I, int J, int KTop, int KBottom, SimWellControl Control,
    double TargetRateMscfPerDay, double BhpPsia, double[]? InjectionComposition = null, double WellboreRadiusFt = 0.25, double Skin = 0);

/// <summary>Numerical options of the <see cref="CompositionalSimulator"/>.</summary>
/// <param name="InitialDtDays">First step, days.</param>
/// <param name="MaxDtDays">Largest step, days.</param>
/// <param name="MinDtDays">Smallest step, days.</param>
/// <param name="MaxSaturationChange">Target maximum gas-saturation change per step.</param>
/// <param name="MaxCompositionChange">Target maximum overall mole-fraction change per step.</param>
/// <param name="MaxPressureChangePsi">Target maximum pressure change per step, psi.</param>
/// <param name="MaxThroughput">Explicit-transport stability limit: outflow moles·Δt / moles in cell (CFL number).</param>
/// <param name="LinearTolerance">Pressure solver relative tolerance.</param>
/// <param name="MaxLinearIterations">Pressure solver iteration limit.</param>
public sealed record CompositionalOptions(double InitialDtDays = 0.05, double MaxDtDays = 10, double MinDtDays = 1e-5, double MaxSaturationChange = 0.1,
    double MaxCompositionChange = 0.1, double MaxPressureChangePsi = 300, double MaxThroughput = 0.7, double LinearTolerance = 1e-11, int MaxLinearIterations = 1000);

/// <summary>Per-well results of a compositional step.</summary>
/// <param name="Name">Well name.</param>
/// <param name="BhpPsia">Bottom-hole pressure, psia.</param>
/// <param name="OilRateStbPerDay">Stock-tank oil rate (single-stage flash at 14.696 psia / 60 °F), STB/d.</param>
/// <param name="GasRateMscfPerDay">Produced (or injected) surface gas rate, Mscf/d.</param>
/// <param name="MolarRateLbmolPerDay">Total molar rate (production positive for producers, injection positive for injectors), lbmol/d.</param>
/// <param name="CumulativeOilStb">Cumulative stock-tank oil, STB.</param>
/// <param name="CumulativeGasMscf">Cumulative surface gas, Mscf.</param>
/// <param name="ActiveControl">Control in force.</param>
public readonly record struct CompositionalWellReport(string Name, double BhpPsia, double OilRateStbPerDay, double GasRateMscfPerDay, double MolarRateLbmolPerDay,
    double CumulativeOilStb, double CumulativeGasMscf, SimWellControl ActiveControl);

/// <summary>Compositional time-step report.</summary>
/// <param name="Step">Accepted step number.</param>
/// <param name="TimeDays">Time, days.</param>
/// <param name="DtDays">Step size, days.</param>
/// <param name="PressurePsia">Cell pressures, psia.</param>
/// <param name="GasSaturation">Cell gas saturations (fraction of pore volume).</param>
/// <param name="OilSaturation">Cell oil saturations (fraction of pore volume).</param>
/// <param name="OverallComposition">Cell overall mole fractions, row-major [cell·nc + component].</param>
/// <param name="Wells">Well reports.</param>
/// <param name="AveragePressurePsia">Pore-volume weighted average pressure, psia.</param>
/// <param name="CumulativeOilStb">Field cumulative stock-tank oil, STB.</param>
/// <param name="OilRecoveryFactor">Cumulative stock-tank oil / initial stock-tank oil in place.</param>
/// <param name="TwoPhaseCells">Number of two-phase cells.</param>
/// <param name="LinearIterations">Pressure-solver iterations of the step.</param>
public sealed record CompositionalStepReport(int Step, double TimeDays, double DtDays, double[] PressurePsia, double[] GasSaturation, double[] OilSaturation,
    double[] OverallComposition, CompositionalWellReport[] Wells, double AveragePressurePsia, double CumulativeOilStb, double OilRecoveryFactor,
    int TwoPhaseCells, int LinearIterations)
{
    /// <summary>Overall mole fraction of component <paramref name="component"/> in every cell.</summary>
    public double[] ComponentProfile(int component)
    {
        int nc = OverallComposition.Length / PressurePsia.Length;
        var r = new double[PressurePsia.Length];
        for (int c = 0; c < r.Length; c++) r[c] = OverallComposition[c * nc + component];
        return r;
    }
}

/// <summary>
/// IMPEC compositional reservoir simulator (implicit pressure, explicit composition; Acs, Doleschall &amp; Farkas 1985 / Watts 1986
/// volume-balance formulation) with the Peng-Robinson EOS of OilGas.Thermo. Unknowns are cell pressure and component moles.
/// Each step: (1) solve the linearized volume-balance pressure equation
/// (∂Vp/∂p − ∂Vt/∂p)·Δp − Δt·Σᵢ V̄ᵢ·(Σ Fᵢ + qᵢ) = Vtⁿ − Vpⁿ (V̄ᵢ partial molar volumes, by finite differences of the flash) with a
/// non-symmetric Krylov solver; (2) update component moles explicitly with upstream-weighted phase fluxes
/// Fᵢ = T·Σα (ξα·xᵢα·krα/μα)_up·ΔΦα (exactly conservative); (3) flash every cell at (pⁿ⁺¹, z) warm-started from its previous
/// K-values (stability test only for single-phase cells whose state changed). Phase viscosities from Lohrenz-Bray-Clark; gas-oil
/// Corey relative permeabilities with immobile connate water. Time steps obey a throughput (CFL) limit plus saturation, composition
/// and pressure change targets; steps exceeding them are repeated with a smaller Δt.
/// </summary>
public sealed class CompositionalSimulator
{
    private const double Ft3PerBbl = 5.614583;
    private const double ScfPerLbmol = 379.49;
    private const double StdPressure = 14.696, StdTemperatureF = 60;
    private readonly CartesianGrid _g;
    private readonly RockProperties _rock;
    private readonly CubicEos _eos;
    private readonly GasOilRelPerm _kr;
    private readonly LbcViscosity _lbc;
    private readonly CompositionalOptions _opt;
    private readonly ILinearSolver _solver;
    private readonly CellFlash _flash;
    private readonly double _tF, _tR;
    private readonly int _n, _nc;
    private readonly double[] _mw;
    // state
    private readonly double[] _p, _N, _pBak, _NBak;
    // phase state
    private readonly double[] _k, _x, _y, _xiL, _xiV, _rhoL, _rhoV, _lamL, _lamV, _sL, _sV, _vt, _dVtdp, _vbar, _vpRef, _nTot;
    private readonly bool[] _two;
    private readonly PhaseLabel[] _label;
    private readonly double[] _zStable, _pStable;
    private readonly bool[] _stableValid;
    // connections
    private readonly int[] _f1, _f2, _pos12, _pos21;
    private readonly double[] _fT, _fDz;
    private readonly CsrMatrix _a;
    private readonly double[] _rhs, _pNew, _flux, _wellQ, _scratchZ, _scratchK, _scratchX, _scratchY, _scratchX2;
    private readonly CWell[] _wells;
    private double _dt;
    private readonly double _stoPerMole; // stock-tank oil (STB) per lbmol of initial reservoir fluid

    private sealed class CWell
    {
        public required CompositionalWell Def;
        public required int[] Cells;
        public required double[] Wi;
        public required double[] Zinj;
        public SimWellControl Control;
        public double Bhp, CumOil, CumGas, OilRate, GasRate, MolarRate;
        public double[] CumMoles = [];
    }

    /// <summary>Create a compositional simulator.</summary>
    /// <param name="grid">Cartesian grid (1D/2D/3D).</param>
    /// <param name="rock">Rock properties.</param>
    /// <param name="eos">Cubic EOS (Peng-Robinson recommended) defining the component slate.</param>
    /// <param name="temperatureF">Reservoir temperature (isothermal), °F.</param>
    /// <param name="relPerm">Gas-oil relative permeability (with immobile connate water).</param>
    /// <param name="wells">Wells.</param>
    /// <param name="initialPressurePsia">Initial pressure (uniform), psia.</param>
    /// <param name="initialComposition">Initial overall mole fractions.</param>
    /// <param name="options">Numerical options.</param>
    /// <param name="solver">Pressure solver (default BiCGSTAB + ILU(0)).</param>
    public CompositionalSimulator(CartesianGrid grid, RockProperties rock, CubicEos eos, double temperatureF, GasOilRelPerm relPerm,
        IReadOnlyList<CompositionalWell> wells, double initialPressurePsia, ReadOnlySpan<double> initialComposition,
        CompositionalOptions? options = null, ILinearSolver? solver = null)
    {
        _g = grid; _rock = rock; _eos = eos; _kr = relPerm; _tF = temperatureF; _tR = temperatureF + 459.67;
        _opt = options ?? new CompositionalOptions();
        _solver = solver ?? new BiCgStabSolver();
        _n = grid.CellCount; _nc = eos.Count;
        if (initialComposition.Length != _nc) throw new ArgumentException("Composition length must equal the EOS component count.", nameof(initialComposition));
        _lbc = new LbcViscosity(eos.Components);
        _flash = new CellFlash(eos, temperatureF);
        _mw = eos.Components.Select(c => c.MolarMass).ToArray();
        int nn = _n * _nc;
        double[] A(int m) => new double[m];
        _p = A(_n); _N = A(nn); _pBak = A(_n); _NBak = A(nn);
        _k = A(nn); _x = A(nn); _y = A(nn); _xiL = A(_n); _xiV = A(_n); _rhoL = A(_n); _rhoV = A(_n); _lamL = A(_n); _lamV = A(_n);
        _sL = A(_n); _sV = A(_n); _vt = A(_n); _dVtdp = A(_n); _vbar = A(nn); _vpRef = A(_n); _nTot = A(_n);
        _two = new bool[_n]; _label = new PhaseLabel[_n]; _zStable = A(nn); _pStable = A(_n); _stableValid = new bool[_n];
        _rhs = A(_n); _pNew = A(_n); _flux = A(nn); _wellQ = A(nn);
        _scratchZ = A(_nc); _scratchK = A(_nc); _scratchX = A(_nc); _scratchY = A(_nc); _scratchX2 = A(_nc);

        // initial state: flash the initial fluid once, fill each cell's hydrocarbon pore volume
        var z0 = Normalize(initialComposition);
        for (int c = 0; c < _n; c++)
            _vpRef[c] = grid.BulkVolume(c) * rock.Porosity[c] * (1 - relPerm.Swc);
        var kw = Flash.WilsonK(eos.Components, initialPressurePsia, temperatureF);
        for (int c = 0; c < _n; c++)
        {
            _p[c] = initialPressurePsia;
            for (int i = 0; i < _nc; i++) { _N[c * _nc + i] = z0[i]; _k[c * _nc + i] = kw[i]; }
            UpdateCell(c, true);
            // scale moles so the fluid exactly fills the pore volume
            double s = PoreVolume(c, _p[c]) / _vt[c];
            for (int i = 0; i < _nc; i++) _N[c * _nc + i] *= s;
            UpdateCell(c, false);
        }
        InitialMoles = TotalMoles();
        _stoPerMole = StockTankOilPerMole(z0);
        InitialOilInPlaceStb = _stoPerMole * InitialMoles.Sum();

        // connections (TPFA, converted from rb·cP/(d·psi) to ft³·cP/(d·psi))
        var f1 = new List<int>(); var f2 = new List<int>(); var ft = new List<double>();
        for (int kk = 0; kk < grid.Nz; kk++)
        for (int j = 0; j < grid.Ny; j++)
        for (int i = 0; i < grid.Nx; i++)
        {
            int c = grid.Index(i, j, kk);
            if (i < grid.Nx - 1) { int d = c + 1; f1.Add(c); f2.Add(d); ft.Add(Ft3PerBbl * BlackOilSimulator.Trans(grid.Dx[i], rock.Kx[c], grid.Dy[j] * grid.Dz[kk], grid.Dx[i + 1], rock.Kx[d], grid.Dy[j] * grid.Dz[kk])); }
            if (j < grid.Ny - 1) { int d = c + grid.Nx; f1.Add(c); f2.Add(d); ft.Add(Ft3PerBbl * BlackOilSimulator.Trans(grid.Dy[j], rock.Ky[c], grid.Dx[i] * grid.Dz[kk], grid.Dy[j + 1], rock.Ky[d], grid.Dx[i] * grid.Dz[kk])); }
            if (kk < grid.Nz - 1) { int d = c + grid.Nx * grid.Ny; f1.Add(c); f2.Add(d); ft.Add(Ft3PerBbl * BlackOilSimulator.Trans(grid.Dz[kk], rock.Kz[c], grid.Dx[i] * grid.Dy[j], grid.Dz[kk + 1], rock.Kz[d], grid.Dx[i] * grid.Dy[j])); }
        }
        _f1 = f1.ToArray(); _f2 = f2.ToArray(); _fT = ft.ToArray();
        _a = CsrMatrix.SevenPoint(grid.Nx, grid.Ny, grid.Nz);
        _fDz = new double[_f1.Length]; _pos12 = new int[_f1.Length]; _pos21 = new int[_f1.Length];
        for (int f = 0; f < _f1.Length; f++)
        {
            _fDz[f] = grid.Depth[_f2[f]] - grid.Depth[_f1[f]];
            _pos12[f] = _a.Find(_f1[f], _f2[f]); _pos21[f] = _a.Find(_f2[f], _f1[f]);
        }
        _wells = new CWell[wells.Count];
        for (int w = 0; w < wells.Count; w++)
        {
            var def = wells[w];
            int ncell = def.KBottom - def.KTop + 1;
            var cells = new int[ncell]; var wi = new double[ncell];
            for (int m = 0; m < ncell; m++)
            {
                int c = grid.Index(def.I, def.J, def.KTop + m);
                cells[m] = c;
                wi[m] = Ft3PerBbl * BlackOilSimulator.PeacemanWellIndex(rock.Kx[c], rock.Ky[c], grid.Dx[def.I], grid.Dy[def.J], grid.Dz[def.KTop + m], def.WellboreRadiusFt, def.Skin);
            }
            if (def.Type == CompositionalWellType.GasInjector && (def.InjectionComposition is null || def.InjectionComposition.Length != _nc))
                throw new ArgumentException($"Injector '{def.Name}' needs an injection composition of length {_nc}.", nameof(wells));
            var control = def.Type == CompositionalWellType.Producer ? SimWellControl.Bhp : def.Control;
            _wells[w] = new CWell
            {
                Def = def, Cells = cells, Wi = wi, Control = control, Bhp = def.BhpPsia, CumMoles = new double[_nc],
                Zinj = def.InjectionComposition is null ? new double[_nc] : Normalize(def.InjectionComposition),
            };
        }
        _dt = _opt.InitialDtDays;
    }

    /// <summary>Grid.</summary>
    public CartesianGrid Grid => _g;
    /// <summary>Equation of state.</summary>
    public CubicEos Eos => _eos;
    /// <summary>Current time, days.</summary>
    public double TimeDays { get; private set; }
    /// <summary>Accepted steps.</summary>
    public int StepCount { get; private set; }
    /// <summary>Rejected (repeated) steps.</summary>
    public int RejectedSteps { get; private set; }
    /// <summary>Cell pressures, psia (live view).</summary>
    public ReadOnlySpan<double> Pressure => _p;
    /// <summary>Component moles per cell, lbmol, row-major [cell·nc + component] (live view).</summary>
    public ReadOnlySpan<double> ComponentMoles => _N;
    /// <summary>Gas saturation per cell (live view).</summary>
    public ReadOnlySpan<double> GasSaturation => _sV;
    /// <summary>Initial moles of each component in place, lbmol.</summary>
    public double[] InitialMoles { get; }
    /// <summary>Initial stock-tank oil in place (single-stage separation at 14.696 psia / 60 °F), STB.</summary>
    public double InitialOilInPlaceStb { get; }
    /// <summary>Cumulative moles injected per component (all injectors), lbmol.</summary>
    public double[] CumulativeInjectedMoles => SumWellMoles(CompositionalWellType.GasInjector);
    /// <summary>Cumulative moles produced per component (all producers), lbmol.</summary>
    public double[] CumulativeProducedMoles => SumWellMoles(CompositionalWellType.Producer);
    /// <summary>Flash successive-substitution iterations so far.</summary>
    public long FlashIterations => _flash.Iterations;
    /// <summary>Stability tests run so far.</summary>
    public long StabilityTests => _flash.StabilityTests;

    /// <summary>Current moles in place per component, lbmol.</summary>
    public double[] TotalMoles()
    {
        var s = new double[_nc];
        for (int c = 0; c < _n; c++) for (int i = 0; i < _nc; i++) s[i] += _N[c * _nc + i];
        return s;
    }

    private double[] SumWellMoles(CompositionalWellType type)
    {
        var s = new double[_nc];
        foreach (var w in _wells) if (w.Def.Type == type) for (int i = 0; i < _nc; i++) s[i] += w.CumMoles[i];
        return s;
    }

    private double PoreVolume(int c, double p) => _vpRef[c] * (1 + _rock.CompressibilityPerPsi * (p - _rock.ReferencePressurePsi));

    private static double[] Normalize(ReadOnlySpan<double> z)
    {
        double s = 0;
        foreach (var v in z) s += v;
        var r = new double[z.Length];
        for (int i = 0; i < z.Length; i++) r[i] = z[i] / s;
        return r;
    }

    /// <summary>Stock-tank oil volume (STB) per lbmol of a stream, single-stage flash at 14.696 psia and 60 °F.</summary>
    public double StockTankOilPerMole(ReadOnlySpan<double> z) => SurfaceSplit(z).OilStbPerMole;

    private (double OilStbPerMole, double GasMscfPerMole) SurfaceSplit(ReadOnlySpan<double> z)
    {
        var fr = Flash.PT(_eos, z, StdPressure, StdTemperatureF);
        double v = fr.VaporFraction;
        if (fr.State == PhaseState.Vapor) return (0, ScfPerLbmol / 1000);
        var liq = fr.Liquid!;
        double oil = (1 - v) * liq.MolarVolumeFt3PerLbmol / Ft3PerBbl;
        return (oil, v * ScfPerLbmol / 1000);
    }

    /// <summary>Run to <paramref name="endTimeDays"/>, reporting every <paramref name="reportIntervalDays"/> (0 = every step).</summary>
    public IReadOnlyList<CompositionalStepReport> Run(double endTimeDays, double reportIntervalDays = 0, Action<CompositionalStepReport>? onStep = null)
    {
        var list = new List<CompositionalStepReport>();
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

    /// <summary>Advance one adaptive IMPEC step not exceeding <paramref name="maxDtDays"/>.</summary>
    public CompositionalStepReport Step(double maxDtDays = double.MaxValue)
    {
        Array.Copy(_p, _pBak, _n);
        Array.Copy(_N, _NBak, _N.Length);
        var sgOld = (double[])_sV.Clone();
        var bak = SnapshotPhases();
        var wBak = _wells.Select(w => (w.CumOil, w.CumGas, (double[])w.CumMoles.Clone(), w.Bhp)).ToArray();
        while (true)
        {
            double natural = Math.Max(_opt.MinDtDays, Math.Min(_dt, _opt.MaxDtDays));
            double dt = Math.Min(natural, maxDtDays);
            bool clipped = dt < natural;
            int lin = SolvePressure(dt);
            double throughput = Transport(dt, out bool negative);
            double dS = 0, dZ = 0, dP = 0;
            if (!negative && throughput <= _opt.MaxThroughput * 1.5)
            {
                for (int c = 0; c < _n; c++) UpdateCell(c, false);
                for (int c = 0; c < _n; c++)
                {
                    dS = Math.Max(dS, Math.Abs(_sV[c] - sgOld[c]));
                    dP = Math.Max(dP, Math.Abs(_p[c] - _pBak[c]));
                    double t0 = 0, t1 = 0;
                    for (int i = 0; i < _nc; i++) { t0 += _NBak[c * _nc + i]; t1 += _N[c * _nc + i]; }
                    for (int i = 0; i < _nc; i++) dZ = Math.Max(dZ, Math.Abs(_N[c * _nc + i] / t1 - _NBak[c * _nc + i] / t0));
                }
            }
            double fac = Math.Min(Math.Min(_opt.MaxThroughput / Math.Max(throughput, 1e-12), _opt.MaxSaturationChange / Math.Max(dS, 1e-12)),
                Math.Min(_opt.MaxCompositionChange / Math.Max(dZ, 1e-12), _opt.MaxPressureChangePsi / Math.Max(dP, 1e-12)));
            bool reject = (negative || fac < 0.6) && dt > _opt.MinDtDays * 1.0001;
            if (reject)
            {
                RejectedSteps++;
                Array.Copy(_pBak, _p, _n);
                Array.Copy(_NBak, _N, _N.Length);
                RestorePhases(bak);
                for (int i = 0; i < _wells.Length; i++)
                {
                    var w = _wells[i];
                    w.Control = w.Def.Type == CompositionalWellType.Producer ? SimWellControl.Bhp : w.Def.Control;
                    (w.CumOil, w.CumGas, var cm, w.Bhp) = wBak[i];
                    cm.CopyTo(w.CumMoles, 0);
                }
                _dt = Math.Max(_opt.MinDtDays, dt * Math.Clamp(0.8 * fac, 0.1, 0.5));
                continue;
            }
            for (int i = 0; i < _N.Length; i++) if (_N[i] < 0) _N[i] = 0; // round-off only (negatives above are rejected)
            TimeDays += dt;
            StepCount++;
            double next = dt * Math.Clamp(0.9 * fac, 0.5, 2.0);
            _dt = Math.Min(_opt.MaxDtDays, clipped ? Math.Max(next, natural) : next);
            return Report(dt, lin);
        }
    }

    private (double[] k, double[] x, double[] y, double[][] cell, bool[] two, PhaseLabel[] lab, bool[] sv, double[] zs, double[] ps) SnapshotPhases() =>
        ((double[])_k.Clone(), (double[])_x.Clone(), (double[])_y.Clone(),
         [(double[])_xiL.Clone(), (double[])_xiV.Clone(), (double[])_rhoL.Clone(), (double[])_rhoV.Clone(), (double[])_lamL.Clone(), (double[])_lamV.Clone(),
          (double[])_sL.Clone(), (double[])_sV.Clone(), (double[])_vt.Clone(), (double[])_dVtdp.Clone(), (double[])_vbar.Clone(), (double[])_nTot.Clone()],
         (bool[])_two.Clone(), (PhaseLabel[])_label.Clone(), (bool[])_stableValid.Clone(), (double[])_zStable.Clone(), (double[])_pStable.Clone());

    private void RestorePhases((double[] k, double[] x, double[] y, double[][] cell, bool[] two, PhaseLabel[] lab, bool[] sv, double[] zs, double[] ps) s)
    {
        s.k.CopyTo(_k, 0); s.x.CopyTo(_x, 0); s.y.CopyTo(_y, 0);
        double[][] dst = [_xiL, _xiV, _rhoL, _rhoV, _lamL, _lamV, _sL, _sV, _vt, _dVtdp, _vbar, _nTot];
        for (int i = 0; i < dst.Length; i++) s.cell[i].CopyTo(dst[i], 0);
        s.two.CopyTo(_two, 0); s.lab.CopyTo(_label, 0); s.sv.CopyTo(_stableValid, 0); s.zs.CopyTo(_zStable, 0); s.ps.CopyTo(_pStable, 0);
    }

    /// <summary>Upstream phase "component mobility" ξα·xᵢα·λα of cell c.</summary>
    private double Zeta(int c, int i, int phase) => phase == 0 ? _xiL[c] * _x[c * _nc + i] * _lamL[c] : _xiV[c] * _y[c * _nc + i] * _lamV[c];

    private int SolvePressure(double dt)
    {
        int its = 0;
        for (int attempt = 0; attempt < 2 + _wells.Length; attempt++)
        {
            var v = _a.Values;
            Array.Clear(v);
            for (int c = 0; c < _n; c++)
            {
                double vp = PoreVolume(c, _p[c]);
                double comp = _vpRef[c] * _rock.CompressibilityPerPsi - _dVtdp[c];
                v[_a.DiagonalIndex[c]] = comp;
                _rhs[c] = comp * _p[c] + _vt[c] - vp;
            }
            for (int f = 0; f < _f1.Length; f++)
            {
                int c1 = _f1[f], c2 = _f2[f];
                double t = _fT[f] * dt, dz = _fDz[f];
                for (int ph = 0; ph < 2; ph++)
                {
                    double gam = ph == 0 ? 0.5 * (_rhoL[c1] + _rhoL[c2]) / 144 : 0.5 * (_rhoV[c1] + _rhoV[c2]) / 144;
                    double dphi = _p[c2] - _p[c1] - gam * dz;
                    int up = dphi >= 0 ? c2 : c1;
                    double b1 = 0, b2 = 0;
                    for (int i = 0; i < _nc; i++)
                    {
                        double zt = Zeta(up, i, ph);
                        b1 += _vbar[c1 * _nc + i] * zt; b2 += _vbar[c2 * _nc + i] * zt;
                    }
                    // row c1: + t·b1·(p1 − p2) ... gravity flux into c1 = −t·b1·gam·dz → moves to rhs
                    v[_a.DiagonalIndex[c1]] += t * b1; v[_pos12[f]] -= t * b1;
                    v[_a.DiagonalIndex[c2]] += t * b2; v[_pos21[f]] -= t * b2;
                    _rhs[c1] -= t * b1 * gam * dz;
                    _rhs[c2] += t * b2 * gam * dz;
                }
            }
            foreach (var w in _wells)
            {
                bool inj = w.Def.Type == CompositionalWellType.GasInjector;
                for (int m = 0; m < w.Cells.Length; m++)
                {
                    int c = w.Cells[m];
                    if (inj)
                    {
                        double vz = 0;
                        for (int i = 0; i < _nc; i++) vz += _vbar[c * _nc + i] * w.Zinj[i];
                        if (w.Control == SimWellControl.Rate)
                        {
                            double q = InjectorAllocation(w, m) * w.Def.TargetRateMscfPerDay * 1000 / ScfPerLbmol;
                            _rhs[c] += dt * vz * q;
                        }
                        else
                        {
                            double g = dt * w.Wi[m] * InjectorMobility(w, c) * vz;
                            v[_a.DiagonalIndex[c]] += g; _rhs[c] += g * w.Bhp;
                        }
                    }
                    else if (_p[c] > w.Bhp)
                    {
                        double b = 0;
                        for (int ph = 0; ph < 2; ph++)
                            for (int i = 0; i < _nc; i++) b += _vbar[c * _nc + i] * Zeta(c, i, ph);
                        double g = dt * w.Wi[m] * b;
                        v[_a.DiagonalIndex[c]] += g; _rhs[c] += g * w.Bhp;
                    }
                }
            }
            Array.Copy(_p, _pNew, _n);
            var res = _solver.Solve(_a, _rhs, _pNew, _opt.LinearTolerance, _opt.MaxLinearIterations);
            its += res.Iterations;
            // injector BHP limit check
            bool switched = false;
            foreach (var w in _wells)
            {
                if (w.Def.Type != CompositionalWellType.GasInjector || w.Control != SimWellControl.Rate) continue;
                double num = 0, den = 0;
                for (int m = 0; m < w.Cells.Length; m++)
                {
                    int c = w.Cells[m];
                    double g = w.Wi[m] * InjectorMobility(w, c);
                    num += g * _pNew[c]; den += g;
                }
                double qMol = w.Def.TargetRateMscfPerDay * 1000 / ScfPerLbmol;
                w.Bhp = den > 0 ? (num + qMol) / den : w.Def.BhpPsia;
                if (w.Bhp > w.Def.BhpPsia) { w.Control = SimWellControl.Bhp; w.Bhp = w.Def.BhpPsia; switched = true; }
            }
            if (!switched) break;
        }
        return its;
    }

    /// <summary>Injected-fluid mobility: total cell mobility × injected-fluid molar density at cell pressure, lbmol/(ft³·cP).</summary>
    private double InjectorMobility(CWell w, int c)
    {
        double z = _flash.SinglePhaseZ(_p[c], w.Zinj);
        double xi = _p[c] / (z * CubicEos.R * _tR);
        return (_lamL[c] + _lamV[c]) * xi;
    }

    private double InjectorAllocation(CWell w, int m)
    {
        double sum = 0;
        for (int q = 0; q < w.Cells.Length; q++) sum += w.Wi[q] * (_lamL[w.Cells[q]] + _lamV[w.Cells[q]]);
        return sum > 0 ? w.Wi[m] * (_lamL[w.Cells[m]] + _lamV[w.Cells[m]]) / sum : 1.0 / w.Cells.Length;
    }

    /// <summary>Explicit component transport with the new pressure; returns the maximum throughput (outflow·Δt / moles).</summary>
    private double Transport(double dt, out bool negative)
    {
        Array.Clear(_flux);
        var outflow = new double[_n];
        for (int f = 0; f < _f1.Length; f++)
        {
            int c1 = _f1[f], c2 = _f2[f];
            double dz = _fDz[f];
            for (int ph = 0; ph < 2; ph++)
            {
                // upstream decided on the old pressure (same as the pressure matrix), driving force with the new pressure
                double gam = ph == 0 ? 0.5 * (_rhoL[c1] + _rhoL[c2]) / 144 : 0.5 * (_rhoV[c1] + _rhoV[c2]) / 144;
                double dphiOld = _p[c2] - _p[c1] - gam * dz;
                int up = dphiOld >= 0 ? c2 : c1;
                double dphi = _pNew[c2] - _pNew[c1] - gam * dz;
                double tot = 0;
                for (int i = 0; i < _nc; i++)
                {
                    double fi = _fT[f] * Zeta(up, i, ph) * dphi; // into c1
                    _flux[c1 * _nc + i] += fi; _flux[c2 * _nc + i] -= fi;
                    tot += fi;
                }
                if (tot > 0) outflow[c2] += tot; else outflow[c1] -= tot;
            }
        }
        Array.Clear(_wellQ);
        foreach (var w in _wells)
        {
            bool inj = w.Def.Type == CompositionalWellType.GasInjector;
            double molar = 0;
            Array.Clear(_scratchZ);
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                if (inj)
                {
                    double q = w.Control == SimWellControl.Rate
                        ? InjectorAllocation(w, m) * w.Def.TargetRateMscfPerDay * 1000 / ScfPerLbmol
                        : Math.Max(0, w.Wi[m] * InjectorMobility(w, c) * (w.Bhp - _pNew[c]));
                    for (int i = 0; i < _nc; i++) { _wellQ[c * _nc + i] += q * w.Zinj[i]; _scratchZ[i] += q * w.Zinj[i]; }
                    molar += q;
                }
                else if (_p[c] > w.Bhp)
                {
                    double dd = Math.Max(0, _pNew[c] - w.Bhp), tot = 0;
                    for (int i = 0; i < _nc; i++)
                    {
                        double q = w.Wi[m] * (Zeta(c, i, 0) + Zeta(c, i, 1)) * dd;
                        _wellQ[c * _nc + i] -= q; _scratchZ[i] += q; tot += q;
                    }
                    outflow[c] += tot;
                    molar += tot;
                }
            }
            w.MolarRate = molar;
            for (int i = 0; i < _nc; i++) w.CumMoles[i] += _scratchZ[i] * dt;
            if (molar > 0)
            {
                for (int i = 0; i < _nc; i++) _scratchZ[i] /= molar;
                if (inj) { w.GasRate = molar * ScfPerLbmol / 1000; w.OilRate = 0; }
                else { var (o, g) = SurfaceSplit(_scratchZ); w.OilRate = o * molar; w.GasRate = g * molar; }
            }
            else { w.OilRate = 0; w.GasRate = 0; }
            w.CumOil += w.OilRate * dt; w.CumGas += w.GasRate * dt;
        }
        negative = false;
        double thr = 0;
        for (int c = 0; c < _n; c++)
        {
            double tot = 0;
            for (int i = 0; i < _nc; i++)
            {
                int k = c * _nc + i;
                _N[k] += dt * (_flux[k] + _wellQ[k]);
                tot += _N[k];
                if (_N[k] < -1e-9 * _nTot[c]) negative = true;
            }
            thr = Math.Max(thr, outflow[c] * dt / Math.Max(_nTot[c], 1e-30));
        }
        Array.Copy(_pNew, _p, _n);
        return thr;
    }

    /// <summary>Flash cell c at its pressure and composition and refresh phase properties, saturations, Vt and partial molar volumes.</summary>
    private void UpdateCell(int c, bool initial)
    {
        int o = c * _nc;
        var nC = _N.AsSpan(o, _nc);
        double nt = 0;
        for (int i = 0; i < _nc; i++) nt += Math.Max(nC[i], 0);
        _nTot[c] = nt;
        for (int i = 0; i < _nc; i++) _scratchZ[i] = Math.Max(nC[i], 0) / nt;
        double p = _p[c];
        bool startTwo = _two[c] && !initial;
        bool needStab = true;
        if (!startTwo && !initial && _stableValid[c] && Math.Abs(p - _pStable[c]) < 0.5)
        {
            double dz = 0;
            for (int i = 0; i < _nc; i++) dz = Math.Max(dz, Math.Abs(_scratchZ[i] - _zStable[o + i]));
            if (dz < 1e-5) needStab = false;
        }
        var kc = _k.AsSpan(o, _nc);
        var st = _flash.Run(p, _scratchZ, kc, _x.AsSpan(o, _nc), _y.AsSpan(o, _nc), startTwo, needStab, 1e-15);
        _two[c] = st.TwoPhase;
        if (!st.TwoPhase)
        {
            _label[c] = st.SingleLabel;
            if (needStab) { _stableValid[c] = true; _pStable[c] = p; _scratchZ.CopyTo(_zStable, o); }
            // keep previous K for a later two-phase restart; Wilson if none
            if (initial) Flash.WilsonK(_eos.Components, p, _tF).CopyTo(kc);
        }
        else _stableValid[c] = false;
        PhaseProperties(c, st, nt, p);
        if (initial) return;
        // derivatives of Vt by central finite differences of the flash (warm-started, tight tolerance, no stability test)
        double vMol = _vt[c] / nt;
        double dp = Math.Max(0.05, 5e-4 * p);
        double dv = (TotalVolume(c, p + dp, _scratchZ, nt, st) - TotalVolume(c, p - dp, _scratchZ, nt, st)) / (2 * dp);
        // a physical fluid is compressible: bound the estimate (protects against flash state flips inside the stencil)
        _dVtdp[c] = double.IsFinite(dv) ? Math.Clamp(dv, -_vt[c] / p * 5, -_vt[c] * 1e-7) : -_vt[c] / p;
        for (int j = 0; j < _nc; j++)
        {
            double dn = 5e-4 * nt;
            double vPlus = 0, vMinus = 0;
            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                double nj = Math.Max(nC[j], 0) + sgn * dn;
                double ntp = nt + sgn * dn;
                for (int i = 0; i < _nc; i++) _scratchY[i] = (i == j ? Math.Max(nj, 0) : Math.Max(nC[i], 0)) / ntp;
                double vv = TotalVolume(c, p, _scratchY, ntp, st);
                if (sgn < 0) vMinus = vv; else vPlus = vv;
            }
            double vb = (vPlus - vMinus) / (2 * dn);
            _vbar[o + j] = double.IsFinite(vb) ? Math.Clamp(vb, 0.05 * vMol, 20 * vMol) : vMol;
        }
    }

    private double TotalVolume(int c, double p, double[] z, double nt, CellPhaseState baseState)
    {
        double rt = CubicEos.R * _tR / p;
        if (!baseState.TwoPhase)
            return nt * _flash.SinglePhaseZ(p, z) * rt;
        _k.AsSpan(c * _nc, _nc).CopyTo(_scratchK);
        var st = _flash.Run(p, z, _scratchK, _scratchX, _scratchX2, true, false, 1e-15);
        if (!st.TwoPhase) return nt * st.Zl * rt;
        return nt * ((1 - st.VaporFraction) * st.Zl + st.VaporFraction * st.Zv) * rt;
    }

    private void PhaseProperties(int c, CellPhaseState st, double nt, double p)
    {
        int o = c * _nc;
        double rt = CubicEos.R * _tR / p;
        double swc = _kr.Swc;
        if (st.TwoPhase)
        {
            double vl = st.Zl * rt, vv = st.Zv * rt;
            double nl = (1 - st.VaporFraction) * nt, nv = st.VaporFraction * nt;
            _xiL[c] = 1 / vl; _xiV[c] = 1 / vv;
            double mwl = 0, mwv = 0;
            for (int i = 0; i < _nc; i++) { mwl += _x[o + i] * _mw[i]; mwv += _y[o + i] * _mw[i]; }
            _rhoL[c] = mwl / vl; _rhoV[c] = mwv / vv;
            _vt[c] = nl * vl + nv * vv;
            double sl = nl * vl / _vt[c];
            _sL[c] = sl * (1 - swc); _sV[c] = (1 - sl) * (1 - swc);
        }
        else
        {
            double v = st.Zl * rt;
            double mw = 0;
            for (int i = 0; i < _nc; i++) mw += _scratchZ[i] * _mw[i];
            _xiL[c] = _xiV[c] = 1 / v;
            _rhoL[c] = _rhoV[c] = mw / v;
            _vt[c] = nt * v;
            bool vap = st.SingleLabel == PhaseLabel.Vapor;
            _sL[c] = vap ? 0 : 1 - swc; _sV[c] = vap ? 1 - swc : 0;
        }
        double muL = _lbc.Viscosity(_x.AsSpan(o, _nc), _xiL[c], _tR);
        double muV = _lbc.Viscosity(_y.AsSpan(o, _nc), _xiV[c], _tR);
        _lamL[c] = _sL[c] > 0 ? _kr.Kro(_sL[c]) / muL : 0;
        _lamV[c] = _sV[c] > 0 ? _kr.Krg(_sV[c]) / muV : 0;
    }

    private CompositionalStepReport Report(double dt, int lin)
    {
        var wr = new CompositionalWellReport[_wells.Length];
        double cumO = 0;
        for (int i = 0; i < _wells.Length; i++)
        {
            var w = _wells[i];
            wr[i] = new CompositionalWellReport(w.Def.Name, w.Bhp, w.OilRate, w.GasRate, w.MolarRate, w.CumOil, w.CumGas, w.Control);
            if (w.Def.Type == CompositionalWellType.Producer) cumO += w.CumOil;
        }
        double pv = 0, pvp = 0;
        int two = 0;
        for (int c = 0; c < _n; c++) { double v = PoreVolume(c, _p[c]); pv += v; pvp += v * _p[c]; if (_two[c]) two++; }
        var z = new double[_N.Length];
        for (int c = 0; c < _n; c++)
        {
            double t = 0;
            for (int i = 0; i < _nc; i++) t += _N[c * _nc + i];
            for (int i = 0; i < _nc; i++) z[c * _nc + i] = t > 0 ? _N[c * _nc + i] / t : 0;
        }
        return new CompositionalStepReport(StepCount, TimeDays, dt, (double[])_p.Clone(), (double[])_sV.Clone(), (double[])_sL.Clone(), z, wr,
            pvp / pv, cumO, InitialOilInPlaceStb > 0 ? cumO / InitialOilInPlaceStb : 0, two, lin);
    }
}
