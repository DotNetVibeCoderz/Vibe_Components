using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Nonlinear;

/// <summary>Options of a pushover analysis.</summary>
/// <param name="LoadPattern">Load case whose loads form the lateral pattern (scaled by the load factor λ).</param>
/// <param name="ControlNode">Node whose displacement controls the analysis (usually the roof).</param>
/// <param name="ControlDof">Translational DOF of the control node (Ux, Uy or Uz).</param>
/// <param name="TargetDisplacement">Control displacement (m, signed) at which the analysis ends.</param>
/// <param name="GravityCase">Optional load case or combination applied first (held constant), e.g. "D" or "1.0D+0.25L".</param>
/// <param name="MaxSteps">Maximum number of events.</param>
/// <param name="StopAtHingeFailure">Stop when a hinge reaches point C; otherwise keep it at its capping moment.</param>
/// <param name="Analysis">Solver options (shear deformation, back end).</param>
public sealed record PushoverOptions(string LoadPattern, string ControlNode, Dof ControlDof, double TargetDisplacement,
    string? GravityCase = null, int MaxSteps = 500, bool StopAtHingeFailure = true, AnalysisOptions? Analysis = null);

/// <summary>State of one hinge after a step.</summary>
/// <param name="Member">Member name.</param>
/// <param name="AtJ">True at end J, false at end I.</param>
/// <param name="Axis">Bending axis.</param>
/// <param name="Moment">Current moment (N·m, member end force convention).</param>
/// <param name="PlasticRotation">Accumulated plastic rotation (rad, signed).</param>
/// <param name="State">Performance state.</param>
public sealed record HingeStatus(string Member, bool AtJ, HingeAxis Axis, double Moment, double PlasticRotation, HingeState State);

/// <summary>One point of the capacity curve.</summary>
/// <param name="Index">Step number (0 = after gravity).</param>
/// <param name="LoadFactor">Pattern load factor λ.</param>
/// <param name="BaseShear">Base shear (N): λ times the pattern resultant along the control axis.</param>
/// <param name="ControlDisplacement">Control displacement (m).</param>
/// <param name="Event">What ended the step ("Gravity", "C12 J yields", "Target reached", …).</param>
/// <param name="Hinges">Hinge states after the step.</param>
public sealed record PushoverStep(int Index, double LoadFactor, double BaseShear, double ControlDisplacement, string Event, IReadOnlyList<HingeStatus> Hinges);

/// <summary>Result of a pushover analysis.</summary>
public sealed class PushoverResult
{
    private readonly List<double[]> _u;

    internal PushoverResult(StructuralModel model, PushoverOptions options, List<PushoverStep> steps, List<double[]> u, string stopReason, double patternResultant)
    {
        Model = model; Options = options; Steps = steps; _u = u; StopReason = stopReason; PatternResultant = patternResultant;
    }

    /// <summary>The analysed model.</summary>
    public StructuralModel Model { get; }

    /// <summary>Options used.</summary>
    public PushoverOptions Options { get; }

    /// <summary>Capacity curve points, one per event.</summary>
    public IReadOnlyList<PushoverStep> Steps { get; }

    /// <summary>Why the analysis ended.</summary>
    public string StopReason { get; }

    /// <summary>Pattern resultant along the control axis (N per unit λ).</summary>
    public double PatternResultant { get; }

    /// <summary>Control displacements (m) of the capacity curve.</summary>
    public double[] Displacements => Steps.Select(s => s.ControlDisplacement).ToArray();

    /// <summary>Base shears (N) of the capacity curve.</summary>
    public double[] BaseShears => Steps.Select(s => s.BaseShear).ToArray();

    /// <summary>Largest base shear (N).</summary>
    public double MaxBaseShear => Steps.Max(s => Math.Abs(s.BaseShear));

    /// <summary>Full displacement vector (6 per node) after step <paramref name="step"/>. Copy.</summary>
    public double[] DisplacementVector(int step) => (double[])_u[step].Clone();

    /// <summary>Base shear (N) at a control displacement, interpolated on the curve (clamped to its ends).</summary>
    public double BaseShearAt(double controlDisplacement)
    {
        var d = Displacements; var v = BaseShears;
        double x = Math.Abs(controlDisplacement);
        for (int i = 1; i < d.Length; i++)
            if (Math.Abs(d[i]) >= x)
            {
                double a = Math.Abs(d[i - 1]), b = Math.Abs(d[i]);
                return b > a ? v[i - 1] + (v[i] - v[i - 1]) * (x - a) / (b - a) : v[i];
            }
        return v[^1];
    }
}

/// <summary>
/// Nonlinear static (pushover) analysis with lumped rigid-plastic hinges at frame member ends, solved event to event
/// (each step is linear with the current tangent stiffness and ends at the next hinge event, so the capacity curve of an
/// elastic–perfectly-plastic frame is exact): FEMA 356 §3.3.3 / ASCE 41-17 §7.4.3 / EN 1998-1 §4.3.3.4.2.
/// <para>
/// A yielded hinge is a rotational spring in series with the elastic member, with the tangent slope of its backbone
/// (0 on a plateau); the spring's internal rotation is condensed out of the member matrix. A hinge whose plastic
/// rotation would reverse unloads elastically (rigid again). When the tangent stiffness becomes singular a plastic
/// mechanism has formed: the curve is continued at constant base shear to the target displacement. Small displacements,
/// no P-Δ, no axial–moment interaction (hinges are pure moment hinges).
/// </para>
/// </summary>
public static class PushoverAnalysis
{
    private sealed class Hinge
    {
        public required int Member { get; init; }
        public required int Dof { get; init; }         // local DOF 4, 5, 10, 11
        public required PlasticHinge Definition { get; init; }
        public double Moment;
        public double PlasticRotation;
        public int Direction;                           // 0 elastic, ±1 plastic
        public bool Failed;
        public HingeBackbone B => Definition.Backbone;

        public double Tangent => Failed ? 0 : B.PlasticSlope;

        public HingeState State
        {
            get
            {
                double p = Math.Abs(PlasticRotation);
                if (Failed || p >= B.A) return HingeState.Failed;
                if (Direction == 0 && p == 0) return HingeState.Elastic;
                if (p >= B.CollapsePrevention) return HingeState.CollapsePrevention;
                if (p >= B.LifeSafety) return HingeState.LifeSafety;
                if (p >= B.ImmediateOccupancy) return HingeState.ImmediateOccupancy;
                return HingeState.Yielded;
            }
        }

        public HingeStatus Status(string member) =>
            new(member, Dof >= 6, Definition.Axis, Moment, PlasticRotation, State);
    }

    /// <summary>Runs the pushover analysis.</summary>
    public static PushoverResult Run(StructuralModel model, PushoverOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ControlDof is not (Dof.Ux or Dof.Uy or Dof.Uz)) throw new ArgumentException("The control DOF must be a translation.", nameof(options));
        if (options.TargetDisplacement == 0) throw new ArgumentException("The target displacement must not be zero.", nameof(options));
        var analysis = options.Analysis ?? AnalysisOptions.Default;
        var cm = CompiledModel.Compile(model, analysis);
        int ctrl = model.NodeIndex(options.ControlNode) * 6 + (int)options.ControlDof;
        var patternCase = model.FindLoadCase(options.LoadPattern) ?? throw new KeyNotFoundException($"Load case '{options.LoadPattern}' does not exist.");
        var pattern = cm.BuildLoadCase(patternCase);
        int axis = (int)options.ControlDof;
        double resultant = axis == 0 ? pattern.Force.X : axis == 1 ? pattern.Force.Y : pattern.Force.Z;
        if (resultant == 0) throw new ArgumentException($"Load pattern '{options.LoadPattern}' has no resultant along {options.ControlDof}.", nameof(options));

        var hinges = new List<Hinge>();
        foreach (var h in model.Hinges)
        {
            int m = model.MemberIndex(h.Member);
            int dI = h.Axis == HingeAxis.Major ? 5 : 4;
            foreach (bool atJ in h.End switch { HingeEnd.I => new[] { false }, HingeEnd.J => [true], _ => [false, true] })
            {
                int d = atJ ? dI + 6 : dI;
                if (cm.Members[m].Released[d]) continue; // already a pin
                hinges.Add(new Hinge { Member = m, Dof = d, Definition = h });
            }
        }

        // Gravity (held constant).
        var u = new double[cm.DofCount];
        var forces = new double[cm.Members.Length * 12];
        if (options.GravityCase is { } gname)
        {
            var gv = new LoadVector(cm.NodeCount, cm.Members.Length);
            if (model.FindLoadCase(gname) is { } glc) gv.AddScaled(cm.BuildLoadCase(glc), 1);
            else if (model.Combinations.FirstOrDefault(c => c.Name == gname) is { } combo)
                foreach (var (name, f) in combo.Factors) gv.AddScaled(cm.BuildLoadCase(model.FindLoadCase(name)!), f);
            else throw new KeyNotFoundException($"No load case or combination named '{gname}'.");
            using var sys = StiffnessSystem.Build(cm, analysis);
            u = sys.Solve([gv])[0];
            var r = sys.Recover(gname, gv, u);
            for (int m = 0; m < cm.Members.Length; m++) r.MemberEndForceSpan(m).CopyTo(forces.AsSpan(m * 12, 12));
            foreach (var h in hinges)
            {
                h.Moment = forces[h.Member * 12 + h.Dof];
                if (Math.Abs(h.Moment) >= h.B.YieldMoment)
                    throw new InvalidOperationException($"Hinge at member '{cm.Members[h.Member].Name}' already yields under the gravity load ({h.Moment:0} N·m ≥ My).");
            }
        }

        var steps = new List<PushoverStep>();
        var history = new List<double[]>();
        double lambda = 0;
        List<HingeStatus> Snapshot() => hinges.Select(h => h.Status(cm.Members[h.Member].Name)).ToList();
        steps.Add(new PushoverStep(0, 0, 0, u[ctrl], options.GravityCase is null ? "Start" : "Gravity", Snapshot()));
        history.Add((double[])u.Clone());

        double target = options.TargetDisplacement, sign = Math.Sign(target);
        string stop = "Maximum number of steps reached";
        int unloadGuard = 0;
        for (int step = 1; step <= options.MaxSteps; step++)
        {
            var tangents = TangentMatrices(cm, hinges);
            double[] du;
            StaticResult res;
            try
            {
                using var sys = StiffnessSystem.Build(cm, analysis, memberStiffness: m => tangents.TryGetValue(m, out var t) ? t.K : null);
                du = sys.Solve([pattern])[0];
                res = sys.Recover("ΔP", pattern, du);
            }
            catch (StructuralInstabilityException)
            {
                // Plastic mechanism: constant base shear up to the target.
                if (sign * u[ctrl] < sign * target)
                {
                    var up = (double[])u.Clone();
                    steps.Add(new PushoverStep(steps.Count, lambda, lambda * resultant, target, "Mechanism (plateau to target)", Snapshot()));
                    history.Add(up);
                }
                stop = "Plastic mechanism";
                break;
            }
            double dc = du[ctrl];
            if (!(sign * dc > 1e-15 * Math.Max(1, Math.Abs(target))))
            {
                stop = "The control displacement does not increase under the pattern";
                break;
            }

            // Incremental hinge moments and plastic rotations.
            var dM = new double[hinges.Count];
            var dTh = new double[hinges.Count];
            bool unloaded = false;
            for (int k = 0; k < hinges.Count; k++)
            {
                var h = hinges[k];
                dM[k] = res.MemberEndForceSpan(h.Member)[h.Dof];
                if (h.Direction != 0)
                {
                    dTh[k] = tangents[h.Member].PlasticRotation(res.MemberLocalDisplacement(h.Member), h.Dof);
                    if (dTh[k] * h.Direction < -1e-14)
                    {
                        h.Direction = 0; // elastic unloading
                        unloaded = true;
                    }
                }
            }
            if (unloaded)
            {
                if (++unloadGuard > 50) { stop = "Hinge unloading did not settle"; break; }
                step--;
                continue;
            }
            unloadGuard = 0;

            double best = (target - u[ctrl]) / dc;
            string ev = "Target reached";
            var triggers = new List<int>();
            for (int k = 0; k < hinges.Count; k++)
            {
                var h = hinges[k];
                double l = double.PositiveInfinity;
                string what = "";
                if (h.Direction == 0)
                {
                    if (dM[k] != 0)
                    {
                        l = (Math.Sign(dM[k]) * h.B.YieldMoment - h.Moment) / dM[k];
                        what = "yields";
                    }
                }
                else if (!h.Failed && dTh[k] != 0)
                {
                    double p = Math.Abs(h.PlasticRotation), rate = Math.Abs(dTh[k]);
                    foreach (var (th, name) in new[] { (h.B.ImmediateOccupancy, "IO"), (h.B.LifeSafety, "LS"), (h.B.CollapsePrevention, "CP"), (h.B.A, "C") })
                        if (th > p + 1e-15 && !double.IsPositiveInfinity(th)) { l = (th - p) / rate; what = $"reaches {name}"; break; }
                }
                if (l < 0) l = 0;
                if (l < best * (1 - 1e-9))
                {
                    best = l; triggers.Clear(); triggers.Add(k);
                    ev = $"{cm.Members[h.Member].Name} {(h.Dof >= 6 ? "J" : "I")} {what}";
                }
                else if (l <= best * (1 + 1e-9) && double.IsFinite(l))
                {
                    triggers.Add(k);
                }
            }

            // Apply the step.
            for (int g = 0; g < u.Length; g++) u[g] += best * du[g];
            lambda += best;
            for (int k = 0; k < hinges.Count; k++)
            {
                hinges[k].Moment += best * dM[k];
                hinges[k].PlasticRotation += best * dTh[k];
            }
            bool failed = false;
            foreach (int k in triggers)
            {
                var h = hinges[k];
                if (h.Direction == 0 && Math.Abs(Math.Abs(h.Moment) - h.B.YieldMoment) <= 1e-6 * h.B.YieldMoment)
                {
                    h.Direction = Math.Sign(dM[k]);
                    h.Moment = h.Direction * h.B.YieldMoment;
                }
                else if (h.Direction != 0 && Math.Abs(h.PlasticRotation) >= h.B.A * (1 - 1e-9))
                {
                    h.Failed = true;
                    failed = true;
                }
            }
            bool reached = sign * u[ctrl] >= sign * target * (1 - 1e-12);
            if (reached) ev = "Target reached";
            steps.Add(new PushoverStep(steps.Count, lambda, lambda * resultant, u[ctrl], ev, Snapshot()));
            history.Add((double[])u.Clone());
            if (reached) { stop = "Target displacement reached"; break; }
            if (failed && options.StopAtHingeFailure) { stop = "Hinge failure (point C reached)"; break; }
        }
        return new PushoverResult(model, options, steps, history, stop, resultant);
    }

    /// <summary>Member tangent matrix with yielded hinges as series springs; internal rotations condensed.</summary>
    private sealed class Tangent
    {
        public required double[] K { get; init; }
        public required int[] Dofs { get; init; }         // hinged external DOFs
        public required double[] Recovery { get; init; }  // nh × 12: θ_int = −R·u
        public double PlasticRotation(ReadOnlySpan<double> ul, int dof)
        {
            int i = Array.IndexOf(Dofs, dof);
            double s = 0;
            for (int j = 0; j < 12; j++) s += Recovery[i * 12 + j] * ul[j];
            return ul[dof] + s; // θ_node − θ_int
        }
    }

    private static Dictionary<int, Tangent> TangentMatrices(CompiledModel cm, List<Hinge> hinges)
    {
        var map = new Dictionary<int, Tangent>();
        foreach (var group in hinges.Where(h => h.Direction != 0 || h.Failed).GroupBy(h => h.Member))
        {
            var mem = cm.Members[group.Key];
            var list = group.ToList();
            int nh = list.Count, n = 12 + nh;
            var k0 = mem.KElastic;
            var idx = new int[12];
            for (int a = 0; a < 12; a++) idx[a] = a;
            for (int i = 0; i < nh; i++) idx[list[i].Dof] = 12 + i;
            var ka = new double[n * n];
            for (int a = 0; a < 12; a++)
                for (int b = 0; b < 12; b++) ka[idx[a] * n + idx[b]] += k0[a * 12 + b];
            for (int i = 0; i < nh; i++)
            {
                int d = list[i].Dof, q = 12 + i;
                double k = list[i].Tangent;
                ka[d * n + d] += k; ka[q * n + q] += k; ka[d * n + q] -= k; ka[q * n + d] -= k;
            }
            // Kii⁻¹ (nh ≤ 4) by Gauss–Jordan.
            var kii = new double[nh * nh];
            for (int i = 0; i < nh; i++)
                for (int j = 0; j < nh; j++) kii[i * nh + j] = ka[(12 + i) * n + 12 + j];
            var inv = InvertSmall(kii, nh) ?? throw new StructuralInstabilityException($"Member '{mem.Name}' became a mechanism (all hinges plastic with no member stiffness).", member: mem.Name);
            var rec = new double[nh * 12];
            for (int i = 0; i < nh; i++)
                for (int j = 0; j < 12; j++)
                {
                    double s = 0;
                    for (int m = 0; m < nh; m++) s += inv[i * nh + m] * ka[(12 + m) * n + j];
                    rec[i * 12 + j] = s;
                }
            var kc = new double[144];
            for (int a = 0; a < 12; a++)
                for (int b = 0; b < 12; b++)
                {
                    double s = ka[a * n + b];
                    for (int m = 0; m < nh; m++) s -= ka[a * n + 12 + m] * rec[m * 12 + b];
                    kc[a * 12 + b] = s;
                }
            map[group.Key] = new Tangent { K = kc, Dofs = list.Select(h => h.Dof).ToArray(), Recovery = rec };
        }
        return map;
    }

    private static double[]? InvertSmall(double[] a, int n)
    {
        var m = (double[])a.Clone();
        var inv = new double[n * n];
        for (int i = 0; i < n; i++) inv[i * n + i] = 1;
        double scale = 0;
        for (int i = 0; i < n; i++) scale = Math.Max(scale, Math.Abs(m[i * n + i]));
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(m[r * n + c]) > Math.Abs(m[p * n + c])) p = r;
            if (Math.Abs(m[p * n + c]) <= 1e-12 * Math.Max(scale, 1e-300)) return null;
            for (int j = 0; j < n; j++)
            {
                (m[c * n + j], m[p * n + j]) = (m[p * n + j], m[c * n + j]);
                (inv[c * n + j], inv[p * n + j]) = (inv[p * n + j], inv[c * n + j]);
            }
            double d = m[c * n + c];
            for (int j = 0; j < n; j++) { m[c * n + j] /= d; inv[c * n + j] /= d; }
            for (int r = 0; r < n; r++)
            {
                if (r == c) continue;
                double f = m[r * n + c];
                for (int j = 0; j < n; j++) { m[r * n + j] -= f * m[c * n + j]; inv[r * n + j] -= f * inv[c * n + j]; }
            }
        }
        return inv;
    }

    /// <summary>Lumped mass per node along the control axis (kg), for <see cref="N2Method"/>.</summary>
    internal static double[] NodeMasses(StructuralModel model, int axis, ModalOptions? massOptions)
    {
        var cm = CompiledModel.Compile(model);
        var mass = ModalAnalysis.AssembleMass(cm, massOptions ?? new ModalOptions());
        var r = new double[cm.NodeCount];
        for (int i = 0; i < r.Length; i++) r[i] = mass[6 * i + axis];
        return r;
    }

    /// <summary>Nodal pattern forces along the control axis (N per unit λ).</summary>
    internal static double[] PatternForces(StructuralModel model, string loadCase, int axis)
    {
        var cm = CompiledModel.Compile(model);
        var lv = cm.BuildLoadCase(model.FindLoadCase(loadCase)!);
        var r = new double[cm.NodeCount];
        for (int i = 0; i < r.Length; i++) r[i] = lv.Nodal[6 * i + axis];
        return r;
    }
}
