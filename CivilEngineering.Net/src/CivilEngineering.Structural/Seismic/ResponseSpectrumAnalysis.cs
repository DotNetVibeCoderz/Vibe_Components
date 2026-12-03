using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Seismic;

/// <summary>Modal combination rule.</summary>
public enum ModalCombination
{
    /// <summary>Complete quadratic combination (Der Kiureghian 1981), required by SNI 1726:2019 §7.9.1.3 for closely spaced modes.</summary>
    Cqc,
    /// <summary>Square root of the sum of squares.</summary>
    Srss,
}

/// <summary>Options of a response spectrum analysis.</summary>
/// <param name="Axis">Excitation direction: 0 = global X, 1 = global Y, 2 = global Z.</param>
/// <param name="Scale">Multiplier on Sa (g) to obtain the design acceleration in m/s²; typically g·Ie/R.</param>
/// <param name="Damping">Modal damping ratio ζ for CQC (5 % in SNI 1726).</param>
/// <param name="Combination">Modal combination rule.</param>
public sealed record ResponseSpectrumOptions(int Axis = 0, double Scale = 9.80665, double Damping = 0.05, ModalCombination Combination = ModalCombination.Cqc);

/// <summary>Combined (absolute) response spectrum results.</summary>
public sealed class ResponseSpectrumResult
{
    private readonly ModalResult _modal;
    private readonly double[][] _modalU;     // per mode, 6 per node
    private readonly double[][] _modalF;     // per mode, 12 per member
    private readonly double[][] _modalR;     // per mode, 6 per node
    private readonly double[,] _rho;

    internal ResponseSpectrumResult(ModalResult modal, ResponseSpectrumOptions options, double[] sa, double[] modalShear,
        double[][] u, double[][] f, double[][] r, double[,] rho, double scale)
    {
        _modal = modal; Options = options; SpectralAccelerations = sa; ModalBaseShears = modalShear;
        _modalU = u; _modalF = f; _modalR = r; _rho = rho; ScaleFactor = scale;
    }

    /// <summary>Options used.</summary>
    public ResponseSpectrumOptions Options { get; }

    /// <summary>Additional scale applied by <see cref="ScaleTo"/> (1 when unscaled).</summary>
    public double ScaleFactor { get; }

    /// <summary>Sa(Tₙ) in g for each mode.</summary>
    public double[] SpectralAccelerations { get; }

    /// <summary>Signed modal base shears Γₙ²·Aₙ (N).</summary>
    public double[] ModalBaseShears { get; }

    /// <summary>Combined base shear (N).</summary>
    public double BaseShear => Combine(ModalBaseShears) * ScaleFactor;

    /// <summary>Combines arbitrary per-mode values with the selected rule.</summary>
    public double Combine(ReadOnlySpan<double> perMode)
    {
        double s = 0;
        int n = perMode.Length;
        if (Options.Combination == ModalCombination.Srss)
            for (int i = 0; i < n; i++) s += perMode[i] * perMode[i];
        else
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) s += _rho[i, j] * perMode[i] * perMode[j];
        return Math.Sqrt(Math.Max(s, 0));
    }

    private double CombineAt(double[][] modal, int index)
    {
        Span<double> v = stackalloc double[modal.Length];
        for (int k = 0; k < modal.Length; k++) v[k] = modal[k][index];
        return Combine(v) * ScaleFactor;
    }

    /// <summary>Combined (peak, positive) displacement components of a node.</summary>
    public NodeDisplacement Displacement(string node)
    {
        int i = _modal.Model.NodeIndex(node) * 6;
        return new(node, new Vec3(CombineAt(_modalU, i), CombineAt(_modalU, i + 1), CombineAt(_modalU, i + 2)),
            new Vec3(CombineAt(_modalU, i + 3), CombineAt(_modalU, i + 4), CombineAt(_modalU, i + 5)));
    }

    /// <summary>Combined peak displacements of all nodes.</summary>
    public IReadOnlyList<NodeDisplacement> Displacements => _modal.Model.Nodes.Select(n => Displacement(n.Name)).ToList();

    /// <summary>Combined (peak, positive) member end forces in local axes.</summary>
    public MemberEndForces EndForces(string member)
    {
        int m = _modal.Model.MemberIndex(member) * 12;
        var v = new double[12];
        for (int k = 0; k < 12; k++) v[k] = CombineAt(_modalF, m + k);
        return new(member, new EndForces(v[0], v[1], v[2], v[3], v[4], v[5]), new EndForces(v[6], v[7], v[8], v[9], v[10], v[11]));
    }

    /// <summary>Combined (peak, positive) reactions.</summary>
    public NodeReaction Reaction(string node)
    {
        int i = _modal.Model.NodeIndex(node) * 6;
        return new(node, new Vec3(CombineAt(_modalR, i), CombineAt(_modalR, i + 1), CombineAt(_modalR, i + 2)),
            new Vec3(CombineAt(_modalR, i + 3), CombineAt(_modalR, i + 4), CombineAt(_modalR, i + 5)));
    }

    /// <summary>
    /// Combined drift between two groups of nodes along the excitation axis: per mode, the mean displacement
    /// of each group is differenced and the modal drifts are then combined (the correct order: combining
    /// displacements first would overestimate drifts).
    /// </summary>
    public double CombinedDrift(IReadOnlyList<int> upperNodes, IReadOnlyList<int> lowerNodes)
    {
        int axis = Options.Axis;
        Span<double> v = stackalloc double[_modalU.Length];
        for (int k = 0; k < _modalU.Length; k++)
        {
            double a = 0, b = 0;
            foreach (int i in upperNodes) a += _modalU[k][6 * i + axis];
            foreach (int i in lowerNodes) b += _modalU[k][6 * i + axis];
            v[k] = a / upperNodes.Count - (lowerNodes.Count > 0 ? b / lowerNodes.Count : 0);
        }
        return Combine(v) * ScaleFactor;
    }

    /// <summary>
    /// Returns the result scaled so the base shear equals <paramref name="target"/> when it is lower
    /// (SNI 1726:2019 §7.9.1.4.1: scale forces to 100 % of the ELF base shear V).
    /// </summary>
    public ResponseSpectrumResult ScaleTo(double target)
    {
        double v = BaseShear;
        double f = v > 0 && v < target ? target / v : 1;
        return new ResponseSpectrumResult(_modal, Options, SpectralAccelerations, ModalBaseShears, _modalU, _modalF, _modalR, _rho, ScaleFactor * f);
    }

    internal ModalResult Modal => _modal;
}

/// <summary>
/// Response spectrum analysis (SNI 1726:2019 §7.9.1; Chopra, Dynamics of Structures, ch. 13). For each mode
/// n the peak displacement is uₙ = Γₙ·φₙ·Aₙ/ωₙ² with Aₙ = Sa(Tₙ)·scale; member forces and reactions follow
/// from the element stiffness, and peaks are combined with CQC (Der Kiureghian 1981 correlation
/// ρᵢⱼ = 8ζ²(1+r)r^1.5 / [(1−r²)² + 4ζ²r(1+r)²], r = ωⱼ/ωᵢ) or SRSS.
/// </summary>
public static class ResponseSpectrumAnalysis
{
    /// <summary>Runs RSA with an arbitrary spectrum Sa(T) in g.</summary>
    public static ResponseSpectrumResult Run(ModalResult modal, Func<double, double> spectrumG, ResponseSpectrumOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(modal);
        options ??= new ResponseSpectrumOptions();
        if (options.Axis is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(options), "Axis must be 0, 1 or 2.");
        var cm = modal.Compiled;
        int nModes = modal.Modes.Count;
        var cond = cm.Members.Select(m => Condensation.Create(m.KElastic, m.Released, m.Name)).ToArray();
        var sa = new double[nModes];
        var shear = new double[nModes];
        var us = new double[nModes][]; var fs = new double[nModes][]; var rs = new double[nModes][];
        Span<double> ue = stackalloc double[12];
        Span<double> ul = stackalloc double[12];
        Span<double> fl = stackalloc double[12];
        Span<double> fg = stackalloc double[12];
        for (int k = 0; k < nModes; k++)
        {
            var mode = modal.Modes[k];
            sa[k] = spectrumG(mode.Period);
            double a = sa[k] * options.Scale;
            double gamma = mode.ParticipationFactors[options.Axis];
            double coef = gamma * a / (mode.Omega * mode.Omega);
            var u = new double[cm.DofCount];
            for (int g = 0; g < u.Length; g++) u[g] = coef * mode.Shape[g];
            var f = new double[cm.Members.Length * 12];
            var nodeForce = new double[cm.DofCount];
            for (int m = 0; m < cm.Members.Length; m++)
            {
                var mem = cm.Members[m];
                for (int q = 0; q < 12; q++) ue[q] = u[(q < 6 ? mem.I : mem.J) * 6 + q % 6];
                ElementMatrices.VectorToLocal(ue, mem.R, ul);
                ElementMatrices.Multiply(cond[m].Condensed, ul, fl);
                fl.CopyTo(f.AsSpan(m * 12, 12));
                ElementMatrices.VectorToGlobal(fl, mem.R, fg);
                for (int q = 0; q < 12; q++) nodeForce[(q < 6 ? mem.I : mem.J) * 6 + q % 6] += fg[q];
            }
            foreach (var sh in cm.Shells) sh.AddNodalForces(u, nodeForce);
            var r = new double[cm.DofCount];
            for (int g = 0; g < r.Length; g++)
            {
                if (cm.Restrained[g]) r[g] = nodeForce[g];
                else if (cm.Springs[g] != 0) r[g] = -cm.Springs[g] * u[g];
            }
            us[k] = u; fs[k] = f; rs[k] = r;
            shear[k] = gamma * gamma * a;
        }
        var rho = new double[nModes, nModes];
        double z = options.Damping;
        for (int i = 0; i < nModes; i++)
            for (int j = 0; j < nModes; j++)
            {
                double ratio = modal.Modes[j].Omega / modal.Modes[i].Omega;
                rho[i, j] = i == j ? 1 : 8 * z * z * (1 + ratio) * Math.Pow(ratio, 1.5)
                    / ((1 - ratio * ratio) * (1 - ratio * ratio) + 4 * z * z * ratio * (1 + ratio) * (1 + ratio));
            }
        return new ResponseSpectrumResult(modal, options, sa, shear, us, fs, rs, rho, 1.0);
    }

    /// <summary>
    /// Runs RSA with the SNI 1726:2019 design spectrum, scaling Sa by g·Ie/R (§7.9.1.2) in direction
    /// <paramref name="axis"/>.
    /// </summary>
    public static ResponseSpectrumResult Run(ModalResult modal, Sni1726Spectrum spectrum, SeismicDesignParameters parameters, int axis = 0,
        ModalCombination combination = ModalCombination.Cqc, double damping = 0.05) =>
        Run(modal, spectrum.Sa, new ResponseSpectrumOptions(axis, Material.Gravity * parameters.Ie / parameters.R, damping, combination));
}
