using OilGas.Reservoir.Simulation;

namespace OilGas.Simulation;

/// <summary>Type of a <see cref="BlackOilWell"/>.</summary>
public enum BlackOilWellType
{
    /// <summary>Producer (no cross-flow).</summary>
    Producer,
    /// <summary>Water injector.</summary>
    WaterInjector,
    /// <summary>Gas injector.</summary>
    GasInjector,
}

/// <summary>Control mode of a <see cref="BlackOilWell"/>; rate targets are surface rates.</summary>
public enum BlackOilWellControl
{
    /// <summary>Oil rate, STB/d (producers).</summary>
    OilRate,
    /// <summary>Liquid (oil + water) rate, STB/d (producers).</summary>
    LiquidRate,
    /// <summary>Total (free + solution) gas rate, Mscf/d (producers) or gas injection rate (gas injectors).</summary>
    GasRate,
    /// <summary>Water rate, STB/d (producers) or water injection rate (water injectors).</summary>
    WaterRate,
    /// <summary>Bottom-hole pressure, psia.</summary>
    Bhp,
}

/// <summary>A vertical well of the <see cref="ThreePhaseBlackOilSimulator"/> completed in layers KTop..KBottom of column (I, J).</summary>
/// <param name="Name">Well name.</param>
/// <param name="Type">Producer, water injector or gas injector.</param>
/// <param name="I">Column index i (0-based).</param>
/// <param name="J">Row index j (0-based).</param>
/// <param name="KTop">Top completed layer.</param>
/// <param name="KBottom">Bottom completed layer.</param>
/// <param name="Control">Control mode.</param>
/// <param name="TargetRate">Rate target: STB/d for oil, liquid and water rates, Mscf/d for gas rates (ignored under BHP control).</param>
/// <param name="BhpLimitPsia">BHP target (BHP control) or limit (minimum for producers, maximum for injectors), psia.</param>
/// <param name="WellboreRadiusFt">Wellbore radius, ft.</param>
/// <param name="Skin">Skin factor.</param>
public sealed record BlackOilWell(string Name, BlackOilWellType Type, int I, int J, int KTop, int KBottom, BlackOilWellControl Control,
    double TargetRate, double BhpLimitPsia, double WellboreRadiusFt = 0.25, double Skin = 0);

/// <summary>Per-well results of a <see cref="ThreePhaseBlackOilSimulator"/> step (surface units, production positive).</summary>
/// <param name="Name">Well name.</param>
/// <param name="Type">Well type.</param>
/// <param name="OilRateStbPerDay">Oil rate, STB/d.</param>
/// <param name="WaterRateStbPerDay">Water production rate, STB/d.</param>
/// <param name="GasRateMscfPerDay">Total (free + solution) gas production rate, Mscf/d.</param>
/// <param name="GasOilRatioScfPerStb">Producing GOR, scf/STB (0 without oil).</param>
/// <param name="WaterCut">Water cut, fraction.</param>
/// <param name="WaterInjectionRateStbPerDay">Water injection rate, STB/d.</param>
/// <param name="GasInjectionRateMscfPerDay">Gas injection rate, Mscf/d.</param>
/// <param name="CumulativeOilStb">Cumulative oil, STB.</param>
/// <param name="CumulativeWaterStb">Cumulative water produced, STB.</param>
/// <param name="CumulativeGasMscf">Cumulative gas produced, Mscf.</param>
/// <param name="CumulativeWaterInjectionStb">Cumulative water injected, STB.</param>
/// <param name="CumulativeGasInjectionMscf">Cumulative gas injected, Mscf.</param>
/// <param name="BhpPsia">Bottom-hole pressure, psia.</param>
/// <param name="ActiveControl">Control active in the step.</param>
public readonly record struct BlackOilWellReport(string Name, BlackOilWellType Type, double OilRateStbPerDay, double WaterRateStbPerDay,
    double GasRateMscfPerDay, double GasOilRatioScfPerStb, double WaterCut, double WaterInjectionRateStbPerDay, double GasInjectionRateMscfPerDay,
    double CumulativeOilStb, double CumulativeWaterStb, double CumulativeGasMscf, double CumulativeWaterInjectionStb,
    double CumulativeGasInjectionMscf, double BhpPsia, BlackOilWellControl ActiveControl);

/// <summary>Output of one accepted <see cref="ThreePhaseBlackOilSimulator"/> step.</summary>
/// <param name="Step">Accepted step number.</param>
/// <param name="TimeDays">Time at the end of the step, days.</param>
/// <param name="DtDays">Step size, days.</param>
/// <param name="PressurePsia">Cell pressures, psia.</param>
/// <param name="WaterSaturation">Cell water saturations.</param>
/// <param name="GasSaturation">Cell gas saturations.</param>
/// <param name="SolutionGorScfStb">Cell solution GOR, scf/STB.</param>
/// <param name="Wells">Well results.</param>
/// <param name="NewtonIterations">Newton iterations of the accepted attempt.</param>
/// <param name="LinearIterations">Linear iterations of the step (all attempts).</param>
/// <param name="FieldOilRateStbPerDay">Field oil rate, STB/d.</param>
/// <param name="FieldWaterRateStbPerDay">Field water production rate, STB/d.</param>
/// <param name="FieldGasRateMscfPerDay">Field gas production rate, Mscf/d.</param>
/// <param name="FieldGasOilRatioScfPerStb">Field producing GOR, scf/STB.</param>
/// <param name="FieldCumulativeOilStb">Field cumulative oil, STB.</param>
/// <param name="FieldCumulativeWaterStb">Field cumulative water produced, STB.</param>
/// <param name="FieldCumulativeGasMscf">Field cumulative gas produced, Mscf.</param>
/// <param name="FieldCumulativeWaterInjectionStb">Field cumulative water injected, STB.</param>
/// <param name="FieldCumulativeGasInjectionMscf">Field cumulative gas injected, Mscf.</param>
/// <param name="AveragePressurePsia">Pore-volume-weighted average pressure, psia.</param>
/// <param name="SaturatedCells">Cells in the saturated state (free gas may exist).</param>
public sealed record BlackOilStepReport(int Step, double TimeDays, double DtDays, double[] PressurePsia, double[] WaterSaturation,
    double[] GasSaturation, double[] SolutionGorScfStb, BlackOilWellReport[] Wells, int NewtonIterations, int LinearIterations,
    double FieldOilRateStbPerDay, double FieldWaterRateStbPerDay, double FieldGasRateMscfPerDay, double FieldGasOilRatioScfPerStb,
    double FieldCumulativeOilStb, double FieldCumulativeWaterStb, double FieldCumulativeGasMscf, double FieldCumulativeWaterInjectionStb,
    double FieldCumulativeGasInjectionMscf, double AveragePressurePsia, int SaturatedCells);

/// <summary>
/// Fully implicit three-phase (oil, water, gas) black-oil simulator with dissolved gas on a Cartesian grid. Component balances
/// (surface units: STB oil, STB water, Mscf gas)
/// R_o = Δ(Vp·So·bo)/Δt − Σ T·(kro·bo/μo)_up·ΔΦo + q_o,
/// R_w = Δ(Vp·Sw·bw)/Δt − Σ T·(krw·bw/μw)_up·ΔΦw + q_w,
/// R_g = Δ(Vp·(Sg·bg + So·bo·Rs))/Δt − Σ T·[(krg·bg/μg)_up·ΔΦg + (Rs·kro·bo/μo)_up·ΔΦo] + q_g
/// with b = 1/B, TPFA transmissibilities, phase-potential upstream weighting, gravity (live-oil density), and pore compressibility.
/// Primary unknowns per cell are (p, Sw, X) with variable switching: X = Sg in saturated cells (Rs = Rs,sat(p)), X = Rs in
/// undersaturated cells (Sg = 0, variable bubble point). A cell switches to undersaturated when Sg &lt; 0 and to saturated when
/// Rs &gt; Rs,sat(p). Newton-Raphson with Appleyard chopping; the Jacobian (3×3 blocks plus one BHP row/column per well) uses
/// analytical flux/well chain rules with cell-property derivatives from finite differences of the PVT/relative-permeability
/// evaluation. The first row of every cell is replaced by the true-IMPES volume balance (Bo − Rs·Bg)·R_o + Bw·R_w + Bg·R_g, which
/// suits both ILU(0) and the <see cref="CprSolver"/>. Capillary pressure is neglected.
/// </summary>
public sealed class ThreePhaseBlackOilSimulator
{
    private const double Ft3PerBbl = 5.614583;
    private const int K = 15;           // cell properties
    private const int PAo = 0, PAw = 1, PAg = 2, PMo = 3, PMw = 4, PMg = 5, PMog = 6, PInjW = 7, PInjG = 8, PGo = 9, PGw = 10, PGg = 11, PBo = 12, PBw = 13, PBg = 14;
    private readonly CartesianGrid _g;
    private readonly RockProperties _rock;
    private readonly LiveOilPvt _pvt;
    private readonly ThreePhaseRelPerm _kr;
    private readonly FullyImplicitOptions _opt;
    private readonly ILinearSolver _solver;
    private readonly int _n, _nw, _nu;
    private readonly double[] _p, _sw, _x, _pOld, _swOld, _xOld, _vpRef, _accOld;
    private readonly bool[] _sat, _satOld;
    private readonly double[] _prop, _dprop, _rs, _sg;
    private readonly int[] _f1, _f2;
    private readonly double[] _fT, _fDz;
    private readonly int[] _posD;   // per cell row (3c+a): position of column 3c
    private readonly int[] _posF;   // per face: 6 positions (rows of c1 → col 3·c2, rows of c2 → col 3·c1)
    private readonly CsrMatrix _j;
    private readonly double[] _r, _dx;
    private readonly WellState[] _wells;
    private readonly Dictionary<string, int> _wellIndex = new(StringComparer.OrdinalIgnoreCase);
    private double _dt;

    private sealed class WellState
    {
        public required BlackOilWell Def;
        public required int[] Cells;
        public required double[] Wi;
        public required int[] PosCW;  // per completion & row a: position (3c+a, well col)
        public required int[] PosWC;  // per completion: position (well row, 3c)
        public BlackOilWellControl Control;
        public double Target, Limit, Bhp, BhpOld, Gradient, RefDepth;
        public double OilRate, WaterRate, GasRate, WaterInj, GasInj;
        public double CumOil, CumWater, CumGas, CumWaterInj, CumGasInj;
        public bool OriginallyRate;
    }

    /// <summary>Create a three-phase fully implicit black-oil simulator.</summary>
    /// <param name="grid">Cartesian grid.</param>
    /// <param name="rock">Rock properties.</param>
    /// <param name="pvt">Live-oil PVT.</param>
    /// <param name="relPerm">Three-phase relative permeability.</param>
    /// <param name="wells">Wells.</param>
    /// <param name="initialPressurePsia">Pressure at <paramref name="datumDepthFt"/>; the initial state is hydrostatic (oil gradient, gas gradient above the GOC).</param>
    /// <param name="initialWaterSaturation">Initial water saturation (uniform).</param>
    /// <param name="initialSolutionGorScfStb">Initial solution GOR of the oil; capped at Rs,sat(p), so a value at or above saturation gives saturated oil. Null = saturated at the datum pressure.</param>
    /// <param name="gasOilContactDepthFt">Optional initial gas-oil contact: cells above it start with Sg = 1 − Sw (gas cap).</param>
    /// <param name="datumDepthFt">Datum depth (defaults to the grid top).</param>
    /// <param name="options">Numerical options (shared with the two-phase <see cref="FullyImplicitSimulator"/>; saturation limits apply to Sw and Sg).</param>
    /// <param name="solver">Linear solver (default <see cref="BiCgStabSolver"/> with ILU(0); <see cref="CprSolver"/> for large/heterogeneous models).</param>
    public ThreePhaseBlackOilSimulator(CartesianGrid grid, RockProperties rock, LiveOilPvt pvt, ThreePhaseRelPerm relPerm,
        IReadOnlyList<BlackOilWell> wells, double initialPressurePsia, double initialWaterSaturation, double? initialSolutionGorScfStb = null,
        double? gasOilContactDepthFt = null, double? datumDepthFt = null, FullyImplicitOptions? options = null, ILinearSolver? solver = null)
    {
        _g = grid; _rock = rock; _pvt = pvt; _kr = relPerm;
        _opt = options ?? new FullyImplicitOptions(MaxDtDays: 90, MaxSaturationUpdate: 0.15, TargetSaturationChange: 0.2, TargetPressureChangePsi: 500);
        _solver = solver ?? new BiCgStabSolver();
        _n = grid.CellCount; _nw = wells.Count; _nu = 3 * _n + _nw;
        (_solver as IBlockStructureAware)?.SetBlockStructure(3, _n);
        double[] A() => new double[_n];
        _p = A(); _sw = A(); _x = A(); _pOld = A(); _swOld = A(); _xOld = A(); _vpRef = A(); _rs = A(); _sg = A();
        _accOld = new double[3 * _n];
        _sat = new bool[_n]; _satOld = new bool[_n];
        _prop = new double[_n * K]; _dprop = new double[_n * K * 3];
        foreach (var w in wells) Validate(w, grid);

        // hydrostatic initialization
        double datum = datumDepthFt ?? grid.TopDepthFt;
        double rsInit = initialSolutionGorScfStb ?? pvt.SaturatedRs(initialPressurePsia);
        double goc = gasOilContactDepthFt ?? double.NegativeInfinity;
        double OilGrad(double p) { double rs = Math.Min(rsInit, pvt.SaturatedRs(p)); return pvt.OilDensity(p, rs) / 144.0; }
        double PressureAt(double depth)
        {
            // the datum is taken in the oil zone: oil gradient from the datum down/up to the cell or to the GOC, gas gradient above the GOC
            const int m = 20;
            double p = initialPressurePsia;
            double zOil = depth >= goc ? depth : goc;
            double h = (zOil - datum) / m;
            for (int s = 0; s < m; s++) p += OilGrad(p) * h;
            if (depth < goc)
            {
                h = (depth - goc) / m;
                for (int s = 0; s < m; s++) p += pvt.GasDensity(p) / 144.0 * h;
            }
            return p;
        }
        for (int c = 0; c < _n; c++)
        {
            double p = PressureAt(grid.Depth[c]);
            _p[c] = p;
            _sw[c] = initialWaterSaturation;
            _vpRef[c] = grid.BulkVolume(c) * rock.Porosity[c] / Ft3PerBbl;
            double rsSat = pvt.SaturatedRs(p);
            if (grid.Depth[c] < goc) { _sat[c] = true; _x[c] = Math.Max(0, 1 - initialWaterSaturation); }
            else if (rsInit >= rsSat - 1e-9 || 1 - initialWaterSaturation < 1e-6) { _sat[c] = true; _x[c] = 0; }
            else { _sat[c] = false; _x[c] = rsInit / 1000.0; }
        }

        // connections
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

        // sparsity: the three rows of a cell share one column set
        var rows = new HashSet<int>[_nu];
        for (int r = 0; r < _nu; r++) rows[r] = [];
        void Couple(int c, int d) { for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++) rows[3 * c + a].Add(3 * d + b); }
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
                for (int a = 0; a < 3; a++) { rows[3 * c + a].Add(3 * _n + w); rows[3 * _n + w].Add(3 * c + a); }
            }
            wellCells[w] = cells; wellWi[w] = wi;
        }
        _j = SparsePattern.FromRows(_nu, rows);
        _r = new double[_nu]; _dx = new double[_nu];
        _posD = new int[3 * _n];
        for (int c = 0; c < _n; c++) for (int a = 0; a < 3; a++) _posD[3 * c + a] = _j.Find(3 * c + a, 3 * c);
        _posF = new int[6 * _f1.Length];
        for (int f = 0; f < _f1.Length; f++)
            for (int a = 0; a < 3; a++)
            {
                _posF[6 * f + a] = _j.Find(3 * _f1[f] + a, 3 * _f2[f]);
                _posF[6 * f + 3 + a] = _j.Find(3 * _f2[f] + a, 3 * _f1[f]);
            }
        _wells = new WellState[_nw];
        for (int w = 0; w < _nw; w++)
        {
            var def = wells[w];
            var cells = wellCells[w];
            var pcw = new int[3 * cells.Length]; var pwc = new int[cells.Length];
            for (int m = 0; m < cells.Length; m++)
            {
                for (int a = 0; a < 3; a++) pcw[3 * m + a] = _j.Find(3 * cells[m] + a, 3 * _n + w);
                pwc[m] = _j.Find(3 * _n + w, 3 * cells[m]);
            }
            double p0 = _p[cells[0]];
            var ws = new WellState
            {
                Def = def, Cells = cells, Wi = wellWi[w], PosCW = pcw, PosWC = pwc, Control = def.Control, Target = def.TargetRate,
                Limit = def.BhpLimitPsia, RefDepth = grid.Depth[cells[0]], OriginallyRate = def.Control != BlackOilWellControl.Bhp,
            };
            ws.Bhp = def.Control == BlackOilWellControl.Bhp ? def.BhpLimitPsia : (def.Type == BlackOilWellType.Producer ? p0 - 100 : p0 + 100);
            _wells[w] = ws;
            _wellIndex[def.Name] = w;
        }
        _dt = _opt.InitialDtDays;
        ComputeProperties();
    }

    private static void Validate(BlackOilWell w, CartesianGrid g)
    {
        if (w.I < 0 || w.I >= g.Nx || w.J < 0 || w.J >= g.Ny || w.KTop < 0 || w.KBottom >= g.Nz || w.KTop > w.KBottom)
            throw new ArgumentException($"Well {w.Name} is outside the grid.");
        bool ok = w.Type switch
        {
            BlackOilWellType.WaterInjector => w.Control is BlackOilWellControl.WaterRate or BlackOilWellControl.Bhp,
            BlackOilWellType.GasInjector => w.Control is BlackOilWellControl.GasRate or BlackOilWellControl.Bhp,
            _ => true,
        };
        if (!ok) throw new ArgumentException($"Injector {w.Name} must be controlled by its injected-phase rate or by BHP.");
    }

    /// <summary>Grid.</summary>
    public CartesianGrid Grid => _g;
    /// <summary>PVT in use.</summary>
    public LiveOilPvt Pvt => _pvt;
    /// <summary>Current simulation time, days.</summary>
    public double TimeDays { get; private set; }
    /// <summary>Accepted steps.</summary>
    public int StepCount { get; private set; }
    /// <summary>Linear solver in use.</summary>
    public ILinearSolver Solver => _solver;
    /// <summary>Number of unknowns (3 per cell + 1 per well).</summary>
    public int UnknownCount => _nu;
    /// <summary>Non-zeros of the Jacobian.</summary>
    public int JacobianNonZeros => _j.NonZeros;
    /// <summary>Total Newton iterations (accepted and rejected attempts).</summary>
    public long TotalNewtonIterations { get; private set; }
    /// <summary>Total linear iterations.</summary>
    public long TotalLinearIterations { get; private set; }
    /// <summary>Total time-step chops.</summary>
    public int TotalChops { get; private set; }
    /// <summary>Total primary-variable switches (saturated ↔ undersaturated).</summary>
    public long TotalVariableSwitches { get; private set; }
    /// <summary>Statistics of every accepted step.</summary>
    public List<StepStatistics> Statistics { get; } = [];
    /// <summary>Well names in definition order.</summary>
    public IEnumerable<string> WellNames => _wells.Select(w => w.Def.Name);
    /// <summary>Current cell pressures, psia.</summary>
    public ReadOnlySpan<double> Pressure => _p;
    /// <summary>Current cell water saturations.</summary>
    public ReadOnlySpan<double> WaterSaturation => _sw;
    /// <summary>Current cell gas saturations.</summary>
    public ReadOnlySpan<double> GasSaturation => _sg;

    /// <summary>Current solution GOR of a cell, scf/STB.</summary>
    public double SolutionGor(int cell) => _rs[cell] * 1000;
    /// <summary>True when a cell is in the saturated state (primary variable Sg).</summary>
    public bool IsSaturated(int cell) => _sat[cell];

    private double PoreVolume(int c, double p) => _vpRef[c] * (1 + _rock.CompressibilityPerPsi * (p - _rock.ReferencePressurePsi));

    /// <summary>Oil in place, STB.</summary>
    public double OilInPlaceStb { get { double s = 0; for (int c = 0; c < _n; c++) s += _prop[c * K + PAo]; return s; } }
    /// <summary>Water in place, STB.</summary>
    public double WaterInPlaceStb { get { double s = 0; for (int c = 0; c < _n; c++) s += _prop[c * K + PAw]; return s; } }
    /// <summary>Gas in place (free + dissolved), Mscf.</summary>
    public double GasInPlaceMscf { get { double s = 0; for (int c = 0; c < _n; c++) s += _prop[c * K + PAg]; return s; } }
    /// <summary>Free gas in place, Mscf.</summary>
    public double FreeGasInPlaceMscf { get { double s = 0; for (int c = 0; c < _n; c++) s += PoreVolume(c, _p[c]) * _sg[c] * _prop[c * K + PBg]; return s; } }
    /// <summary>Total pore volume at current pressure, rb.</summary>
    public double PoreVolumeRb { get { double s = 0; for (int c = 0; c < _n; c++) s += PoreVolume(c, _p[c]); return s; } }
    /// <summary>Pore-volume-weighted average pressure, psia.</summary>
    public double AveragePressurePsia { get { double s = 0, v = 0; for (int c = 0; c < _n; c++) { double vp = PoreVolume(c, _p[c]); s += vp * _p[c]; v += vp; } return s / v; } }

    /// <summary>Change a well's control and target (rate in STB/d or Mscf/d; BHP in psia) for the next steps.</summary>
    public void SetWellControl(string wellName, BlackOilWellControl control, double target)
    {
        var w = _wells[_wellIndex[wellName]];
        w.Control = control;
        w.OriginallyRate = control != BlackOilWellControl.Bhp;
        if (control == BlackOilWellControl.Bhp) { w.Limit = target; w.Bhp = target; }
        else w.Target = target;
    }

    /// <summary>Change the BHP limit (minimum for producers, maximum for injectors) used under rate control.</summary>
    public void SetWellBhpLimit(string wellName, double bhpLimitPsia) => _wells[_wellIndex[wellName]].Limit = bhpLimitPsia;

    /// <summary>Run until <paramref name="endTimeDays"/>, returning reports every <paramref name="reportIntervalDays"/> (0 = every step).</summary>
    public IReadOnlyList<BlackOilStepReport> Run(double endTimeDays, double reportIntervalDays = 0, Action<BlackOilStepReport>? onStep = null)
    {
        var list = new List<BlackOilStepReport>();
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

    /// <summary>Advance one adaptive time step, not exceeding <paramref name="maxDtDays"/>.</summary>
    public BlackOilStepReport Step(double maxDtDays = double.MaxValue)
    {
        Array.Copy(_p, _pOld, _n); Array.Copy(_sw, _swOld, _n); Array.Copy(_x, _xOld, _n); Array.Copy(_sat, _satOld, _n);
        foreach (var w in _wells) w.BhpOld = w.Bhp;
        var ctrl = _wells.Select(w => w.Control).ToArray();
        ComputeProperties();
        for (int c = 0; c < _n; c++) for (int a = 0; a < 3; a++) _accOld[3 * c + a] = _prop[c * K + a];
        UpdateWellGradients();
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
                Array.Copy(_pOld, _p, _n); Array.Copy(_swOld, _sw, _n); Array.Copy(_xOld, _x, _n); Array.Copy(_satOld, _sat, _n);
                for (int i = 0; i < _nw; i++) { _wells[i].Bhp = _wells[i].BhpOld; _wells[i].Control = ctrl[i]; }
                _dt = Math.Max(_opt.MinDtDays, dt * _opt.ChopFactor);
                continue;
            }
            TimeDays += dt;
            StepCount++;
            double dS = 0, dP = 0;
            for (int c = 0; c < _n; c++)
            {
                double sgOld = _satOld[c] ? _xOld[c] : 0;
                dS = Math.Max(dS, Math.Max(Math.Abs(_sw[c] - _swOld[c]), Math.Abs(_sg[c] - sgOld)));
                dP = Math.Max(dP, Math.Abs(_p[c] - _pOld[c]));
            }
            double f = Math.Min((double)_opt.TargetNewtonIterations / Math.Max(1, newtonIts),
                Math.Min(_opt.TargetSaturationChange / Math.Max(dS, 1e-9), _opt.TargetPressureChangePsi / Math.Max(dP, 1e-9)));
            double next = dt * Math.Clamp(f, 0.25, _opt.MaxDtGrowth);
            _dt = Math.Min(_opt.MaxDtDays, clipped ? Math.Max(next, natural) : next);
            Statistics.Add(new StepStatistics(StepCount, TimeDays, dt, newtonIts, linTotal, chops, ok));
            TotalLinearIterations += linTotal;
            return Report(dt, newtonIts, linTotal);
        }
    }

    private void UpdateWellGradients()
    {
        foreach (var w in _wells)
        {
            double num = 0, den = 0;
            foreach (int c in w.Cells)
            {
                double p = _p[c], rs = _rs[c] * 1000;
                if (w.Def.Type == BlackOilWellType.Producer)
                {
                    // mobility-weighted mixture density of the produced fluids
                    double lo = _prop[c * K + PMo] / Math.Max(_prop[c * K + PBo], 1e-12), lw = _prop[c * K + PMw] / Math.Max(_prop[c * K + PBw], 1e-12);
                    double lg = _prop[c * K + PMg] / Math.Max(_prop[c * K + PBg], 1e-12);
                    num += lo * _pvt.OilDensity(p, rs) + lw * _pvt.WaterDensity(p) + lg * _pvt.GasDensity(p);
                    den += lo + lw + lg;
                }
                else
                {
                    num += w.Def.Type == BlackOilWellType.WaterInjector ? _pvt.WaterDensity(p) : _pvt.GasDensity(p);
                    den += 1;
                }
            }
            w.Gradient = den > 0 ? num / den / 144.0 : _pvt.OilDensity(_p[w.Cells[0]], _rs[w.Cells[0]] * 1000) / 144.0;
        }
    }

    private BlackOilStepReport Report(double dt, int newton, int lin)
    {
        var wr = new BlackOilWellReport[_nw];
        double fo = 0, fw = 0, fg = 0, co = 0, cw = 0, cg = 0, cwi = 0, cgi = 0;
        for (int i = 0; i < _nw; i++)
        {
            var w = _wells[i];
            w.CumOil += w.OilRate * dt; w.CumWater += w.WaterRate * dt; w.CumGas += w.GasRate * dt;
            w.CumWaterInj += w.WaterInj * dt; w.CumGasInj += w.GasInj * dt;
            double liq = w.OilRate + w.WaterRate;
            wr[i] = new BlackOilWellReport(w.Def.Name, w.Def.Type, w.OilRate, w.WaterRate, w.GasRate, w.OilRate > 1e-12 ? w.GasRate * 1000 / w.OilRate : 0,
                liq > 0 ? w.WaterRate / liq : 0, w.WaterInj, w.GasInj, w.CumOil, w.CumWater, w.CumGas, w.CumWaterInj, w.CumGasInj, w.Bhp, w.Control);
            fo += w.OilRate; fw += w.WaterRate; fg += w.GasRate;
            co += w.CumOil; cw += w.CumWater; cg += w.CumGas; cwi += w.CumWaterInj; cgi += w.CumGasInj;
        }
        int sat = 0; foreach (var s in _sat) if (s) sat++;
        return new BlackOilStepReport(StepCount, TimeDays, dt, (double[])_p.Clone(), (double[])_sw.Clone(), (double[])_sg.Clone(),
            _rs.Select(r => r * 1000).ToArray(), wr, newton, lin, fo, fw, fg, fo > 1e-12 ? fg * 1000 / fo : 0, co, cw, cg, cwi, cgi,
            AveragePressurePsia, sat);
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
            double sum = 0; foreach (var v in _r) sum += v;
            if (!double.IsFinite(sum)) return false;
            if (Converged(dt))
            {
                if (switches >= 2 * _nw + 2 || !SwitchControls()) return true;
                switches++;
                ComputeProperties();
                Assemble(dt);
            }
            if (it == _opt.MaxNewtonIterations) break;
            // true-IMPES decoupled right-hand side (matches the row combination applied to the Jacobian), negated
            for (int c = 0; c < _n; c++)
            {
                Weights(c, out double wo, out double ww, out double wg);
                _r[3 * c] = wo * _r[3 * c] + ww * _r[3 * c + 1] + wg * _r[3 * c + 2];
            }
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

    private void Weights(int c, out double wo, out double ww, out double wg)
    {
        int o = c * K;
        double bgInv = 1 / _prop[o + PBg];
        wo = 1 / _prop[o + PBo] - _rs[c] * bgInv;
        ww = 1 / _prop[o + PBw];
        wg = bgInv;
    }

    private bool SwitchControls()
    {
        bool any = false;
        foreach (var w in _wells)
        {
            if (!w.OriginallyRate) continue;
            bool prod = w.Def.Type == BlackOilWellType.Producer;
            if (w.Control != BlackOilWellControl.Bhp)
            {
                bool violate = prod ? w.Bhp < w.Limit : w.Bhp > w.Limit;
                if (violate) { w.Control = BlackOilWellControl.Bhp; w.Bhp = w.Limit; any = true; }
            }
            else
            {
                var target = w.Def.Control;
                double rate = RateOf(w, target);
                if (rate > w.Target * (1 + 1e-4)) { w.Control = target; any = true; }
            }
        }
        return any;
    }

    private static double RateOf(WellState w, BlackOilWellControl control) => w.Def.Type switch
    {
        BlackOilWellType.WaterInjector => w.WaterInj,
        BlackOilWellType.GasInjector => w.GasInj,
        _ => control switch
        {
            BlackOilWellControl.OilRate => w.OilRate,
            BlackOilWellControl.LiquidRate => w.OilRate + w.WaterRate,
            BlackOilWellControl.GasRate => w.GasRate,
            BlackOilWellControl.WaterRate => w.WaterRate,
            _ => 0,
        },
    };

    private bool Converged(double dt)
    {
        double cnv = 0, mb0 = 0, mb1 = 0, mb2 = 0, s0 = 0, s1 = 0, s2 = 0;
        for (int c = 0; c < _n; c++)
        {
            int o = c * K;
            double vp = PoreVolume(c, _p[c]);
            double so = vp * _prop[o + PBo], sw = vp * _prop[o + PBw], sg = vp * _prop[o + PBg];
            cnv = Math.Max(cnv, Math.Abs(_r[3 * c]) * dt / so);
            cnv = Math.Max(cnv, Math.Abs(_r[3 * c + 1]) * dt / sw);
            cnv = Math.Max(cnv, Math.Abs(_r[3 * c + 2]) * dt / sg);
            mb0 += _r[3 * c]; mb1 += _r[3 * c + 1]; mb2 += _r[3 * c + 2]; s0 += so; s1 += sw; s2 += sg;
        }
        if (!double.IsFinite(cnv)) return false;
        double mb = Math.Max(Math.Abs(mb0) * dt / s0, Math.Max(Math.Abs(mb1) * dt / s1, Math.Abs(mb2) * dt / s2));
        double wellErr = 0;
        for (int w = 0; w < _nw; w++)
        {
            var ws = _wells[w];
            double scale = ws.Control == BlackOilWellControl.Bhp ? 1.0 : Math.Max(1.0, Math.Abs(ws.Target));
            wellErr = Math.Max(wellErr, Math.Abs(_r[3 * _n + w]) / scale);
        }
        return cnv < _opt.ResidualTolerance && mb < _opt.ResidualTolerance * 1e-2 && wellErr < 1e-6;
    }

    private void ApplyUpdate()
    {
        double maxDs = _opt.MaxSaturationUpdate;
        for (int c = 0; c < _n; c++)
        {
            double dp = Math.Clamp(_dx[3 * c], -_opt.MaxPressureUpdatePsi, _opt.MaxPressureUpdatePsi);
            double dsw = _dx[3 * c + 1], dxx = _dx[3 * c + 2];
            if (!double.IsFinite(dp)) dp = 0;
            if (!double.IsFinite(dsw)) dsw = 0;
            if (!double.IsFinite(dxx)) dxx = 0;
            // Appleyard: scale the saturation update so no saturation changes by more than maxDs
            double big = Math.Abs(dsw);
            if (_sat[c]) big = Math.Max(big, Math.Max(Math.Abs(dxx), Math.Abs(dsw + dxx)));
            if (big > maxDs) { double s = maxDs / big; dsw *= s; if (_sat[c]) dxx *= s; }
            if (!_sat[c])
            {
                double lim = Math.Max(0.2 * Math.Abs(_x[c]), 0.02);
                dxx = Math.Clamp(dxx, -lim, lim);
            }
            double p = Math.Max(14.7, _p[c] + dp);
            double sw = Math.Clamp(_sw[c] + dsw, 0, 1);
            _p[c] = p; _sw[c] = sw;
            if (_sat[c])
            {
                double sg = _x[c] + dxx;
                if (sg < 0 && 1 - sw > 1e-6)
                {
                    // gas disappears: undersaturated oil at the saturation Rs of the current pressure
                    _sat[c] = false; _x[c] = _pvt.SaturatedRs(p) / 1000.0; TotalVariableSwitches++;
                }
                else _x[c] = Math.Clamp(sg, 0, 1 - sw);
            }
            else
            {
                double rs = Math.Max(0, _x[c] + dxx);
                double rsSat = _pvt.SaturatedRs(p) / 1000.0;
                if (rs > rsSat || 1 - sw <= 1e-6)
                {
                    // oil reaches its bubble point: free gas appears
                    _sat[c] = true; _x[c] = 0; TotalVariableSwitches++;
                }
                else _x[c] = rs;
            }
        }
        for (int w = 0; w < _nw; w++)
        {
            double db = Math.Clamp(_dx[3 * _n + w], -_opt.MaxPressureUpdatePsi, _opt.MaxPressureUpdatePsi);
            if (double.IsFinite(db)) _wells[w].Bhp = Math.Max(14.7, _wells[w].Bhp + db);
        }
    }

    private void Evaluate(int c, double p, double sw, double x, bool sat, Span<double> o)
    {
        double sg, rsScf;
        if (sat) { sg = x; rsScf = _pvt.SaturatedRs(p); }
        else { sg = 0; rsScf = x * 1000; }
        double rs = rsScf / 1000; // Mscf/STB
        double so = 1 - sw - sg;
        double vp = PoreVolume(c, p);
        double bo = 1 / _pvt.OilFvf(p, rsScf), bw = 1 / _pvt.WaterFvf(p), bg = 1 / _pvt.GasFvf(p);
        double muo = _pvt.OilViscosity(p, rsScf), mug = _pvt.GasViscosity(p), muw = _pvt.MuW;
        double krw = _kr.Krw(sw), krg = _kr.Krg(sg), kro = _kr.Kro(sw, sg);
        o[PAo] = vp * so * bo;
        o[PAw] = vp * sw * bw;
        o[PAg] = vp * (sg * bg + so * bo * rs);
        o[PMo] = kro * bo / muo;
        o[PMw] = krw * bw / muw;
        o[PMg] = krg * bg / mug;
        o[PMog] = rs * o[PMo];
        double lt = kro / muo + krw / muw + krg / mug;
        o[PInjW] = lt * bw;
        o[PInjG] = lt * bg;
        o[PGo] = (_pvt.OilDensitySc + rsScf * _pvt.GasDensitySc / Ft3PerBbl) * bo / 144.0;
        o[PGw] = _pvt.WaterDensitySc * bw / 144.0;
        o[PGg] = _pvt.GasDensitySc * 1000 * bg / Ft3PerBbl / 144.0;
        o[PBo] = bo; o[PBw] = bw; o[PBg] = bg;
    }

    private void ComputeProperties()
    {
        Span<double> b0 = stackalloc double[K];
        Span<double> b1 = stackalloc double[K];
        for (int c = 0; c < _n; c++)
        {
            double p = _p[c], sw = _sw[c], x = _x[c];
            bool sat = _sat[c];
            Evaluate(c, p, sw, x, sat, b0);
            b0.CopyTo(_prop.AsSpan(c * K, K));
            _sg[c] = sat ? x : 0;
            _rs[c] = sat ? _pvt.SaturatedRs(p) / 1000 : x;
            // forward differences in (p, Sw, X); the step direction keeps saturations inside [0, 1]
            for (int j = 0; j < 3; j++)
            {
                double h = j == 0 ? 1e-3 : 1e-7;
                if (j == 1 && sw + h > 1) h = -h;
                if (j == 2 && sat && x + h + sw > 1) h = -h;
                Evaluate(c, p + (j == 0 ? h : 0), sw + (j == 1 ? h : 0), x + (j == 2 ? h : 0), sat, b1);
                int baseIdx = c * K * 3;
                for (int k = 0; k < K; k++) _dprop[baseIdx + k * 3 + j] = (b1[k] - b0[k]) / h;
            }
        }
    }

    private double D(int c, int prop, int j) => _dprop[(c * K + prop) * 3 + j];

    private void Assemble(double dt)
    {
        var v = _j.Values;
        Array.Clear(v);
        Array.Clear(_r);
        // accumulation
        for (int c = 0; c < _n; c++)
            for (int a = 0; a < 3; a++)
            {
                _r[3 * c + a] = (_prop[c * K + a] - _accOld[3 * c + a]) / dt;
                int pos = _posD[3 * c + a];
                for (int j = 0; j < 3; j++) v[pos + j] += D(c, a, j) / dt;
            }
        // fluxes: (component row, mobility property, potential phase gravity property)
        Span<double> dF1 = stackalloc double[3];
        Span<double> dF2 = stackalloc double[3];
        for (int f = 0; f < _f1.Length; f++)
        {
            int c1 = _f1[f], c2 = _f2[f];
            double t = _fT[f], dz = _fDz[f];
            if (t == 0) continue;
            for (int flow = 0; flow < 4; flow++)
            {
                int comp = flow switch { 0 => 0, 1 => 1, _ => 2 };
                int mob = flow switch { 0 => PMo, 1 => PMw, 2 => PMg, _ => PMog };
                int grav = flow switch { 0 => PGo, 1 => PGw, 2 => PGg, _ => PGo };
                double g1 = _prop[c1 * K + grav], g2 = _prop[c2 * K + grav];
                double dphi = _p[c2] - _p[c1] - 0.5 * (g1 + g2) * dz;
                int up = dphi >= 0 ? c2 : c1;
                double mu = _prop[up * K + mob];
                if (mu == 0 && D(up, mob, 0) == 0 && D(up, mob, 1) == 0 && D(up, mob, 2) == 0) continue;
                double flux = t * mu * dphi; // into c1
                for (int j = 0; j < 3; j++)
                {
                    double dphi1 = (j == 0 ? -1 : 0) - 0.5 * D(c1, grav, j) * dz;
                    double dphi2 = (j == 0 ? 1 : 0) - 0.5 * D(c2, grav, j) * dz;
                    dF1[j] = t * (mu * dphi1 + (up == c1 ? D(c1, mob, j) * dphi : 0));
                    dF2[j] = t * (mu * dphi2 + (up == c2 ? D(c2, mob, j) * dphi : 0));
                }
                _r[3 * c1 + comp] -= flux;
                _r[3 * c2 + comp] += flux;
                int d1 = _posD[3 * c1 + comp], d2 = _posD[3 * c2 + comp];
                int o12 = _posF[6 * f + comp], o21 = _posF[6 * f + 3 + comp];
                for (int j = 0; j < 3; j++)
                {
                    v[d1 + j] -= dF1[j];
                    v[o12 + j] -= dF2[j];
                    v[d2 + j] += dF2[j];
                    v[o21 + j] += dF1[j];
                }
            }
        }
        // wells
        Span<double> dRate = stackalloc double[3];
        for (int wi = 0; wi < _nw; wi++)
        {
            var w = _wells[wi];
            int row = 3 * _n + wi;
            int wd = _j.DiagonalIndex[row];
            var type = w.Def.Type;
            bool rateCtl = w.Control != BlackOilWellControl.Bhp;
            double rateSum = 0, dRateDb = 0;
            double oil = 0, wat = 0, gas = 0, inj = 0;
            for (int m = 0; m < w.Cells.Length; m++)
            {
                int c = w.Cells[m];
                double wix = w.Wi[m];
                double head = w.Gradient * (_g.Depth[c] - w.RefDepth);
                if (type == BlackOilWellType.Producer)
                {
                    double dd = _p[c] - (w.Bhp + head);
                    if (dd <= 0) continue;
                    // phase rates: oil, water, gas (free + solution)
                    dRate.Clear();
                    for (int a = 0; a < 3; a++)
                    {
                        double M = a switch { 0 => _prop[c * K + PMo], 1 => _prop[c * K + PMw], _ => _prop[c * K + PMg] + _prop[c * K + PMog] };
                        double q = wix * M * dd;
                        if (a == 0) oil += q; else if (a == 1) wat += q; else gas += q;
                        _r[3 * c + a] += q;
                        int pos = _posD[3 * c + a];
                        double rw = RateWeight(w.Control, a);
                        for (int j = 0; j < 3; j++)
                        {
                            double dM = a switch { 0 => D(c, PMo, j), 1 => D(c, PMw, j), _ => D(c, PMg, j) + D(c, PMog, j) };
                            double dq = wix * (dM * dd + (j == 0 ? M : 0));
                            v[pos + j] += dq;
                            dRate[j] += rw * dq;
                        }
                        v[w.PosCW[3 * m + a]] += -wix * M;
                        if (rateCtl) { rateSum += rw * q; dRateDb += -rw * wix * M; }
                    }
                    if (rateCtl) for (int j = 0; j < 3; j++) v[w.PosWC[m] + j] += dRate[j];
                }
                else
                {
                    double dd = w.Bhp + head - _p[c];
                    if (dd <= 0) continue;
                    int a = type == BlackOilWellType.WaterInjector ? 1 : 2;
                    int prop = a == 1 ? PInjW : PInjG;
                    double M = _prop[c * K + prop];
                    double q = wix * M * dd;
                    inj += q;
                    _r[3 * c + a] -= q;
                    int pos = _posD[3 * c + a];
                    for (int j = 0; j < 3; j++)
                    {
                        double dq = wix * (D(c, prop, j) * dd + (j == 0 ? -M : 0));
                        v[pos + j] -= dq;
                        if (rateCtl) v[w.PosWC[m] + j] += dq;
                    }
                    v[w.PosCW[3 * m + a]] -= wix * M;
                    if (rateCtl) { rateSum += q; dRateDb += wix * M; }
                }
            }
            w.OilRate = oil; w.WaterRate = wat; w.GasRate = gas;
            w.WaterInj = type == BlackOilWellType.WaterInjector ? inj : 0;
            w.GasInj = type == BlackOilWellType.GasInjector ? inj : 0;
            if (!rateCtl)
            {
                _r[row] = w.Bhp - w.Limit;
                v[wd] = 1;
            }
            else
            {
                _r[row] = rateSum - w.Target;
                double eps = 0;
                for (int m = 0; m < w.Cells.Length; m++) eps += w.Wi[m] * Math.Max(_prop[w.Cells[m] * K + PInjW], 1e-3);
                v[wd] = Math.Abs(dRateDb) > 1e-12 * eps ? dRateDb : (type == BlackOilWellType.Producer ? -1 : 1) * 1e-6 * eps;
            }
        }
        // true-IMPES decoupling: row 0 ← (Bo − Rs·Bg)·oil + Bw·water + Bg·gas (reservoir-volume balance)
        var rp = _j.RowPtr;
        for (int c = 0; c < _n; c++)
        {
            Weights(c, out double wo, out double ww, out double wg);
            int r0 = rp[3 * c], r1 = rp[3 * c + 1], r2 = rp[3 * c + 2], len = r1 - r0;
            for (int k = 0; k < len; k++) v[r0 + k] = wo * v[r0 + k] + ww * v[r1 + k] + wg * v[r2 + k];
        }
    }

    private static double RateWeight(BlackOilWellControl control, int phase) => control switch
    {
        BlackOilWellControl.OilRate => phase == 0 ? 1 : 0,
        BlackOilWellControl.LiquidRate => phase <= 1 ? 1 : 0,
        BlackOilWellControl.GasRate => phase == 2 ? 1 : 0,
        BlackOilWellControl.WaterRate => phase == 1 ? 1 : 0,
        _ => 0,
    };
}
