using OilGas.Thermo;

namespace OilGas.Simulation;

/// <summary>
/// Lohrenz-Bray-Clark (1964) phase viscosity with the Stiel-Thodos (1961) dilute-gas term and Herning-Zipperer mixing.
/// Critical volumes are estimated from Vc = Zc·R·Tc/Pc with Zc = 0.2905 − 0.085·ω (Pitzer) unless supplied.
/// </summary>
public sealed class LbcViscosity
{
    private readonly int _n;
    private readonly double[] _tcK, _pcAtm, _mw, _sqrtMw, _vc, _xiI;

    /// <summary>Create the correlation for a component slate.</summary>
    /// <param name="components">Components.</param>
    /// <param name="criticalVolumesFt3PerLbmol">Optional critical volumes, ft³/lbmol.</param>
    public LbcViscosity(IReadOnlyList<Component> components, double[]? criticalVolumesFt3PerLbmol = null)
    {
        _n = components.Count;
        _tcK = new double[_n]; _pcAtm = new double[_n]; _mw = new double[_n]; _sqrtMw = new double[_n]; _vc = new double[_n]; _xiI = new double[_n];
        for (int i = 0; i < _n; i++)
        {
            var c = components[i];
            _tcK[i] = c.CriticalTemperatureR / 1.8;
            _pcAtm[i] = c.CriticalPressurePsia / 14.69595;
            _mw[i] = c.MolarMass;
            _sqrtMw[i] = Math.Sqrt(c.MolarMass);
            _vc[i] = criticalVolumesFt3PerLbmol?[i] ?? (0.2905 - 0.085 * c.AcentricFactor) * CubicEos.R * c.CriticalTemperatureR / c.CriticalPressurePsia;
            _xiI[i] = Math.Pow(_tcK[i], 1.0 / 6) / (_sqrtMw[i] * Math.Pow(_pcAtm[i], 2.0 / 3));
        }
    }

    /// <summary>Critical volumes used, ft³/lbmol.</summary>
    public ReadOnlySpan<double> CriticalVolumes => _vc;

    /// <summary>Phase viscosity, cP.</summary>
    /// <param name="x">Phase mole fractions.</param>
    /// <param name="molarDensityLbmolFt3">Phase molar density, lbmol/ft³.</param>
    /// <param name="temperatureR">Temperature, °R.</param>
    public double Viscosity(ReadOnlySpan<double> x, double molarDensityLbmolFt3, double temperatureR)
    {
        double tK = temperatureR / 1.8;
        double num = 0, den = 0, tc = 0, pc = 0, mw = 0, vc = 0;
        for (int i = 0; i < _n; i++)
        {
            double xi = x[i];
            if (xi <= 0) continue;
            double tr = tK / _tcK[i];
            double mu = tr <= 1.5 ? 34e-5 * Math.Pow(tr, 0.94) / _xiI[i] : 17.78e-5 * Math.Pow(4.58 * tr - 1.67, 0.625) / _xiI[i];
            num += xi * mu * _sqrtMw[i]; den += xi * _sqrtMw[i];
            tc += xi * _tcK[i]; pc += xi * _pcAtm[i]; mw += xi * _mw[i]; vc += xi * _vc[i];
        }
        double muStar = den > 0 ? num / den : 0.01;
        double xiM = Math.Pow(tc, 1.0 / 6) / (Math.Sqrt(mw) * Math.Pow(pc, 2.0 / 3));
        double rr = molarDensityLbmolFt3 * vc;
        double poly = 0.1023 + rr * (0.023364 + rr * (0.058533 + rr * (-0.040758 + rr * 0.0093324)));
        double p4 = poly * poly; p4 *= p4;
        return muStar + (p4 - 1e-4) / xiM;
    }
}

/// <summary>Gas-oil relative permeability (Corey) with immobile connate water for the compositional simulator.</summary>
/// <param name="Swc">Connate (immobile) water saturation.</param>
/// <param name="Sorg">Residual oil saturation to gas.</param>
/// <param name="Sgc">Critical gas saturation.</param>
/// <param name="KroMax">End-point oil relative permeability.</param>
/// <param name="KrgMax">End-point gas relative permeability.</param>
/// <param name="No">Oil Corey exponent.</param>
/// <param name="Ng">Gas Corey exponent.</param>
public sealed record GasOilRelPerm(double Swc = 0.2, double Sorg = 0.1, double Sgc = 0.0, double KroMax = 0.8, double KrgMax = 0.9, double No = 2, double Ng = 2)
{
    private double Span => 1 - Swc - Sorg - Sgc;

    /// <summary>Oil relative permeability at oil saturation (fraction of total pore volume).</summary>
    public double Kro(double so) => KroMax * Math.Pow(Math.Clamp((so - Sorg) / (1 - Swc - Sorg), 0, 1), No);

    /// <summary>Gas relative permeability at gas saturation (fraction of total pore volume).</summary>
    public double Krg(double sg) => KrgMax * Math.Pow(Math.Clamp((sg - Sgc) / Span, 0, 1), Ng);
}

/// <summary>Converged phase split of one cell.</summary>
internal struct CellPhaseState
{
    public bool TwoPhase;
    public double VaporFraction;
    public double Zl, Zv;
    public PhaseLabel SingleLabel;
}

/// <summary>
/// Allocation-light two-phase PT flash for simulators: successive substitution on ln K warm-started from the previous K-values of
/// the cell (with Rachford-Rice negative flash), falling back to the Michelsen stability test of <see cref="Flash"/> only when a cell is,
/// or becomes, single phase.
/// </summary>
internal sealed class CellFlash
{
    private readonly CubicEos _eos;
    private readonly int _n;
    private readonly double _tR, _tF;
    private readonly double[] _lnPhiL, _lnPhiV, _lnK, _r, _rPrev, _zn;

    public CellFlash(CubicEos eos, double temperatureF)
    {
        _eos = eos; _n = eos.Count; _tF = temperatureF; _tR = temperatureF + 459.67;
        _lnPhiL = new double[_n]; _lnPhiV = new double[_n]; _lnK = new double[_n]; _r = new double[_n]; _rPrev = new double[_n]; _zn = new double[_n];
    }

    public long Iterations { get; private set; }
    public long StabilityTests { get; private set; }

    /// <summary>Flash z at p; k holds the starting K-values and receives the converged ones; x/y receive phase compositions.</summary>
    /// <param name="useStability">Run a stability test when the start is (or converges to) single phase.</param>
    public CellPhaseState Run(double p, ReadOnlySpan<double> z, Span<double> k, Span<double> x, Span<double> y, bool startTwoPhase, bool useStability, double tol = 1e-12)
    {
        double sum = 0;
        for (int i = 0; i < _n; i++) sum += Math.Max(z[i], 0);
        for (int i = 0; i < _n; i++) _zn[i] = Math.Max(z[i], 0) / sum;
        if (!startTwoPhase)
        {
            if (!useStability) return Single(p, x, y);
            StabilityTests++;
            var st = Flash.Stability(_eos, _zn, p, _tF);
            if (st.IsStable) return Single(p, x, y);
            st.SuggestedK.CopyTo(k);
        }
        var res = SuccessiveSubstitution(p, k, x, y, tol);
        if (res.TwoPhase || !useStability || !startTwoPhase) return res;
        // lost a phase from a two-phase start: confirm with a stability test
        StabilityTests++;
        var st2 = Flash.Stability(_eos, _zn, p, _tF);
        if (st2.IsStable) return Single(p, x, y);
        st2.SuggestedK.CopyTo(k);
        res = SuccessiveSubstitution(p, k, x, y, tol);
        return res.TwoPhase ? res : Single(p, x, y);
    }

    private CellPhaseState SuccessiveSubstitution(double p, Span<double> k, Span<double> x, Span<double> y, double tol)
    {
        for (int i = 0; i < _n; i++) { _lnK[i] = Math.Log(Math.Max(k[i], 1e-30)); _rPrev[i] = 0; }
        double v = 0.5, zl = 0, zv = 0;
        bool ok = false;
        for (int it = 1; it <= 300; it++)
        {
            Iterations++;
            v = RachfordRice.Solve(_zn, k, allowNegative: true);
            RachfordRice.Compositions(_zn, k, v, x, y);
            _eos.LnPhi(p, _tR, x, RootSelection.MinimumGibbs, _lnPhiL, out zl, out _);
            _eos.LnPhi(p, _tR, y, RootSelection.MinimumGibbs, _lnPhiV, out zv, out _);
            double err = 0, triv = 0, rr = 0, rp = 0;
            for (int i = 0; i < _n; i++)
            {
                double ln = _lnPhiL[i] - _lnPhiV[i];
                _r[i] = ln - _lnK[i];
                err += _r[i] * _r[i]; rr += _r[i] * _rPrev[i]; rp += _rPrev[i] * _rPrev[i];
                _lnK[i] = ln; triv += ln * ln;
            }
            if (triv < 1e-8) break;
            if (err < tol) { ok = true; for (int i = 0; i < _n; i++) k[i] = Math.Exp(_lnK[i]); break; }
            if (it % 5 == 0 && rp > 0)
            {
                double lam = rr / rp;
                if (lam > 0 && lam < 0.98) { double f = lam / (1 - lam); for (int i = 0; i < _n; i++) _lnK[i] += f * _r[i]; }
            }
            for (int i = 0; i < _n; i++) { k[i] = Math.Exp(_lnK[i]); _rPrev[i] = _r[i]; }
        }
        double t2 = 0;
        for (int i = 0; i < _n; i++) t2 += _lnK[i] * _lnK[i];
        if (t2 < 1e-8 || v <= 1e-10 || v >= 1 - 1e-10) return Single(p, x, y);
        if (!ok)
        {
            v = RachfordRice.Solve(_zn, k, allowNegative: true);
            if (v <= 0 || v >= 1) return Single(p, x, y);
            RachfordRice.Compositions(_zn, k, v, x, y);
            _eos.LnPhi(p, _tR, x, RootSelection.MinimumGibbs, _lnPhiL, out zl, out _);
            _eos.LnPhi(p, _tR, y, RootSelection.MinimumGibbs, _lnPhiV, out zv, out _);
        }
        return new CellPhaseState { TwoPhase = true, VaporFraction = v, Zl = zl, Zv = zv };
    }

    private CellPhaseState Single(double p, Span<double> x, Span<double> y)
    {
        _eos.LnPhi(p, _tR, _zn, RootSelection.MinimumGibbs, _lnPhiL, out double z, out var label);
        _zn.CopyTo(x); _zn.CopyTo(y);
        bool vap = label == PhaseLabel.Vapor;
        return new CellPhaseState { TwoPhase = false, VaporFraction = vap ? 1 : 0, Zl = z, Zv = z, SingleLabel = label };
    }

    /// <summary>Z-factor of a fixed-composition single phase.</summary>
    public double SinglePhaseZ(double p, ReadOnlySpan<double> z)
    {
        _eos.LnPhi(p, _tR, z, RootSelection.MinimumGibbs, _lnPhiL, out double zf, out _);
        return zf;
    }
}
