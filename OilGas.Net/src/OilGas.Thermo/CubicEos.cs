using OilGas.Numerics;

namespace OilGas.Thermo;

/// <summary>Cubic equation-of-state family.</summary>
public enum EosModel
{
    /// <summary>Peng-Robinson (1976) with the 1978 m(ω) extension for ω &gt; 0.49.</summary>
    PengRobinson,
    /// <summary>Soave-Redlich-Kwong (1972).</summary>
    SoaveRedlichKwong,
}

/// <summary>How to pick the compressibility-factor root when the cubic has more than one real root.</summary>
public enum RootSelection
{
    /// <summary>Root with the lowest molar Gibbs energy (thermodynamically stable root).</summary>
    MinimumGibbs,
    /// <summary>Smallest root (liquid-like).</summary>
    Liquid,
    /// <summary>Largest root (vapor-like).</summary>
    Vapor,
}

/// <summary>Phase label of an EOS evaluation.</summary>
public enum PhaseLabel
{
    /// <summary>Liquid or liquid-like dense phase.</summary>
    Liquid,
    /// <summary>Vapor or vapor-like phase.</summary>
    Vapor,
}

/// <summary>Result of evaluating the EOS for one phase at fixed p, T and composition.</summary>
/// <param name="Phase">Phase label (from root choice, or V/b &lt; 1.75 criterion for a single root).</param>
/// <param name="Z">Compressibility factor.</param>
/// <param name="MolarVolumeFt3PerLbmol">Molar volume, ft³/lbmol.</param>
/// <param name="DensityLbmFt3">Mass density, lbm/ft³.</param>
/// <param name="MolarMass">Mixture molar mass, lbm/lbmol.</param>
/// <param name="Composition">Mole fractions used.</param>
/// <param name="LnFugacityCoefficients">ln φi for each component.</param>
public sealed record EosPhase(
    PhaseLabel Phase,
    double Z,
    double MolarVolumeFt3PerLbmol,
    double DensityLbmFt3,
    double MolarMass,
    double[] Composition,
    double[] LnFugacityCoefficients)
{
    /// <summary>Fugacity coefficient φi.</summary>
    public double FugacityCoefficient(int i) => Math.Exp(LnFugacityCoefficients[i]);

    /// <summary>Fugacity fi = xi·φi·p, psia.</summary>
    public double FugacityPsia(int i, double pressurePsia) => Composition[i] * Math.Exp(LnFugacityCoefficients[i]) * pressurePsia;

    /// <summary>Mass density, kg/m³.</summary>
    public double DensityKgM3 => DensityLbmFt3 * 16.01846337;
}

/// <summary>
/// Two-parameter cubic equation of state (Peng-Robinson 1976/1978 or Soave-Redlich-Kwong 1972) with van der Waals
/// one-fluid mixing rules and binary interaction parameters kij. Field units: psia, °F/°R, ft³/lbmol, R = 10.7316.
/// </summary>
/// <remarks>Generic form p = RT/(v−b) − a/((v+δ1·b)(v+δ2·b)); PR: δ1,2 = 1 ± √2, SRK: δ1 = 1, δ2 = 0. Thread-safe and immutable.</remarks>
public sealed class CubicEos
{
    /// <summary>Gas constant, psia·ft³/(lbmol·°R).</summary>
    public const double R = 10.7316;

    private readonly Component[] _comps;
    private readonly double[] _ac, _m, _b, _tc, _mw;
    private readonly double[] _kij; // n*n row-major
    private readonly double _d1, _d2;
    private readonly int _n;

    /// <summary>Creates an EOS for the given component slate.</summary>
    /// <param name="components">Components (order defines composition vectors).</param>
    /// <param name="model">EOS model.</param>
    /// <param name="binaryInteraction">Symmetric kij matrix (n×n); defaults to <see cref="DefaultBinaryInteraction"/>.</param>
    public CubicEos(IReadOnlyList<Component> components, EosModel model = EosModel.PengRobinson, double[,]? binaryInteraction = null)
    {
        _n = components.Count;
        if (_n == 0) throw new ArgumentException("At least one component is required.", nameof(components));
        _comps = [.. components];
        Model = model;
        double omegaA, omegaB;
        if (model == EosModel.PengRobinson) { omegaA = 0.45723553; omegaB = 0.07779607; _d1 = 1 + Math.Sqrt(2); _d2 = 1 - Math.Sqrt(2); }
        else { omegaA = 0.42748023; omegaB = 0.08664035; _d1 = 1; _d2 = 0; }
        _ac = new double[_n]; _m = new double[_n]; _b = new double[_n]; _tc = new double[_n]; _mw = new double[_n];
        for (int i = 0; i < _n; i++)
        {
            var c = _comps[i];
            double w = c.AcentricFactor;
            _tc[i] = c.CriticalTemperatureR;
            _mw[i] = c.MolarMass;
            _ac[i] = omegaA * R * R * c.CriticalTemperatureR * c.CriticalTemperatureR / c.CriticalPressurePsia;
            _b[i] = omegaB * R * c.CriticalTemperatureR / c.CriticalPressurePsia;
            _m[i] = model == EosModel.PengRobinson
                ? (w <= 0.49 ? 0.37464 + 1.54226 * w - 0.26992 * w * w : 0.379642 + 1.48503 * w - 0.164423 * w * w + 0.016666 * w * w * w)
                : 0.480 + 1.574 * w - 0.176 * w * w;
        }
        var k = binaryInteraction ?? DefaultBinaryInteraction(components);
        if (k.GetLength(0) != _n || k.GetLength(1) != _n) throw new ArgumentException("kij matrix must be n×n.", nameof(binaryInteraction));
        _kij = new double[_n * _n];
        for (int i = 0; i < _n; i++)
            for (int j = 0; j < _n; j++) _kij[i * _n + j] = i == j ? 0 : k[i, j];
    }

    /// <summary>EOS model.</summary>
    public EosModel Model { get; }

    /// <summary>Component slate.</summary>
    public IReadOnlyList<Component> Components => _comps;

    /// <summary>Number of components.</summary>
    public int Count => _n;

    /// <summary>Binary interaction parameter kij.</summary>
    public double Kij(int i, int j) => _kij[i * _n + j];

    /// <summary>
    /// Typical literature kij values (Whitson &amp; Brulé 2000; Nagy &amp; Shirkovskiy): N2–HC 0.02–0.10, CO2–HC 0.10–0.13,
    /// H2S–HC 0.05–0.08, H2O–HC 0.48, CO2–H2S 0.10, N2–CO2 0.0; hydrocarbon–hydrocarbon pairs 0
    /// except C1 with heavy fractions (Chueh-Prausnitz-type, small).
    /// </summary>
    public static double[,] DefaultBinaryInteraction(IReadOnlyList<Component> components)
    {
        int n = components.Count;
        var k = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                double v = PairKij(components[i], components[j]);
                k[i, j] = v; k[j, i] = v;
            }
        return k;
    }

    private static double PairKij(Component a, Component b)
    {
        if (a.Family != ComponentFamily.Hydrocarbon && b.Family == ComponentFamily.Hydrocarbon) (a, b) = (b, a);
        // a hydrocarbon (if any), b other
        if (a.Family == ComponentFamily.Hydrocarbon && b.Family == ComponentFamily.Hydrocarbon)
        {
            // Small C1–heavy interaction (Chueh-Prausnitz style, exponent 1/6 on critical volume proxy via Tc).
            var (light, heavy) = a.MolarMass < b.MolarMass ? (a, b) : (b, a);
            if (light.MolarMass < 17 && heavy.MolarMass > 90) return 0.02 + 0.0002 * (heavy.MolarMass - 90);
            return 0;
        }
        if (a.Family == ComponentFamily.Hydrocarbon)
        {
            bool methane = a.MolarMass < 17;
            return b.Family switch
            {
                ComponentFamily.Nitrogen => methane ? 0.025 : (a.MolarMass < 31 ? 0.05 : 0.10),
                ComponentFamily.CarbonDioxide => methane ? 0.105 : 0.13,
                ComponentFamily.HydrogenSulfide => methane ? 0.07 : 0.06,
                ComponentFamily.Water => 0.48,
                _ => 0,
            };
        }
        return (a.Family, b.Family) switch
        {
            (ComponentFamily.CarbonDioxide, ComponentFamily.HydrogenSulfide) or (ComponentFamily.HydrogenSulfide, ComponentFamily.CarbonDioxide) => 0.10,
            (ComponentFamily.Nitrogen, ComponentFamily.HydrogenSulfide) or (ComponentFamily.HydrogenSulfide, ComponentFamily.Nitrogen) => 0.13,
            (ComponentFamily.Water, _) or (_, ComponentFamily.Water) => 0.2,
            _ => 0,
        };
    }

    /// <summary>Mixture molar mass Σ xi·Mi.</summary>
    public double MolarMass(ReadOnlySpan<double> composition)
    {
        double m = 0;
        for (int i = 0; i < _n; i++) m += composition[i] * _mw[i];
        return m;
    }

    /// <summary>Physically meaningful (Z &gt; B) compressibility-factor roots, sorted ascending.</summary>
    public double[] CompressibilityRoots(double pressurePsia, double temperatureF, ReadOnlySpan<double> composition)
    {
        Span<double> sumA = _n <= 64 ? stackalloc double[_n] : new double[_n];
        Mix(temperatureF + 459.67, composition, sumA, out double am, out double bm);
        double t = temperatureF + 459.67;
        double A = am * pressurePsia / (R * R * t * t), B = bm * pressurePsia / (R * t);
        var roots = SolveCubic(A, B);
        int cnt = 0;
        foreach (var z in roots) if (z > B) cnt++;
        var res = new double[cnt];
        cnt = 0;
        foreach (var z in roots) if (z > B) res[cnt++] = z;
        return res;
    }

    /// <summary>Evaluates the EOS for one phase: Z, molar volume, density and fugacity coefficients.</summary>
    /// <param name="pressurePsia">Pressure, psia.</param>
    /// <param name="temperatureF">Temperature, °F.</param>
    /// <param name="composition">Mole fractions (normalized internally is NOT performed; pass normalized values).</param>
    /// <param name="root">Root selection rule.</param>
    public EosPhase Evaluate(double pressurePsia, double temperatureF, ReadOnlySpan<double> composition, RootSelection root = RootSelection.MinimumGibbs)
    {
        var lnPhi = new double[_n];
        LnPhi(pressurePsia, temperatureF + 459.67, composition, root, lnPhi, out double z, out var label);
        double t = temperatureF + 459.67;
        double mw = MolarMass(composition);
        double v = z * R * t / pressurePsia;
        return new EosPhase(label, z, v, mw / v, mw, composition.ToArray(), lnPhi);
    }

    /// <summary>
    /// Core routine: ln φi of a phase at p (psia), T (°R). Allocation-free except for the cubic root array.
    /// </summary>
    public void LnPhi(double pressurePsia, double temperatureR, ReadOnlySpan<double> x, RootSelection root,
        Span<double> lnPhi, out double z, out PhaseLabel label)
    {
        Span<double> sumA = _n <= 64 ? stackalloc double[_n] : new double[_n];
        Mix(temperatureR, x, sumA, out double am, out double bm);
        double A = am * pressurePsia / (R * R * temperatureR * temperatureR);
        double B = bm * pressurePsia / (R * temperatureR);
        var roots = SolveCubic(A, B);

        double zl = double.NaN, zv = double.NaN;
        foreach (var r in roots)
        {
            if (r <= B) continue;
            if (double.IsNaN(zl) || r < zl) zl = r;
            if (double.IsNaN(zv) || r > zv) zv = r;
        }
        if (double.IsNaN(zl)) { zl = zv = B * 1.0001 + 1e-12; }

        bool twoRoots = zv - zl > 1e-10;
        if (!twoRoots)
        {
            z = zl;
            label = z / B < 1.75 ? PhaseLabel.Liquid : PhaseLabel.Vapor;
        }
        else if (root == RootSelection.Liquid) { z = zl; label = PhaseLabel.Liquid; }
        else if (root == RootSelection.Vapor) { z = zv; label = PhaseLabel.Vapor; }
        else
        {
            double gl = GibbsResidual(zl, A, B), gv = GibbsResidual(zv, A, B);
            if (gl <= gv) { z = zl; label = PhaseLabel.Liquid; } else { z = zv; label = PhaseLabel.Vapor; }
        }

        double logTerm = Math.Log((z + _d1 * B) / (z + _d2 * B));
        double coef = A / (B * (_d1 - _d2));
        double lnZB = Math.Log(z - B);
        for (int i = 0; i < _n; i++)
        {
            double bi = _b[i] / bm;
            lnPhi[i] = bi * (z - 1) - lnZB - coef * (2 * sumA[i] / am - bi) * logTerm;
        }
    }

    /// <summary>Dimensionless residual Gibbs energy Σ xi ln φi for a root.</summary>
    private double GibbsResidual(double z, double A, double B) =>
        z - 1 - Math.Log(z - B) - A / (B * (_d1 - _d2)) * Math.Log((z + _d1 * B) / (z + _d2 * B));

    private double[] SolveCubic(double A, double B)
    {
        // Z³ − (1 + B − uB)Z² + (A + wB² − uB − uB²)Z − (AB + wB² + wB³) = 0
        double u = _d1 + _d2, w = _d1 * _d2;
        double a2 = -(1 + B - u * B);
        double a1 = A + w * B * B - u * B - u * B * B;
        double a0 = -(A * B + w * B * B + w * B * B * B);
        return Roots.Cubic(a2, a1, a0);
    }

    private void Mix(double temperatureR, ReadOnlySpan<double> x, Span<double> sumA, out double am, out double bm)
    {
        Span<double> sq = _n <= 64 ? stackalloc double[_n] : new double[_n];
        for (int i = 0; i < _n; i++)
        {
            double s = 1 + _m[i] * (1 - Math.Sqrt(temperatureR / _tc[i]));
            sq[i] = Math.Sqrt(_ac[i]) * s; // sqrt(a_i(T))
        }
        am = 0; bm = 0;
        for (int i = 0; i < _n; i++)
        {
            double sum = 0;
            int row = i * _n;
            for (int j = 0; j < _n; j++) sum += x[j] * (1 - _kij[row + j]) * sq[i] * sq[j];
            sumA[i] = sum;
            am += x[i] * sum;
            bm += x[i] * _b[i];
        }
    }
}
